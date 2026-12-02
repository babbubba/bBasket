using bBasket.Api.Catalog;
using bBasket.Api.Security;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace bBasket.Api.Market;

internal static class MarketEndpoints
{
    public static void AddMarket(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<PriceProjection>();
        services.AddScoped<MarketQuery>();
        services.AddScoped<PriceSourceDiagnostics>();
    }

    public static void MapMarket(this RouteGroupBuilder api)
    {
        var workspace = api.MapGroup("").RequireAuthorization(BasketPolicies.Workspace).AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync);

        workspace.MapGet("/market/prices", (Guid? productId, Guid? merchandiseProductId, Guid? formatId, Guid? storeId, Guid? chainId,
                DateOnly? from, DateOnly? to, string? currency, string? basis, string? promo, string? quality, string? order, int? limit,
                string? cursor, MarketQuery query, CancellationToken ct)
                => query.PricesAsync(new MarketPriceFilter(productId, merchandiseProductId, formatId, storeId, chainId, from, to, currency,
                    basis, promo, quality, order, limit, cursor), ct))
            .WithTags("Market")
            .WithName("ListMarketPrices")
            .WithSummary("Shared observed prices of one product or merchandise, with store, sale unit and saved format. " +
                "A basis filter may select pack or documented drained mass from the same observation. Quality describes the source's physical coverage. " +
                "Counts are observations, never users; ordering by price requires compatible merchandise, currency, basis and promotion policy.")
            .Produces<MarketPricesView>().ProducesProblem(422);

        workspace.MapGet("/contributions/price-sources", (string? status, string? reason, Guid? receiptId, Guid? lineIdentityId, bool? current,
                int? limit, string? cursor, PriceSourceDiagnostics diagnostics, CancellationToken ct)
                => diagnostics.ListAsync(status, reason, receiptId, lineIdentityId, current, limit, cursor, ct))
            .WithTags("Contributions")
            .WithName("ListPriceSources")
            .WithSummary("Owner-only diagnostics of the workspace's price sources (Published, Pending*, Ineligible, Withdrawn): filter by status, reason, receipt or line, " +
                "with the printed line description, the receipt day, the missing identity part, a machine-readable suggestedAction per reason and a summary of the live sources by status and reason.")
            .Produces<PriceSourcesView>().ProducesProblem(422);

        workspace.MapPost("/contributions/price-sources/reevaluate", (PriceSourcesReevaluateInput input, PriceSourceDiagnostics diagnostics, CancellationToken ct)
                => diagnostics.ReevaluateAsync(input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithTags("Contributions")
            .WithName("ReevaluatePriceSources")
            .WithSummary("Owner-only: re-evaluates the live price sources of the workspace (optionally of the listed receipts, at most 100) with the current catalog and receipt facts, " +
                "under the same locks as a publication. Idempotent, never grants consent and never duplicates an observation.")
            .Produces<PriceSourcesReevaluateView>().ProducesProblem(403).ProducesProblem(404).ProducesProblem(422);
    }
}
