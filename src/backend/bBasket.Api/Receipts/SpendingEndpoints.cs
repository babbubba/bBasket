using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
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
            .WithSummary("Private spending totals for active published receipts, split by currency, chain and store. Dates are inclusive purchase days.")
            .ProducesProblem(400).ProducesProblem(401).ProducesProblem(403);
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
        var current = ReceiptHistory.ActiveRevisions(db);
        if (from is { } first) current = current.Where(revision => revision.PurchaseDate >= first);
        if (to is { } last) current = current.Where(revision => revision.PurchaseDate <= last);
        if (currency is not null) current = current.Where(revision => revision.Currency == currency);
        if (storeId is { } storeFilter) current = current.Where(revision => revision.StoreId == storeFilter);
        if (unknownStore == true) current = current.Where(revision => revision.StoreId == null);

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
                             revision.DeclaredTotal, revision.ComputedDue, revision.ReconciliationStatus,
                             Applied = payment.Total,
                             Covered = payment.Total == revision.DeclaredTotal && payment.HasInconsistentChange == false
                         };
        var groups = await classified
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

        var summaries = groups.GroupBy(row => row.Key.Currency).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
            new SpendingCurrencyView(group.Key, Totals.Sum(group.Select(row => row.Amounts)).View(),
                group.GroupBy(row => new { row.Key.ChainId, row.Key.ChainName })
                    .OrderBy(chain => chain.Key.ChainName, StringComparer.OrdinalIgnoreCase)
                    .Select(chain => new SpendingChainView(chain.Key.ChainId, chain.Key.ChainName,
                        Totals.Sum(chain.Select(row => row.Amounts)).View(),
                        chain.OrderBy(row => row.Key.City, StringComparer.OrdinalIgnoreCase)
                            .ThenBy(row => row.Key.Address, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Key.StoreId)
                            .Select(row => new SpendingStoreView(row.Key.StoreId, row.Key.Address, row.Key.City,
                                row.Key.VerifiedStoreCode, row.Amounts.View())).ToArray())).ToArray())).ToArray();
        return TypedResults.Ok(new SpendingSummaryView(summaries));
    }

    private static ProblemHttpResult Invalid(string code) =>
        TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["code"] = code });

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
internal sealed record SpendingChainView(Guid? ChainId, string? ChainName, SpendingTotalsView Totals, SpendingStoreView[] Stores);
internal sealed record SpendingStoreView(Guid? StoreId, string? Address, string? City, string? StoreCode, SpendingTotalsView Totals);
/// <summary>Payment coverage describes whether the recorded applied amounts cover the declared due on each receipt.</summary>
internal sealed record SpendingTotalsView(int ReceiptCount, string DeclaredDue, string ComputedDue, string Difference,
    int DiscrepancyCount, string? AppliedPayments, int CoveredPaymentCount, int PartialPaymentCount, int MissingPaymentCount);
