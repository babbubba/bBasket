using bBasket.Api.Security;
using Microsoft.AspNetCore.Http.HttpResults;

namespace bBasket.Api.Catalog;

internal static class CatalogRelinkEndpoints
{
    public static void AddCatalogRelink(this IServiceCollection services)
    {
        services.AddScoped<CatalogRelink>();
        services.AddScoped<CatalogMerge>();
    }

    public static void MapCatalogRelink(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Proposals").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync);

        // ---- Owner: the link between a receipt line and the catalog ------------------------------------------
        var owner = catalog.MapGroup("").RequireAuthorization(BasketPolicies.Workspace);
        owner.MapPost("/proposals/line-links", (LineLinkInput input, CatalogRelink service, CancellationToken ct) => service.LinkAsync(input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("LinkDraftLineToProposal")
            .WithSummary("Link (or unlink, with a null proposal) a draft line to a product proposal of the workspace; expected draft version required.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        owner.MapPost("/proposals/from-line", async Task<Results<Created<FromLineView>, Ok<FromLineView>>> (FromLineInput input, CatalogRelink service,
                CancellationToken ct) =>
            {
                var (view, created) = await service.FromLineAsync(input, ct);
                return created ? TypedResults.Created($"/api/v1/catalog/proposal-bundles/{view.Bundle.Id}", view) : TypedResults.Ok(view);
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("CreateProposalFromLine")
            .WithSummary("Create the private draft bundle for an unknown draft line from a typed suggestion (name, brand and format hints) and link the line to it; identical open content is reused.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        owner.MapGet("/proposal-bundles/{id:guid}/relink-preview", (Guid id, CatalogRelink service, CancellationToken ct) => service.PreviewAsync(id, ct))
            .WithName("PreviewProposalRelink")
            .WithSummary("Owner-only preview of the lines of published Active revisions that an approved bundle can relink; ambiguous lines are listed as pending.")
            .ProducesProblem(404).ProducesProblem(409);
        owner.MapPost("/proposal-bundles/{id:guid}/relink", (Guid id, RelinkInput input, CatalogRelink service, CancellationToken ct) => service.RelinkAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("RelinkPublishedRevisions")
            .WithSummary("Explicit bulk relink: publishes a new non-economic revision per receipt keeping line identities; stale revision 412, re-run is a no-op.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);

        // ---- Curator: product merge ---------------------------------------------------------------------------
        catalog.MapPost("/products/{id:guid}/merge", (Guid id, ProductMergeInput input, CatalogMerge service, CancellationToken ct) => service.MergeAsync(id, input, ct))
            .RequireAuthorization(BasketPolicies.CatalogCurator)
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("MergeCommercialProduct")
            .WithSummary("Merge product X into Y with expected global versions: X becomes Deprecated with a redirect, lookups follow the chain, history is untouched.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
    }
}
