using bBasket.Api.Storage;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Security;

internal static class WorkspaceEndpoints
{
    public static void MapWorkspaceReads(this RouteGroupBuilder api)
    {
        api.MapGet("/receipts/{id:guid}", GetReceiptAsync)
            .RequireAuthorization(BasketPolicies.Workspace).WithTags("Receipts")
            .WithSummary("Get the status of a receipt in the current workspace.")
            .Produces<ReceiptStatusResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        api.MapGet("/catalog/products/{id:guid}", GetCatalogProductAsync)
            .RequireAuthorization(BasketPolicies.CatalogRead).WithTags("Catalog")
            .WithSummary("Get a verified product from the global catalog.")
            .Produces<CatalogProductResponse>().ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> GetReceiptAsync(Guid id, HttpContext context, BasketDbContext db, CancellationToken cancellationToken)
    {
        var result = await db.Receipts.AsNoTracking().Where(receipt => receipt.Id == id)
            .Select(receipt => new { receipt.Id, receipt.Status, receipt.Version, receipt.WorkingDraftId, receipt.PublishedRevisionId })
            .SingleOrDefaultAsync(cancellationToken);
        if (result is null) return TypedResults.NotFound();
        ReceiptStorageEndpoints.SetEtag(context, result.Version);
        return TypedResults.Ok(new ReceiptStatusResponse(result.Id, result.Status.ToString(), result.Version,
            result.WorkingDraftId, result.PublishedRevisionId));
    }

    private static async Task<IResult> GetCatalogProductAsync(Guid id, BasketDbContext db, CancellationToken cancellationToken)
    {
        var result = await db.CommercialProducts.AsNoTracking().Where(product => product.Id == id && product.IsVerified)
            .Select(product => new CatalogProductResponse(product.Id, product.CanonicalName))
            .SingleOrDefaultAsync(cancellationToken);
        return result is null ? TypedResults.NotFound() : TypedResults.Ok(result);
    }
}

/// <summary>A receipt status in the request's workspace.</summary>
internal sealed record ReceiptStatusResponse(Guid Id, string Status, long Version, Guid? WorkingDraftId, Guid? PublishedRevisionId);

/// <summary>A verified product projection shared between workspaces.</summary>
internal sealed record CatalogProductResponse(Guid Id, string CanonicalName);
