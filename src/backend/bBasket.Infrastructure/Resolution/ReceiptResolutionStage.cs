using System.Text.Json;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Classification;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// Extraction stage followed by the routing step, in one job. The extraction review row is the first checkpoint (a retry or
/// recovery after it never extracts again); the routing step has its own checkpoint inside that row and is committed together
/// with the job state, so every result is bound to the draft version the job started from.
/// </summary>
internal sealed class ReceiptPipelineStage(BasketDbContext db, WorkspaceScope scope, ReceiptExtractorStage extraction,
    ReceiptResolutionStage resolution, ProcessingJobStore jobs) : IReceiptProcessingStage
{
    public async Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken cancellationToken)
    {
        scope.Bind(execution.WorkspaceId);
        // A resolution-only job (X3 recompute) never extracts or transcribes: the extraction of the draft is already there.
        if (execution.Kind == ProcessingJobKind.Extraction &&
            !await db.ReceiptDraftExtractions.AsNoTracking().AnyAsync(row => row.JobId == execution.JobId, cancellationToken))
        {
            var result = await extraction.ExecuteAsync(execution, cancellationToken);
            // Failures keep the established path: the job commit applies whatever was observed and ends the job.
            if (result.Outcome != ProcessingOutcome.Succeeded || result.Extraction is not { } output) return result;
            if (!await jobs.ApplyExtractionAsync(execution, output, cancellationToken))
                return new ProcessingResult(ProcessingOutcome.Failed);
        }
        return await resolution.ExecuteAsync(execution, cancellationToken);
    }
}

/// <summary>
/// Deterministic routing of the extracted draft (docs/spec/05 "Routing obbligatorio", M3): store from the printed merchant,
/// exact identifier/alias lookup for every economic line, ProductResolver only for lines the lookup left open (never when a
/// review is already needed), MerchandiseClassifier only for known unclassified products or new proposals. Verified lookups are
/// applied by the job commit; specialist output is a suggestion. Budget and timeouts end in a partial outcome, never in a failure.
/// </summary>
internal sealed class ReceiptResolutionStage(BasketDbContext db, WorkspaceScope scope, StoreResolver stores, AliasResolver aliases,
    IProductResolver products, IMerchandiseClassifier classifier, ProcessingJobStore jobs, TimeProvider clock,
    ILogger<ReceiptResolutionStage> logger, IConfiguration? configuration = null) : IReceiptProcessingStage
{
    /// <summary>Lines per ProductResolver call (<see cref="ProductResolverOptions.BatchSize"/>, default 10): the same size the resolver chunks by.</summary>
    private readonly int resolverBatchSize = ProductResolverOptions.From(configuration).BatchSize;
    /// <summary>Items per MerchandiseClassifier call.</summary>
    internal const int BatchSize = MerchandiseClassifier.MaxBatch;

    public async Task<ProcessingResult> ExecuteAsync(ProcessingExecution execution, CancellationToken ct)
    {
        scope.Bind(execution.WorkspaceId);
        var draft = await db.ReceiptDrafts.AsNoTracking().SingleAsync(item => item.Id == execution.DraftId, ct);
        // An extraction job owns its review row; a resolution-only job (X3 recompute) works on the draft's current one.
        var recompute = execution.Kind == ProcessingJobKind.Resolution;
        var stored = recompute
            ? await db.ReceiptDraftExtractions.AsNoTracking().Where(item => item.DraftId == draft.Id)
                .OrderByDescending(item => item.AppliedDraftVersion).FirstAsync(ct)
            : await db.ReceiptDraftExtractions.AsNoTracking().SingleAsync(item => item.JobId == execution.JobId, ct);
        var details = JsonSerializer.Deserialize<ReceiptReviewDetails>(stored.ReviewJson, JsonSerializerOptions.Web)
                      ?? throw new InvalidOperationException("Invalid stored extraction review.");
        // A checkpoint is reusable only for the draft version the job is bound to.
        var prior = details.Resolution is { Status: ResolutionStatus.InProgress } checkpointed &&
                    checkpointed.InputDraftVersion == draft.Version ? checkpointed : null;
        var lines = await db.ReceiptLineVersions.AsNoTracking().Where(item => item.DraftId == draft.Id)
            .OrderBy(item => item.Sequence).ToArrayAsync(ct);
        var work = lines.Where(line => line.Kind is ReceiptLineKind.Product or ReceiptLineKind.Return or ReceiptLineKind.Unknown)
            .Select(line => new Work(line, ReceiptLineText.Hash(line), ReceiptLineText.IdentityText(line), ReceiptLineText.Resolution(line))).ToList();
        var priorByLine = prior?.Lines.ToDictionary(item => item.LineIdentityId) ?? [];
        foreach (var item in work)
            if (priorByLine.TryGetValue(item.Line.LineIdentityId, out var carried) && ReceiptLineText.Matches(carried, item.Line)) item.Restore(carried);

        var reasons = new SortedSet<string>(prior?.Reasons ?? [], StringComparer.Ordinal);
        if (recompute && prior is null) await CarryOverAsync(execution, details.Resolution, work, reasons, ct);
        var used0 = (await ReadBudgetAsync(execution, ct)).Used;
        ReceiptStoreResolution store;
        try
        {
            store = await stores.ResolveAsync(draft, details.MerchantStoreCode, ct);
            await ResolveAliasesAsync(execution, draft, store, work, reasons, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Routing lookups unavailable ({ErrorType}).", exception.GetType().Name);
            store = new ReceiptStoreResolution("Unresolved", null, null, [], [ResolutionReasons.ResolutionUnavailable]);
            foreach (var item in work) item.Unavailable();
            reasons.Add(ResolutionReasons.ResolutionUnavailable);
        }

        var calls = new CallCounter(prior?.Calls);
        calls.Matched = work.Count(item => item.Applied);
        calls.KnownClassifiedSkipped = work.Count(item => item.Applied && item.Alias!.IsClassified);

        // Alias hits that still lack a merchandise product are classified; reserve their calls before the resolver spends them.
        var classifyKnown = work.Count(item => item.Applied && item.Alias!.NeedsClassifier && item.ClassifierState is null);
        await RunResolverAsync(execution, draft, work, reasons, calls, Batches(classifyKnown), ct);
        if (work.Any(item => item.ResolverState is not null) && calls.ResolverRan)
        {
            var checkpoint = Build(ResolutionStatus.InProgress, draft, store, work, reasons, calls, await ReadBudgetAsync(execution, ct));
            if (!await jobs.SaveResolutionCheckpointAsync(execution, checkpoint, ct)) return new ProcessingResult(ProcessingOutcome.Failed);
        }
        await RunClassifierAsync(execution, work, reasons, calls, ct);

        var budget = await ReadBudgetAsync(execution, ct);
        var partial = reasons.Count > 0;
        var final = Build(partial ? ResolutionStatus.Partial : ResolutionStatus.Complete, draft, store, work, reasons, calls, budget);
        // Counts only: receipt text, names and model output are private.
        logger.LogInformation(
            "Receipt resolution {Status}: {Lines} lines, {Matched} matched, {Skipped} known classified skipped, resolver {ResolverLines} lines/{ResolverCalls} calls, classifier {ClassifierItems} items/{ClassifierCalls} calls, budget {Used}/{Budget} (started at {Used0}).",
            final.Status, work.Count, calls.Matched, calls.KnownClassifiedSkipped, calls.ResolverLines, calls.ResolverCalls,
            calls.ClassifierItems, calls.ClassifierCalls, budget.Used, budget.Budget, used0);
        return new ProcessingResult(ProcessingOutcome.Succeeded, Resolution: final);
    }

    /// <summary>
    /// A recomputation limited to some lines keeps the previous outcome of the others (never a second specialist call for them).
    /// Without a request every line is computed again. A previous outcome is reused only while it still describes the line.
    /// </summary>
    private async Task CarryOverAsync(ProcessingExecution execution, ReceiptResolutionReview? previous, List<Work> work,
        SortedSet<string> reasons, CancellationToken ct)
    {
        var request = await db.ProcessingJobs.AsNoTracking().Where(item => item.Id == execution.JobId)
            .Select(item => item.RequestJson).SingleAsync(ct);
        var targets = request is null ? null : JsonSerializer.Deserialize<RecomputeRequest>(request, JsonSerializerOptions.Web)?.LineIdentityIds;
        if (previous is null || targets is not { Count: > 0 }) return;
        var wanted = targets.ToHashSet();
        var byLine = previous.Lines.ToDictionary(item => item.LineIdentityId);
        foreach (var item in work)
        {
            if (wanted.Contains(item.Line.LineIdentityId) || !byLine.TryGetValue(item.Line.LineIdentityId, out var saved) ||
                !ReceiptLineText.Matches(saved, item.Line)) continue;
            item.Restore(saved);
            foreach (var reason in saved.Reasons.Where(code => code is ResolutionReasons.BudgetExhausted or ResolutionReasons.Timeout or
                         ResolutionReasons.ResolverFailed or ResolutionReasons.ClassifierFailed)) reasons.Add(reason);
        }
    }

    /// <summary>Payload of a resolution-only job: the line identities to recompute (null or empty: every line).</summary>
    internal sealed record RecomputeRequest(IReadOnlyList<Guid>? LineIdentityIds);

    private async Task ResolveAliasesAsync(ProcessingExecution execution, ReceiptDraft draft, ReceiptStoreResolution store,
        List<Work> work, SortedSet<string> reasons, CancellationToken ct)
    {
        if (draft.PurchaseDate is not { } date)
        {
            // Alias validity is dated: a missing receipt date is never replaced by a guess.
            foreach (var item in work) item.MissingDate();
            if (work.Count > 0) reasons.Add(ResolutionReasons.MissingPurchaseDate);
            return;
        }
        var storeId = store.Kind is "Matched" or "Preserved" ? store.StoreId : null;
        foreach (var item in work)
        {
            item.Date = date;
            // Cleaned identity text first; the legacy text (alias written before line-text-v2) only when it differs and the first found nothing.
            item.Alias = await aliases.ResolveAsync(new AliasLine(execution.WorkspaceId, store.ChainId, storeId, date, item.Text,
                item.Line.PrintedCode, null), ct);
            if (!item.Applied && item.LegacyText is { } legacy && !string.Equals(legacy, item.Text, StringComparison.Ordinal))
            {
                var fallback = await aliases.ResolveAsync(new AliasLine(execution.WorkspaceId, store.ChainId, storeId, date, legacy,
                    item.Line.PrintedCode, null), ct);
                if (fallback is { ProductId: not null } && Work.Matches.Contains(fallback.Kind)) item.Alias = fallback;
            }
        }
    }

    private async Task RunResolverAsync(ProcessingExecution execution, ReceiptDraft draft, List<Work> work, SortedSet<string> reasons,
        CallCounter calls, int reservedForClassifier, CancellationToken ct)
    {
        // Only lines the lookup left open and that need no review first: ambiguity and conflicts are for the owner, not the model.
        var open = work.Where(item => item.Alias is { NeedsResolver: true, NeedsReview: false } && item.ResolverState is null).ToList();
        if (open.Count == 0) return;
        var groups = open.GroupBy(item => item.Alias!.NormalizedText.Length > 0 ? item.Alias.NormalizedText : item.Line.LineIdentityId.ToString())
            .Select(group => group.ToList()).ToList();
        if (clock.GetUtcNow() >= execution.DeadlineAt)
        {
            Stop(open, "Timeout", ResolutionReasons.Timeout, reasons);
            return;
        }
        var allowed = Math.Max(0, (await ReadBudgetAsync(execution, ct)).Remaining - reservedForClassifier) * resolverBatchSize;
        var sent = groups.Take(allowed).ToList();
        foreach (var group in groups.Skip(allowed)) Stop(group, "BudgetExhausted", ResolutionReasons.BudgetExhausted, reasons);
        if (sent.Count == 0) return;

        var before = (await ReadBudgetAsync(execution, ct)).Used;
        var input = sent.Select(group => new UnresolvedLine(group[0].Line.LineIdentityId, group[0].Text ?? "", draft.PurchaseDate!.Value,
            group[0].Alias!)).ToArray();
        IReadOnlyList<ProductResolutionOutcome> outcomes;
        try
        {
            outcomes = await products.ResolveAsync(execution, input, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Product resolver failed unexpectedly ({ErrorType}).", exception.GetType().Name);
            outcomes = input.Select(line => new ProductResolutionOutcome(line.LineId, ProductDecisionKind.Unknown, null, null,
                ProductProvenance.None, true, null, [], "ProviderFailure", null, [], AiFailureCode.ProviderFailure)).ToArray();
        }
        calls.ResolverRan = true;
        calls.ResolverLines += sent.Count;
        calls.ResolverCalls += Math.Max(0, (await ReadBudgetAsync(execution, ct)).Used - before);
        var byLine = outcomes.GroupBy(outcome => outcome.LineId).ToDictionary(group => group.Key, group => group.First());
        foreach (var group in sent)
        {
            if (!byLine.TryGetValue(group[0].Line.LineIdentityId, out var outcome))
            {
                foreach (var item in group) item.ResolverFailed("MissingOutcome", reasons);
                continue;
            }
            foreach (var item in group) item.ApplyResolver(outcome, reasons);
        }
    }

    private async Task RunClassifierAsync(ProcessingExecution execution, List<Work> work, SortedSet<string> reasons,
        CallCounter calls, CancellationToken ct)
    {
        // Known unclassified products and brand new proposals only: a known classified product never reaches the classifier.
        var open = work.Where(item => item.ClassifierState is null &&
            (item.Applied && item.Alias!.NeedsClassifier || item.Proposal is not null)).ToList();
        if (open.Count == 0) return;
        var groups = open.GroupBy(item => (item.Proposal?.Name ?? item.Text ?? "").Trim().ToLowerInvariant())
            .Select(group => group.ToList()).ToList();
        if (clock.GetUtcNow() >= execution.DeadlineAt)
        {
            foreach (var group in groups) Stop(group, "Timeout", ResolutionReasons.Timeout, reasons, classifier: true);
            return;
        }
        var allowed = (await ReadBudgetAsync(execution, ct)).Remaining * BatchSize;
        var sent = groups.Take(allowed).ToList();
        foreach (var group in groups.Skip(allowed)) Stop(group, "BudgetExhausted", ResolutionReasons.BudgetExhausted, reasons, classifier: true);
        if (sent.Count == 0) return;

        var before = (await ReadBudgetAsync(execution, ct)).Used;
        var input = sent.Select(group => new MerchandiseItem(group[0].Line.LineIdentityId,
            group[0].Proposal?.Name ?? group[0].Text ?? "")).ToArray();
        IReadOnlyList<MerchandiseOutcome> outcomes;
        try
        {
            outcomes = await classifier.ClassifyAsync(execution, input, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Merchandise classifier failed unexpectedly ({ErrorType}).", exception.GetType().Name);
            outcomes = input.Select(item => new MerchandiseOutcome(item.CorrelationId, MerchandiseDecisionKind.Unknown, null, null,
                "ProviderFailure", AiFailureCode.ProviderFailure)).ToArray();
        }
        calls.ClassifierItems += sent.Count;
        calls.ClassifierCalls += Math.Max(0, (await ReadBudgetAsync(execution, ct)).Used - before);
        var byLine = outcomes.GroupBy(outcome => outcome.CorrelationId).ToDictionary(group => group.Key, group => group.First());
        foreach (var group in sent)
        {
            if (!byLine.TryGetValue(group[0].Line.LineIdentityId, out var outcome))
            {
                foreach (var item in group) item.ClassifierFailed("MissingOutcome", reasons);
                continue;
            }
            foreach (var item in group) item.ApplyClassifier(outcome, reasons);
        }
    }

    private static void Stop(List<Work> group, string state, string reason, SortedSet<string> reasons, bool classifier = false)
    {
        reasons.Add(reason);
        foreach (var item in group) item.Stopped(state, reason, classifier);
    }

    private static int Batches(int count) => (count + BatchSize - 1) / BatchSize;

    private async Task<(int Budget, int Used, int Remaining)> ReadBudgetAsync(ProcessingExecution execution, CancellationToken ct)
    {
        var job = await db.ProcessingJobs.AsNoTracking().Where(item => item.Id == execution.JobId)
            .Select(item => new { item.CallBudget, item.CallsUsed }).SingleAsync(ct);
        return (job.CallBudget, job.CallsUsed, Math.Max(0, job.CallBudget - job.CallsUsed));
    }

    private static ReceiptResolutionReview Build(string status, ReceiptDraft draft, ReceiptStoreResolution store, List<Work> work,
        SortedSet<string> reasons, CallCounter calls, (int Budget, int Used, int Remaining) budget)
        => new(status, draft.Version, store, work.Select(item => item.ToResolution()).ToArray(),
            new ReceiptResolutionCalls(calls.Matched, calls.KnownClassifiedSkipped, calls.ResolverLines, calls.ResolverCalls,
                calls.ClassifierItems, calls.ClassifierCalls, budget.Budget, budget.Used), reasons.ToArray());

    private sealed class CallCounter
    {
        public CallCounter(ReceiptResolutionCalls? prior)
        {
            if (prior is null) return;
            ResolverLines = prior.ResolverLines;
            ResolverCalls = prior.ResolverCalls;
            ClassifierItems = prior.ClassifierItems;
            ClassifierCalls = prior.ClassifierCalls;
        }

        public int Matched, KnownClassifiedSkipped, ResolverLines, ResolverCalls, ClassifierItems, ClassifierCalls;
        public bool ResolverRan;
    }

    /// <summary>Mutable routing state of one economic line while the step runs.</summary>
    private sealed class Work(ReceiptLineVersion line, string hash, string? text, string? legacyText)
    {
        internal static readonly HashSet<AliasResolutionKind> Matches =
            [AliasResolutionKind.Gtin, AliasResolutionKind.RetailerCode, AliasResolutionKind.PrivateOverride, AliasResolutionKind.VerifiedAlias];

        private readonly SortedSet<string> reasons = new(StringComparer.Ordinal);

        public ReceiptLineVersion Line { get; } = line;
        public string Hash { get; } = hash;
        /// <summary>Cleaned identity text of the line: what the lookups and the resolver receive.</summary>
        public string? Text { get; } = text;
        /// <summary>Product text of the resolution before line-text-v2; null when it is the same as <see cref="Text"/>.</summary>
        public string? LegacyText { get; } = legacyText;
        public string IdentityHash { get; } = ReceiptLineText.IdentityHash(line);
        public DateOnly? Date { get; set; }
        public AliasResolution? Alias { get; set; }
        public ReceiptProductSuggestion? Suggestion { get; private set; }
        public ReceiptProductProposal? Proposal { get; private set; }
        public ReceiptMerchandiseSuggestion? Merchandise { get; private set; }
        public string? ResolverState { get; private set; }
        public string? ClassifierState { get; private set; }

        /// <summary>A verified exact lookup (identifier, private override or alias) that names a product.</summary>
        public bool Applied => Alias is { ProductId: not null } alias && Matches.Contains(alias.Kind);

        public void Restore(ReceiptLineResolution saved)
        {
            Suggestion = saved.Suggestion;
            Proposal = saved.Proposal;
            Merchandise = saved.Merchandise;
            ResolverState = saved.ResolverState;
            ClassifierState = saved.ClassifierState;
            foreach (var reason in saved.Reasons) reasons.Add(reason);
        }

        public void Unavailable() => reasons.Add(ResolutionReasons.ResolutionUnavailable);
        public void MissingDate() => reasons.Add(ResolutionReasons.MissingPurchaseDate);

        public void Stopped(string state, string reason, bool classifier)
        {
            reasons.Add(reason);
            if (classifier) ClassifierState = state; else ResolverState = state;
        }

        public void ResolverFailed(string code, SortedSet<string> shared)
        {
            ResolverState = $"Failed:{code}";
            reasons.Add(ResolutionReasons.ResolverFailed);
            shared.Add(ResolutionReasons.ResolverFailed);
        }

        public void ClassifierFailed(string code, SortedSet<string> shared)
        {
            ClassifierState = $"Failed:{code}";
            reasons.Add(ResolutionReasons.ClassifierFailed);
            shared.Add(ResolutionReasons.ClassifierFailed);
        }

        public void ApplyResolver(ProductResolutionOutcome outcome, SortedSet<string> shared)
        {
            if (outcome.Failure is { } failure)
            {
                ResolverFailed(failure.ToString(), shared);
                return;
            }
            // An Unknown that the resolver itself rejected keeps its stable code (Unknown:InvalidCandidate, Unknown:MissingDecision, ...).
            ResolverState = outcome.Decision == ProductDecisionKind.Unknown && ProductResolver.RejectionCodes.Contains(outcome.Reason)
                ? $"Unknown:{outcome.Reason}" : outcome.Decision.ToString();
            var reason = outcome.Reason;
            switch (outcome.Decision)
            {
                case ProductDecisionKind.Candidate when outcome.ProductId is { } product:
                    // A model candidate is a suggestion with AI provenance: it never becomes the line identity.
                    Suggestion = new ReceiptProductSuggestion(product, outcome.FormatId, "ProductResolver", null,
                        ResolutionProvenance.AiProposal, reason);
                    break;
                case ProductDecisionKind.NewProposal when outcome.Proposal is { } proposal:
                    Proposal = new ReceiptProductProposal(proposal.Name, proposal.BrandHint, proposal.FormatHint,
                        ResolutionProvenance.AiProposal, reason, proposal.Variant);
                    break;
            }
        }

        public void ApplyClassifier(MerchandiseOutcome outcome, SortedSet<string> shared)
        {
            if (outcome.Failure is { } failure)
            {
                ClassifierFailed(failure.ToString(), shared);
                return;
            }
            ClassifierState = outcome.Decision.ToString();
            if (outcome.Decision == MerchandiseDecisionKind.Existing && outcome.MerchandiseProductId is { } merchandise)
                Merchandise = new ReceiptMerchandiseSuggestion("Existing", merchandise, null, null, ResolutionProvenance.AiProposal, outcome.Reason);
            else if (outcome.Decision == MerchandiseDecisionKind.Propose && outcome.Proposal is { } proposal)
                Merchandise = new ReceiptMerchandiseSuggestion("Propose", null, proposal.ProposedCanonicalName, proposal.CategoryId,
                    ResolutionProvenance.AiProposal, outcome.Reason);
        }

        public ReceiptLineResolution ToResolution()
        {
            var all = new SortedSet<string>(reasons, StringComparer.Ordinal);
            if (Alias is null)
                return new ReceiptLineResolution(Line.LineIdentityId, Hash, nameof(AliasResolutionKind.Unresolved), ResolutionProvenance.None,
                    null, null, null, true, all.ToArray(), [], Suggestion, Proposal, Merchandise, ResolverState, ClassifierState,
                    IdentityHash: IdentityHash);

            foreach (var reason in Alias.Reasons) all.Add(reason);
            var applied = Applied;
            var needsReview = Alias.NeedsReview || !applied || Suggestion is not null || Proposal is not null || ResolverState?.StartsWith("Failed", StringComparison.Ordinal) == true;
            // A known product without a verified format is never a new SKU: keep the product, send the format to review.
            if (applied && Alias.FormatId is null)
            {
                if (!Alias.Reasons.Contains(AliasReasons.FormatEvidenceConflict) && !Alias.Reasons.Contains(AliasReasons.FormatNotValid))
                    all.Add(ResolutionReasons.FormatUnresolved);
                needsReview = true;
            }
            ReceiptProductSuggestion[] candidates = applied ? [] : Alias.Candidates.Select(candidate => new ReceiptProductSuggestion(candidate.ProductId,
                candidate.FormatId, candidate.Source.ToString(), candidate.Score, ResolutionProvenance.Deterministic, null)).ToArray();
            return new ReceiptLineResolution(Line.LineIdentityId, Hash, Alias.Kind.ToString(),
                applied ? ResolutionProvenance.VerifiedAlias : Suggestion is not null || Proposal is not null ? ResolutionProvenance.AiProposal : ResolutionProvenance.None,
                applied ? Alias.ProductId : null, applied ? Alias.FormatId : null, applied ? Alias.FormatSource?.ToString() : null,
                needsReview, all.ToArray(), candidates, Suggestion, Proposal, Merchandise, ResolverState, ClassifierState,
                IdentityHash: IdentityHash);
        }
    }
}
