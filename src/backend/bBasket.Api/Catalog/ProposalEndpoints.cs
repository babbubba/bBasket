using bBasket.Api.Security;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace bBasket.Api.Catalog;

internal static class ProposalEndpoints
{
    public static void AddCatalogProposals(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<PrivateWriter>();
        services.AddScoped<CatalogRevocation>();
        services.AddScoped<ContributionService>();
        services.AddScoped<ProposalService>();
        services.AddScoped<ProposalReview>();
        services.AddCatalogRelink();
        services.AddNutrition();
    }

    public static void MapCatalogProposals(this RouteGroupBuilder api)
    {
        // ---- Contribution authorization of the caller's workspace --------------------------------------------
        var contributions = api.MapGroup("/contributions").WithTags("Contributions")
            .AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync).RequireAuthorization(BasketPolicies.Workspace);
        contributions.MapGet("", (ContributionService service, CancellationToken ct) => service.ListAsync(ct))
            .WithName("ListContributionAuthorizations")
            .WithSummary("Current authorization per contribution type for the workspace (default: not authorized).");
        contributions.MapPut("/{type}", (string type, ContributionDecisionInput input, ContributionService service, CancellationToken ct)
                => service.DecideAsync(type, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("DecideContributionAuthorization")
            .WithSummary("Grant or revoke the authorization of one type (Price, Catalog, Alias, Nutrition); every decision is a new version. Revoking Catalog or Alias withdraws the workspace's sources.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(412).ProducesProblem(422);
        contributions.MapGet("/sources", (ContributionService service, CancellationToken ct) => service.ListSourcesAsync(ct))
            .WithName("ListContributionSources")
            .WithSummary("Private status of the workspace's approved proposals (canonical record, version, source status).");

        // ---- Proposals of the caller's workspace --------------------------------------------------------------
        var catalog = api.MapGroup("/catalog").WithTags("Proposals").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync);
        var owner = catalog.MapGroup("").RequireAuthorization(BasketPolicies.Workspace);
        owner.MapPost("/proposals", async Task<Results<Created<ProposalBundleView>, Ok<ProposalBundleView>>> (ProposalBundleInput input,
                ProposalService service, CancellationToken ct) =>
            {
                var (view, created) = await service.CreateAsync(input, ct);
                return created ? TypedResults.Created($"/api/v1/catalog/proposal-bundles/{view.Id}", view) : TypedResults.Ok(view);
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("CreateProposalBundle")
            .WithSummary("Create a private Draft bundle of typed proposals; identical open content in the workspace returns the existing bundle (200).")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
        owner.MapGet("/proposals", (string? status, int? limit, ProposalService service, CancellationToken ct)
                => service.ListAsync(status, limit, ct))
            .WithName("ListProposalBundles").WithSummary("The workspace's own proposal bundles.").ProducesProblem(422);
        owner.MapGet("/proposal-bundles/{id:guid}", async (Guid id, ProposalService service, CancellationToken ct)
                => await service.GetAsync(id, ct) is { } bundle ? Results.Ok(bundle) : Results.NotFound())
            .WithName("GetProposalBundle").Produces<ProposalBundleView>().ProducesProblem(404);
        owner.MapPost("/proposal-bundles/{id:guid}/submit", (Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BundleTransitionInput? input,
                ProposalService service, CancellationToken ct) => service.SubmitAsync(id, input?.ExpectedVersion, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("SubmitProposalBundle")
            .WithSummary("Submit for curator review; needs a current Catalog (and Alias, for alias items) authorization.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412);
        owner.MapPost("/proposal-bundles/{id:guid}/withdraw", (Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] BundleTransitionInput? input,
                ProposalService service, CancellationToken ct) => service.WithdrawAsync(id, input?.ExpectedVersion, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("WithdrawProposalBundle").WithSummary("Withdraw a bundle that is not decided yet.")
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(412);

        // ---- Curator review (sanitized) ----------------------------------------------------------------------
        var review = catalog.MapGroup("/review").RequireAuthorization(BasketPolicies.CatalogCurator);
        review.MapGet("/proposal-bundles", (int? limit, ProposalReview service, CancellationToken ct) => service.QueueAsync(limit, ct))
            .WithName("ListSubmittedProposalBundles")
            .WithSummary("Submitted bundles as a sanitized queue: no workspace, actor, evidence, source link or exact time.")
            .ProducesProblem(403).ProducesProblem(422);
        review.MapGet("/proposal-bundles/{id:guid}", async (Guid id, ProposalReview service, CancellationToken ct)
                => await service.GetAsync(id, ct) is { } bundle ? Results.Ok(bundle) : Results.NotFound())
            .WithName("GetSubmittedProposalBundle").Produces<ReviewBundleView>().ProducesProblem(403).ProducesProblem(404);
        review.MapPost("/proposal-bundles/{id:guid}/approve", (Guid id, BundleApproveInput input, ProposalReview service, CancellationToken ct)
                => service.ApproveAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("ApproveProposalBundle")
            .WithSummary("Approve a bundle atomically: Verified global records or curator-chosen reuse, private source and mapping recorded. Re-approving returns the same mapping.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        review.MapPost("/proposal-bundles/{id:guid}/reject", (Guid id, BundleDecisionInput input, ProposalReview service, CancellationToken ct)
                => service.RejectAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("RejectProposalBundle").WithSummary("Reject a submitted bundle with a reason; nothing global changes.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        review.MapPost("/proposal-bundles/{id:guid}/conflict", (Guid id, BundleDecisionInput input, ProposalReview service, CancellationToken ct)
                => service.ConflictAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("ReportProposalBundleConflict").WithSummary("Mark a submitted bundle as conflicting with a reason; nothing is overwritten.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        review.MapGet("/items", (bool? includeResolved, int? limit, ProposalReview service, CancellationToken ct)
                => service.ReviewItemsAsync(includeResolved == true, limit, ct))
            .WithName("ListCatalogReviewItems")
            .WithSummary("Global records parked for review (for example after their only authorized source was revoked).")
            .ProducesProblem(403).ProducesProblem(422);
        review.MapPost("/items/{id:guid}/resolve", (Guid id, ReviewResolveInput input, ProposalReview service, CancellationToken ct)
                => service.ResolveReviewItemAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("ResolveCatalogReviewItem").WithSummary("Reinstate (curator vouches) or deprecate a parked record.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422);

        // A curator working in their own workspace proposes and approves in one request (two audited actions, one transaction).
        catalog.MapPost("/proposals/contextual-approve", (ContextualApproveInput input, ProposalReview service, CancellationToken ct)
                => service.ProposeAndApproveAsync(input, ct))
            .RequireAuthorization(BasketPolicies.CatalogCurator).RequireAuthorization(BasketPolicies.Workspace)
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("ProposeAndApproveContextually")
            .WithSummary("Curator-only: propose in the caller's workspace and approve at once; the workspace authorization is still required.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
    }
}
