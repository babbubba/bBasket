using bBasket.Api.Security;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Catalog;

/// <summary>
/// Receipt aliases. Global aliases are curator-written (one transaction through <see cref="CatalogWriter"/>); a Verified
/// alias cannot overlap another Verified alias of the same scope and text with a different target (exclusion
/// constraint, reported as 409 <c>alias_collision</c>). Private overrides belong to the caller's workspace only.
/// Resolution is a read-only preview of <see cref="AliasResolver"/>.
/// </summary>
internal sealed class AliasCatalog(BasketDbContext db, CatalogWriter writer, RequestActor actor, AliasResolver resolver)
{
    private const int MaxResolveLines = 100;

    // ---- Global aliases --------------------------------------------------------------------------------------

    public async Task<AliasView[]> ListAliasesAsync(Guid? chainId, Guid? storeId, string? query, bool includeProposed,
        int? limit, CancellationToken ct)
    {
        if (chainId is not { } chain) throw new CatalogApiException(422, "chain_required");
        if (includeProposed && !actor.HasCapability(AccountCapability.CatalogCurator)) throw new CatalogApiException(403, "forbidden");
        var rows = db.GlobalReceiptAliases.AsNoTracking().Where(row => row.ChainId == chain &&
            (row.Status == CatalogStatus.Verified || (includeProposed && row.Status == CatalogStatus.Proposed)));
        if (storeId is { } store) rows = rows.Where(row => row.StoreId == null || row.StoreId == store);
        if (AliasNormalizer.Normalize(query is { Length: > 400 } ? throw new CatalogApiException(422, "invalid_catalog_text") : query) is { Length: > 0 } text)
        {
            var pattern = RetailerText.LikePattern(text);
            rows = rows.Where(row => EF.Functions.ILike(row.NormalizedText, pattern, "\\"));
        }

        var found = await rows.OrderBy(row => row.NormalizedText).ThenBy(row => row.ValidFrom).ThenBy(row => row.Id).Take(Limit(limit)).ToArrayAsync(ct);
        var redirects = await CatalogRedirects.LoadAsync(db, ct);
        return found.Select(row => new AliasView(row.Id, row.ChainId, row.StoreId, row.PrintedCode, row.RawExample, row.NormalizedText,
            row.NormalizerVersion, redirects.Terminal(row.ProductId), redirects.MapFormat(row.ProductId, row.FormatId), row.Status.ToString(),
            row.ValidFrom, row.ValidTo, row.Version)).ToArray();
    }

    public async Task<AliasView> CreateAliasAsync(AliasInput input, CancellationToken ct)
    {
        var from = input.ValidFrom ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (input.ValidTo is { } to && to <= from) throw new CatalogApiException(422, "invalid_validity");
        var example = RetailerText.Required(input.RawExample, 160);
        var normalized = AliasNormalizer.Normalize(example);
        if (AliasNormalizer.IsGeneric(normalized)) throw new CatalogApiException(422, "generic_alias_text");
        var alias = new GlobalReceiptAlias
        {
            Id = Guid.NewGuid(), ChainId = input.ChainId, StoreId = input.StoreId, PrintedCode = Code(input.PrintedCode),
            RawExample = example, NormalizedText = normalized, NormalizerVersion = AliasNormalizer.Version,
            ProductId = input.ProductId, FormatId = input.FormatId, Status = CatalogText.CreateStatus(input.Status),
            ValidFrom = from, ValidTo = input.ValidTo
        };
        try
        {
            await writer.WriteAsync(async () =>
            {
                if (!await db.RetailChains.AnyAsync(chain => chain.Id == input.ChainId && chain.Status == CatalogStatus.Verified, ct))
                    throw new CatalogApiException(422, "unknown_retail_chain");
                if (input.StoreId is { } storeId && !await db.VerifiedStores().AnyAsync(store => store.Id == storeId && store.ChainId == input.ChainId, ct))
                    throw new CatalogApiException(422, "store_chain_mismatch");
                await RequireTargetAsync(input.ProductId, input.FormatId, alias.Status == CatalogStatus.Verified, normalized, ct);
                db.GlobalReceiptAliases.Add(alias);
            }, ct);
        }
        catch (CatalogApiException exception) when (exception.Code == "catalog_conflict")
        {
            throw new CatalogApiException(409, "alias_collision");
        }

        return new AliasView(alias.Id, alias.ChainId, alias.StoreId, alias.PrintedCode, alias.RawExample, alias.NormalizedText,
            alias.NormalizerVersion, alias.ProductId, alias.FormatId, alias.Status.ToString(), alias.ValidFrom, alias.ValidTo,
            alias.Version);
    }

    // ---- Private overrides (the caller's workspace only) ------------------------------------------------------

    public async Task<AliasOverrideView[]> ListOverridesAsync(Guid? chainId, bool includeRetired, int? limit, CancellationToken ct)
    {
        var rows = db.PrivateAliasOverrides.AsNoTracking().Where(row => row.WorkspaceId == Workspace);
        if (!includeRetired) rows = rows.Where(row => row.Status == PrivateAliasStatus.Active);
        if (chainId is { } chain) rows = rows.Where(row => row.ChainId == chain);
        return await rows.OrderBy(row => row.NormalizedText).ThenBy(row => row.ValidFrom).ThenBy(row => row.Id).Take(Limit(limit))
            .Select(row => new AliasOverrideView(row.Id, row.ChainId, row.StoreId, row.PrintedCode, row.NormalizedText,
                row.NormalizerVersion, row.ProductId, row.FormatId, row.Status.ToString(), row.ValidFrom, row.ValidTo))
            .ToArrayAsync(ct);
    }

    public async Task<AliasOverrideView> CreateOverrideAsync(AliasOverrideInput input, CancellationToken ct)
    {
        var from = input.ValidFrom ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (input.ValidTo is { } to && to <= from) throw new CatalogApiException(422, "invalid_validity");
        var text = RetailerText.Required(input.RawText, 400);
        var normalized = AliasNormalizer.Normalize(text);
        if (AliasNormalizer.IsGeneric(normalized)) throw new CatalogApiException(422, "generic_alias_text");
        var row = new PrivateAliasOverride
        {
            Id = Guid.NewGuid(), WorkspaceId = Workspace, ChainId = input.ChainId, StoreId = input.StoreId,
            PrintedCode = Code(input.PrintedCode), NormalizedText = normalized, NormalizerVersion = AliasNormalizer.Version,
            ProductId = input.ProductId, FormatId = input.FormatId, Status = PrivateAliasStatus.Active, ValidFrom = from,
            ValidTo = input.ValidTo, CreatedAt = DateTimeOffset.UtcNow
        };
        await WriteOverrideAsync(async () =>
        {
            if (!await db.RetailChains.AnyAsync(chain => chain.Id == input.ChainId && chain.Status == CatalogStatus.Verified, ct))
                throw new CatalogApiException(422, "unknown_retail_chain");
            if (input.StoreId is { } storeId && !await db.VerifiedStores().AnyAsync(store => store.Id == storeId && store.ChainId == input.ChainId, ct))
                throw new CatalogApiException(422, "store_chain_mismatch");
            await RequireTargetAsync(input.ProductId, input.FormatId, true, normalized, ct);
            db.PrivateAliasOverrides.Add(row);
        }, ct);
        return ToView(row);
    }

    /// <summary>Retires an override of this workspace. Idempotent; another workspace's override is simply not found.</summary>
    public async Task<AliasOverrideView> RetireOverrideAsync(Guid id, CancellationToken ct)
    {
        PrivateAliasOverride? row = null;
        await WriteOverrideAsync(async () =>
        {
            row = await db.PrivateAliasOverrides.SingleOrDefaultAsync(item => item.Id == id && item.WorkspaceId == Workspace, ct)
                ?? throw new CatalogApiException(404, "not_found");
            if (row.Status == PrivateAliasStatus.Retired) return;
            row.Status = PrivateAliasStatus.Retired;
            row.RetiredAt = DateTimeOffset.UtcNow;
        }, ct);
        return ToView(row!);
    }

    // ---- Resolution preview ----------------------------------------------------------------------------------

    public async Task<AliasResolveView> ResolveAsync(AliasResolveInput input, CancellationToken ct)
    {
        if (input.Lines is not { Length: > 0 and <= MaxResolveLines } lines) throw new CatalogApiException(422, "invalid_lines");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var line in lines)
        {
            if (line.StoreId is not null && line.ChainId is null) throw new CatalogApiException(422, "chain_required");
            if (line.RawText is { Length: > 400 } || line.PrintedCode is { Length: > 96 } || line.Gtin is { Length: > 32 })
                throw new CatalogApiException(422, "invalid_catalog_text");
        }

        var results = await resolver.ResolveManyAsync(lines.Select(line => new AliasLine(Workspace, line.ChainId, line.StoreId,
            line.LocalDate ?? today, line.RawText, line.PrintedCode, line.Gtin)).ToArray(), ct);
        return new AliasResolveView(results.Select((result, index) => new AliasResolutionView(index, result.Kind.ToString(),
            result.ProductId, result.FormatId, result.FormatSource?.ToString(), result.IsClassified, result.NeedsResolver,
            result.NeedsClassifier, result.NeedsReview, result.Reasons.ToArray(), result.Candidates.Select(candidate =>
                new AliasCandidateView(candidate.ProductId, candidate.FormatId, candidate.Score, candidate.Source.ToString())).ToArray(),
            result.NormalizerVersion, result.NormalizedText, result.EvidenceId)).ToArray());
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------

    private Guid Workspace => actor.WorkspaceId!.Value;

    /// <summary>Workspace-scoped write: one transaction that locks the caller's active workspace authorization.</summary>
    private async Task WriteOverrideAsync(Func<Task> work, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await WorkspaceWriteGuard.IsActiveAsync(db, Workspace, actor.UserId, actor.SecurityStamp, ct))
            throw new CatalogApiException(403, "forbidden");
        await work();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException postgres)
        {
            throw postgres.SqlState switch
            {
                PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation
                    => new CatalogApiException(409, "alias_override_conflict"),
                PostgresErrorCodes.ForeignKeyViolation => new CatalogApiException(422, "unknown_catalog_reference"),
                PostgresErrorCodes.CheckViolation or PostgresErrorCodes.IntegrityConstraintViolation
                    => new CatalogApiException(422, "invalid_catalog_record"),
                _ => exception
            };
        }

        await transaction.CommitAsync(ct);
    }

    /// <summary>The product and format must exist, belong together and (when published or reused) be Verified.</summary>
    private async Task RequireTargetAsync(Guid productId, Guid? formatId, bool mustBeVerified, string normalizedText, CancellationToken ct)
    {
        var product = await db.CommercialProducts.AsNoTracking().Where(row => row.Id == productId)
            .Select(row => new { row.Status }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_product");
        if (mustBeVerified && product.Status != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
        if (formatId is not { } id) return;
        var format = await db.ProductFormats.AsNoTracking().Where(row => row.Id == id && row.ProductId == productId)
            .Select(row => new
            {
                row.Status, Pack = new PackShape(row.NetQuantity, row.NetUnit, row.DrainedQuantity, row.DrainedUnit, row.PackCount,
                    row.QuantityPerPiece)
            }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "format_product_mismatch");
        if (mustBeVerified && format.Status != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
        // A text that prints another pack size than the aliased format would teach a contradiction.
        if (PrintedFormatParser.Compare(PrintedFormatParser.Parse(normalizedText), format.Pack) == PrintedFormatMatch.Conflicts)
            throw new CatalogApiException(422, "format_evidence_conflict");
    }

    private static string? Code(string? value) => RetailerText.Optional(value, 96)?.ToUpperInvariant();

    private static int Limit(int? limit) => limit switch
    {
        null => 50,
        >= 1 and <= 100 => limit.Value,
        _ => throw new CatalogApiException(422, "invalid_limit")
    };

    private static AliasOverrideView ToView(PrivateAliasOverride row) => new(row.Id, row.ChainId, row.StoreId, row.PrintedCode,
        row.NormalizedText, row.NormalizerVersion, row.ProductId, row.FormatId, row.Status.ToString(), row.ValidFrom, row.ValidTo);
}
