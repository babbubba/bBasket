using bBasket.Api.Security;
using bBasket.Api.Storage;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

/// <summary>
/// ADR-36 (decision D2): the owner's explicit attestation that the amount an Unverified or Conflict line shows is the amount printed
/// for that line. It changes no amount: the draft line becomes Attested, which the shared price policy treats like an owner-entered
/// amount once the draft is confirmed. Scoped to the actor's workspace (receipt and draft are locked with the workspace filter),
/// guarded by If-Match on the draft version and by Idempotency-Key, and audited in the next revision: the published line keeps
/// Attested next to the revision's publisher and time. Already eligible lines are an idempotent no-op that does not bump the version.
/// </summary>
internal sealed class ReceiptAmountAttestation(BasketDbContext db, ReceiptWorkflow intake, ReceiptIdempotency idempotency,
    TimeProvider clock, RequestActor actor, ILogger<ReceiptAmountAttestation> logger)
{
    /// <summary>
    /// Audit trail of an attestation: actor, receipt, draft, line and time, ids only, never content (no amount, no text). Written
    /// after the commit, under a stable event id, to the application audit log; the published line keeps Attested next to the
    /// revision's publisher and time. A dedicated persisted audit row needs a schema change (see the EVR2 handoff).
    /// </summary>
    internal static readonly EventId AttestedEvent = new(3601, "ReceiptAmountAttested");
    internal Task<ReceiptOperationResult<ReceiptAmountAttestationResponse>> AttestAsync(Guid receiptId, Guid draftId,
        Guid lineIdentityId, long expected, string key, CancellationToken ct)
        => idempotency.RunAsync("amount-attestation", key, ReceiptInput.Hash(new { receiptId, draftId, lineIdentityId, expected }), async token =>
        {
            var receipt = await intake.LockReceiptAsync(receiptId, token);
            var draft = await intake.LockDraftAsync(receiptId, draftId, token);
            ReceiptWorkflow.EnsureVersion(draft.Version, expected);
            ReceiptWorkflow.EnsureEditable(receipt, draft);
            var line = await db.ReceiptLineVersions.SingleOrDefaultAsync(row => row.ReceiptId == receipt.Id && row.DraftId == draft.Id &&
                row.LineIdentityId == lineIdentityId, token) ?? throw new ReceiptApiException(404, "not_found");
            var outcome = LineAmountAssociations.Attest(line.AmountAssociation, line.ManualLineAmount ?? line.PrintedAmount);
            switch (outcome)
            {
                case AmountAttestationOutcome.NotRequired: throw new ReceiptApiException(409, "amount_attestation_not_required");
                case AmountAttestationOutcome.AmountRequired: throw new ReceiptApiException(422, "amount_required");
                case AmountAttestationOutcome.Attested:
                    line.AmountAssociation = LineAmountAssociations.OwnerAttestedAmount();
                    draft.Version++;
                    draft.UpdatedAt = clock.GetUtcNow();
                    await db.SaveChangesAsync(token);
                    logger.LogInformation(AttestedEvent, "Amount attested by {ActorId} on receipt {ReceiptId} draft {DraftId} line {LineIdentityId} at {At:O}.",
                        actor.UserId, receipt.Id, draft.Id, line.LineIdentityId, draft.UpdatedAt);
                    break;
            }
            return new ReceiptOperationResult<ReceiptAmountAttestationResponse>(200, $"/api/v1/receipts/{receipt.Id}/drafts/{draft.Id}",
                draft.Version, new ReceiptAmountAttestationResponse(receipt.Id, draft.Id, draft.Version, line.LineIdentityId,
                    line.AmountAssociation.ToString(), outcome == AmountAttestationOutcome.Attested));
        }, ct);

    internal static void Map(RouteGroupBuilder intake)
        => intake.MapPost("/receipts/{receiptId:guid}/drafts/{draftId:guid}/lines/{lineIdentityId:guid}/amount-attestation", AttestEndpointAsync)
            .WithName("AttestReceiptLineAmount")
            .WithSummary("Owner attestation that an Unverified or Conflict line shows its printed amount (ADR-36); the amount is not changed.")
            .Produces<ReceiptAmountAttestationResponse>().Versioned();

    private static async Task<IResult> AttestEndpointAsync(Guid receiptId, Guid draftId, Guid lineIdentityId, HttpContext context,
        ReceiptAmountAttestation attestation, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await attestation.AttestAsync(receiptId, draftId, lineIdentityId,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));
}
