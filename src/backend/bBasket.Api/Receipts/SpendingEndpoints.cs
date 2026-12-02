using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class SpendingEndpoints
{
    public const string Verified = "Verified";
    public const string PrintedUnverified = "PrintedUnverified";
    public const string Unknown = "Unknown";

    public static void MapSpending(this RouteGroupBuilder api)
    {
        api.MapGet("/spending/summary", GetSummaryAsync)
            .RequireAuthorization(BasketPolicies.Workspace)
            .WithTags("Spending")
            .WithName("GetSpendingSummary")
            .WithSummary("Private spending totals for active published receipts, split by currency, chain and store. Receipts without a verified store are split by the merchant printed on them (identity PrintedUnverified, a text grouping and never a verified identity) plus a residual Unknown group. Dates are inclusive purchase days.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403);
        api.MapGet("/spending/receipts", ListReceiptsAsync)
            .RequireAuthorization(BasketPolicies.Workspace)
            .WithTags("Spending")
            .WithName("ListSpendingReceipts")
            .WithSummary("Drill-down of the spending summary: the active published receipts of one group (verified store or chain, printed merchant group, or the residual unknown group) with the link targets for a store association.")
            .Produces<SpendingReceiptsView>().ProducesProblem(400).ProducesProblem(401).ProducesProblem(403);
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

        // All three receipt tables use the request's workspace filter. The published pointer picks one revision per receipt.
        var current = Filter(ReceiptHistory.ActiveRevisions(db), from, to, currency, storeId, unknownStore == true);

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
        var classified = from revision in current
                         join store in db.Stores.AsNoTracking() on revision.StoreId equals store.Id into stores
                         from store in stores.DefaultIfEmpty()
                         join chain in db.RetailChains.AsNoTracking() on store.ChainId equals chain.Id into chains
                         from chain in chains.DefaultIfEmpty()
                         join payment in applied on revision.Id equals payment.RevisionId into payments
                         from payment in payments.DefaultIfEmpty()
                         where chainId == null || store.ChainId == chainId
                         select new
                         {
                             revision.Currency, revision.StoreId, ChainId = (Guid?)store.ChainId,
                             ChainName = chain.CanonicalName, store.Address, store.City, store.VerifiedStoreCode,
                             revision.MerchantName, revision.MerchantAddress,
                             revision.DeclaredTotal, revision.ComputedDue, revision.ReconciliationStatus,
                             Applied = payment.Total,
                             Covered = payment.Total == revision.DeclaredTotal && payment.HasInconsistentChange == false
                         };

        // Verified stores: grouped in SQL, exactly as before.
        var verifiedGroups = await classified.Where(row => row.StoreId != null)
            .GroupBy(row => new { row.Currency, row.StoreId, row.ChainId, row.ChainName, row.Address, row.City, row.VerifiedStoreCode })
            .Select(group => new
            {
                group.Key,
                Amounts = new Totals(
                    group.Count(), group.Sum(row => row.DeclaredTotal), group.Sum(row => row.ComputedDue),
                    group.Count(row => row.ReconciliationStatus == ReconciliationStatus.Discrepancy),
                    group.Sum(row => row.Applied) ?? 0m,
                    group.Count(row => row.Covered), group.Count(row => row.Applied != null))
            }).ToArrayAsync(ct);

        // Receipts without a verified store: one row each, grouped by the printed merchant key (text normalization cannot run in SQL).
        var looseRows = await classified.Where(row => row.StoreId == null).Select(row => new
        {
            row.Currency, row.MerchantName, row.MerchantAddress, row.DeclaredTotal, row.ComputedDue, row.ReconciliationStatus,
            row.Applied, row.Covered
        }).ToArrayAsync(ct);
        var loose = looseRows.Select(row => new LooseRow(row.Currency, row.MerchantName, row.MerchantAddress,
            new Totals(1, row.DeclaredTotal, row.ComputedDue, row.ReconciliationStatus == ReconciliationStatus.Discrepancy ? 1 : 0,
                row.Applied ?? 0m, row.Covered ? 1 : 0, row.Applied != null ? 1 : 0))).ToArray();

        var groups = verifiedGroups.Select(row => new Group(row.Key.Currency, row.Key.ChainId, row.Key.ChainName, row.Key.StoreId,
                row.Key.Address, row.Key.City, row.Key.VerifiedStoreCode, Verified, null, null, null, row.Amounts)).ToList();
        foreach (var bucket in loose.GroupBy(row => (row.Currency, Key: PrintedMerchantKey.Of(row.MerchantName, row.MerchantAddress))))
        {
            var amounts = Totals.Sum(bucket.Select(row => row.Amounts));
            groups.Add(bucket.Key.Key is null
                ? new Group(bucket.Key.Currency, null, null, null, null, null, null, Unknown, null, null, null, amounts)
                : new Group(bucket.Key.Currency, null, null, null, null, null, null, PrintedUnverified, bucket.Key.Key,
                    Display(bucket.Select(row => row.MerchantName)), Display(bucket.Select(row => row.MerchantAddress)), amounts));
        }

        var summaries = groups.GroupBy(row => row.Currency).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
            new SpendingCurrencyView(group.Key, Totals.Sum(group.Select(row => row.Amounts)).View(),
                group.GroupBy(row => new { row.ChainId, row.ChainName })
                    .OrderBy(chain => chain.Key.ChainName, StringComparer.OrdinalIgnoreCase)
                    .Select(chain => new SpendingChainView(chain.Key.ChainId, chain.Key.ChainName,
                        chain.Key.ChainId is null ? "Unverified" : Verified,
                        Totals.Sum(chain.Select(row => row.Amounts)).View(),
                        chain.OrderBy(row => Rank(row.Identity))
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
        bool? unknownGroup, int? limit, string? cursor, BasketDbContext db, CancellationToken ct)
    {
        currency = currency?.Trim().ToUpperInvariant();
        if (from > to) return Invalid("invalid_period");
        if (currency is not null && (currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper)))
            return Invalid("invalid_currency");
        var printed = string.IsNullOrWhiteSpace(printedGroup) ? null : printedGroup.Trim();
        var residual = unknownGroup == true;
        var looseOnly = unknownStore == true || printed is not null || residual;
        if (chainId == Guid.Empty || storeId == Guid.Empty || printed?.Length > PrintedMerchantKey.MaxKeyLength ||
            looseOnly && (storeId.HasValue || chainId.HasValue) || printed is not null && residual)
            return Invalid("invalid_store_filter");
        var take = limit ?? 25;
        if (take is < 1 or > 100) return Invalid("invalid_limit");
        SpendingCursor? after = null;
        if (cursor is not null)
        {
            after = ReadCursor(cursor);
            if (after is null) return Invalid("invalid_cursor");
        }

        var current = Filter(ReceiptHistory.ActiveRevisions(db), from, to, currency, storeId, looseOnly);
        var joined = from revision in current
                     join receipt in db.Receipts.AsNoTracking() on revision.ReceiptId equals receipt.Id
                     join s in db.Stores.AsNoTracking() on revision.StoreId equals s.Id into stores
                     from store in stores.DefaultIfEmpty()
                     join c in db.RetailChains.AsNoTracking() on store.ChainId equals c.Id into chains
                     from chain in chains.DefaultIfEmpty()
                     where chainId == null || store.ChainId == chainId
                     select new
                     {
                         revision.ReceiptId, RevisionId = revision.Id, revision.RevisionNumber, revision.PurchaseDate, revision.Currency,
                         revision.DeclaredTotal, revision.ComputedDue, revision.ReconciliationStatus, revision.StoreId,
                         ChainId = (Guid?)store.ChainId, ChainName = chain.CanonicalName, StoreAddress = store.Address, StoreCity = store.City,
                         revision.MerchantName, revision.MerchantAddress, receipt.WorkingDraftId
                     };
        Row[] page;
        if (printed is null && !residual)
        {
            if (after is { } position)
                joined = joined.Where(row => row.PurchaseDate < position.Day || row.PurchaseDate == position.Day && row.ReceiptId.CompareTo(position.ReceiptId) < 0);
            page = (await joined.OrderByDescending(row => row.PurchaseDate).ThenByDescending(row => row.ReceiptId).Take(take + 1).ToArrayAsync(ct))
                .Select(row => new Row(row.ReceiptId, row.RevisionId, row.RevisionNumber, row.PurchaseDate, row.Currency, row.DeclaredTotal,
                    row.ComputedDue, row.ReconciliationStatus, row.StoreId, row.ChainId, row.ChainName, row.StoreAddress, row.StoreCity,
                    row.MerchantName, row.MerchantAddress, row.WorkingDraftId)).ToArray();
        }
        else
        {
            // The printed key is computed in code: the candidate set (receipts without a verified store) is loaded and filtered here.
            var candidates = (await joined.ToArrayAsync(ct)).Select(row => new Row(row.ReceiptId, row.RevisionId, row.RevisionNumber,
                row.PurchaseDate, row.Currency, row.DeclaredTotal, row.ComputedDue, row.ReconciliationStatus, row.StoreId, row.ChainId,
                row.ChainName, row.StoreAddress, row.StoreCity, row.MerchantName, row.MerchantAddress, row.WorkingDraftId));
            var matching = candidates.Where(row =>
            {
                var key = PrintedMerchantKey.Of(row.MerchantName, row.MerchantAddress);
                return printed is not null ? key == printed : key is null;
            }).OrderByDescending(row => row.PurchaseDate).ThenByDescending(row => row.ReceiptId).AsEnumerable();
            if (after is { } position)
                matching = matching.Where(row => row.PurchaseDate < position.Day || row.PurchaseDate == position.Day && row.ReceiptId.CompareTo(position.ReceiptId) < 0);
            page = matching.Take(take + 1).ToArray();
        }

        var items = page.Take(take).Select(row =>
        {
            var key = row.StoreId is null ? PrintedMerchantKey.Of(row.MerchantName, row.MerchantAddress) : null;
            var identity = row.StoreId is not null ? Verified : key is null ? Unknown : PrintedUnverified;
            return new SpendingReceiptView(row.ReceiptId, row.RevisionId, row.RevisionNumber, row.PurchaseDate, row.Currency,
                ReceiptInput.Format(row.DeclaredTotal, 2)!, ReceiptInput.Format(row.ComputedDue, 2)!,
                row.Reconciliation.ToString(), identity, row.StoreId, row.ChainId, row.ChainName, row.StoreAddress, row.StoreCity, key,
                row.MerchantName, row.MerchantAddress,
                new SpendingStoreLinkView(row.WorkingDraftId is null, row.WorkingDraftId is null ? null : "WorkingDraftOpen", row.WorkingDraftId));
        }).ToArray();
        var next = page.Length > take
            ? WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new SpendingCursor(page[take - 1].PurchaseDate, page[take - 1].ReceiptId)))
            : null;
        return TypedResults.Ok(new SpendingReceiptsView(items, next));
    }

    private static IQueryable<ReceiptRevision> Filter(IQueryable<ReceiptRevision> current, DateOnly? from, DateOnly? to, string? currency,
        Guid? storeId, bool unverifiedOnly)
    {
        if (from is { } first) current = current.Where(revision => revision.PurchaseDate >= first);
        if (to is { } last) current = current.Where(revision => revision.PurchaseDate <= last);
        if (currency is not null) current = current.Where(revision => revision.Currency == currency);
        if (storeId is { } storeFilter) current = current.Where(revision => revision.StoreId == storeFilter);
        if (unverifiedOnly) current = current.Where(revision => revision.StoreId == null);
        return current;
    }

    private static int Rank(string identity) => identity switch { Verified => 0, PrintedUnverified => 1, _ => 2 };

    /// <summary>The most frequent printed spelling of a group (ties by ordinal order), so the label is stable between requests.</summary>
    private static string? Display(IEnumerable<string?> values) => values.Select(value => value?.Trim())
        .Where(value => !string.IsNullOrEmpty(value)).GroupBy(value => value!)
        .OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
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
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    private sealed record SpendingCursor(DateOnly Day, Guid ReceiptId);

    private sealed record LooseRow(string Currency, string? MerchantName, string? MerchantAddress, Totals Amounts);

    private sealed record Group(string Currency, Guid? ChainId, string? ChainName, Guid? StoreId, string? Address, string? City,
        string? StoreCode, string Identity, string? PrintedKey, string? PrintedName, string? PrintedAddress, Totals Amounts);

    private sealed record Row(Guid ReceiptId, Guid RevisionId, int RevisionNumber, DateOnly PurchaseDate, string Currency,
        decimal DeclaredTotal, decimal ComputedDue, ReconciliationStatus Reconciliation, Guid? StoreId, Guid? ChainId, string? ChainName,
        string? StoreAddress, string? StoreCity, string? MerchantName, string? MerchantAddress, Guid? WorkingDraftId);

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

internal sealed record SpendingSummaryView(SpendingCurrencyView[] Currencies);
internal sealed record SpendingCurrencyView(string Currency, SpendingTotalsView Totals, SpendingChainView[] Chains);

/// <summary>
/// <c>Identity</c> is <c>Verified</c> for a catalog chain and <c>Unverified</c> for the bucket of receipts without a verified
/// store (<c>ChainId</c> null), whose <c>Stores</c> are the printed-merchant groups.
/// </summary>
internal sealed record SpendingChainView(Guid? ChainId, string? ChainName, string Identity, SpendingTotalsView Totals, SpendingStoreView[] Stores);

/// <summary>
/// One spending group. <c>Identity</c>: <c>Verified</c> (a catalog store, <c>StoreId</c> set), <c>PrintedUnverified</c> (receipts whose printed
/// merchant normalizes to the same <c>PrintedKey</c>: a text grouping, never a verified identity; <c>PrintedName</c>/<c>PrintedAddress</c> are the
/// most frequent printed spellings) or <c>Unknown</c> (no printed merchant at all). Drill-down: <c>storeId</c>, <c>printedGroup=PrintedKey</c> or <c>unknownGroup=true</c>.
/// </summary>
internal sealed record SpendingStoreView(Guid? StoreId, string? Address, string? City, string? StoreCode, SpendingTotalsView Totals,
    string Identity, string? PrintedKey, string? PrintedName, string? PrintedAddress);
/// <summary>Payment coverage describes whether the recorded applied amounts cover the declared due on each receipt.</summary>
internal sealed record SpendingTotalsView(int ReceiptCount, string DeclaredDue, string ComputedDue, string Difference,
    int DiscrepancyCount, string? AppliedPayments, int CoveredPaymentCount, int PartialPaymentCount, int MissingPaymentCount);

internal sealed record SpendingReceiptsView(SpendingReceiptView[] Items, string? NextCursor);

/// <summary>
/// One receipt of a spending group. <c>RevisionId</c> is the active published revision (the <c>expectedRevisionId</c> of a store relink);
/// <c>StoreLink</c> says whether an association can start now. Identity is as in <see cref="SpendingStoreView"/>.
/// </summary>
internal sealed record SpendingReceiptView(Guid ReceiptId, Guid RevisionId, int RevisionNumber, DateOnly PurchaseDate, string Currency,
    string DeclaredDue, string ComputedDue, string ReconciliationStatus, string Identity, Guid? StoreId, Guid? ChainId, string? ChainName,
    string? StoreAddress, string? StoreCity, string? PrintedKey, string? PrintedMerchant, string? PrintedAddress, SpendingStoreLinkView StoreLink);

/// <summary><c>Possible</c> is false while the receipt has an open working draft (<c>BlockedReason</c> WorkingDraftOpen): the store is then edited on that draft.</summary>
internal sealed record SpendingStoreLinkView(bool Possible, string? BlockedReason, Guid? WorkingDraftId);
