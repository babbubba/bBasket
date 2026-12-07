using bBasket.Api.Security;
using bBasket.Api.Storage;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal static class ReceiptEndpoints
{
    public static void AddReceiptIntake(this IServiceCollection services)
    {
        services.AddScoped<ReceiptIdempotency>();
        services.AddScoped<ReceiptWorkflow>();
        services.AddScoped<ReceiptPublicationWorkflow>();
        services.AddScoped<ReceiptHistory>();
        services.AddScoped<ReceiptAmountAttestation>();
        services.AddScoped<ReceiptReprocessPreview>();
    }

    public static void MapReceiptIntake(this RouteGroupBuilder api)
    {
        var intake = api.MapGroup("").RequireAuthorization(BasketPolicies.Workspace).WithTags("Receipts")
            .AddEndpointFilter(HandleErrorsAsync);
        intake.MapPost("/receipts", CreateManualAsync).WithName("CreateManualReceipt")
            .Produces<ReceiptMutationResponse>(201).ProducesProblem(409).ProducesProblem(422);
        intake.MapPost("/receipt-uploads/{uploadId:guid}/complete", CompleteUploadAsync).WithName("CompleteReceiptUpload")
            .Produces<ReceiptMutationResponse>(201).Produces<ReceiptMutationResponse>(202)
            .ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        var draft = intake.MapGroup("/receipts/{receiptId:guid}/drafts/{draftId:guid}");
        draft.MapGet("", ReadDraftAsync).WithName("ReadReceiptDraft").Produces<ReceiptDraftView>().ProducesProblem(404);
        draft.MapPatch("", EditDraftAsync).WithName("EditReceiptDraft").Produces<ReceiptDraftView>()
            .ProducesProblem(412).ProducesProblem(422).ProducesProblem(428);
        draft.MapPost("/resolution/recompute", RecomputeAsync).WithName("RecomputeReceiptResolution")
            .WithSummary("Recompute the routing of the draft's lines as a resolution-only job (no extraction); 202 with the job id.")
            .Produces<ReceiptMutationResponse>(202).Versioned();
        draft.MapPost("/duplicate-decision", DecideAsync).WithName("DecideReceiptDuplicate")
            .Produces<ReceiptMutationResponse>().ProducesProblem(409).ProducesProblem(412).ProducesProblem(422);
        intake.MapGet("/jobs/{id:guid}", ReadJobAsync).WithName("ReadReceiptJob")
            .Produces<ReceiptJobView>().ProducesProblem(404);
        ReceiptPublicationEndpoints.Map(intake);
        ReceiptAmountAttestation.Map(intake);
    }

    private static async Task<IResult> CreateManualAsync(ReceiptDraftInput input, HttpContext context,
        ReceiptWorkflow workflow, CancellationToken ct)
        => Respond(context, await workflow.CreateManualAsync(input, ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> CompleteUploadAsync(Guid uploadId, CompleteReceiptUploadInput input, HttpContext context,
        ReceiptWorkflow workflow, CancellationToken ct)
        => Respond(context, await workflow.CompleteUploadAsync(uploadId, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> ReadDraftAsync(Guid receiptId, Guid draftId, HttpContext context,
        ReceiptWorkflow workflow, CancellationToken ct)
        => DraftResponse(context, await workflow.ReadAsync(receiptId, draftId, ct));

    private static async Task<IResult> EditDraftAsync(Guid receiptId, Guid draftId, ReceiptDraftInput input, HttpContext context,
        ReceiptWorkflow workflow, CancellationToken ct)
        => DraftResponse(context, await workflow.EditAsync(receiptId, draftId, input, ReceiptStorageEndpoints.ReadEtag(context.Request), ct));

    private static async Task<IResult> RecomputeAsync(Guid receiptId, Guid draftId, ReceiptRecomputeInput? input, HttpContext context,
        ReceiptWorkflow workflow, CancellationToken ct)
        => Respond(context, await workflow.RecomputeResolutionAsync(receiptId, draftId, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> DecideAsync(Guid receiptId, Guid draftId, DuplicateDecisionInput input, HttpContext context,
        ReceiptWorkflow workflow, CancellationToken ct)
        => Respond(context, await workflow.DecideAsync(receiptId, draftId, input, ReceiptStorageEndpoints.ReadEtag(context.Request),
            ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> ReadJobAsync(Guid id, ReceiptWorkflow workflow, CancellationToken ct)
        => TypedResults.Ok(await workflow.ReadJobAsync(id, ct));

    private static IResult DraftResponse(HttpContext context, ReceiptDraftView view)
    {
        ReceiptStorageEndpoints.SetEtag(context, view.DraftVersion);
        return TypedResults.Ok(view);
    }

    internal static IResult Respond<T>(HttpContext context, ReceiptOperationResult<T> result)
    {
        context.Response.Headers.Location = result.Location;
        ReceiptStorageEndpoints.SetEtag(context, result.Version);
        return TypedResults.Json(result.Body, statusCode: result.StatusCode);
    }

    internal static async ValueTask<object?> HandleErrorsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (ReceiptApiException exception)
        {
            if (exception.Code == "idempotency_in_progress") context.HttpContext.Response.Headers.RetryAfter = "1";
            return Problem(exception.StatusCode, exception.Code);
        }
        catch (ReceiptConfirmationBlocked exception)
        {
            return TypedResults.Problem(statusCode: 422, extensions: new Dictionary<string, object?>
            {
                ["code"] = "confirmation_requires_review", ["review"] = exception.Review
            });
        }
        catch (ReceiptStorageException exception) { return Problem(exception.StatusCode, exception.Code); }
        catch (DbUpdateConcurrencyException) { return Problem(412, "receipt_version_mismatch"); }
    }

    private static IResult Problem(int status, string code) => TypedResults.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });
}
