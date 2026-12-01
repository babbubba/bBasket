using bBasket.Api.Security;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace bBasket.Api.Catalog;

internal static class NutritionEndpoints
{
    public static void AddNutrition(this IServiceCollection services)
    {
        services.AddScoped<NutritionCaptureService>();
        services.AddScoped<NutritionReads>();
    }

    public static void MapNutrition(this RouteGroupBuilder api)
    {
        // Approved global nutrition: the same for everyone who can read the catalog; no private source is ever included.
        api.MapGroup("/catalog").WithTags("Nutrition").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync)
            .RequireAuthorization(BasketPolicies.CatalogRead)
            .MapGet("/products/{id:guid}/nutrition", async (Guid id, bool? includeHistory, NutritionReads service, CancellationToken ct)
                => await service.ForProductAsync(id, includeHistory == true, ct) is { } profiles ? Results.Ok(profiles) : Results.NotFound())
            .WithName("GetProductNutrition")
            .WithSummary("Approved (Verified) nutrition profiles of a product: current versions by default, every version with includeHistory.")
            .Produces<NutritionProfileView[]>().ProducesProblem(403).ProducesProblem(404);

        // Private captures of the caller's workspace.
        var captures = api.MapGroup("/nutrition/captures").WithTags("Nutrition").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync)
            .RequireAuthorization(BasketPolicies.Workspace);
        captures.MapPost("", async Task<Created<NutritionCaptureView>> (NutritionCaptureInput input, NutritionCaptureService service, CancellationToken ct) =>
            {
                var view = await service.CreateAsync(input, ct);
                return TypedResults.Created($"/api/v1/nutrition/captures/{view.Id}", view);
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("CreateNutritionCapture")
            .WithSummary("Start a manual nutrition capture (private draft, no job) for a verified product or a private product proposal.")
            .ProducesProblem(403).ProducesProblem(422);
        captures.MapGet("", (Guid? productId, int? limit, NutritionCaptureService service, CancellationToken ct)
                => service.ListAsync(productId, limit, ct))
            .WithName("ListNutritionCaptures").WithSummary("The workspace's own nutrition captures.").ProducesProblem(422);
        captures.MapGet("/{id:guid}", async (Guid id, NutritionCaptureService service, CancellationToken ct)
                => await service.GetAsync(id, ct) is { } capture ? Results.Ok(capture) : Results.NotFound())
            .WithName("GetNutritionCapture").Produces<NutritionCaptureView>().ProducesProblem(404);
        captures.MapPut("/{id:guid}", (Guid id, NutritionCaptureUpdateInput input, NutritionCaptureService service, CancellationToken ct)
                => service.UpdateAsync(id, input, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("UpdateNutritionCapture")
            .WithSummary("Replace the draft table and format of a capture that is not under review; validated, warnings returned.")
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        captures.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, NutritionCaptureService service, CancellationToken ct) =>
            {
                await service.DiscardAsync(id, ct);
                return TypedResults.NoContent();
            })
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("DiscardNutritionCapture").WithSummary("Discard a draft capture (not one under review or approved).")
            .ProducesProblem(404).ProducesProblem(409);
        captures.MapPost("/{id:guid}/submit", (Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NutritionCaptureSubmitInput? input,
                NutritionCaptureService service, CancellationToken ct) => service.SubmitAsync(id, input?.ExpectedVersion, ct))
            .AddEndpointFilter<CatalogIdempotencyFilter>()
            .WithName("SubmitNutritionCapture")
            .WithSummary("Submit the finished table as a Nutrition proposal for curator review; needs a current Nutrition authorization.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
    }
}
