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

        workspace.MapGet("/contributions/price-sources", (string? status, int? limit, string? cursor, MarketQuery query, CancellationToken ct)
                => query.SourcesAsync(status, limit, cursor, ct))
            .WithTags("Contributions")
            .WithName("ListPriceSources")
            .WithSummary("Owner-only status and reason of the workspace's price sources (Published, Pending*, Ineligible, Withdrawn).")
            .Produces<PriceSourcesView>().ProducesProblem(422);
    }
}
