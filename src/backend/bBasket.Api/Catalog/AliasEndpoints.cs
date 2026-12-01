using bBasket.Api.Security;

namespace bBasket.Api.Catalog;

internal static class AliasEndpoints
{
    public static void MapAliasCatalog(this RouteGroupBuilder api)
    {
        var aliases = api.MapGroup("/catalog/aliases").WithTags("Aliases").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync);

        aliases.MapGet("", (Guid? chainId, Guid? storeId, string? q, bool? includeProposed, int? limit, AliasCatalog service,
                CancellationToken ct) => service.ListAliasesAsync(chainId, storeId, q, includeProposed == true, limit, ct))
            .RequireAuthorization(BasketPolicies.CatalogRead)
            .WithName("ListReceiptAliases")
            .WithSummary("Verified global aliases of a chain (a store adds its own); curators may include proposed ones.")
            .ProducesProblem(403).ProducesProblem(422);
        aliases.MapPost("", async (AliasInput input, AliasCatalog service, CancellationToken ct) =>
            {
                var alias = await service.CreateAliasAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/aliases?chainId={alias.ChainId}", alias);
            })
            .RequireAuthorization(BasketPolicies.CatalogCurator)
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("CreateReceiptAlias")
            .WithSummary("Publish a global alias (curator only); overlapping verified aliases with another target are rejected.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        // POST keeps printed text out of URLs and logs; it only reads and never assigns anything to a receipt.
        aliases.MapPost("/resolve", (AliasResolveInput input, AliasCatalog service, CancellationToken ct) => service.ResolveAsync(input, ct))
            .RequireAuthorization(BasketPolicies.Workspace)
            .WithName("ResolveReceiptAliases")
            .WithSummary("Deterministic preview of identifier, private override and alias resolution for lines of the caller's workspace.")
            .ProducesProblem(422);

        var overrides = aliases.MapGroup("/overrides").RequireAuthorization(BasketPolicies.Workspace);
        overrides.MapGet("", (Guid? chainId, bool? includeRetired, int? limit, AliasCatalog service, CancellationToken ct)
                => service.ListOverridesAsync(chainId, includeRetired == true, limit, ct))
            .WithName("ListAliasOverrides").WithSummary("Private alias overrides of the caller's workspace only.")
            .ProducesProblem(422);
        overrides.MapPost("", async (AliasOverrideInput input, AliasCatalog service, CancellationToken ct) =>
            {
                var created = await service.CreateOverrideAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/aliases/overrides?chainId={created.ChainId}", created);
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("CreateAliasOverride").WithSummary("Create a private override reused by this workspace only.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
        overrides.MapPost("/{id:guid}/retire", (Guid id, AliasCatalog service, CancellationToken ct) => service.RetireOverrideAsync(id, ct))
            .WithName("RetireAliasOverride").WithSummary("Retire a private override of this workspace (idempotent).")
            .ProducesProblem(403).ProducesProblem(404);
    }
}
