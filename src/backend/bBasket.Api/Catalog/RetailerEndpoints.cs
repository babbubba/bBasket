using bBasket.Api.Security;
using bBasket.Infrastructure.Aliases;

namespace bBasket.Api.Catalog;

internal static class RetailerEndpoints
{
    public static void AddRetailerCatalog(this IServiceCollection services)
    {
        services.AddScoped<CatalogWriter>();
        services.AddScoped<RetailerCatalog>();
        services.AddScoped<CommercialCatalog>();
        services.AddOptions<AliasResolverOptions>().BindConfiguration("AliasResolver");
        services.AddScoped<AliasResolver>();
        services.AddScoped<AliasCatalog>();
        services.AddCatalogProposals();
    }

    public static void MapRetailerCatalog(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Retailers").AddEndpointFilter(HandleErrorsAsync);
        var read = catalog.MapGroup("").RequireAuthorization(BasketPolicies.CatalogRead);
        // Global records are published by curators only; ordinary proposals arrive with the curator flow (T24).
        var curate = catalog.MapGroup("").RequireAuthorization(BasketPolicies.CatalogCurator)
            .AddEndpointFilter<CatalogIdempotencyFilter>();

        read.MapGet("/retail-chains", (string? q, string? country, int? limit, RetailerCatalog service, CancellationToken ct)
                => service.ListChainsAsync(q, country, limit, ct))
            .WithName("ListRetailChains").WithSummary("Search global retail chains by name, alias or country.");
        read.MapGet("/retail-chains/{id:guid}", async (Guid id, RetailerCatalog service, CancellationToken ct)
                => await service.GetChainAsync(id, ct) is { } chain ? Results.Ok(chain) : Results.NotFound())
            .WithName("GetRetailChain").Produces<RetailChainView>().ProducesProblem(404);
        curate.MapPost("/retail-chains", async (RetailChainInput input, RetailerCatalog service, CancellationToken ct) =>
            {
                var chain = await service.CreateChainAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/retail-chains/{chain.Id}", chain);
            })
            .WithName("CreateRetailChain").WithSummary("Publish a verified global retail chain (curator only).")
            .ProducesProblem(403).ProducesProblem(422);

        read.MapGet("/legal-entities", (string? q, string? country, string? vatNumber, int? limit, RetailerCatalog service,
                CancellationToken ct) => service.ListLegalEntitiesAsync(q, country, vatNumber, limit, ct))
            .WithName("ListRetailerLegalEntities").WithSummary("Search legal entities; VAT is unique per country and never identifies a store.");
        read.MapGet("/legal-entities/{id:guid}", async (Guid id, RetailerCatalog service, CancellationToken ct)
                => await service.GetLegalEntityAsync(id, ct) is { } legal ? Results.Ok(legal) : Results.NotFound())
            .WithName("GetRetailerLegalEntity").Produces<RetailerLegalEntityView>().ProducesProblem(404);
        curate.MapPost("/legal-entities", async (RetailerLegalEntityInput input, RetailerCatalog service, CancellationToken ct) =>
            {
                var legal = await service.CreateLegalEntityAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/legal-entities/{legal.Id}", legal);
            })
            .WithName("CreateRetailerLegalEntity").WithSummary("Publish a verified legal entity (curator only).")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        read.MapGet("/stores", (Guid chainId, int? limit, RetailerCatalog service, CancellationToken ct)
                => service.ListStoresAsync(chainId, limit, ct))
            .WithName("ListStores").WithSummary("List verified stores of a chain.");
        read.MapGet("/stores/{id:guid}", async (Guid id, RetailerCatalog service, CancellationToken ct)
                => await service.GetStoreAsync(id, ct) is { } store ? Results.Ok(store) : Results.NotFound())
            .WithName("GetStore").Produces<StoreView>().ProducesProblem(404);
        curate.MapPost("/stores", async (StoreInput input, RetailerCatalog service, CancellationToken ct) =>
            {
                var store = await service.CreateStoreAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/stores/{store.Id}", store);
            })
            .WithName("CreateStore").WithSummary("Publish a verified store; the store code is unique within its chain only.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
        // POST keeps printed merchant facts out of URLs and logs; it reads only and never assigns a store.
        read.MapPost("/stores/candidates", (StoreCandidateInput input, RetailerCatalog service, CancellationToken ct)
                => service.FindStoreCandidatesAsync(input, ct))
            .WithName("FindStoreCandidates")
            .WithSummary("Deterministic store candidates by chain and verified code or normalized address; VAT alone never resolves a store.")
            .ProducesProblem(422);
    }

    internal static async ValueTask<object?> HandleErrorsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (CatalogApiException exception)
        {
            return TypedResults.Problem(statusCode: exception.StatusCode,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
    }
}
