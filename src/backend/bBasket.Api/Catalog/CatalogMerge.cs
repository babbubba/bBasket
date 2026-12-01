using System.Text.Json.Serialization;
using bBasket.Api.Market;
using bBasket.Api.Security;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProductMergeInput(Guid? IntoProductId, long? ExpectedVersion, long? ExpectedIntoVersion);

internal sealed record ProductMergeView(Guid ProductId, Guid RedirectId, Guid TerminalId, string Status, long Version);

/// <summary>
/// Curator merge of a commercial product X into Y. X becomes Deprecated with <c>redirect_id = Y</c> (a database check keeps
/// redirects on merged products only and never to itself); X's formats, identifiers, codes and aliases are not rewritten,
/// lookups follow the chain to the terminal product. Published history is untouched. Expected versions are the global
/// record versions; a merge is audited and repeating the same merge returns the same result.
/// </summary>
internal sealed class CatalogMerge(BasketDbContext db, CatalogWriter writer, RequestActor actor, PriceProjection prices)
{
    public Task<ProductMergeView> MergeAsync(Guid id, ProductMergeInput input, CancellationToken ct)
    {
        if (input.IntoProductId is not { } into || into == Guid.Empty) throw new CatalogApiException(422, "unknown_product");
        if (into == id) throw new CatalogApiException(422, "merge_into_self");
        if (input.ExpectedVersion is not { } expected || input.ExpectedIntoVersion is not { } expectedInto)
            throw new CatalogApiException(422, "expected_version_required");
        writer.AuditSource = "merge";
        return writer.WriteAsync(async () =>
        {
            await prices.LockCatalogGateAsync(exclusive: true, ct);
            // Both rows are locked in id order so two opposite merges cannot deadlock.
            foreach (var product in new[] { id, into }.Order())
                if (await CatalogRecordSql.LockAsync(db, ProposalTargetType.CommercialProduct, product, exclusive: true, ct) is null)
                    throw product == id ? new CatalogApiException(404, "not_found") : new CatalogApiException(422, "unknown_product");
            var merged = await db.CommercialProducts.SingleAsync(row => row.Id == id, ct);
            var survivor = await db.CommercialProducts.SingleAsync(row => row.Id == into, ct);
            if (merged is { Status: CatalogStatus.Deprecated, RedirectId: { } already } && already == into)
                return new ProductMergeView(id, into, (await CatalogRedirects.LoadAsync(db, ct)).Terminal(id), merged.Status.ToString(),
                    await CatalogRecordSql.VersionAsync(db, ProposalTargetType.CommercialProduct, id, ct));
            if (merged.Status != CatalogStatus.Verified) throw new CatalogApiException(409, "product_not_mergeable");
            if (survivor.Status != CatalogStatus.Verified) throw new CatalogApiException(422, "reference_not_verified");
            if (expected != await CatalogRecordSql.VersionAsync(db, ProposalTargetType.CommercialProduct, id, ct) ||
                expectedInto != await CatalogRecordSql.VersionAsync(db, ProposalTargetType.CommercialProduct, into, ct))
                throw new CatalogApiException(412, "stale_global_version");
            // The survivor is Verified, so it has no redirect and the chain cannot loop back to the merged product.
            merged.Status = CatalogStatus.Deprecated;
            merged.RedirectId = into;
            await CatalogRecordSql.BumpVersionAsync(db, ProposalTargetType.CommercialProduct, id, null, ct);
            CatalogAudit.Record(db, nameof(CommercialProduct), id, "ProductMerged", actor.UserId, writer.CorrelationId,
                new { into, status = nameof(CatalogStatus.Deprecated) });
            await writer.SaveAsync(ct);
            // The merged product is no longer Verified: its price sources are suspended (the survivor's own prices are untouched).
            await prices.IdentityChangedAsync(ProposalTargetType.CommercialProduct, id, ct);
            return new ProductMergeView(id, into, (await CatalogRedirects.LoadAsync(db, ct)).Terminal(id), merged.Status.ToString(),
                await CatalogRecordSql.VersionAsync(db, ProposalTargetType.CommercialProduct, id, ct));
        }, ct);
    }
}
