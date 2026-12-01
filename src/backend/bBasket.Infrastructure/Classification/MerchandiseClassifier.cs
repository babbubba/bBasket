using System.Globalization;
using System.Text;
using System.Text.Json;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Classification;

public enum MerchandiseDecisionKind { Existing, Propose, Ambiguous, Unknown }

/// <summary>One unclassified item. DisplayText is untrusted receipt text; the classifier never infers brand or size.</summary>
public sealed record MerchandiseItem(Guid CorrelationId, string DisplayText, string? BrandName = null,
    Guid? CurrentMerchandiseProductId = null);

/// <summary>A merchandise family suggestion. It is not a catalog write: T24 turns it into a curator proposal.</summary>
public sealed record MerchandiseProposal(string ProposedCanonicalName, Guid? CategoryId);

/// <summary>
/// Reason is a stable code when the classifier decided (AlreadyClassified, InvalidCandidate, MissingDecision, ...)
/// or the bounded model reason otherwise. Failure is set only when the provider call itself failed.
/// </summary>
public sealed record MerchandiseOutcome(Guid CorrelationId, MerchandiseDecisionKind Decision, Guid? MerchandiseProductId,
    MerchandiseProposal? Proposal, string Reason, AiFailureCode? Failure = null);

public interface IMerchandiseClassifier
{
    /// <summary>Returns one outcome per input item, in input order; provider problems never throw.</summary>
    Task<IReadOnlyList<MerchandiseOutcome>> ClassifyAsync(ProcessingExecution execution,
        IReadOnlyList<MerchandiseItem> items, CancellationToken cancellationToken);
}

internal interface IMerchandiseModelRunner
{
    Task<AiResult<AiMerchandiseClassification>> RunAsync(ProcessingExecution execution, AiInput input, CancellationToken ct);
}

internal sealed class HarnessMerchandiseRunner(AiHarness harness) : IMerchandiseModelRunner
{
    public Task<AiResult<AiMerchandiseClassification>> RunAsync(ProcessingExecution execution, AiInput input, CancellationToken ct)
        => harness.RunForJobAsync(execution, AiContracts.Merchandise, input, ct);
}

/// <summary>
/// Classifies items without a merchandise product against the verified taxonomy. Candidate retrieval is deterministic
/// and read-only; the model sees a bounded whitelist per item and every returned ID is re-checked against it.
/// </summary>
internal sealed class MerchandiseClassifier(BasketDbContext db, IMerchandiseModelRunner runner,
    ILogger<MerchandiseClassifier> logger) : IMerchandiseClassifier
{
    /// <summary>Test seam: replaces the database snapshot of the verified taxonomy.</summary>
    internal Func<CancellationToken, Task<Taxonomy>>? TaxonomyLoader { get; init; }

    internal const int MaxBatch = 20;
    internal const int ShortlistSize = 10;
    private const int MaxPromptBytes = 28 * 1024;
    private const int MaxCandidateSet = 180;
    private const int RowsPerText = 25;
    private const int MaxTexts = 100;
    private const int MaxRootCategories = 50;
    private const int MaxAncestorRounds = 4;
    // Far below the pg_trgm default operator threshold: scoring is done afterwards on the loaded rows.
    private const float RetrievalSimilarity = 0.12f;

    public async Task<IReadOnlyList<MerchandiseOutcome>> ClassifyAsync(ProcessingExecution execution,
        IReadOnlyList<MerchandiseItem> items, CancellationToken cancellationToken)
    {
        var outcomes = new Dictionary<int, MerchandiseOutcome>();
        var pending = new List<(int Index, MerchandiseItem Item, string Text)>();
        var seen = new HashSet<Guid>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (item.CorrelationId == Guid.Empty || !seen.Add(item.CorrelationId))
                outcomes[index] = Unknown(item.CorrelationId, "InvalidItem");
            else if (item.CurrentMerchandiseProductId is { } current)
                outcomes[index] = new(item.CorrelationId, MerchandiseDecisionKind.Existing, current, null, "AlreadyClassified");
            else if (Clean(item.DisplayText, 200) is not { Length: > 0 } text)
                outcomes[index] = Unknown(item.CorrelationId, "EmptyText");
            else pending.Add((index, item, text));
        }

        if (pending.Count > 0)
        {
            Taxonomy? taxonomy = null;
            try
            {
                taxonomy = await LoadTaxonomyAsync(pending.Select(row => row.Text).ToArray(), cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Merchandise taxonomy unavailable ({ErrorType}).", exception.GetType().Name);
            }
            foreach (var chunk in pending.Chunk(MaxBatch))
            {
                var result = taxonomy is null
                    ? chunk.ToDictionary(row => row.Index, row => Failed(row.Item.CorrelationId, AiFailureCode.Unavailable))
                    : await ClassifyBatchAsync(execution, chunk, taxonomy, cancellationToken);
                foreach (var (index, outcome) in result) outcomes[index] = outcome;
            }
        }
        return Enumerable.Range(0, items.Count).Select(index => outcomes[index]).ToArray();
    }

    private async Task<Dictionary<int, MerchandiseOutcome>> ClassifyBatchAsync(ProcessingExecution execution,
        (int Index, MerchandiseItem Item, string Text)[] batch, Taxonomy taxonomy, CancellationToken ct)
    {
        var perItem = Math.Min(ShortlistSize, MaxCandidateSet / batch.Length);
        Shortlist[] lists;
        string prompt;
        while (true)
        {
            lists = batch.Select(row => taxonomy.Shortlist(row.Text, perItem)).ToArray();
            prompt = BuildPrompt(batch, lists);
            if (Encoding.UTF8.GetByteCount(prompt) <= MaxPromptBytes || perItem <= 1) break;
            perItem--;
        }

        var allowedSubjects = batch.Select(row => row.Item.CorrelationId.ToString()).ToHashSet(StringComparer.Ordinal);
        var allowedCandidates = lists.SelectMany(list => list.Products.Concat(list.Categories)).Select(row => row.Id.ToString())
            .ToHashSet(StringComparer.Ordinal);
        AiResult<AiMerchandiseClassification> response;
        try
        {
            response = await runner.RunAsync(execution, new AiInput(prompt, [], allowedSubjects, allowedCandidates), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            response = AiResult<AiMerchandiseClassification>.Fail(new AiFailure(AiFailureCode.Cancelled));
        }
        catch (Exception exception)
        {
            logger.LogWarning("Merchandise classification call failed ({ErrorType}).", exception.GetType().Name);
            response = AiResult<AiMerchandiseClassification>.Fail(new AiFailure(AiFailureCode.ProviderFailure));
        }

        if (response.Value is null)
        {
            var code = response.Failure?.Code ?? AiFailureCode.ProviderFailure;
            return batch.ToDictionary(row => row.Index, row => Failed(row.Item.CorrelationId, code));
        }

        var byId = response.Value.Decisions.GroupBy(row => row.CorrelationId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<int, MerchandiseOutcome>();
        var rejected = 0;
        for (var i = 0; i < batch.Length; i++)
        {
            var (index, item, _) = batch[i];
            var outcome = !byId.TryGetValue(item.CorrelationId.ToString(), out var decisions) ? Unknown(item.CorrelationId, "MissingDecision")
                : decisions.Length > 1 ? Unknown(item.CorrelationId, "DuplicateDecision")
                : Validate(item.CorrelationId, decisions[0], lists[i]);
            if (outcome.Reason is "InvalidCandidate" or "MissingDecision" or "DuplicateDecision" or "ProposalWithoutName") rejected++;
            result[index] = outcome;
        }
        // Counts only: item text and model output are private.
        logger.LogInformation("Merchandise batch classified: {Items} items, {Rejected} rejected by validation.", batch.Length, rejected);
        return result;
    }

    /// <summary>
    /// Candidate id as the model returned it: a bare GUID, or the closed candidate string copied whole ("M|id|name" for
    /// merchandise products, "C|id|path" for categories), whose kind must match. The id is still checked against the whitelist.
    /// </summary>
    internal static Guid? CandidateId(string? value, string kind)
    {
        if (value is null) return null;
        var parts = value.Split('|', 3, StringSplitOptions.TrimEntries);
        if (parts.Length == 1) return Guid.TryParse(parts[0], out var bare) ? bare : null;
        return parts[0] == kind && Guid.TryParse(parts[1], out var listed) ? listed : null;
    }

    private static MerchandiseOutcome Validate(Guid id, AiMerchandiseDecision decision, Shortlist list)
    {
        var reason = Clean(decision.Reason, 256) ?? decision.Decision;
        Guid? product = CandidateId(decision.MerchandiseProductId, "M");
        Guid? category = CandidateId(decision.CategoryCandidateId, "C");
        var productOk = product is { } pv && list.Products.Any(row => row.Id == pv);
        var categoryOk = category is { } cv && list.Categories.Any(row => row.Id == cv);
        switch (decision.Decision)
        {
            case "Existing":
                return productOk ? new(id, MerchandiseDecisionKind.Existing, product, null, reason) : Unknown(id, "InvalidCandidate");
            case "Propose":
                if (decision.MerchandiseProductId is not null && !productOk) return Unknown(id, "InvalidCandidate");
                if (decision.CategoryCandidateId is not null && !categoryOk) return Unknown(id, "InvalidCandidate");
                if (Clean(decision.ProposedCanonicalName, 200) is not { Length: > 0 } name) return Unknown(id, "ProposalWithoutName");
                return new(id, MerchandiseDecisionKind.Propose, null, new MerchandiseProposal(name, categoryOk ? category : null), reason);
            case "Ambiguous":
                return new(id, MerchandiseDecisionKind.Ambiguous, null, null, reason);
            default:
                return new(id, MerchandiseDecisionKind.Unknown, null, null, reason);
        }
    }

    private static string BuildPrompt(IReadOnlyList<(int Index, MerchandiseItem Item, string Text)> batch, IReadOnlyList<Shortlist> lists)
    {
        var items = batch.Select((row, i) => new
        {
            correlationId = row.Item.CorrelationId.ToString(),
            text = row.Text,
            brand = Clean(row.Item.BrandName, 80),
            candidates = lists[i].Products.Select(c => $"M|{c.Id}|{c.Label}")
                .Concat(lists[i].Categories.Select(c => $"C|{c.Id}|{c.Label}")).ToArray()
        });
        // Untrusted text travels only as JSON string values so it cannot be mistaken for instructions.
        return JsonSerializer.Serialize(new { promptVersion = "merchandise-it-1", items }, JsonSerializerOptions.Web);
    }

    /// <summary>
    /// Bounded retrieval: per distinct item text the top rows by pg_trgm similarity of the verified product and category
    /// names, plus the root categories, their children and the ancestors needed to render category paths. The whole
    /// taxonomy is never read, so the cost does not grow with the catalog.
    /// </summary>
    private async Task<Taxonomy> LoadTaxonomyAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (TaxonomyLoader is not null) return await TaxonomyLoader(ct);
        var names = texts.Select(text => AliasNormalizer.Normalize(text)).Where(name => name.Length > 0).Distinct()
            .Take(MaxTexts).ToArray();
        var products = new Dictionary<Guid, MerchandiseProduct>();
        var categories = new Dictionary<Guid, MerchandiseCategory>();
        foreach (var name in names)
        {
            var foundProducts = await db.MerchandiseProducts.AsNoTracking()
                .Where(row => row.Status == CatalogStatus.Verified && EF.Functions.TrigramsSimilarity(row.NormalizedName, name) >= RetrievalSimilarity)
                .OrderByDescending(row => EF.Functions.TrigramsSimilarity(row.NormalizedName, name)).ThenBy(row => row.Id)
                .Take(RowsPerText).ToArrayAsync(ct);
            foreach (var row in foundProducts) products[row.Id] = row;
            var foundCategories = await db.MerchandiseCategories.AsNoTracking()
                .Where(row => row.Status == CatalogStatus.Verified && EF.Functions.TrigramsSimilarity(row.NormalizedName, name) >= RetrievalSimilarity)
                .OrderByDescending(row => EF.Functions.TrigramsSimilarity(row.NormalizedName, name)).ThenBy(row => row.Id)
                .Take(RowsPerText).ToArrayAsync(ct);
            foreach (var row in foundCategories) categories[row.Id] = row;
        }

        // Fallback families for unmatched text: roots and their children (the shortlist only uses depth 0 and 1).
        var roots = await db.MerchandiseCategories.AsNoTracking()
            .Where(row => row.Status == CatalogStatus.Verified && row.ParentId == null).OrderBy(row => row.Name)
            .Take(MaxRootCategories).ToArrayAsync(ct);
        foreach (var row in roots) categories[row.Id] = row;
        var rootIds = roots.Select(row => row.Id).ToArray();
        var children = await db.MerchandiseCategories.AsNoTracking()
            .Where(row => row.Status == CatalogStatus.Verified && row.ParentId != null && rootIds.Contains(row.ParentId.Value))
            .OrderBy(row => row.Name).Take(MaxRootCategories * 4).ToArrayAsync(ct);
        foreach (var row in children) categories[row.Id] = row;

        // Categories of matched products and ancestors of every loaded category, so paths and proposals stay coherent.
        for (var round = 0; round < MaxAncestorRounds; round++)
        {
            var missing = products.Values.Select(row => row.CategoryId)
                .Concat(categories.Values.Where(row => row.ParentId != null).Select(row => row.ParentId!.Value))
                .Where(id => !categories.ContainsKey(id)).Distinct().ToArray();
            if (missing.Length == 0) break;
            foreach (var row in await db.MerchandiseCategories.AsNoTracking()
                         .Where(row => missing.Contains(row.Id) && row.Status == CatalogStatus.Verified).ToArrayAsync(ct))
                categories[row.Id] = row;
            if (!missing.Any(id => categories.ContainsKey(id))) break;
        }
        return new Taxonomy(categories.Values.ToArray(), products.Values.ToArray());
    }

    private static MerchandiseOutcome Unknown(Guid id, string reason) => new(id, MerchandiseDecisionKind.Unknown, null, null, reason);
    private static MerchandiseOutcome Failed(Guid id, AiFailureCode code)
        => new(id, MerchandiseDecisionKind.Unknown, null, null, "ProviderFailure", code);

    internal static string? Clean(string? value, int max)
    {
        if (value is null) return null;
        var builder = new StringBuilder(Math.Min(value.Length, max));
        foreach (var character in value)
        {
            if (builder.Length >= max) break;
            builder.Append(char.IsControl(character) ? ' ' : character);
        }
        var text = string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? null : text;
    }

    internal sealed record Candidate(Guid Id, string Label);
    internal sealed record Shortlist(IReadOnlyList<Candidate> Products, IReadOnlyList<Candidate> Categories);

    /// <summary>Read-only snapshot of the verified taxonomy with token scoring; no fuzzy extension required.</summary>
    internal sealed class Taxonomy
    {
        private readonly Dictionary<Guid, MerchandiseCategory> categoryById;
        private readonly (MerchandiseProduct Row, string[][] Terms)[] products;
        private readonly (MerchandiseCategory Row, string[][] Terms)[] categories;

        public Taxonomy(IReadOnlyList<MerchandiseCategory> categoryRows, IReadOnlyList<MerchandiseProduct> productRows)
        {
            categoryById = categoryRows.ToDictionary(row => row.Id);
            categories = categoryRows.Select(row => (row, Terms(row.Name, row.Synonyms))).ToArray();
            products = productRows.Select(row => (row, Terms(row.CanonicalName, row.Synonyms))).ToArray();
        }

        public Shortlist Shortlist(string text, int size)
        {
            var tokens = Tokens(text);
            var scoredProducts = products.Select(row => (row.Row.Id, Label: Clean(row.Row.CanonicalName, 80)!,
                    Score: Score(tokens, row.Terms), Category: row.Row.CategoryId))
                .Where(row => row.Score > 0).OrderByDescending(row => row.Score)
                .ThenBy(row => row.Label, StringComparer.Ordinal).Take(size).ToArray();
            var scoredCategories = categories.Select(row => (row.Row.Id, Label: PathOf(row.Row), Score: Score(tokens, row.Terms)))
                .Where(row => row.Score > 0).OrderByDescending(row => row.Score)
                .ThenBy(row => row.Label, StringComparer.Ordinal).ToArray();

            if (scoredProducts.Length == 0 && scoredCategories.Length == 0)
            {
                // Nothing matched: top-level then second-level categories so the model can still propose a family.
                var fallback = categories.Select(row => (row.Row, Depth: Depth(row.Row))).Where(row => row.Depth <= 1)
                    .OrderBy(row => row.Depth).ThenBy(row => row.Row.Name, StringComparer.Ordinal).Take(size)
                    .Select(row => new Candidate(row.Row.Id, PathOf(row.Row))).ToArray();
                return new Shortlist([], fallback);
            }

            // Matched products bring their own category, so a proposal can land next to the family it resembles.
            var categoryPick = new List<Candidate>();
            foreach (var owner in scoredProducts.Select(row => row.Category).Distinct().Take(Math.Max(1, size / 3)))
                if (categoryById.TryGetValue(owner, out var parent)) categoryPick.Add(new(parent.Id, PathOf(parent)));
            foreach (var row in scoredCategories)
                if (categoryPick.All(existing => existing.Id != row.Id)) categoryPick.Add(new(row.Id, row.Label));

            var reserved = Math.Min(categoryPick.Count, Math.Max(1, size / 3));
            var chosenProducts = scoredProducts.Take(Math.Max(size - reserved, 0)).Select(row => new Candidate(row.Id, row.Label)).ToArray();
            return new Shortlist(chosenProducts, categoryPick.Take(size - chosenProducts.Length).ToArray());
        }

        private string PathOf(MerchandiseCategory category)
        {
            var names = new List<string> { category.Name };
            var current = category;
            while (current.ParentId is { } id && categoryById.TryGetValue(id, out var parent) && names.Count < 4)
            {
                names.Add(parent.Name);
                current = parent;
            }
            names.Reverse();
            return Clean(string.Join(" > ", names), 80)!;
        }

        private int Depth(MerchandiseCategory category)
        {
            var depth = 0;
            var current = category;
            while (current.ParentId is { } id && categoryById.TryGetValue(id, out var parent) && depth < 8)
            {
                depth++;
                current = parent;
            }
            return depth;
        }

        private static string[][] Terms(string name, IEnumerable<string> synonyms)
            => synonyms.Prepend(name).Select(Tokens).Where(tokens => tokens.Length > 0).ToArray();

        /// <summary>Exact token match scores 2, prefix match (abbreviations such as POM/PEL) 1; a fully matched term adds 3.</summary>
        private static int Score(string[] tokens, string[][] terms)
        {
            var best = 0;
            foreach (var term in terms)
            {
                var score = 0;
                var matched = 0;
                foreach (var word in term)
                {
                    var hit = tokens.Contains(word) ? 2
                        : tokens.Any(token => word.StartsWith(token, StringComparison.Ordinal) ||
                                              token.StartsWith(word, StringComparison.Ordinal)) ? 1 : 0;
                    score += hit;
                    if (hit > 0) matched++;
                }
                if (matched == term.Length) score += 3;
                best = Math.Max(best, score);
            }
            return best;
        }

        internal static string[] Tokens(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var character in value.Normalize(NormalizationForm.FormD))
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
                builder.Append(char.IsLetter(character) ? char.ToUpperInvariant(character) : ' ');
            }
            return builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(token => token.Length >= 3).Distinct().ToArray();
        }
    }
}
