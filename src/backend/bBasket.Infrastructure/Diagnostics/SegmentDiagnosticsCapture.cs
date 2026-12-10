using System.Security.Cryptography;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Diagnostics;

/// <summary>
/// Collects the artifacts of one segment read (transcriber tiles, interpreter, assembly) while the pipeline runs and hands them to
/// <see cref="IExtractionDiagnostics"/> in one flush. Created only when capture is enabled. Collecting never throws; the flush is
/// best effort. Images are recorded by SHA-256 and size only: the original is already stored.
/// </summary>
internal sealed class SegmentDiagnosticsCapture(IExtractionDiagnostics sink, ExtractionDiagnosticScope scope)
{
    private readonly List<(int? Tile, string Stage, object Content)> artifacts = [];
    private readonly HashSet<AiSpecialist> pinned = [];
    private int transcriberCalls;

    public void Add(int? tile, string stage, object content) => artifacts.Add((tile, stage, content));

    /// <summary>Layout observer of <see cref="Extraction.ReceiptTranscription"/>: parsed and refined layout of one tile.</summary>
    public void ObserveTile(int tile, AiReceiptLayout parsed, AiReceiptLayout refined)
    {
        Add(tile, ExtractionDiagnosticStages.LayoutParsed, parsed);
        Add(tile, ExtractionDiagnosticStages.LayoutRefined, refined);
    }

    /// <summary>Veto observer of <see cref="Extraction.ReceiptTranscription"/>: why the refiner kept boxes of one tile Estimated.</summary>
    public void ObserveVetoes(int tile, IReadOnlyList<Extraction.RefinerVeto> vetoes) => Add(tile, ExtractionDiagnosticStages.RefinerVetoes, vetoes);

    /// <summary>Harness observer for one call; the images (if any) are the call's input, recorded as hash and size.</summary>
    public Func<AiRawExchange, Task> Exchange(params AiImage[] images)
    {
        int? tile = null;
        if (images.Length > 0)
        {
            tile = transcriberCalls++;
            Add(tile, ExtractionDiagnosticStages.TileImage, images.Select(image => new
            {
                sha256 = Convert.ToHexStringLower(SHA256.HashData(image.Bytes.Span)), bytes = image.Bytes.Length, mimeType = image.MimeType
            }).ToArray());
        }
        return exchange =>
        {
            if (pinned.Add(exchange.Specialist))
                Add(null, ExtractionDiagnosticStages.Pin, new
                {
                    specialist = exchange.Specialist.ToString(), contractVersion = exchange.ContractVersion,
                    provider = exchange.Provider.ToString(), model = exchange.Model, serverModelId = exchange.ServerModelId,
                    structuredOutput = exchange.StructuredOutput, instructions = exchange.Instructions, schema = exchange.SchemaJson
                });
            if (exchange.Specialist == AiSpecialist.ReceiptTranscriber)
                Add(tile, ExtractionDiagnosticStages.TranscriberRaw, new { text = exchange.RawText, failure = exchange.FailureCode });
            else
            {
                Add(null, ExtractionDiagnosticStages.InterpreterPrompt, new { contractVersion = exchange.ContractVersion, text = exchange.InputText });
                Add(null, ExtractionDiagnosticStages.InterpreterRaw, new { text = exchange.RawText, failure = exchange.FailureCode });
            }
            return Task.CompletedTask;
        };
    }

    /// <summary>The assembled segment extraction: result, spatial outcomes, ledger summary and anomalies.</summary>
    public void AddAssembled(AiReceiptExtraction extraction)
    {
        Add(null, ExtractionDiagnosticStages.Assembled, extraction);
        var spatial = (extraction.Anomalies ?? []).Where(anomaly =>
            anomaly.Code is ReceiptAnomalyCodes.AmountAssociationConflict or ReceiptAnomalyCodes.TileMergeConflict ||
            anomaly.Reason is ReceiptAnomalyReasons.EconomicRowAsNote or ReceiptAnomalyReasons.SpatialConflict).ToArray();
        Add(null, ExtractionDiagnosticStages.SpatialOutcomes, new
        {
            lines = extraction.Lines.Select(line => new { line.Sequence, line.AmountAssociation, line.FragmentIds }).ToArray(),
            anomalies = spatial
        });
        Add(null, ExtractionDiagnosticStages.Ledger, new
        {
            lines = extraction.Lines.Count, adjustments = extraction.Adjustments.Count, payments = extraction.Payments.Count,
            warnings = extraction.Warnings, coverage = extraction.Coverage, document = extraction.Document
        });
        Add(null, ExtractionDiagnosticStages.Anomalies, extraction.Anomalies ?? []);
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        foreach (var (tile, stage, content) in artifacts)
        {
            try { await sink.CaptureAsync(scope with { TileIndex = tile }, stage, content, ct); }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // The sink is best effort already; this keeps a faulty implementation from reaching the job.
                _ = exception;
            }
        }
    }
}
