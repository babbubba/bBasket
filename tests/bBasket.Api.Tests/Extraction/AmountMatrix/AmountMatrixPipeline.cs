using System.Globalization;
using bBasket.Domain.Receipts;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace bBasket.Api.Tests.Extraction.AmountMatrix;

/// <summary>
/// What became of one printed amount of the truth. Assembled: on its own printed row (with the line's association status).
/// ForeignUnverified: taken from a fragment printed on another row but declared Unverified/Conflict. Flagged: not assembled, and an
/// anomaly (or a Conflict) names it. Lost: not assembled and nothing says so (silent loss). Mis: assembled with a wrong value, or from
/// another printed row without any Unverified/Conflict mark (silent mis-association). Duplicated: the row is assembled more than once.
/// </summary>
internal enum RowOutcome { Assembled, ForeignUnverified, Flagged, Lost, Mis, Duplicated }

/// <summary>One truth amount followed through the real pipeline. Group is "Items" (purchase rows and the discount) or "Footer" (total, payment).</summary>
internal sealed record RowResult(string Subject, string Printed, string Group, RowOutcome Outcome, string Association, string? Anomaly, string Detail);

/// <summary>Everything one experiment (scenario x oracle mode) produced.</summary>
internal sealed record RunResult(string Scenario, string Mode, string Description, int TranscriberCalls, int Segments, IReadOnlyList<RowResult> Rows,
    string LedgerStatus, decimal? ComputedDue, decimal? DeclaredTotal, IReadOnlyList<string> Anomalies, IReadOnlyList<string> Warnings,
    bool Incomplete, string? Failure, IReadOnlyList<string>? ForeignVerified = null)
{
    public string Id => $"{Scenario}/{Mode}";
    public int Count(RowOutcome outcome) => Rows.Count(row => row.Outcome == outcome);
    public bool HasSilentLoss => Rows.Any(row => row.Outcome is RowOutcome.Lost or RowOutcome.Mis or RowOutcome.Duplicated);
}

/// <summary>
/// Offline replay of <c>HarnessReceiptExtractor.ExtractAsync</c> with the production code at every step: segment plan and crop
/// (ReceiptExtractionTiles), tile plan, per-tile transcriber call through a fake provider and the real contract validation
/// (AiHarness), box refinement and tile merge (ReceiptTranscription.ReadAsync), evidence, prompt, an interpreter answered by the
/// deterministic oracle through the real contract validation, Assemble and the checkpoint mapping. The economic reconstruction is an
/// approximation of the DB-bound ReceiptExtractionMapper fed to the real domain ReceiptLedger. No network, no database.
/// </summary>
internal static class AmountMatrixPipeline
{
    public static async Task<RunResult> RunAsync(Scenario scenario, string mode, CancellationToken ct = default)
    {
        var truth = SyntheticReceipt.Truth;
        var image = SyntheticReceipt.Render(scenario.Tall, scenario.Blank);
        var fake = new FakeAiProvider();
        var harness = new AiHarness(fake, NullLogger<AiHarness>.Instance);
        var transcriberPin = scenario.Native
            ? new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.Sparky, "matrix-native-vlm", "matrix-native-vlm", false, AiContracts.ReceiptLayout.Version)
            : new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter, "matrix/cloud-vlm", "matrix/cloud-vlm", true,
                AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter));
        var extractorPin = new AiModelPin(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter, "matrix/interpreter", "matrix/interpreter",
            true, AiContracts.Receipt.Version);
        var contract = ReceiptTranscriberContract.For(transcriberPin.Provider);

        var transcriberCalls = 0;
        fake.Script(AiSpecialist.ReceiptTranscriber, (_, _) => Task.FromResult(new AiProviderResult(scenario.Answers(transcriberCalls++), null)));
        fake.Script(AiSpecialist.ReceiptExtractor, (request, _) =>
            Task.FromResult(new AiProviderResult(OracleInterpreter.Answer(request.Input.Text, truth, mode, scenario.Quirks).Json, null)));

        // Image, segment plan and crop exactly as ReceiptExtractorStage.
        var (width, height) = Size(image);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image));
        var data = new ReceiptImageData(Guid.Empty, Guid.Empty, hash, hash, "image/jpeg", image.Length, width, height, 1, width, height);
        var page = new ReceiptImage { PageIndex = 0, Data = data };
        var options = ReceiptExtractionBudget.Default.Transcription;

        var lines = new List<AiReceiptWireLine>();
        var adjustments = new List<AiReceiptWireAdjustment>();
        var payments = new List<AiReceiptWirePayment>();
        var fragments = new List<AiReceiptWireFragment>();
        var anomalies = new List<ReceiptAnomaly>();
        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        string? total = null, totalFragment = null, failure = null;
        var incomplete = false;
        AiReceiptExtraction? checkpoint = null;
        var segments = ReceiptExtractionTiles.Plan(page);
        foreach (var geometry in segments)
        {
            var bytes = ReceiptExtractionTiles.Crop(image, data, geometry);
            var layout = await ReceiptTranscription.ReadAsync(new AiImage(bytes, "image/jpeg"), options,
                (tile, token) => harness.RunAsync(contract, transcriberPin, Guid.NewGuid(), new AiInput("", [tile]), token), ct);
            if (layout.Value is null) { failure = $"transcriber: {layout.Failure?.Code}"; continue; }
            var provenance = new AiEvidenceProvenance(contract.Version, transcriberPin.Provider.ToString(), TileCount: layout.Value.TileCount);
            if (ReceiptReferenceAssembler.Prepare(layout.Value, provenance) is not { } evidence) { failure = "ContextLimit"; continue; }
            var roles = await harness.RunAsync(AiContracts.Receipt, extractorPin, Guid.NewGuid(),
                new AiInput(ReceiptReferenceAssembler.Prompt(evidence), []), ct);
            if (roles.Value is null) { failure = $"interpreter: {roles.Failure?.Code}"; continue; }
            var wire = ReceiptReferenceAssembler.Assemble(evidence, roles.Value, geometry);
            checkpoint = ReceiptExtractionWireMapper.ToCheckpoint(wire);
            lines.AddRange(wire.Lines);
            adjustments.AddRange(wire.Adjustments);
            payments.AddRange(wire.Payments);
            fragments.AddRange(wire.Fragments);
            anomalies.AddRange(wire.Anomalies ?? []);
            warnings.UnionWith(wire.Warnings);
            incomplete |= wire.Coverage.Incomplete;
            if (total is null && wire.Document.Total is not null) (total, totalFragment) = (wire.Document.Total, wire.Document.Evidence.Total);
        }

        var assembled = new Assembled(lines, adjustments, payments, fragments, anomalies, total, height, SyntheticReceipt.Size(scenario.Tall).Pitch,
            totalFragment);
        var rows = failure is not null && checkpoint is null ? LostRows(truth, failure) : Classify(truth, assembled);
        var ledger = checkpoint is null ? null : Ledger(checkpoint, total);
        return new RunResult(scenario.Name, mode, scenario.Description, transcriberCalls, segments.Count, rows,
            ledger?.Result.Status.ToString() ?? "n/a", ledger?.Result.ComputedDue, ledger?.Declared,
            anomalies.Select(anomaly => $"{anomaly.Code}/{anomaly.Reason}").ToArray(), warnings.ToArray(), incomplete, failure,
            ForeignVerified(truth, assembled));
    }

    /// <summary>
    /// EVR1 invariant: every Verified line amount is printed on the line's own printed row. Lists the Verified lines whose amount
    /// fragment lies on another printed row, or that match no row of the truth (a header cited as an Item).
    /// </summary>
    private static List<string> ForeignVerified(Truth truth, Assembled result)
    {
        var violations = new List<string>();
        foreach (var line in result.Lines.Where(line => line.AmountAssociation == nameof(AiAmountAssociation.Verified) && line.LineAmount is not null))
        {
            var item = truth.Items.FirstOrDefault(item => StartsWith(line.RawText, item.Desc));
            var value = Parse(line.LineAmount);
            var source = result.Fragments.FirstOrDefault(fragment => line.FragmentIds.Contains(fragment.FragmentId) &&
                ReceiptEvidence.Read(fragment.RawText).Any(token => token.Form == "money" && token.Value == value));
            if (item is null) violations.Add($"line {line.Sequence} '{line.RawText}' matches no printed item and is Verified");
            else if (source?.Bbox is { } box && IsForeign(box, item.Row, result))
                violations.Add($"{item.Desc}: Verified amount {line.LineAmount} printed on another row ({source.FragmentId})");
        }
        return violations;
    }

    private static (int Width, int Height) Size(byte[] jpeg)
    {
        using var data = SKData.CreateCopy(jpeg);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("The image is not readable by SkiaSharp.");
        return (codec.Info.Width, codec.Info.Height);
    }

    // ---- outcome classification -------------------------------------------------------------------------------------------------

    private sealed record Assembled(IReadOnlyList<AiReceiptWireLine> Lines, IReadOnlyList<AiReceiptWireAdjustment> Adjustments,
        IReadOnlyList<AiReceiptWirePayment> Payments, IReadOnlyList<AiReceiptWireFragment> Fragments, IReadOnlyList<ReceiptAnomaly> Anomalies,
        string? Total, int PageHeight, int Pitch, string? TotalFragment);

    private static List<RowResult> LostRows(Truth truth, string failure)
        => [.. truth.Items.Select(item => new RowResult(item.Desc, item.Price, "Items", RowOutcome.Lost, "n/a", null, failure)),
            new("TOTAL", truth.Total.Amount, "Footer", RowOutcome.Lost, "n/a", null, failure),
            new("PAYMENT", truth.Payment.Amount, "Footer", RowOutcome.Lost, "n/a", null, failure)];

    private static decimal? Amount(string? printed)
        => printed is not null && decimal.TryParse(printed.Replace(".", "").Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var value) ? value : null;

    private static decimal? Parse(string? text)
        => decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static bool StartsWith(string rawText, string label)
        => rawText.Split('\n').Any(part => OracleInterpreter.Norm(part).StartsWith(OracleInterpreter.Norm(label), StringComparison.Ordinal));

    private static string Association(string? value) => string.IsNullOrEmpty(value) ? nameof(AiAmountAssociation.NotAssessed) : value;

    private static List<RowResult> Classify(Truth truth, Assembled result)
    {
        var rows = new List<RowResult>();
        string[] RowFragments(string label, string? printed) => result.Fragments
            .Where(fragment => !StartsWith(fragment.RawText, "DESCRIZIONE") &&
                (StartsWith(fragment.RawText, label) || (printed is not null && OracleInterpreter.PrintedIn(fragment.RawText, printed))))
            .Select(fragment => fragment.FragmentId).ToArray();

        // Anomaly naming the row: it cites one of the row's fragments, names the printed amount, or has the given event kind.
        ReceiptAnomaly? Naming(string[] ids, string? printedAmount, string? eventKind) => result.Anomalies.FirstOrDefault(anomaly =>
            anomaly.FragmentIds.Intersect(ids).Any() || (printedAmount is not null && anomaly.AmountText == printedAmount) ||
            (eventKind is not null && anomaly.EventKind == eventKind));

        foreach (var item in truth.Items)
        {
            var value = Amount(item.Price);
            var ids = RowFragments(item.Desc, item.Price);
            var descIds = result.Fragments.Where(fragment => StartsWith(fragment.RawText, item.Desc)).Select(fragment => fragment.FragmentId).ToArray();
            var matches = item.Kind == "Discount"
                ? result.Adjustments.Where(adjustment => StartsWith(adjustment.RawText, item.Desc))
                    .Select(adjustment => (Amount: adjustment.Amount, Association: (string?)null, adjustment.FragmentIds)).ToList()
                : result.Lines.Where(line => StartsWith(line.RawText, item.Desc))
                    .Select(line => (Amount: line.LineAmount, Association: line.AmountAssociation, line.FragmentIds)).ToList();
            var anomaly = Naming(ids, item.Price, null);
            var anomalyName = anomaly is null ? null : $"{anomaly.Code}/{anomaly.Reason}";
            RowResult Row(RowOutcome outcome, string association, string detail) => new(item.Desc, item.Price, "Items", outcome, association, anomalyName, detail);

            if (matches.Count > 1)
            {
                // The same row accepted twice is explicit only when an anomaly names it and no copy is Verified (EVR1 B1 c).
                rows.Add(anomaly is not null && matches.All(match => match.Association != nameof(AiAmountAssociation.Verified))
                    ? Row(RowOutcome.Flagged, "n/a", $"{matches.Count} accepted events, anomaly, none verified")
                    : Row(RowOutcome.Duplicated, "n/a", $"{matches.Count} accepted events"));
                continue;
            }
            if (matches.Count == 0)
            {
                var attached = result.Lines.Any(line => line.AnnotationFragmentIds?.Intersect(descIds).Any() == true);
                rows.Add(anomaly is not null ? Row(RowOutcome.Flagged, "n/a", "no event; anomaly")
                    : Row(RowOutcome.Lost, "n/a", attached ? "attached as an annotation of another line, no anomaly" : "no event, no anomaly"));
                continue;
            }
            var (amount, association, fragmentIds) = matches[0];
            var shown = item.Kind == "Discount" ? "n/a" : Association(association);
            if (amount is null)
            {
                rows.Add(anomaly is not null || shown == nameof(AiAmountAssociation.Conflict) ? Row(RowOutcome.Flagged, shown, "event without amount; anomaly")
                    : Row(RowOutcome.Lost, shown, "event without amount, no anomaly"));
                continue;
            }
            if (Parse(amount) != value)
            {
                // A wrong value is silent only without a mark: Unverified/Conflict or a naming anomaly keeps it out of the market and the
                // ledger (EVR1: an interpreter taking the neighbour row's amount).
                rows.Add(shown is nameof(AiAmountAssociation.Unverified) or nameof(AiAmountAssociation.Conflict)
                    ? Row(RowOutcome.ForeignUnverified, shown, $"wrong value {amount}, flagged")
                    : anomaly is not null ? Row(RowOutcome.Flagged, shown, $"wrong value {amount}; anomaly")
                    : Row(RowOutcome.Mis, shown, $"wrong value {amount}"));
                continue;
            }
            // The amount's source fragment is the one of the event that prints the price. Foreign = its box is nearer to another printed row.
            var source = result.Fragments.Where(fragment => fragmentIds.Contains(fragment.FragmentId) &&
                OracleInterpreter.PrintedIn(fragment.RawText, item.Price)).FirstOrDefault();
            var foreign = source?.Bbox is { } box && IsForeign(box, item.Row, result);
            if (!foreign) { rows.Add(Row(RowOutcome.Assembled, shown, "own row")); continue; }
            rows.Add(shown is nameof(AiAmountAssociation.Unverified) or nameof(AiAmountAssociation.Conflict)
                ? Row(RowOutcome.ForeignUnverified, shown, "amount printed on another row, flagged")
                : Row(RowOutcome.Mis, shown, "amount printed on another row, accepted without a mark"));
        }

        var totalValue = Amount(truth.Total.Amount);
        var totalIds = RowFragments(truth.Total.Label, null);
        var totalAnomaly = Naming(totalIds, null, "Total");
        var totalName = totalAnomaly is null ? null : $"{totalAnomaly.Code}/{totalAnomaly.Reason}";
        var documentTotal = Parse(result.Total);
        // EVR1: the total and the payment are checked for their source row too (the payment prints the same amount as the total).
        var totalSource = result.Fragments.FirstOrDefault(fragment => fragment.FragmentId == result.TotalFragment &&
            OracleInterpreter.PrintedIn(fragment.RawText, truth.Total.Amount));
        var totalForeign = totalSource?.Bbox is { } totalBox && IsForeign(totalBox, truth.Total.Row, result);
        rows.Add(documentTotal == totalValue && totalForeign
                ? new("TOTAL", truth.Total.Amount, "Footer", RowOutcome.Mis, "n/a", totalName, $"total taken from another row ({totalSource!.FragmentId})")
            : documentTotal == totalValue ? new("TOTAL", truth.Total.Amount, "Footer", RowOutcome.Assembled, "n/a", totalName, "declared total")
            : documentTotal is not null ? new("TOTAL", truth.Total.Amount, "Footer", RowOutcome.Mis, "n/a", totalName, $"wrong total {result.Total}")
            : totalAnomaly is not null ? new("TOTAL", truth.Total.Amount, "Footer", RowOutcome.Flagged, "n/a", totalName, "no total; anomaly")
            : new("TOTAL", truth.Total.Amount, "Footer", RowOutcome.Lost, "n/a", null, "no total, no anomaly"));

        var paymentValue = Amount(truth.Payment.Amount);
        var paymentIds = RowFragments(truth.Payment.Label, null);
        var paymentAnomaly = Naming(paymentIds, null, "AppliedPayment");
        var paymentName = paymentAnomaly is null ? null : $"{paymentAnomaly.Code}/{paymentAnomaly.Reason}";
        bool OwnRow(AiReceiptWirePayment payment) => !result.Fragments.Any(fragment => payment.FragmentIds.Contains(fragment.FragmentId) &&
            OracleInterpreter.PrintedIn(fragment.RawText, truth.Payment.Amount) && fragment.Bbox is { } box && IsForeign(box, truth.Payment.Row, result));
        var paid = result.Payments.Where(payment => Parse(payment.Amount) == paymentValue).ToArray();
        rows.Add(paid.Length > 0 && !paid.Any(OwnRow)
                ? new("PAYMENT", truth.Payment.Amount, "Footer", RowOutcome.Mis, "n/a", paymentName, "payment taken from another row")
            : paid.Length > 0 ? new("PAYMENT", truth.Payment.Amount, "Footer", RowOutcome.Assembled, "n/a", paymentName, "applied payment")
            : result.Payments.Count > 0 ? new("PAYMENT", truth.Payment.Amount, "Footer", RowOutcome.Mis, "n/a", paymentName, "wrong payment amount")
            : paymentAnomaly is not null ? new("PAYMENT", truth.Payment.Amount, "Footer", RowOutcome.Flagged, "n/a", paymentName, "no payment; anomaly")
            : new("PAYMENT", truth.Payment.Amount, "Footer", RowOutcome.Lost, "n/a", null, "no payment, no anomaly"));
        return rows;
    }

    /// <summary>The fragment's box center (page-normalised) is nearer to another printed row than to the row the truth prints the amount on.</summary>
    private static bool IsForeign(AiBoundingBox box, int row, Assembled result)
    {
        var (top, bottom) = SyntheticReceipt.RowBand(row, result.Pitch);
        var center = (double)(box.Y + box.Height / 2) * result.PageHeight;
        return Math.Abs(center - (top + bottom) / 2.0) > result.Pitch / 2.0;
    }

    // ---- economic reconstruction ------------------------------------------------------------------------------------------------

    internal sealed record LedgerOutcome(ReceiptLedgerResult Result, decimal? Declared);

    /// <summary>
    /// Approximation of ReceiptExtractionMapper (needs the DB): a line or adjustment amount counts only when it is printed in its
    /// own fragments (same SupportedNumber rule), then the real domain ReceiptLedger.Evaluate compares due and declared total.
    /// </summary>
    private static LedgerOutcome Ledger(AiReceiptExtraction value, string? declaredTotal)
    {
        var fragmentIds = value.Fragments.ToDictionary(fragment => fragment.FragmentId, _ => Guid.NewGuid(), StringComparer.Ordinal);
        var raw = value.Fragments.ToDictionary(fragment => fragment.FragmentId, fragment => fragment.RawText, StringComparer.Ordinal);
        string Text(IEnumerable<string> ids) => string.Join('\n', ids.Where(raw.ContainsKey).Select(id => raw[id]));
        var lines = new List<LedgerLine>();
        var components = new List<LedgerComponent>();
        foreach (var line in value.Lines)
        {
            var id = Guid.NewGuid();
            var amount = ReceiptExtractionMapper.SupportedNumber(line.LineAmount, Text(line.FragmentIds));
            lines.Add(new LedgerLine(id, LedgerLineKind.Product, null, null, amount));
            components.Add(new LedgerComponent(Guid.NewGuid(), $"line-{line.Sequence}", fragmentIds[line.FragmentIds[0]], LedgerComponentKind.Base,
                amount is null ? LedgerInclusion.Unknown : LedgerInclusion.Counted, amount, id));
        }
        foreach (var adjustment in value.Adjustments)
        {
            var amount = ReceiptExtractionMapper.SupportedNumber(adjustment.Amount, Text(adjustment.FragmentIds));
            components.Add(new LedgerComponent(Guid.NewGuid(), $"adj-{components.Count}", fragmentIds[adjustment.FragmentIds[0]],
                adjustment.Kind == "Discount" ? LedgerComponentKind.Discount : LedgerComponentKind.Rounding,
                amount is null ? LedgerInclusion.Unknown : LedgerInclusion.Counted, amount));
        }
        var ledgerPayments = value.Payments.Select(payment => new LedgerPayment(Parse(payment.Amount))).ToArray();
        var declared = Parse(declaredTotal);
        DateOnly? date = DateOnly.TryParseExact(value.Document.LocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
        var result = ReceiptLedger.Evaluate(new ReceiptLedgerInput(date, value.Document.Currency, declared,
            fragmentIds.Values.Select(id => new LedgerFragment(id, LedgerFragmentKind.Economic)).ToArray(), lines, components, ledgerPayments,
            !value.Coverage.Incomplete && (value.Anomalies?.Count ?? 0) == 0, false, true));
        return new LedgerOutcome(result, declared);
    }
}
