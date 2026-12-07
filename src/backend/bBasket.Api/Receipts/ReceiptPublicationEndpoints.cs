using bBasket.Api.Storage;
using Microsoft.OpenApi;

namespace bBasket.Api.Receipts;

internal static class ReceiptPublicationEndpoints
{
    internal static void Map(RouteGroupBuilder intake)
    {
        intake.MapGet("/receipts", ListAsync).WithName("ListReceipts").Produces<ReceiptCollectionResponse>();
        var receipt = intake.MapGroup("/receipts/{receiptId:guid}");
        receipt.MapGet("/revisions", HistoryAsync).WithName("ListReceiptRevisions").Produces<ReceiptHistoryResponse>().ProducesProblem(404);
        receipt.MapGet("/revisions/{revisionId:guid}", GetRevisionAsync).WithName("ReadReceiptRevision")
            .Produces<ReceiptRevisionView>().ProducesProblem(404);

        var draft = receipt.MapGroup("/drafts/{draftId:guid}");
        draft.MapGet("/review", ReviewAsync).WithName("ReviewReceiptDraft").Produces<ReceiptReviewResponse>().ProducesProblem(404);
        draft.MapPost("/confirm", ConfirmAsync).WithName("ConfirmReceiptDraft").Produces<ReceiptConfirmedResponse>(201).Versioned();
        draft.MapPost("/cancel", CancelAsync).WithName("CancelReceiptDraft").Produces<ReceiptLifecycleResponse>().Versioned();
        receipt.MapPost("/revise", ReviseAsync).WithName("ReviseReceipt").Produces<ReceiptNextDraftResponse>(201).Versioned();
        receipt.MapGet("/reprocess-preview", ReprocessPreviewAsync).WithName("PreviewReceiptReprocess")
            .WithSummary("The AI configuration a reprocess started now would pin, and whether it equals the last failed attempt's.")
            .Produces<ReprocessPreviewView>().ProducesProblem(404).ProducesProblem(409);
        receipt.MapPost("/reprocess", ReprocessAsync).WithName("ReprocessReceipt").Produces<ReceiptNextDraftResponse>(202).Versioned();
        receipt.MapPost("/void", VoidAsync).WithName("VoidReceipt").Produces<ReceiptLifecycleResponse>().Versioned();
    }

    private static async Task<IResult> ListAsync(int? limit, string? cursor, ReceiptHistory history, CancellationToken ct)
        => TypedResults.Ok(await history.ListAsync(limit, cursor, ct));

    private static async Task<IResult> HistoryAsync(Guid receiptId, int? limit, int? before, ReceiptHistory history, CancellationToken ct)
        => TypedResults.Ok(await history.HistoryAsync(receiptId, limit, before, ct));

    private static async Task<IResult> GetRevisionAsync(Guid receiptId, Guid revisionId, ReceiptHistory history, CancellationToken ct)
        => TypedResults.Ok(await history.RevisionAsync(receiptId, revisionId, ct));

    private static async Task<IResult> ReviewAsync(Guid receiptId, Guid draftId, HttpContext context,
        ReceiptPublicationWorkflow workflow, CancellationToken ct)
    {
        var review = await workflow.ReviewAsync(receiptId, draftId, ct);
        ReceiptStorageEndpoints.SetEtag(context, review.DraftVersion);
        return TypedResults.Ok(review);
    }

    private static async Task<IResult> ConfirmAsync(Guid receiptId, Guid draftId, ReceiptConfirmationInput input,
        HttpContext context, ReceiptPublicationWorkflow workflow, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await workflow.ConfirmAsync(receiptId, draftId, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> CancelAsync(Guid receiptId, Guid draftId, ReceiptReasonInput input,
        HttpContext context, ReceiptPublicationWorkflow workflow, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await workflow.EndAsync(receiptId, draftId, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> ReviseAsync(Guid receiptId, ReceiptReasonInput input, HttpContext context,
        ReceiptPublicationWorkflow workflow, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await workflow.StartDraftAsync(receiptId, reprocess: false, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> ReprocessPreviewAsync(Guid receiptId, ReceiptReprocessPreview preview, CancellationToken ct)
        => TypedResults.Ok(await preview.ReadAsync(receiptId, ct));

    private static async Task<IResult> ReprocessAsync(Guid receiptId, ReceiptReasonInput input, HttpContext context,
        ReceiptPublicationWorkflow workflow, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await workflow.StartDraftAsync(receiptId, reprocess: true, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    private static async Task<IResult> VoidAsync(Guid receiptId, ReceiptReasonInput input, HttpContext context,
        ReceiptPublicationWorkflow workflow, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await workflow.EndAsync(receiptId, null, input,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));

    internal static RouteHandlerBuilder Versioned(this RouteHandlerBuilder route)
        => route.ProducesProblem(403).ProducesProblem(404).ProducesProblem(409)
            .ProducesProblem(412).ProducesProblem(422).ProducesProblem(428)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters ??= [];
                foreach (var name in new[] { "If-Match", "Idempotency-Key" })
                {
                    operation.Parameters.Add(new OpenApiParameter
                    {
                        Name = name, In = ParameterLocation.Header, Required = true,
                        Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                    });
                }
                return Task.CompletedTask;
            });
}
