using bBasket.Domain.Catalog;
using System.Text.Json.Serialization;

namespace bBasket.Api.Catalog;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RetailChainInput(string? CanonicalName, string? Country, string[]? Aliases);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RetailerLegalEntityInput(string? LegalName, string? Country, string? VatNumber);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreInput(Guid ChainId, Guid? LegalEntityId, string? StoreCode, string? Address,
    string? City, string? PostalCode, string? Country, string? TimeZone);

/// <summary>Curator edit of a store (full replacement of the editable fields; chain and country are fixed). Requires If-Match.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreEditInput(Guid? LegalEntityId, string? StoreCode, string? Address, string? City, string? PostalCode, string? TimeZone);

/// <summary>Adds (POST) or removes (DELETE, query) one banner alias of a chain. Requires If-Match.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ChainAliasInput(string? Alias);

/// <summary>Printed merchant facts used to look up store candidates. The lookup never changes a receipt.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreCandidateInput(Guid? ChainId, string? StoreCode, string? Address, string? PostalCode,
    string? Country, string? VatNumber);

/// <summary>A chain; <c>Version</c> (the global record version, also the ETag) is filled on single reads, null in lists.</summary>
internal sealed record RetailChainView(Guid Id, string CanonicalName, string Country, string[] Aliases, long? Version = null);
internal sealed record RetailerLegalEntityView(Guid Id, string LegalName, string Country, string? VatNumber);
internal sealed record StoreView(Guid Id, Guid ChainId, Guid? LegalEntityId, string? StoreCode, string? Address,
    string? City, string? PostalCode, string Country, string? TimeZone, long? Version = null);

/// <summary>A page of the store search; <c>NextCursor</c> is passed back as <c>cursor</c> for the next page (null on the last one).</summary>
internal sealed record StoreSearchView(StoreView[] Items, string? NextCursor);

/// <summary>
/// Store search body (POST: a query may hold a printed address, kept out of URLs and logs). <c>Q</c> words shorter than 2 characters
/// are ignored; <c>Limit</c> 1..100 (default 50); <c>Cursor</c> is the previous page's <c>nextCursor</c>.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StoreSearchInput(string? Q = null, Guid? ChainId = null, string? Cursor = null, int? Limit = null);

/// <summary>Retail chain search body (POST, like the store search): name or alias text, optional country, keyset paging.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RetailChainSearchInput(string? Q = null, string? Country = null, string? Cursor = null, int? Limit = null);

/// <summary>A page of the chain search; <c>NextCursor</c> is passed back as <c>cursor</c> (null on the last page).</summary>
internal sealed record RetailChainSearchView(RetailChainView[] Items, string? NextCursor);

/// <summary>A possible store with the deterministic facts that matched (StoreCode, Address). Never auto-assigned.</summary>
internal sealed record StoreCandidateView(StoreView Store, string[] Matches);

/// <summary>Candidates only; a matching VAT number is reported as the legal entity and never selects a store.</summary>
internal sealed record StoreCandidatesView(StoreCandidateView[] Candidates, RetailerLegalEntityView? LegalEntity);

/// <summary>
/// A problem answer of the catalog endpoints: status, stable <c>code</c> and, for a few conflicts, extra non-sensitive members
/// (for example the item <c>key</c> and the <c>candidateIds</c> a curator can map it to).
/// </summary>
internal sealed class CatalogApiException(int statusCode, string code, IReadOnlyDictionary<string, object?>? details = null) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, object?>? Details { get; } = details;
}

internal static class RetailerText
{
    public static string Required(string? value, int max)
        => Optional(value, max) ?? throw new CatalogApiException(422, "invalid_catalog_text");

    public static string? Optional(string? value, int max)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        if (value.Length > max || value.Any(char.IsControl)) throw new CatalogApiException(422, "invalid_catalog_text");
        return value;
    }

    public static string Country(string? value)
    {
        var country = value?.Trim().ToUpperInvariant();
        return country is { Length: 2 } && country.All(char.IsAsciiLetterUpper)
            ? country : throw new CatalogApiException(422, "invalid_country");
    }

    /// <summary>Validated input (length, no control characters) folded with the Domain name key: equality only, no fuzzy matching.</summary>
    public static string? Key(string? value, int max = 400) => RetailerNormalizer.NameKey(Optional(value, max));

    public static string? StoreCode(string? value) => RetailerNormalizer.StoreCode(Optional(value, 96));

    public static string? PostalCode(string? value) => RetailerNormalizer.PostalCode(Optional(value, 16));

    /// <summary>A VAT number within a country (Domain rule: the prefix goes only when it equals that country); 422 when not plausible.</summary>
    public static string? VatNumber(string? value, string country)
    {
        value = Optional(value, 32);
        if (value is null) return null;
        return RetailerNormalizer.Vat(value, country) ?? throw new CatalogApiException(422, "invalid_vat_number");
    }

    public static string LikePattern(string value)
        => "%" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
