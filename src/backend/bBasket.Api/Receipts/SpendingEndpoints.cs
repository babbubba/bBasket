using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Api.Security;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class SpendingEndpoints
{
    public static void MapSpending(this RouteGroupBuilder api)
    {
        api.MapGet("/spending/summary", GetSummaryAsync)
            .RequireAuthorization(BasketPolicies.Workspace)
            .WithTags("Spending")
            .WithName("GetSpendingSummary")
            .WithSummary("Private spending totals for active published receipts, split by currency, chain and store. Receipts without a verified store " +
                "(no store, or a store or chain that is not Verified now) are split by the printed merchant group stored on their revision (opaque printedKey handle, identity " +
                "PrintedUnverified, a text grouping and never a verified identity) plus a residual Unknown group. Dates are inclusive purchase days.")
            .Produces<SpendingSummaryView>().ProducesProblem(401).ProducesProblem(403).ProducesProblem(422);
        api.MapGet("/spending/receipts", ListReceiptsAsync)
            .RequireAuthorization(BasketPolicies.Workspace)
            .WithTags("Spending")
            .WithName("ListSpendingReceipts")
            .WithSummary("Drill-down of the spending summary: the active published receipts of one group (verified store or chain, printed merchant group, " +
                "or the residual unknown group) with the link targets for a store association. printedGroup is the opaque printedKey handle of a group (22 base64url characters; anything else is 422 invalid_printed_group); " +
                "linked=any also returns the receipts of that printed merchant that already have a store (default unlinked, as in the summary).")
            .Produces<SpendingReceiptsView>().ProducesProblem(401).ProducesProblem(403).ProducesProblem(422);
    }

    private static async Task<Results<Ok<SpendingSummaryView>, ProblemHttpResult>> GetSummaryAsync(
        DateOnly? from, DateOnly? to, string? currency, Guid? chainId, Guid? storeId, bool? unknownStore,
        BasketDbContext db, CancellationToken ct)
    {
        currency = currency?.Trim().ToUpperInvariant();
        if (from > to) return Invalid("invalid_period");
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
            return Invalid("invalid_currency");
        if (chainId == Guid.Empty || storeId == Guid.Empty || unknownStore == true && (storeId.HasValue || chainId.HasValue))
            return Invalid("invalid_store_filter");

        var classified = Classify(db, from, to, currency, storeId, chainId);
        if (unknownStore == true) classified = classified.Where(row => !row.VerifiedStore);

        // Count and sum applied amounts before joining, so a split payment cannot multiply a receipt's due.
        var applied = from payment in db.ReceiptPayments.AsNoTracking()
                      where payment.IsPublished
                      group payment by payment.RevisionId into payments
                      select new
                      {
                          RevisionId = payments.Key,
                          Total = (decimal?)payments.Sum(payment => payment.AppliedAmount),
                          HasInconsistentChange = (bool?)payments.Any(payment => payment.Tendered.HasValue && payment.Change.HasValue &&
                              payment.Tendered.Value - payment.Change.Value != payment.AppliedAmount)
                      };
        var rows = from row in classified
                   join payment in applied on row.RevisionId equals payment.RevisionId into payments
                   from payment in payments.DefaultIfEmpty()
                   select new
                   {
                       row.Currency, row.StoreId, row.ChainId, row.ChainName, row.StoreAddress, row.StoreCity, row.StoreCode, row.VerifiedStore,
                       row.PrintedKey, row.DeclaredTotal, row.ComputedDue, row.Reconciliation,
                       Applied = payment.Total,
                       Covered = payment.Total == row.DeclaredTotal && payment.HasInconsistentChange == false
                   };

        // Verified stores and printed merchant groups are both grouped in SQL (the printed key is persisted on the revision).
        var verifiedGroups = await rows.Where(row => row.VerifiedStore)
            .GroupBy(row => new { row.Currency, row.StoreId, row.ChainId, row.ChainName, row.StoreAddress, row.StoreCity, row.StoreCode })
            .Select(group => new
            {
                group.Key,
                Amounts = new Totals(
                    group.Count(), group.Sum(row => row.DeclaredTotal), group.Sum(row => row.ComputedDue),
                    group.Count(row => row.Reconciliation == ReconciliationStatus.Discrepancy),
                    group.Sum(row => row.Applied) ?? 0m,
                    group.Count(row => row.Covered), group.Count(row => row.Applied != null))
            }).ToArrayAsync(ct);
        var printedGroups = await rows.Where(row => !row.VerifiedStore)
            .GroupBy(row => new { row.Currency, row.PrintedKey })
            .Select(group => new
            {
                group.Key,
                Amounts = new Totals(
                    group.Count(), group.Sum(row => row.DeclaredTotal), group.Sum(row => row.ComputedDue),
                    group.Count(row => row.Reconciliation == ReconciliationStatus.Discrepancy),
                    group.Sum(row => row.Applied) ?? 0m,
                    group.Count(row => row.Covered), group.Count(row => row.Applied != null))
            }).ToArrayAsync(ct);
        // The label of a printed group is its most frequent printed spelling (ties by ordinal order): counted in SQL per spelling.
        var names = await classified.Where(row => !row.VerifiedStore && row.PrintedKey != null && row.MerchantName != null)
            .GroupBy(row => new { row.Currency, row.PrintedKey, Text = row.MerchantName })
            .Select(group => new Spelling(group.Key.Currency, group.Key.PrintedKey!, group.Key.Text!, group.Count())).ToArrayAsync(ct);
        var addresses = await classified.Where(row => !row.VerifiedStore && row.PrintedKey != null && row.MerchantAddress != null)
            .GroupBy(row => new { row.Currency, row.PrintedKey, Text = row.MerchantAddress })
            .Select(group => new Spelling(group.Key.Currency, group.Key.PrintedKey!, group.Key.Text!, group.Count())).ToArrayAsync(ct);

        var groups = verifiedGroups.Select(row => new Group(row.Key.Currency, row.Key.ChainId, row.Key.ChainName, row.Key.StoreId,
                row.Key.StoreAddress, row.Key.StoreCity, row.Key.StoreCode, SpendingIdentity.Verified, null, null, null, row.Amounts)).ToList();
        groups.AddRange(printedGroups.Select(row => row.Key.PrintedKey is null
            ? new Group(row.Key.Currency, null, null, null, null, null, null, SpendingIdentity.Unknown, null, null, null, row.Amounts)
            : new Group(row.Key.Currency, null, null, null, null, null, null, SpendingIdentity.PrintedUnverified, row.Key.PrintedKey,
                Display(names, row.Key.Currency, row.Key.PrintedKey), Display(addresses, row.Key.Currency, row.Key.PrintedKey), row.Amounts)));

        var summaries = groups.GroupBy(row => row.Currency).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
            new SpendingCurrencyView(group.Key, Totals.Sum(group.Select(row => row.Amounts)).View(),
                group.GroupBy(row => new { row.ChainId, row.ChainName })
                    .OrderBy(chain => chain.Key.ChainName, StringComparer.OrdinalIgnoreCase)
                    .Select(chain => new SpendingChainView(chain.Key.ChainId, chain.Key.ChainName,
                        chain.Key.ChainId is null ? SpendingChainIdentity.Unverified : SpendingChainIdentity.Verified,
                        Totals.Sum(chain.Select(row => row.Amounts)).View(),
                        chain.OrderBy(row => row.Identity)
                            .ThenBy(row => row.City, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(row => row.Address, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(row => row.PrintedName, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(row => row.PrintedAddress, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(row => row.PrintedKey, StringComparer.Ordinal)
                            .ThenBy(row => row.StoreId)
                            .Select(row => new SpendingStoreView(row.StoreId, row.Address, row.City, row.StoreCode, row.Amounts.View(),
                                row.Identity, row.PrintedKey, row.PrintedName, row.PrintedAddress)).ToArray())).ToArray())).ToArray();
        return TypedResults.Ok(new SpendingSummaryView(summaries));
    }

    private static async Task<Results<Ok<SpendingReceiptsView>, ProblemHttpResult>> ListReceiptsAsync(
        DateOnly? from, DateOnly? to, string? currency, Guid? chainId, Guid? storeId, bool? unknownStore, string? printedGroup,
        bool? unknownGroup, string? linked, int? limit, string? cursor, BasketDbContext db, CancellationToken ct)
    {
        currency = currency?.Trim().ToUpperInvariant();
        if (from > to) return Invalid("invalid_period");
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
            return Invalid("invalid_currency");
        var printed = string.IsNullOrWhiteSpace(printedGroup) ? null : printedGroup.Trim();
        // Clients only ever see the opaque handle of a printed merchant key; anything else (a raw key, another format) is refused.
        if (printed is not null && !PrintedMerchantKey.IsHandle(printed)) return Invalid("invalid_printed_group");
        var residual = unknownGroup == true;
        bool? anyLink = linked?.Trim().ToLowerInvariant() switch
        {
            null => false, "unlinked" => false, "any" => true, _ => null
        };
        if (anyLink is null || linked is not null && printed is null) return Invalid("invalid_store_filter");
        var unverifiedOnly = unknownStore == true || residual || printed is not null && anyLink == false;
        if (chainId == Guid.Empty || storeId == Guid.Empty ||
            (unknownStore == true || printed is not null || residual) && (storeId.HasValue || chainId.HasValue) ||
            printed is not null && (residual || unknownStore == true && anyLink == true))
            return Invalid("invalid_store_filter");
        var take = limit ?? 25;
        if (take is < 1 or > 100) return Invalid("invalid_limit");
        SpendingCursor? after = null;
        if (cursor is not null)
        {
            after = ReadCursor(cursor);
            if (after is null) return Invalid("invalid_cursor");
        }

        var rows = Classify(db, from, to, currency, storeId, chainId);
        if (unverifiedOnly) rows = rows.Where(row => !row.VerifiedStore);
        // A store or chain drill-down lists what the summary counts in that verified group: a receipt whose store or chain is no longer
        // Verified is counted in its printed group and is listed there, not here.
        if (storeId.HasValue || chainId.HasValue) rows = rows.Where(row => row.VerifiedStore);
        if (printed is not null) rows = rows.Where(row => row.PrintedKey == printed);
        if (residual) rows = rows.Where(row => row.PrintedKey == null);
        if (after is { } position)
            rows = rows.Where(row => row.PurchaseDate < position.Day || row.PurchaseDate == position.Day && row.ReceiptId.CompareTo(position.ReceiptId) < 0);
        var page = await rows.OrderByDescending(row => row.PurchaseDate).ThenByDescending(row => row.ReceiptId).Take(take + 1).ToArrayAsync(ct);

        var items = page.Take(take).Select(row => new SpendingReceiptView(row.ReceiptId, row.RevisionId, row.RevisionNumber, row.PurchaseDate,
            row.Currency, ReceiptInput.Format(row.DeclaredTotal, 2)!, ReceiptInput.Format(row.ComputedDue, 2)!, row.Reconciliation.ToString(),
            row.VerifiedStore ? SpendingIdentity.Verified : row.PrintedKey is null ? SpendingIdentity.Unknown : SpendingIdentity.PrintedUnverified,
            row.StoreId, row.ChainId, row.ChainName, row.StoreAddress, row.StoreCity, row.PrintedKey, row.MerchantName, row.MerchantAddress,
            new SpendingStoreLinkView(row.WorkingDraftId is null, row.WorkingDraftId is null ? null : "WorkingDraftOpen", row.WorkingDraftId))).ToArray();
        var next = page.Length > take
            ? WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new SpendingCursor(page[take - 1].PurchaseDate, page[take - 1].ReceiptId)))
            : null;
        return TypedResults.Ok(new SpendingReceiptsView(items, next));
    }

    /// <summary>
    /// The active published revisions of the workspace with their store, chain and printed merchant handle (the opaque form of the
    /// server-side key). A store counts as verified only while the store and its chain are Verified (<see cref="VerifiedStoreQuery"/>, as
    /// for prices): a suspended or never verified store groups by the printed merchant like no store.
    /// All three receipt tables use the request's workspace filter; the published pointer picks one revision per receipt.
    /// </summary>
    private static IQueryable<ClassifiedRow> Classify(BasketDbContext db, DateOnly? from, DateOnly? to, string? currency, Guid? storeId, Guid? chainId)
    {
        var current = ReceiptHistory.ActiveRevisions(db);
        if (from is { } first) current = current.Where(revision => revision.PurchaseDate >= first);
        if (to is { } last) current = current.Where(revision => revision.PurchaseDate <= last);
        if (currency is not null) current = current.Where(revision => revision.Currency == currency);
        if (storeId is { } storeFilter) current = current.Where(revision => revision.StoreId == storeFilter);
        var rows = from revision in current
                   join receipt in db.Receipts.AsNoTracking() on revision.ReceiptId equals receipt.Id
                   join s in db.Stores.AsNoTracking() on revision.StoreId equals s.Id into stores
                   from store in stores.DefaultIfEmpty()
                   join c in db.RetailChains.AsNoTracking() on store.ChainId equals c.Id into chains
                   from chain in chains.DefaultIfEmpty()
                   let verifiedStore = db.VerifiedStores().Any(verified => verified.Id == revision.StoreId)
                   select new ClassifiedRow
                   {
                       ReceiptId = revision.ReceiptId, RevisionId = revision.Id, RevisionNumber = revision.RevisionNumber,
                       PurchaseDate = revision.PurchaseDate, Currency = revision.Currency, DeclaredTotal = revision.DeclaredTotal,
                       ComputedDue = revision.ComputedDue, Reconciliation = revision.ReconciliationStatus, StoreId = revision.StoreId,
                       ChainId = (Guid?)store.ChainId, ChainName = chain.CanonicalName, StoreAddress = store.Address, StoreCity = store.City,
                       StoreCode = store.VerifiedStoreCode,
                       VerifiedStore = verifiedStore,
                       PrintedKey = revision.PrintedMerchantHandle, MerchantName = revision.MerchantName, MerchantAddress = revision.MerchantAddress,
                       WorkingDraftId = receipt.WorkingDraftId
                   };
        if (chainId is { } chainFilter) rows = rows.Where(row => row.ChainId == chainFilter);
        return rows;
    }

    private static string? Display(Spelling[] spellings, string currency, string key) => spellings
        .Where(row => row.Currency == currency && row.Key == key)
        .GroupBy(row => row.Text.Trim()).Where(group => group.Key.Length > 0)
        .OrderByDescending(group => group.Sum(row => row.Count)).ThenBy(group => group.Key, StringComparer.Ordinal)
        .Select(group => group.Key).FirstOrDefault();

    private static SpendingCursor? ReadCursor(string value)
    {
        if (value.Length > 192) return null;
        try
        {
            return JsonSerializer.Deserialize<SpendingCursor>(WebEncoders.Base64UrlDecode(value)) is { } cursor &&
                cursor.Day != default && cursor.ReceiptId != Guid.Empty ? cursor : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private static ProblemHttpResult Invalid(string code) =>
        TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    private sealed record SpendingCursor(DateOnly Day, Guid ReceiptId);

    private sealed record Spelling(string Currency, string Key, string Text, int Count);

    private sealed class ClassifiedRow
    {
        public Guid ReceiptId { get; init; }
        public Guid RevisionId { get; init; }
        public int RevisionNumber { get; init; }
        public DateOnly PurchaseDate { get; init; }
        public required string Currency { get; init; }
        public decimal DeclaredTotal { get; init; }
        public decimal ComputedDue { get; init; }
        public ReconciliationStatus Reconciliation { get; init; }
        public Guid? StoreId { get; init; }
        public Guid? ChainId { get; init; }
        public string? ChainName { get; init; }
        public string? StoreAddress { get; init; }
        public string? StoreCity { get; init; }
        public string? StoreCode { get; init; }
        public bool VerifiedStore { get; init; }
        public string? PrintedKey { get; init; }
        public string? MerchantName { get; init; }
        public string? MerchantAddress { get; init; }
        public Guid? WorkingDraftId { get; init; }
    }

    private sealed record Group(string Currency, Guid? ChainId, string? ChainName, Guid? StoreId, string? Address, string? City,
        string? StoreCode, SpendingIdentity Identity, string? PrintedKey, string? PrintedName, string? PrintedAddress, Totals Amounts);

    private sealed record Totals(int Receipts, decimal Declared, decimal Computed, int Discrepancies,
        decimal Applied, int Covered, int Recorded)
    {
        public static Totals Sum(IEnumerable<Totals> rows) =>
            rows.Aggregate(new Totals(0, 0, 0, 0, 0, 0, 0), (a, b) => new Totals(a.Receipts + b.Receipts,
                a.Declared + b.Declared, a.Computed + b.Computed, a.Discrepancies + b.Discrepancies,
                a.Applied + b.Applied, a.Covered + b.Covered, a.Recorded + b.Recorded));

        public SpendingTotalsView View() => new(Receipts, ReceiptInput.Format(Declared, 2)!, ReceiptInput.Format(Computed, 2)!,
            ReceiptInput.Format(Computed - Declared, 2)!, Discrepancies,
            Recorded == 0 ? null : ReceiptInput.Format(Applied, 2), Covered, Recorded - Covered, Receipts - Recorded);
    }
}

/// <summary>Verified: a catalog store whose store and chain are Verified. PrintedUnverified: a printed merchant key group (text only). Unknown: no printed merchant name.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SpendingIdentity>))]
internal enum SpendingIdentity { Verified, PrintedUnverified, Unknown }

/// <summary>Verified: a catalog chain. Unverified: the bucket of the receipts without a verified store (<c>ChainId</c> null).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SpendingChainIdentity>))]
internal enum SpendingChainIdentity { Verified, Unverified }

internal sealed record SpendingSummaryView(SpendingCurrencyView[] Currencies);
internal sealed record SpendingCurrencyView(string Currency, SpendingTotalsView Totals, SpendingChainView[] Chains);

/// <summary>
/// <c>Identity</c> is <c>Verified</c> for a catalog chain and <c>Unverified</c> for the bucket of receipts without a verified
/// store (<c>ChainId</c> null), whose <c>Stores</c> are the printed-merchant groups.
/// </summary>
internal sealed record SpendingChainView(Guid? ChainId, string? ChainName, SpendingChainIdentity Identity, SpendingTotalsView Totals, SpendingStoreView[] Stores);

/// <summary>
/// One spending group. <c>Identity</c>: <c>Verified</c> (a catalog store, <c>StoreId</c> set), <c>PrintedUnverified</c> (receipts whose revision
/// has the same <c>PrintedKey</c>, an opaque per-workspace handle of the server-side printed merchant key (same printed name, street and postal code); a text grouping, never a verified identity; <c>PrintedName</c>/
/// <c>PrintedAddress</c> are the most frequent printed spellings) or <c>Unknown</c> (no printed merchant at all). Drill-down: <c>storeId</c>,
/// <c>printedGroup=PrintedKey</c> or <c>unknownGroup=true</c>.
/// </summary>
internal sealed record SpendingStoreView(Guid? StoreId, string? Address, string? City, string? StoreCode, SpendingTotalsView Totals,
    SpendingIdentity Identity, string? PrintedKey, string? PrintedName, string? PrintedAddress);
/// <summary>Payment coverage describes whether the recorded applied amounts cover the declared due on each receipt.</summary>
internal sealed record SpendingTotalsView(int ReceiptCount, string DeclaredDue, string ComputedDue, string Difference,
    int DiscrepancyCount, string? AppliedPayments, int CoveredPaymentCount, int PartialPaymentCount, int MissingPaymentCount);

internal sealed record SpendingReceiptsView(SpendingReceiptView[] Items, string? NextCursor);

/// <summary>
/// One receipt of a spending group. <c>RevisionId</c> is the active published revision (the <c>expectedRevisionId</c> of a store relink);
/// <c>PrintedKey</c> is the opaque printed merchant handle of that revision (also on receipts with a store); <c>StoreLink</c> says whether an
/// association can start now. Identity is as in <see cref="SpendingStoreView"/>.
/// </summary>
internal sealed record SpendingReceiptView(Guid ReceiptId, Guid RevisionId, int RevisionNumber, DateOnly PurchaseDate, string Currency,
    string DeclaredDue, string ComputedDue, string ReconciliationStatus, SpendingIdentity Identity, Guid? StoreId, Guid? ChainId, string? ChainName,
    string? StoreAddress, string? StoreCity, string? PrintedKey, string? PrintedMerchant, string? PrintedAddress, SpendingStoreLinkView StoreLink);

/// <summary><c>Possible</c> is false while the receipt has an open working draft (<c>BlockedReason</c> WorkingDraftOpen): the store is then edited on that draft.</summary>
internal sealed record SpendingStoreLinkView(bool Possible, string? BlockedReason, Guid? WorkingDraftId);
