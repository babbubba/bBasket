using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Api.Storage;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Receipts;

/// <summary>
/// ADR-36 (decision D2): the owner's explicit attestation that the amount an Unverified or Conflict line shows is the amount printed
/// for that line. It changes no amount: the draft line becomes Attested, which the shared price policy treats like an owner-entered
/// amount once the draft is confirmed. Scoped to the actor's workspace (receipt and draft are locked with the workspace filter),
/// guarded by If-Match on the draft version and by Idempotency-Key, and audited: one persisted
/// <see cref="ReceiptAmountAttestationAudit"/> row (actor, time, draft version, line, decision; ids only) written in the same
/// transaction as the draft change and linked to the revision when the draft is confirmed (<see cref="ReceiptPublicationWorkflow"/>),
/// plus the structured log event. Already eligible lines are an idempotent no-op that does not bump the version nor write a row.
/// ADR-36 addendum of 2026-12-09: while the deploy does not trust extracted amounts (<see cref="PricePublicationOptions"/>), a
/// Verified or NotAssessed product line is attestable too, one line per request (there is no bulk attestation). The attestation
/// belongs to the amount it was given for: an owner change of the amount makes the line Manual (<see cref="LineAmountAssociations"/>),
/// and a new extraction starts from fresh lines. Clearing the amount withdraws the word: the line is Unverified again. A product line
/// whose net does not rest on its own amount alone (a line discount or another component such as a rounding) is not attestable in
/// that mode (409 price_held_for_adjustment): its price stays private anyway.
/// </summary>
internal sealed class ReceiptAmountAttestation(BasketDbContext db, ReceiptWorkflow intake, ReceiptIdempotency idempotency,
    TimeProvider clock, RequestActor actor, IOptionsMonitor<PricePublicationOptions> publication, ILogger<ReceiptAmountAttestation> logger)
{
    /// <summary>
    /// The attestation rule of one line under the deploy's publication mode, shared by the endpoint and the line view
    /// (<see cref="ReceiptLineView.AmountAttestationAvailable"/>) so the UI never knows the configuration. The suspension concerns
    /// shared prices, which only product lines can become: other kinds keep the eligibility-v2 rule (Unverified and Conflict only).
    /// </summary>
    internal static AmountAttestationOutcome OutcomeFor(ReceiptLineVersion line, bool extractedAmountsTrusted)
        => LineAmountAssociations.Attest(AssociationOf(line), line.ManualLineAmount ?? line.PrintedAmount,
            extractedAmountsTrusted || line.Kind != ReceiptLineKind.Product);

    /// <summary>The association the line really has (<see cref="LineAmountAssociations.Effective"/>), for every reader.</summary>
    internal static LineAmountAssociation AssociationOf(ReceiptLineVersion line)
        => LineAmountAssociations.Effective(line.AmountAssociation, line.ManualLineAmount, line.PrintedAmount);

    /// <summary>
    /// While extracted amounts are not trusted, a product line whose net depends on a line discount or on another component of the
    /// line cannot become a shared price (<see cref="PriceSourceReasons.DiscountPublicationSuspended"/>,
    /// <see cref="PriceSourceReasons.AdjustmentPublicationSuspended"/>): no attestation is offered nor accepted for it, since it would
    /// not change the outcome. <paramref name="adjusted"/> comes from <see cref="DiscountFacts.AdjustedLines"/>.
    /// </summary>
    internal static bool HeldForAdjustment(ReceiptLineVersion line, bool extractedAmountsTrusted, bool adjusted)
        => !extractedAmountsTrusted && adjusted && line.Kind == ReceiptLineKind.Product;

    /// <summary>The line waits for the owner's word on its amount (<see cref="ReceiptLineView.AmountAttestationAvailable"/>).</summary>
    internal static bool Available(ReceiptLineVersion line, bool extractedAmountsTrusted, bool adjusted)
        => !HeldForAdjustment(line, extractedAmountsTrusted, adjusted) &&
           OutcomeFor(line, extractedAmountsTrusted) is AmountAttestationOutcome.Attested or AmountAttestationOutcome.AmountRequired;

    /// <summary>
    /// Application audit log line of an attestation: actor, receipt, draft, line and time, ids only, never content (no amount, no
    /// text), under a stable event id, written next to the persisted audit row.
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
            var trusted = publication.CurrentValue.TrustExtractedAmounts;
            if (!trusted && line.Kind == ReceiptLineKind.Product)
            {
                var components = await DiscountFacts.DraftComponentsAsync(db.EconomicComponents, receipt.Id, draft.Id, token);
                if (HeldForAdjustment(line, trusted, DiscountFacts.AdjustedLines(components).Contains(line.Id)))
                    throw new ReceiptApiException(409, "price_held_for_adjustment");
            }
            var outcome = OutcomeFor(line, trusted);
            switch (outcome)
            {
                case AmountAttestationOutcome.NotRequired: throw new ReceiptApiException(409, "amount_attestation_not_required");
                case AmountAttestationOutcome.AmountRequired: throw new ReceiptApiException(422, "amount_required");
                case AmountAttestationOutcome.Attested:
                    line.AmountAssociation = LineAmountAssociations.OwnerAttestedAmount();
                    draft.Version++;
                    draft.UpdatedAt = clock.GetUtcNow();
                    // Persisted audit (ADR-36): same transaction as the draft change, so a replay or a failure never leaves one without the other.
                    db.ReceiptAmountAttestationAudits.Add(new ReceiptAmountAttestationAudit
                    {
                        Id = Guid.NewGuid(), WorkspaceId = receipt.WorkspaceId, ReceiptId = receipt.Id, DraftId = draft.Id,
                        DraftVersion = draft.Version, LineIdentityId = line.LineIdentityId, ActorId = actor.UserId,
                        Decision = AmountAttestationDecision.Attested, CreatedAt = draft.UpdatedAt
                    });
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
            .WithSummary("Owner attestation that one line shows its printed amount (ADR-36): an Unverified or Conflict line, or a Verified or " +
                "NotAssessed product line while the automatic price publication is suspended (amountAttestationAvailable). The amount is not changed.")
            .Produces<ReceiptAmountAttestationResponse>().Versioned();

    private static async Task<IResult> AttestEndpointAsync(Guid receiptId, Guid draftId, Guid lineIdentityId, HttpContext context,
        ReceiptAmountAttestation attestation, CancellationToken ct)
        => ReceiptEndpoints.Respond(context, await attestation.AttestAsync(receiptId, draftId, lineIdentityId,
            ReceiptStorageEndpoints.ReadEtag(context.Request), ReceiptStorageEndpoints.ReadIdempotencyKey(context.Request), ct));
}
