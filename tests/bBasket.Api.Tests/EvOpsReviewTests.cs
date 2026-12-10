using System.Text;
using bBasket.Domain.Pricing;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// EVR2 review fixes without a database: one prompt limit owned by the harness and checked on the final prompt, a diagnostics flush
/// that cannot change a job outcome, anomaly resolution by the owner's edit or attestation, and the explicit owner transitions.
/// Synthetic content only.
/// </summary>
public sealed class EvOpsReviewTests
{
    private static ReceiptEvidence Evidence(int rows)
    {
        var lines = Enumerable.Range(0, rows)
            .Select(index => new AiLayoutLine($"ARTICOLO SINTETICO {index:0000} {index % 9 + 1},{index % 100:00}", null)).ToArray();
        return ReceiptReferenceAssembler.Prepare(new AiReceiptLayout(lines, false))!;
    }

    [Fact]
    public void The_harness_owns_the_single_32_KiB_prompt_limit()
        => Assert.Equal(32 * 1024, AiHarness.MaxPromptBytes);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_interpreter_prompt_is_counted_in_utf8_bytes_for_every_contract_version(bool v6)
    {
        var contract = v6 ? AiContracts.ReceiptV6 : AiContracts.Receipt;
        var small = Evidence(5);
        Assert.Equal(ReceiptReferenceAssembler.Prompt(small, contract.Version), HarnessReceiptExtractor.InterpreterPrompt(small, contract));

        var oversize = Evidence(800);
        Assert.True(Encoding.UTF8.GetByteCount(ReceiptReferenceAssembler.Prompt(oversize, contract.Version)) > AiHarness.MaxPromptBytes);
        Assert.Null(HarnessReceiptExtractor.InterpreterPrompt(oversize, contract));
    }

    [Fact]
    public async Task A_cancelling_diagnostics_sink_cannot_change_the_outcome_of_the_flush()
    {
        var capture = new SegmentDiagnosticsCapture(new CancellingSink(), new ExtractionDiagnosticScope(Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), 1, 0, 0));
        capture.Add(null, ExtractionDiagnosticStages.Evidence, new { });
        await HarnessReceiptExtractor.FlushQuietlyAsync(capture);
    }

    [Fact]
    public void Amount_association_anomalies_are_resolved_only_by_the_owner_on_the_line_itself()
    {
        Guid edited = Guid.NewGuid(), attested = Guid.NewGuid(), untouched = Guid.NewGuid(), unlinked = Guid.NewGuid(), gone = Guid.NewGuid();
        // A Manual line carries the amount the owner typed (a Manual line showing only its printed amount reads as Unverified).
        ReceiptLineVersion Line(Guid id, LineAmountAssociation association) => new()
        {
            LineIdentityId = id, AmountAssociation = association, PrintedAmount = 3m, Sequence = 1,
            ManualLineAmount = association == LineAmountAssociation.Manual ? 3.20m : null
        };
        ReceiptAnomaly Anomaly(Guid? line) => new(ReceiptAnomalyCodes.AmountAssociationConflict, "Purchase", null, null, 0, 0, [], "RowConflict", line);
        var details = new ReceiptReviewDetails([ReceiptExtractionWarnings.AmountAssociationUnverified], [], [], Anomalies:
            [Anomaly(edited), Anomaly(attested), Anomaly(untouched), Anomaly(null), Anomaly(gone)]);
        var lines = new[]
        {
            Line(edited, LineAmountAssociation.Manual), Line(attested, LineAmountAssociation.Attested), Line(untouched, LineAmountAssociation.Conflict)
        };

        var reviewed = ReceiptAnomalyReview.Apply(details, lines, new Dictionary<Guid, (int? Page, int? Segment)>());

        Assert.Equal(new[] { ReceiptAnomalyStatus.ResolvedManual, ReceiptAnomalyStatus.ResolvedManual, ReceiptAnomalyStatus.Open,
            ReceiptAnomalyStatus.Open, ReceiptAnomalyStatus.NeedsVerification }, reviewed.Anomalies!.Select(row => row.Status!).ToArray());
        // One line still needs the owner's word: the warning stays active; once none does it goes away.
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, reviewed.ActiveWarnings!);
        var settled = ReceiptAnomalyReview.Apply(details, lines.Take(2).ToArray(), new Dictionary<Guid, (int? Page, int? Segment)>());
        Assert.DoesNotContain(ReceiptExtractionWarnings.AmountAssociationUnverified, settled.ActiveWarnings!);
        // Review F1 (2026-12-09): an owner amount cleared under the old rule (Manual, no owner amount) does not resolve anything.
        lines[0].ManualLineAmount = null;
        var cleared = ReceiptAnomalyReview.Apply(details, lines.Take(2).ToArray(), new Dictionary<Guid, (int? Page, int? Segment)>());
        Assert.Equal(ReceiptAnomalyStatus.Open, cleared.Anomalies![0].Status);
        Assert.Contains(ReceiptExtractionWarnings.AmountAssociationUnverified, cleared.ActiveWarnings!);
    }

    [Fact]
    public void Owner_transitions_to_Manual_and_Attested_are_explicit_and_keep_their_behaviour()
    {
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.OwnerEnteredAmount());
        Assert.Equal(LineAmountAssociation.Attested, LineAmountAssociations.OwnerAttestedAmount());
        Assert.True(LineAmountAssociations.OwnerChangedAmount(3m, 4m));
        Assert.False(LineAmountAssociations.OwnerChangedAmount(3m, 3m));
        Assert.False(LineAmountAssociations.OwnerChangedAmount(3m, null));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(null, null, 3m, null));
        Assert.Equal(LineAmountAssociation.NotAssessed, LineAmountAssociations.AfterOwnerSave(null, null, null, null));
        Assert.Equal(LineAmountAssociation.Unverified, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Unverified, 3m, 3m, 3m));
        Assert.Equal(LineAmountAssociation.Unverified, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Unverified, 3m, null, 3m));
        Assert.Equal(LineAmountAssociation.Manual, LineAmountAssociations.AfterOwnerSave(LineAmountAssociation.Conflict, 3m, 3.5m, 3m));
    }

    private sealed class CancellingSink : IExtractionDiagnostics
    {
        public bool Enabled => true;
        public ValueTask CaptureAsync(ExtractionDiagnosticScope scope, string stage, object content, CancellationToken ct)
            => throw new OperationCanceledException();
    }
}
