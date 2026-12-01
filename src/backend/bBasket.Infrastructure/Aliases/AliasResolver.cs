using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Infrastructure.Aliases;

public enum AliasResolutionKind { Gtin, RetailerCode, PrivateOverride, VerifiedAlias, Candidates, Ambiguous, Conflict, Unresolved }

/// <summary>Where a returned format comes from. Mirrors the receipt <c>ValueOrigin</c> values VerifiedAlias and Printed.</summary>
public enum AliasFormatSource { VerifiedAlias, VerifiedIdentifier, PrivateOverride, Printed }

public enum AliasCandidateSource { Identifier, PrivateOverride, Alias, ProductName }

/// <summary>Stable reason codes attached to a resolution. Downstream stages branch on these, never on prose.</summary>
public static class AliasReasons
{
    public const string FormatEvidenceConflict = "FormatEvidenceConflict";
    public const string FormatNotValid = "FormatNotValid";
    public const string IdentifierConflict = "IdentifierConflict";
    public const string ScopeConflict = "ScopeConflict";
    public const string AliasCollision = "AliasCollision";
    public const string PrivateOverrideConflict = "PrivateOverrideConflict";
    public const string GenericText = "GenericText";
    public const string InvalidGtin = "InvalidGtin";
    public const string NoChain = "NoChain";
    public const string NoText = "NoText";
    public const string ProductNotVerified = "ProductNotVerified";
    public const string PendingProposal = "PendingProposal";
    /// <summary>The matched alias or override pointed to a format that was superseded; the new pack is not known from the line.</summary>
    public const string FormatChanged = "FormatChanged";
    /// <summary>The product was merged into a survivor; the survivor is returned and a format with no equivalent is dropped.</summary>
    public const string ProductMerged = "ProductMerged";
}

/// <summary>One receipt line to resolve. <c>WorkspaceId</c> selects the only private overrides that may be used.</summary>
public sealed record AliasLine(Guid WorkspaceId, Guid? ChainId, Guid? StoreId, DateOnly LocalDate, string? RawText,
    string? PrintedCode, string? Gtin);

/// <summary>A proposal for a later stage; never a match. Score is 1 for deterministic evidence, trigram similarity otherwise.</summary>
public sealed record AliasCandidate(Guid ProductId, Guid? FormatId, double Score, AliasCandidateSource Source);

/// <summary>
/// Deterministic outcome for one line. <c>Gtin</c>, <c>RetailerCode</c>, <c>PrivateOverride</c> and <c>VerifiedAlias</c>
/// are matches (product known, no resolver needed); <c>Candidates</c> and <c>Unresolved</c> go to the ProductResolver;
/// <c>Ambiguous</c> and <c>Conflict</c> never auto-match and need human review. A known product with a null
/// <c>FormatId</c> and a reason such as <c>FormatEvidenceConflict</c> also sets <c>NeedsReview</c>.
/// </summary>
public sealed record AliasResolution(AliasResolutionKind Kind, Guid? ProductId, Guid? FormatId, AliasFormatSource? FormatSource,
    bool IsClassified, bool NeedsResolver, bool NeedsClassifier, bool NeedsReview, IReadOnlyList<string> Reasons,
    IReadOnlyList<AliasCandidate> Candidates, string NormalizerVersion, string NormalizedText, Guid? EvidenceId);

public sealed class AliasResolverOptions
{
    /// <summary>Upper bound of returned candidates (1..50).</summary>
    public int MaxCandidates { get; set; } = 10;

    /// <summary>Minimum trigram similarity of a candidate; values under the pg_trgm default of 0.3 are raised to it.</summary>
    public double SimilarityFloor { get; set; } = 0.35;
}

/// <summary>
/// Deterministic alias resolver (no AI): verified identifiers, then the workspace's own overrides, then verified
/// aliases, each scoped by chain/store and validity at the receipt date; pg_trgm only proposes candidates. Raw text is
/// only read and normalized with <see cref="AliasNormalizer"/>; nothing is written. Call it with a persistence scope
/// bound to <c>line.WorkspaceId</c> (the private override table is filtered by the scope as well).
/// </summary>
public sealed class AliasResolver(BasketDbContext db, IOptions<AliasResolverOptions> options)
{
    private const int MaxRawLength = 1000;

    public async Task<AliasResolution[]> ResolveManyAsync(IReadOnlyList<AliasLine> lines, CancellationToken ct)
    {
        var results = new AliasResolution[lines.Count];
        var redirects = await CatalogRedirects.LoadAsync(db, ct);
        for (var index = 0; index < lines.Count; index++) results[index] = await ResolveAsync(lines[index], redirects, ct);
        return results;
    }

    public async Task<AliasResolution> ResolveAsync(AliasLine line, CancellationToken ct)
        => await ResolveAsync(line, await CatalogRedirects.LoadAsync(db, ct), ct);

    private async Task<AliasResolution> ResolveAsync(AliasLine line, CatalogRedirects redirects, CancellationToken ct)
    {
        var raw = line.RawText is { Length: > MaxRawLength } ? line.RawText[..MaxRawLength] : line.RawText;
        var text = AliasNormalizer.Normalize(raw);
        var (signals, stripped) = PrintedFormatParser.Extract(text);
        var generic = text.Length == 0 || AliasNormalizer.IsGeneric(text);
        var reasons = new List<string>();
        if (text.Length == 0) reasons.Add(AliasReasons.NoText);
        else if (generic) reasons.Add(AliasReasons.GenericText);
        var date = line.LocalDate;
        var chain = line.ChainId;
        var code = NormalizeCode(line.PrintedCode);

        // 1. Verified identifiers: GTIN, then the retailer code scoped to chain/store.
        Target? gtinTarget = null, codeTarget = null;
        var gtin = GtinNumber.TryNormalize(line.Gtin);
        if (!string.IsNullOrWhiteSpace(line.Gtin) && gtin is null) reasons.Add(AliasReasons.InvalidGtin);
        if (gtin is not null)
        {
            var rows = await db.ProductIdentifiers.AsNoTracking()
                .Where(row => row.Gtin == gtin && row.Status == CatalogStatus.Verified && row.ValidFrom <= date &&
                              (row.ValidTo == null || date < row.ValidTo))
                .Select(row => new { row.Id, row.ProductId, row.FormatId }).Take(5).ToArrayAsync(ct);
            var picked = Pick(rows.Select(row => Make(redirects, row.ProductId, row.FormatId, row.Id)).ToArray());
            if (picked.Ambiguous)
            {
                return Blocked(AliasResolutionKind.Conflict, text, reasons, AliasReasons.IdentifierConflict,
                    rows.Select(row => Evidence(redirects.Terminal(row.ProductId), row.FormatId, AliasCandidateSource.Identifier)).ToArray());
            }

            gtinTarget = picked.Target;
        }

        if (code is not null && chain is null) reasons.Add(AliasReasons.NoChain);
        if (code is not null && chain is { } codeChain)
        {
            var storeId = line.StoreId;
            var rows = await db.RetailerProductCodes.AsNoTracking()
                .Where(row => row.ChainId == codeChain && row.PrintedCode == code && row.Status == CatalogStatus.Verified &&
                              row.ValidFrom <= date && (row.ValidTo == null || date < row.ValidTo) &&
                              (row.StoreId == null || (storeId != null && row.StoreId == storeId)))
                .Select(row => new { row.Id, row.StoreId, row.ProductId, row.FormatId }).Take(10).ToArrayAsync(ct);
            var levels = Levels(rows.Select(row => (row.StoreId != null, Make(redirects, row.ProductId, row.FormatId, row.Id))).ToArray(),
                storeWins: false);
            if (levels.Conflict is { } conflict)
            {
                return Blocked(AliasResolutionKind.Conflict, text, reasons, conflict == AliasReasons.AliasCollision
                    ? AliasReasons.IdentifierConflict : conflict,
                    rows.Select(row => Evidence(redirects.Terminal(row.ProductId), row.FormatId, AliasCandidateSource.Identifier)).ToArray());
            }

            codeTarget = levels.Target;
        }

        Target? identifier = gtinTarget ?? codeTarget;
        var formatConflict = false;
        if (gtinTarget is not null && codeTarget is not null)
        {
            if (gtinTarget.ProductId != codeTarget.ProductId)
            {
                return Blocked(AliasResolutionKind.Conflict, text, reasons, AliasReasons.IdentifierConflict,
                    [Evidence(gtinTarget.ProductId!.Value, gtinTarget.FormatId, AliasCandidateSource.Identifier),
                        Evidence(codeTarget.ProductId!.Value, codeTarget.FormatId, AliasCandidateSource.Identifier)]);
            }

            formatConflict = gtinTarget.FormatId is not null && codeTarget.FormatId is not null && gtinTarget.FormatId != codeTarget.FormatId;
        }

        // 2. Private override of this workspace, 3. verified alias. Never for generic text and never without a chain.
        Target? overrideTarget = null, aliasTarget = null;
        if (!generic && chain is null) reasons.Add(AliasReasons.NoChain);
        if (!generic && chain is { } scopeChain)
        {
            var keys = stripped.Length > 0 && stripped != text ? new[] { text, stripped } : new[] { text };
            var storeId = line.StoreId;
            var overrides = await db.PrivateAliasOverrides.AsNoTracking()
                .Where(row => row.WorkspaceId == line.WorkspaceId && row.Status == PrivateAliasStatus.Active &&
                              row.ChainId == scopeChain && row.ValidFrom <= date && (row.ValidTo == null || date < row.ValidTo) &&
                              keys.Contains(row.NormalizedText) && (row.StoreId == null || (storeId != null && row.StoreId == storeId)) &&
                              (row.PrintedCode == null || row.PrintedCode == code))
                .Select(row => new { row.Id, row.NormalizedText, row.StoreId, row.ProductId, row.FormatId, row.ProposalId, row.FormatChangedFrom })
                .Take(20).ToArrayAsync(ct);
            var exact = overrides.Where(row => row.NormalizedText == text).ToArray();
            var chosen = exact.Length > 0 ? exact : overrides;
            var levels = Levels(chosen.Select(row => (row.StoreId != null, Make(redirects, row.ProductId, row.FormatId, row.Id, row.FormatChangedFrom != null))).ToArray(),
                storeWins: true);
            if (levels.Conflict is { } overrideConflict)
            {
                return Blocked(AliasResolutionKind.Ambiguous, text, reasons, overrideConflict,
                    chosen.Where(row => row.ProductId is not null)
                        .Select(row => Evidence(redirects.Terminal(row.ProductId!.Value), row.FormatId, AliasCandidateSource.PrivateOverride)).ToArray());
            }

            overrideTarget = levels.Target;

            var aliases = await db.GlobalReceiptAliases.AsNoTracking()
                .Where(row => row.ChainId == scopeChain && row.Status == CatalogStatus.Verified && row.ValidFrom <= date &&
                              (row.ValidTo == null || date < row.ValidTo) && keys.Contains(row.NormalizedText) &&
                              (row.StoreId == null || (storeId != null && row.StoreId == storeId)) &&
                              (row.PrintedCode == null || row.PrintedCode == code))
                .Select(row => new { row.Id, row.NormalizedText, row.StoreId, row.ProductId, row.FormatId, row.FormatChangedFrom }).Take(20).ToArrayAsync(ct);
            var exactAliases = aliases.Where(row => row.NormalizedText == text).ToArray();
            var chosenAliases = exactAliases.Length > 0 ? exactAliases : aliases;
            var aliasLevels = Levels(chosenAliases.Select(row => (row.StoreId != null,
                Make(redirects, row.ProductId, row.FormatId, row.Id, row.FormatChangedFrom != null))).ToArray(), storeWins: false);
            if (aliasLevels.Conflict is { } aliasConflict && overrideTarget is null)
            {
                return Blocked(aliasConflict == AliasReasons.AliasCollision ? AliasResolutionKind.Ambiguous : AliasResolutionKind.Conflict,
                    text, reasons, aliasConflict,
                    chosenAliases.Select(row => Evidence(redirects.Terminal(row.ProductId), row.FormatId, AliasCandidateSource.Alias)).ToArray());
            }

            aliasTarget = aliasLevels.Conflict is null ? aliasLevels.Target : null;
        }

        // The identifier is verified evidence: a private override or alias that disagrees with it stops the auto-match.
        if (identifier is not null)
        {
            if (overrideTarget is { ProductId: { } overrideProduct } && overrideProduct != identifier.ProductId)
            {
                return Blocked(AliasResolutionKind.Conflict, text, reasons, AliasReasons.PrivateOverrideConflict,
                    [Evidence(identifier.ProductId!.Value, identifier.FormatId, AliasCandidateSource.Identifier),
                        Evidence(overrideProduct, overrideTarget.FormatId, AliasCandidateSource.PrivateOverride)]);
            }

            if (overrideTarget is null && aliasTarget is not null && aliasTarget.ProductId != identifier.ProductId)
            {
                return Blocked(AliasResolutionKind.Conflict, text, reasons, AliasReasons.IdentifierConflict,
                    [Evidence(identifier.ProductId!.Value, identifier.FormatId, AliasCandidateSource.Identifier),
                        Evidence(aliasTarget.ProductId!.Value, aliasTarget.FormatId, AliasCandidateSource.Alias)]);
            }
        }

        var primary = identifier ?? overrideTarget ?? aliasTarget;
        if (primary is null) return await UnresolvedAsync(line, text, stripped, reasons, redirects, ct);
        if (primary.ProductId is null)
        {
            // A confirmed private proposal that has no catalog product yet: reused here, never shared.
            reasons.Add(AliasReasons.PendingProposal);
            return new AliasResolution(AliasResolutionKind.PrivateOverride, null, null, null, false, false, false, false, reasons, [],
                AliasNormalizer.Version, text, primary.EvidenceId);
        }

        var productId = primary.ProductId.Value;
        var kind = gtinTarget is not null ? AliasResolutionKind.Gtin : codeTarget is not null ? AliasResolutionKind.RetailerCode
            : overrideTarget is not null ? AliasResolutionKind.PrivateOverride : AliasResolutionKind.VerifiedAlias;
        var product = await db.CommercialProducts.AsNoTracking().Where(row => row.Id == productId)
            .Select(row => new { row.Status, row.MerchandiseProductId }).SingleOrDefaultAsync(ct);
        if (product is not { Status: CatalogStatus.Verified })
        {
            reasons.Add(AliasReasons.ProductNotVerified);
            return await UnresolvedAsync(line, text, stripped, reasons, redirects, ct);
        }

        // Formats: identifiers and the strongest of override/alias; any disagreement leaves the format null.
        var proposals = new List<(Guid Format, AliasFormatSource Source)>();
        if (gtinTarget is { FormatId: { } gtinFormat } && gtinTarget.ProductId == productId) proposals.Add((gtinFormat, AliasFormatSource.VerifiedIdentifier));
        if (codeTarget is { FormatId: { } codeFormat } && codeTarget.ProductId == productId) proposals.Add((codeFormat, AliasFormatSource.VerifiedIdentifier));
        if (overrideTarget is not null)
        {
            if (overrideTarget is { FormatId: { } overrideFormat } && overrideTarget.ProductId == productId)
                proposals.Add((overrideFormat, AliasFormatSource.PrivateOverride));
        }
        else if (aliasTarget is { FormatId: { } aliasFormat } && aliasTarget.ProductId == productId)
        {
            proposals.Add((aliasFormat, AliasFormatSource.VerifiedAlias));
        }

        Guid? formatId = null;
        AliasFormatSource? formatSource = null;
        if (formatConflict || proposals.Select(row => row.Format).Distinct().Count() > 1)
        {
            reasons.Add(AliasReasons.FormatEvidenceConflict);
        }
        else if (proposals.Count > 0)
        {
            var (candidateFormat, source) = proposals[0];
            var format = await db.ProductFormats.AsNoTracking().Where(row => row.Id == candidateFormat && row.ProductId == productId)
                .Select(row => new
                {
                    row.Status, row.ValidFrom, row.ValidTo, Pack = new PackShape(row.NetQuantity, row.NetUnit, row.DrainedQuantity,
                        row.DrainedUnit, row.PackCount, row.QuantityPerPiece)
                }).SingleOrDefaultAsync(ct);
            if (format is null || format.Status != CatalogStatus.Verified || format.ValidFrom > date || (format.ValidTo is { } to && date >= to))
            {
                reasons.Add(AliasReasons.FormatNotValid);
            }
            else if (PrintedFormatParser.Compare(signals, format.Pack) == PrintedFormatMatch.Conflicts)
            {
                reasons.Add(AliasReasons.FormatEvidenceConflict);
            }
            else
            {
                formatId = candidateFormat;
                formatSource = source;
            }
        }
        else if (signals.Length > 0)
        {
            // No verified format came with the identity: an explicit printed quantity may select one unique verified format.
            var formats = await db.ProductFormats.AsNoTracking()
                .Where(row => row.ProductId == productId && row.Status == CatalogStatus.Verified && row.ValidFrom <= date &&
                              (row.ValidTo == null || date < row.ValidTo))
                .Select(row => new
                {
                    row.Id, Pack = new PackShape(row.NetQuantity, row.NetUnit, row.DrainedQuantity, row.DrainedUnit, row.PackCount,
                        row.QuantityPerPiece)
                }).Take(50).ToArrayAsync(ct);
            var matching = formats.Where(row => PrintedFormatParser.Compare(signals, row.Pack) == PrintedFormatMatch.Matches).ToArray();
            if (matching.Length == 1)
            {
                formatId = matching[0].Id;
                formatSource = AliasFormatSource.Printed;
            }
        }

        var classified = product.MerchandiseProductId is not null;
        var review = reasons.Contains(AliasReasons.FormatEvidenceConflict) || reasons.Contains(AliasReasons.FormatNotValid);
        if (primary.Merged)
        {
            reasons.Add(AliasReasons.ProductMerged);
            if (primary.FormatLost && formatId is null) review = true;
        }

        // An alias or override that stood for a superseded pack keeps the product but cannot tell the new pack.
        if (formatId is null && (overrideTarget ?? aliasTarget) is { FormatChanged: true })
        {
            reasons.Add(AliasReasons.FormatChanged);
            review = true;
        }

        return new AliasResolution(kind, productId, formatId, formatSource, classified, false, !classified, review, reasons, [],
            AliasNormalizer.Version, text, primary.EvidenceId);
    }

    private async Task<AliasResolution> UnresolvedAsync(AliasLine line, string text, string stripped, List<string> reasons,
        CatalogRedirects redirects, CancellationToken ct)
    {
        var candidates = await CandidatesAsync(line, text, stripped, redirects, ct);
        return new AliasResolution(candidates.Length > 0 ? AliasResolutionKind.Candidates : AliasResolutionKind.Unresolved, null, null,
            null, false, true, false, false, reasons, candidates, AliasNormalizer.Version, text, null);
    }

    /// <summary>Fuzzy proposals by pg_trgm, filtered by chain/store, status and validity. They are never a match.</summary>
    private async Task<AliasCandidate[]> CandidatesAsync(AliasLine line, string text, string stripped, CatalogRedirects redirects,
        CancellationToken ct)
    {
        if (text.Length == 0) return [];
        var limit = Math.Clamp(options.Value.MaxCandidates, 1, 50);
        var floor = Math.Max(options.Value.SimilarityFloor, 0.3);
        var date = line.LocalDate;
        var storeId = line.StoreId;
        var found = new List<AliasCandidate>();
        if (line.ChainId is { } chain)
        {
            var aliasRows = await db.GlobalReceiptAliases.AsNoTracking()
                .Where(row => row.ChainId == chain && row.Status == CatalogStatus.Verified && row.ValidFrom <= date &&
                              (row.ValidTo == null || date < row.ValidTo) &&
                              (row.StoreId == null || (storeId != null && row.StoreId == storeId)) &&
                              EF.Functions.TrigramsAreSimilar(row.NormalizedText, text) &&
                              db.CommercialProducts.Any(product => product.Id == row.ProductId &&
                                  (product.Status == CatalogStatus.Verified || (product.Status == CatalogStatus.Deprecated && product.RedirectId != null))))
                .Select(row => new { row.ProductId, row.FormatId, Score = (double)EF.Functions.TrigramsSimilarity(row.NormalizedText, text) })
                .Where(row => row.Score >= floor).OrderByDescending(row => row.Score).ThenBy(row => row.ProductId).Take(limit)
                .ToArrayAsync(ct);
            var terminals = aliasRows.Select(row => redirects.Terminal(row.ProductId)).Distinct().ToArray();
            var survivors = (await db.CommercialProducts.AsNoTracking().Where(row => row.Status == CatalogStatus.Verified && terminals.Contains(row.Id))
                .Select(row => row.Id).ToArrayAsync(ct)).ToHashSet();
            found.AddRange(aliasRows.Select(row => new AliasCandidate(redirects.Terminal(row.ProductId),
                    redirects.MapFormat(row.ProductId, row.FormatId), row.Score, AliasCandidateSource.Alias))
                .Where(row => survivors.Contains(row.ProductId)));
        }

        var name = stripped.Length > 0 ? stripped : text;
        var productRows = await db.CommercialProducts.AsNoTracking()
            .Where(row => row.Status == CatalogStatus.Verified && EF.Functions.TrigramsAreSimilar(row.NormalizedName, name))
            .Select(row => new { row.Id, Score = (double)EF.Functions.TrigramsSimilarity(row.NormalizedName, name) })
            .Where(row => row.Score >= floor).OrderByDescending(row => row.Score).ThenBy(row => row.Id).Take(limit)
            .ToArrayAsync(ct);
        found.AddRange(productRows.Select(row => new AliasCandidate(row.Id, null, row.Score, AliasCandidateSource.ProductName)));

        return found.GroupBy(row => (row.ProductId, row.FormatId)).Select(group => group.OrderByDescending(row => row.Score).First())
            .OrderByDescending(row => row.Score).ThenBy(row => row.ProductId).Take(limit).ToArray();
    }

    private static AliasResolution Blocked(AliasResolutionKind kind, string text, List<string> reasons, string reason,
        AliasCandidate[] candidates)
    {
        reasons.Add(reason);
        return new AliasResolution(kind, null, null, null, false, false, false, true, reasons,
            candidates.DistinctBy(row => (row.ProductId, row.FormatId, row.Source)).Take(10).ToArray(), AliasNormalizer.Version, text, null);
    }

    private static AliasCandidate Evidence(Guid productId, Guid? formatId, AliasCandidateSource source) => new(productId, formatId, 1d, source);

    private static string? NormalizeCode(string? value)
    {
        var code = value?.Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(code) || code.Length > 96 ? null : code;
    }

    /// <summary>One target of a deterministic lookup; <c>ProductId</c> is null only for a private pending proposal.</summary>
    private sealed record Target(Guid? ProductId, Guid? FormatId, Guid EvidenceId, bool FormatChanged = false, bool Merged = false,
        bool FormatLost = false);

    /// <summary>A target whose product is followed to the merge survivor (and whose format is mapped or dropped).</summary>
    private static Target Make(CatalogRedirects redirects, Guid? productId, Guid? formatId, Guid evidenceId, bool formatChanged = false)
    {
        if (productId is not { } product || !redirects.IsMerged(product)) return new Target(productId, formatId, evidenceId, formatChanged);
        var mapped = redirects.MapFormat(product, formatId);
        return new Target(redirects.Terminal(product), mapped, evidenceId, formatChanged, Merged: true, FormatLost: formatId is not null && mapped is null);
    }

    private readonly record struct Picked(Target? Target, bool Ambiguous);

    private readonly record struct LevelResult(Target? Target, string? Conflict);

    private static Picked Pick(Target[] targets)
    {
        var distinct = targets.DistinctBy(row => (row.ProductId, row.FormatId)).ToArray();
        return distinct.Length switch { 0 => new Picked(null, false), 1 => new Picked(distinct[0], false), _ => new Picked(null, true) };
    }

    /// <summary>
    /// Store-specific mappings come before chain-wide ones. Concurrent targets inside one level are a collision; two
    /// levels that disagree are a scope conflict, unless <paramref name="storeWins"/> (private overrides).
    /// </summary>
    private static LevelResult Levels((bool StoreLevel, Target Target)[] rows, bool storeWins)
    {
        var store = Pick(rows.Where(row => row.StoreLevel).Select(row => row.Target).ToArray());
        var chain = Pick(rows.Where(row => !row.StoreLevel).Select(row => row.Target).ToArray());
        if (store.Ambiguous || chain.Ambiguous) return new LevelResult(null, AliasReasons.AliasCollision);
        if (store.Target is not null && chain.Target is not null && !storeWins &&
            (store.Target.ProductId != chain.Target.ProductId || store.Target.FormatId != chain.Target.FormatId))
        {
            return new LevelResult(null, AliasReasons.ScopeConflict);
        }

        return new LevelResult(store.Target ?? chain.Target, null);
    }
}
