using System.Text.Json;
using System.Text.RegularExpressions;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Resolution;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// The merchant block exactly as printed. A field is null when the receipt does not show it: nothing is guessed or defaulted.
/// <c>PostalCode</c> and <c>City</c> are read from the printed address only when it carries one unambiguous five-digit code;
/// <c>Country</c> is the recognized chain's country, else the two-letter prefix of the printed VAT number.
/// </summary>
internal sealed record PrintedMerchantView(string? Name, string? LegalName, string? VatNumber, string? StoreCode, string? Address,
    string? City, string? PostalCode, string? Country);

/// <summary>
/// Evidence for «propose a chain / legal entity / store» from one of the owner's receipts: the printed facts, what the global catalog
/// already knows about them, and the fresh store resolution (candidates with evidence flags, never an assignment). Private to the
/// workspace; nothing here is published.
/// </summary>
internal sealed record RetailerPrefillView(Guid ReceiptId, Guid? DraftId, long? DraftVersion, Guid? CurrentStoreId, PrintedMerchantView Printed,
    RetailChainView? Chain, RetailerLegalEntityView? LegalEntity, ReceiptStoreResolution Resolution);

internal sealed partial class RetailerPrefill(BasketDbContext db, StoreResolver stores)
{
    /// <summary>Prefill from a draft, or (without <paramref name="draftId"/>) from the receipt's published revision.</summary>
    public async Task<RetailerPrefillView> ReadAsync(Guid receiptId, Guid? draftId, CancellationToken ct)
    {
        string? name, address, vat;
        Guid? storeId;
        long? version = null;
        if (draftId is { } id)
        {
            var draft = await db.ReceiptDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.ReceiptId == receiptId, ct)
                ?? throw new CatalogApiException(404, "not_found");
            (name, address, vat, storeId, version) = (draft.MerchantName, draft.MerchantAddress, draft.MerchantVatNumber, draft.StoreId, draft.Version);
        }
        else
        {
            var receipt = await db.Receipts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == receiptId, ct) ?? throw new CatalogApiException(404, "not_found");
            var revision = receipt.PublishedRevisionId is { } published
                ? await db.ReceiptRevisions.AsNoTracking().SingleAsync(row => row.Id == published, ct) : throw new CatalogApiException(409, "published_revision_required");
            (name, address, vat, storeId) = (revision.MerchantName, revision.MerchantAddress, revision.MerchantVatNumber, revision.StoreId);
        }

        // The store code and the legal name are printed facts kept by the extraction review (not part of the draft header).
        var extraction = await db.ReceiptDraftExtractions.AsNoTracking().Where(row => row.ReceiptId == receiptId && (draftId == null || row.DraftId == draftId))
            .OrderByDescending(row => row.AppliedDraftVersion).Select(row => row.ReviewJson).FirstOrDefaultAsync(ct);
        var details = extraction is null ? null : JsonSerializer.Deserialize<ReceiptReviewDetails>(extraction, JsonSerializerOptions.Web);
        var storeCode = Clean(details?.MerchantStoreCode);
        var postal = AddressNormalizer.PostalCode(address);

        var resolution = await stores.ResolveAsync(new PrintedMerchant(name, address, vat, storeCode, postal), ct);
        RetailChainView? chain = resolution.ChainId is { } chainId
            ? await db.RetailChains.AsNoTracking().Where(row => row.Id == chainId)
                .Select(row => new RetailChainView(row.Id, row.CanonicalName, row.Country, row.Aliases, null)).SingleOrDefaultAsync(ct) : null;
        var country = chain?.Country ?? Prefix(vat);
        RetailerLegalEntityView? legal = null;
        if (RetailerKeys.Vat(vat, country ?? "") is { } normalizedVat)
        {
            // One VAT is one legal entity per country; without a known country only an unambiguous match is reported.
            var matches = await db.RetailerLegalEntities.AsNoTracking().Where(row => row.VatNumber == normalizedVat && (country == null || row.Country == country))
                .Select(row => new RetailerLegalEntityView(row.Id, row.LegalName, row.Country, row.VatNumber)).Take(2).ToArrayAsync(ct);
            legal = matches.Length == 1 ? matches[0] : null;
        }
        var printed = new PrintedMerchantView(Clean(name), Clean(details?.MerchantLegalName), Clean(vat), storeCode, Clean(address), City(address, postal),
            postal, legal?.Country ?? country);
        return new RetailerPrefillView(receiptId, draftId, version, storeId, printed, chain, legal, resolution);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Prefix(string? vat)
    {
        var text = vat?.Trim().ToUpperInvariant();
        return text is { Length: > 2 } && char.IsAsciiLetterUpper(text[0]) && char.IsAsciiLetterUpper(text[1]) ? text[..2] : null;
    }

    /// <summary>The words printed after the postal code, without a trailing province code ("00100 Roma RM" is "Roma").</summary>
    private static string? City(string? address, string? postalCode)
    {
        if (address is null || postalCode is null) return null;
        var index = address.IndexOf(postalCode, StringComparison.Ordinal);
        var tail = address[(index + postalCode.Length)..].Trim(' ', ',', '-', '.');
        tail = Province().Replace(tail, "").Trim(' ', ',', '-', '.', '(', ')');
        return tail.Length is > 0 and <= 120 && tail.Any(char.IsLetter) ? tail : null;
    }

    [GeneratedRegex(@"[\s,(]+[A-Z]{2}\)?$")]
    private static partial Regex Province();
}
