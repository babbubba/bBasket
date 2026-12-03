using System.Text.Json;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// The merchant block exactly as printed. A field is null when the receipt does not show it: nothing is guessed or defaulted.
/// <c>Address</c> is the printed line as it is; <c>Street</c>, <c>PostalCode</c> and <c>City</c> split it at its one unambiguous five-digit
/// postal code (without one, <c>Street</c> is the whole line and the other two are null): a store proposal uses <c>Street</c> as its
/// address. <c>Country</c> is the recognized chain's country, else the two-letter prefix of the printed VAT number.
/// </summary>
internal sealed record PrintedMerchantView(string? Name, string? LegalName, string? VatNumber, string? StoreCode, string? Address,
    string? City, string? PostalCode, string? Country, string? Street = null);

/// <summary>
/// Evidence for «propose a chain / legal entity / store» from one of the owner's receipts: the printed facts, what the global catalog
/// already knows about them, and the fresh store resolution (candidates with evidence flags, never an assignment). Private to the
/// workspace; nothing here is published.
/// </summary>
internal sealed record RetailerPrefillView(Guid ReceiptId, Guid? DraftId, long? DraftVersion, Guid? CurrentStoreId, PrintedMerchantView Printed,
    RetailChainView? Chain, RetailerLegalEntityView? LegalEntity, ReceiptStoreResolution Resolution);

internal sealed class RetailerPrefill(BasketDbContext db, StoreResolver stores)
{
    /// <summary>
    /// Prefill from a draft, or (without <paramref name="draftId"/>) from the receipt's published revision. The printed store code and
    /// legal name come from the extraction review of that very draft (for a revision, the draft it was published from); a receipt typed
    /// by hand has no extraction, so they are null.
    /// </summary>
    public async Task<RetailerPrefillView> ReadAsync(Guid receiptId, Guid? draftId, CancellationToken ct)
    {
        string? name, address, vat;
        Guid? storeId, sourceDraft;
        long? version = null;
        if (draftId is { } id)
        {
            var draft = await db.ReceiptDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.ReceiptId == receiptId, ct)
                ?? throw new CatalogApiException(404, "not_found");
            (name, address, vat, storeId, version, sourceDraft) = (draft.MerchantName, draft.MerchantAddress, draft.MerchantVatNumber, draft.StoreId, draft.Version, id);
        }
        else
        {
            var receipt = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == receiptId, ct) ?? throw new CatalogApiException(404, "not_found");
            var revision = receipt.PublishedRevisionId is { } published
                ? await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == published, ct) : throw new CatalogApiException(409, "published_revision_required");
            (name, address, vat, storeId, sourceDraft) = (revision.MerchantName, revision.MerchantAddress, revision.MerchantVatNumber, revision.StoreId,
                revision.PublishedFromDraftId);
        }

        // The store code and the legal name are printed facts kept by the extraction review (not part of the draft header).
        var extraction = sourceDraft is { } source
            ? await db.ReceiptDraftExtractions.AsNoTracking().Where(row => row.ReceiptId == receiptId && row.DraftId == source)
                .OrderByDescending(row => row.AppliedDraftVersion).Select(row => row.ReviewJson).FirstOrDefaultAsync(ct)
            : null;
        var details = extraction is null ? null : JsonSerializer.Deserialize<ReceiptReviewDetails>(extraction, JsonSerializerOptions.Web);
        var storeCode = Clean(details?.MerchantStoreCode);
        var (street, postal, city) = AddressNormalizer.Split(Clean(address));

        var resolution = await stores.ResolveAsync(new PrintedMerchant(name, address, vat, storeCode, postal), ct);
        RetailChainView? chain = resolution.ChainId is { } chainId
            ? await db.RetailChains.AsNoTracking().Where(row => row.Id == chainId && row.Status == CatalogStatus.Verified)
                .Select(row => new RetailChainView(row.Id, row.CanonicalName, row.Country, row.Aliases, null)).SingleOrDefaultAsync(ct) : null;
        var country = chain?.Country ?? RetailerNormalizer.VatCountry(vat);
        RetailerLegalEntityView? legal = null;
        // Without a country nothing is cut from the printed number (a bare VAT keeps all its digits).
        if (RetailerNormalizer.Vat(vat, country) is { } normalizedVat)
        {
            // One VAT is one legal entity per country; without a known country only an unambiguous match is reported.
            var matches = await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Status == CatalogStatus.Verified && row.VatNumber == normalizedVat &&
                    (country == null || row.Country == country))
                .Select(row => new RetailerLegalEntityView(row.Id, row.LegalName, row.Country, row.VatNumber)).Take(2).ToArrayAsync(ct);
            legal = matches.Length == 1 ? matches[0] : null;
        }
        var printed = new PrintedMerchantView(Clean(name), Clean(details?.MerchantLegalName), Clean(vat), storeCode, Clean(address), city,
            postal, legal?.Country ?? country, street);
        return new RetailerPrefillView(receiptId, draftId, version, storeId, printed, chain, legal, resolution);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
