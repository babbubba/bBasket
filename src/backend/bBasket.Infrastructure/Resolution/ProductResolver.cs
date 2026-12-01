using System.Globalization;
using System.Text;
using System.Text.Json;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Classification;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Resolution;

public enum ProductDecisionKind { Candidate, NewProposal, Ambiguous, Unknown }

/// <summary>Where an identity comes from. A model candidate is only ever <c>AIProposal</c>, never a verification.</summary>
public enum ProductProvenance { None, AIProposal }

/// <summary>
/// A line the AliasResolver could not match (<c>Alias.NeedsResolver</c>). <c>RawText</c> is untrusted printed text;
/// <c>PrintedBrand</c> and <c>PrintedFormat</c> are optional printed fields of the same line, used only as evidence.
/// </summary>
public sealed record UnresolvedLine(Guid LineId, string RawText, DateOnly LocalDate, AliasResolution Alias,
    string? PrintedBrand = null, string? PrintedFormat = null);

/// <summary>
/// Draft for T24/T25 (curator proposal). Name is a generic product name without invented SKU, brand or weight; the
/// brand and format hints survive only when the printed text supports them. Nothing here is written to the catalog.
/// </summary>
public sealed record ProductProposalDraft(string Name, string? BrandHint, string? FormatHint, IReadOnlyList<string> EvidenceRefs,
    string? Variant = null);

/// <summary>
/// One outcome per input line. <c>Reason</c> is a stable code when the resolver decided (NotUnresolved, InvalidCandidate,
/// MissingDecision, ...) or the bounded model reason otherwise. <c>Notes</c> are stable codes of dropped hints
/// (FormatHintWithoutUnit, FormatHintNotPrinted, BrandHintNotInText). <c>Failure</c> is set only when the provider call failed.
/// A Candidate carries <see cref="ProductProvenance.AIProposal"/> and always needs review.
/// </summary>
public sealed record ProductResolutionOutcome(Guid LineId, ProductDecisionKind Decision, Guid? ProductId, Guid? FormatId,
    ProductProvenance Provenance, bool NeedsReview, ProductProposalDraft? Proposal, IReadOnlyList<string> EvidenceRefs,
    string Reason, string? Uncertainty, IReadOnlyList<string> Notes, AiFailureCode? Failure = null);

public interface IProductResolver
{
    /// <summary>Returns one outcome per input line, in input order; provider problems never throw.</summary>
    Task<IReadOnlyList<ProductResolutionOutcome>> ResolveAsync(ProcessingExecution execution,
        IReadOnlyList<UnresolvedLine> lines, CancellationToken cancellationToken);
}

public interface IProductModelRunner
{
    Task<AiResult<AiProductResolution>> RunAsync(ProcessingExecution execution, AiInput input, CancellationToken ct);
}

internal sealed class HarnessProductRunner(AiHarness harness) : IProductModelRunner
{
    public Task<AiResult<AiProductResolution>> RunAsync(ProcessingExecution execution, AiInput input, CancellationToken ct)
        => harness.RunForJobAsync(execution, AiContracts.Products, input, ct);
}

/// <summary>
/// ProductResolver specialist. Only lines the AliasResolver left open are sent. The shortlist per line (AliasResolver
/// candidates + bounded pg_trgm product search, Verified only) is the only identity whitelist: every returned product and
/// format ID is re-checked against that line's list, and a format must belong to its product.
/// </summary>
internal sealed class ProductResolver(BasketDbContext db, IProductModelRunner runner, ILogger<ProductResolver> logger,
    IConfiguration? configuration = null) : IProductResolver
{
    /// <summary>Hard ceiling of lines per call (the harness accepts 20 subjects); the working size is <see cref="ProductResolverOptions.BatchSize"/>.</summary>
    internal const int MaxBatch = ProductResolverOptions.MaxBatchSize;
    /// <summary>The harness refuses a request that offers more than this many candidate IDs.</summary>
    private const int MaxCandidateRefs = 200;
    private readonly ProductResolverOptions options = ProductResolverOptions.From(configuration);
    internal const int ShortlistSize = 10;
    internal const int MaxFormatsPerProduct = 6;
    internal static readonly string[] EvidenceVocabulary = ["text", "brand", "format", "candidate"];
    private const int MaxPromptBytes = 28 * 1024;

    /// <summary>Test seam: replaces the database shortlist.</summary>
    internal Func<IReadOnlyList<UnresolvedLine>, CancellationToken, Task<LineShortlist[]>>? ShortlistLoader { get; init; }

    public async Task<IReadOnlyList<ProductResolutionOutcome>> ResolveAsync(ProcessingExecution execution,
        IReadOnlyList<UnresolvedLine> lines, CancellationToken cancellationToken)
    {
        var outcomes = new Dictionary<int, ProductResolutionOutcome>();
        var pending = new List<(int Index, UnresolvedLine Line, string Text)>();
        var seen = new HashSet<Guid>();
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (line.LineId == Guid.Empty || !seen.Add(line.LineId) || line.Alias is null)
                outcomes[index] = Unknown(line.LineId, "InvalidItem");
            else if (!line.Alias.NeedsResolver || line.Alias.NeedsReview)
                outcomes[index] = Unknown(line.LineId, "NotUnresolved");
            else if (MerchandiseClassifier.Clean(line.RawText, 200) is not { Length: > 0 } text)
                outcomes[index] = Unknown(line.LineId, "EmptyText");
            else pending.Add((index, line, text));
        }

        foreach (var chunk in pending.Chunk(options.BatchSize))
        {
            var result = await ResolveChunkAsync(execution, chunk, cancellationToken);
            foreach (var (index, outcome) in result) outcomes[index] = outcome;
        }
        return Enumerable.Range(0, lines.Count).Select(index => outcomes[index]).ToArray();
    }

    private async Task<Dictionary<int, ProductResolutionOutcome>> ResolveChunkAsync(ProcessingExecution execution,
        (int Index, UnresolvedLine Line, string Text)[] batch, CancellationToken ct)
    {
        LineShortlist[] loaded;
        try
        {
            loaded = await (ShortlistLoader?.Invoke(batch.Select(row => row.Line).ToArray(), ct) ?? LoadShortlistsAsync(batch, ct));
            if (loaded.Length != batch.Length) throw new InvalidOperationException("Shortlist size mismatch.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failed(batch, AiFailureCode.Cancelled);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Product shortlist unavailable ({ErrorType}).", exception.GetType().Name);
            return Failed(batch, AiFailureCode.Unavailable);
        }

        var perLine = ShortlistSize;
        LineShortlist[] lists;
        string prompt;
        BatchRefs refs;
        while (true)
        {
            lists = loaded.Select(list => list.Take(perLine)).ToArray();
            (prompt, refs) = BuildPrompt(batch, lists);
            if ((Encoding.UTF8.GetByteCount(prompt) <= MaxPromptBytes && refs.Products.Count + refs.Formats.Count <= MaxCandidateRefs) || perLine <= 1) break;
            perLine--;
        }

        // The model only ever sees and returns short local references; the server maps them back to the real IDs.
        var allowedSubjects = Enumerable.Range(1, batch.Length).Select(LineRef).ToHashSet(StringComparer.Ordinal);
        var allowedCandidates = refs.Products.Keys.Concat(refs.Formats.Keys).ToHashSet(StringComparer.Ordinal);
        AiResult<AiProductResolution> response;
        try
        {
            response = await runner.RunAsync(execution, new AiInput(prompt, [], allowedSubjects, allowedCandidates), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            response = AiResult<AiProductResolution>.Fail(new AiFailure(AiFailureCode.Cancelled));
        }
        catch (Exception exception)
        {
            logger.LogWarning("Product resolution call failed ({ErrorType}).", exception.GetType().Name);
            response = AiResult<AiProductResolution>.Fail(new AiFailure(AiFailureCode.ProviderFailure));
        }

        if (response.Value is null)
            return Failed(batch, response.Failure?.Code ?? AiFailureCode.ProviderFailure);

        var byId = response.Value.Decisions.GroupBy(row => row.LineId.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<int, ProductResolutionOutcome>();
        var rejected = 0;
        for (var i = 0; i < batch.Length; i++)
        {
            var (index, line, _) = batch[i];
            // A reference the model made up (or took from another line) maps to nothing and rejects only this item.
            var outcome = !byId.TryGetValue(LineRef(i + 1), out var decisions) ? Unknown(line.LineId, "MissingDecision")
                : decisions.Length > 1 ? Unknown(line.LineId, "DuplicateDecision")
                : Validate(line, refs.Resolve(decisions[0]), lists[i]);
            if (outcome.Reason is "InvalidCandidate" or "MissingDecision" or "DuplicateDecision" or "ProposalWithoutName") rejected++;
            result[index] = outcome;
        }
        // Counts only: line text and model output are private.
        logger.LogInformation("Product batch resolved: {Lines} lines, {Rejected} rejected by validation.", batch.Length, rejected);
        return result;
    }

    internal static ProductResolutionOutcome Validate(UnresolvedLine line, AiProductDecision decision, LineShortlist list)
    {
        var id = line.LineId;
        var reason = MerchandiseClassifier.Clean(decision.Reason, 256) ?? decision.Decision;
        var uncertainty = MerchandiseClassifier.Clean(decision.Uncertainty, 256);
        var refs = Evidence(decision.EvidenceRefs);
        Guid? product = Guid.TryParse(decision.CandidateProductId, out var p) ? p : null;
        Guid? format = Guid.TryParse(decision.CandidateFormatId, out var f) ? f : null;
        var picked = product is { } pv ? list.Products.FirstOrDefault(row => row.ProductId == pv) : null;
        var productOk = picked is not null;
        // The format must be in this line's list AND belong to the chosen product.
        var formatOk = format is { } fv && picked is not null && picked.Formats.Any(row => row.FormatId == fv);
        var idsValid = (decision.CandidateProductId is null || productOk) && (decision.CandidateFormatId is null || formatOk) &&
                       (decision.CandidateFormatId is null || decision.CandidateProductId is not null);
        switch (decision.Decision)
        {
            case "Candidate":
                if (!productOk || !idsValid) return Unknown(id, "InvalidCandidate");
                return new(id, ProductDecisionKind.Candidate, product, formatOk ? format : null, ProductProvenance.AIProposal, true,
                    null, refs, reason, uncertainty, []);
            case "NewProposal":
                if (!idsValid) return Unknown(id, "InvalidCandidate");
                if (MerchandiseClassifier.Clean(decision.ProposedName, 200) is not { Length: > 0 } name)
                    return Unknown(id, "ProposalWithoutName");
                var notes = new List<string>();
                var brand = GroundedBrand(line, decision.ProposedBrand, notes);
                var formatHint = GroundedFormat(line, decision.ProposedFormat, notes);
                return new(id, ProductDecisionKind.NewProposal, null, null, ProductProvenance.AIProposal, true,
                    new ProductProposalDraft(name, brand, formatHint, refs, MerchandiseClassifier.Clean(decision.ProposedVariant, 120)),
                    refs, reason, uncertainty, notes);
            case "Ambiguous":
                return new(id, ProductDecisionKind.Ambiguous, null, null, ProductProvenance.None, true, null, refs, reason,
                    uncertainty, []);
            default:
                return new(id, ProductDecisionKind.Unknown, null, null, ProductProvenance.None, true, null, refs, reason,
                    uncertainty, []);
        }
    }

    /// <summary>A brand is kept only when some printed token supports it (prefix match covers abbreviations).</summary>
    private static string? GroundedBrand(UnresolvedLine line, string? hint, List<string> notes)
    {
        if (MerchandiseClassifier.Clean(hint, 80) is not { } brand) return null;
        var printed = Words($"{line.Alias.NormalizedText} {AliasNormalizer.Normalize(line.RawText)} {AliasNormalizer.Normalize(line.PrintedBrand)}");
        var supported = Words(AliasNormalizer.Normalize(brand)).Any(word => printed.Any(token =>
            word.StartsWith(token, StringComparison.Ordinal) || token.StartsWith(word, StringComparison.Ordinal)));
        if (supported) return brand;
        notes.Add("BrandHintNotInText");
        return null;
    }

    /// <summary>A format hint needs an explicit unit and must equal a quantity printed on the line; a bare number is dropped.</summary>
    private static string? GroundedFormat(UnresolvedLine line, string? hint, List<string> notes)
    {
        if (MerchandiseClassifier.Clean(hint, 80) is not { } format) return null;
        var hinted = PrintedFormatParser.Parse(AliasNormalizer.Normalize(format));
        if (hinted.Length == 0)
        {
            notes.Add("FormatHintWithoutUnit");
            return null;
        }
        var printed = PrintedFormatParser.Parse($"{line.Alias.NormalizedText} {AliasNormalizer.Normalize(line.RawText)} {AliasNormalizer.Normalize(line.PrintedFormat)}");
        if (hinted.Any(signal => printed.Contains(signal))) return format;
        notes.Add("FormatHintNotPrinted");
        return null;
    }

    private static string[] Words(string normalized)
        => normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length >= 3).Distinct().ToArray();

    private static string[] Evidence(IReadOnlyList<string> refs)
        => refs.Select(value => value.Trim().ToLowerInvariant()).Where(value => EvidenceVocabulary.Contains(value)).Distinct().ToArray();

    private static string LineRef(int number) => $"R{number}";

    /// <summary>Local references of one request: R1.. lines, P1.. products, F1.. formats, each unique inside the request.</summary>
    private sealed class BatchRefs
    {
        public Dictionary<string, Guid> Products { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Guid> Formats { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Candidate references replaced by the real IDs; an unknown reference becomes text that is not an ID, so Validate rejects it.</summary>
        public AiProductDecision Resolve(AiProductDecision decision) => decision with
        {
            CandidateProductId = Real(decision.CandidateProductId, Products),
            CandidateFormatId = Real(decision.CandidateFormatId, Formats)
        };

        private static string? Real(string? reference, Dictionary<string, Guid> known)
            => reference is null ? null : known.TryGetValue(reference.Trim(), out var id) ? id.ToString() : "unknown-reference";
    }

    private static (string Prompt, BatchRefs Refs) BuildPrompt(IReadOnlyList<(int Index, UnresolvedLine Line, string Text)> batch,
        IReadOnlyList<LineShortlist> lists)
    {
        var refs = new BatchRefs();
        var lines = new List<object>();
        for (var i = 0; i < batch.Count; i++)
        {
            var products = new List<string>();
            var formats = new List<string>();
            foreach (var candidate in lists[i].Products)
            {
                var productRef = $"P{refs.Products.Count + 1}";
                refs.Products[productRef] = candidate.ProductId;
                products.Add($"P|{productRef}|{candidate.Label}");
                foreach (var format in candidate.Formats)
                {
                    var formatRef = $"F{refs.Formats.Count + 1}";
                    refs.Formats[formatRef] = format.FormatId;
                    formats.Add($"F|{formatRef}|{productRef}|{format.Label}");
                }
            }
            lines.Add(new
            {
                lineId = LineRef(i + 1),
                text = batch[i].Text,
                brand = MerchandiseClassifier.Clean(batch[i].Line.PrintedBrand, 80),
                format = MerchandiseClassifier.Clean(batch[i].Line.PrintedFormat, 40),
                products,
                formats
            });
        }
        // Untrusted text travels only as JSON string values so it cannot be mistaken for instructions.
        return (JsonSerializer.Serialize(new { promptVersion = "product-resolve-it-3", lines }, JsonSerializerOptions.Web), refs);
    }

    private async Task<LineShortlist[]> LoadShortlistsAsync((int Index, UnresolvedLine Line, string Text)[] batch, CancellationToken ct)
    {
        var result = new LineShortlist[batch.Length];
        for (var i = 0; i < batch.Length; i++) result[i] = await LoadShortlistAsync(batch[i].Line, ct);
        return result;
    }

    /// <summary>AliasResolver candidates first, then pg_trgm on the product name (Verified, indexed <c>%</c>), at most K products.</summary>
    private async Task<LineShortlist> LoadShortlistAsync(UnresolvedLine line, CancellationToken ct)
    {
        var date = line.LocalDate;
        var ordered = new List<(Guid ProductId, Guid? FormatId)>();
        foreach (var candidate in line.Alias.Candidates.OrderByDescending(row => row.Score))
            if (ordered.All(row => row.ProductId != candidate.ProductId)) ordered.Add((candidate.ProductId, candidate.FormatId));

        var name = PrintedFormatParser.Extract(line.Alias.NormalizedText).Remainder;
        if (name.Length == 0) name = line.Alias.NormalizedText;
        if (name.Length > 0)
        {
            var similar = await db.CommercialProducts.AsNoTracking()
                .Where(row => row.Status == CatalogStatus.Verified && EF.Functions.TrigramsAreSimilar(row.NormalizedName, name))
                .OrderByDescending(row => EF.Functions.TrigramsSimilarity(row.NormalizedName, name)).ThenBy(row => row.Id)
                .Select(row => row.Id).Take(ShortlistSize).ToArrayAsync(ct);
            foreach (var productId in similar)
                if (ordered.All(row => row.ProductId != productId)) ordered.Add((productId, null));
        }

        var ids = ordered.Select(row => row.ProductId).Take(ShortlistSize * 2).ToArray();
        // Verified status is re-read here: alias candidates are only as fresh as the AliasResolver call.
        var products = await db.CommercialProducts.AsNoTracking().Where(row => ids.Contains(row.Id) && row.Status == CatalogStatus.Verified)
            .Select(row => new { row.Id, row.CanonicalName, row.Variant, Brand = db.Brands.Where(b => b.Id == row.BrandId).Select(b => b.Name).FirstOrDefault() })
            .ToArrayAsync(ct);
        var formats = await db.ProductFormats.AsNoTracking()
            .Where(row => ids.Contains(row.ProductId) && row.Status == CatalogStatus.Verified && row.ValidFrom <= date &&
                          (row.ValidTo == null || date < row.ValidTo))
            .ToArrayAsync(ct);
        var byProduct = formats.ToLookup(row => row.ProductId);
        var picked = new List<ProductCandidate>();
        foreach (var (productId, suggested) in ordered)
        {
            var row = products.FirstOrDefault(p => p.Id == productId);
            if (row is null || picked.Count >= ShortlistSize) continue;
            var list = byProduct[productId].OrderByDescending(f => f.Id == suggested).ThenByDescending(f => f.Version)
                .Take(MaxFormatsPerProduct).Select(f => new FormatCandidate(f.Id, FormatLabel(f))).ToArray();
            picked.Add(new ProductCandidate(productId, ProductLabel(row.CanonicalName, row.Brand, row.Variant), list));
        }
        return new LineShortlist(picked);
    }

    private static string ProductLabel(string name, string? brand, string? variant)
        => MerchandiseClassifier.Clean(string.Join(" / ", new[] { name, brand, variant }.Where(value => !string.IsNullOrWhiteSpace(value))), 100)!;

    private static string FormatLabel(ProductFormat format)
    {
        var parts = new List<string>();
        if (format.PackCount is > 1 && format.QuantityPerPiece is { } piece)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{format.PackCount}x{piece:0.###} {format.NetUnit}"));
        else if (format.NetQuantity is { } net) parts.Add(string.Create(CultureInfo.InvariantCulture, $"{net:0.###} {format.NetUnit}"));
        if (format.DrainedQuantity is { } drained)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"sgocciolato {drained:0.###} {format.DrainedUnit}"));
        parts.Add(format.SaleUnit);
        return MerchandiseClassifier.Clean(string.Join(", ", parts), 60)!;
    }

    private static Dictionary<int, ProductResolutionOutcome> Failed((int Index, UnresolvedLine Line, string Text)[] batch, AiFailureCode code)
        => batch.ToDictionary(row => row.Index, row => Failed(row.Line.LineId, code));

    /// <summary>Stable rejection codes (not model text) that the routing step may persist next to the Unknown state.</summary>
    internal static readonly IReadOnlySet<string> RejectionCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "InvalidItem", "NotUnresolved", "EmptyText", "MissingDecision", "DuplicateDecision", "InvalidCandidate", "ProposalWithoutName"
    };

    private static ProductResolutionOutcome Unknown(Guid id, string reason)
        => new(id, ProductDecisionKind.Unknown, null, null, ProductProvenance.None, true, null, [], reason, null, []);

    private static ProductResolutionOutcome Failed(Guid id, AiFailureCode code)
        => new(id, ProductDecisionKind.Unknown, null, null, ProductProvenance.None, true, null, [], "ProviderFailure", null, [], code);

    internal sealed record FormatCandidate(Guid FormatId, string Label);
    internal sealed record ProductCandidate(Guid ProductId, string Label, IReadOnlyList<FormatCandidate> Formats);

    internal sealed record LineShortlist(IReadOnlyList<ProductCandidate> Products)
    {
        public LineShortlist Take(int count) => new(Products.Take(count).ToArray());
    }
}
