using System.Globalization;
using bBasket.Domain.Catalog;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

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

/// <summary>A possible store with the deterministic facts that matched (StoreCode, Address). Never auto-assigned.</summary>
internal sealed record StoreCandidateView(StoreView Store, string[] Matches);

/// <summary>Candidates only; a matching VAT number is reported as the legal entity and never selects a store.</summary>
internal sealed record StoreCandidatesView(StoreCandidateView[] Candidates, RetailerLegalEntityView? LegalEntity);

internal sealed class CatalogApiException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}

internal static partial class RetailerText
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

    /// <summary>Uppercase, accents removed, punctuation folded to single spaces. Equality only, no fuzzy matching.</summary>
    public static string? Key(string? value, int max = 400)
    {
        value = Optional(value, max);
        if (value is null) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(char.IsLetterOrDigit(character) ? char.ToUpperInvariant(character) : ' ');
        }
        var key = Spaces().Replace(builder.ToString(), " ").Trim();
        return key.Length == 0 ? null : key;
    }

    public static string? StoreCode(string? value)
        => Optional(value, 96)?.ToUpperInvariant();

    public static string? PostalCode(string? value)
        => Optional(value, 16)?.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>Normalizes a VAT number within a country, dropping separators and a matching country prefix.</summary>
    public static string? VatNumber(string? value, string country)
    {
        value = Optional(value, 32);
        if (value is null) return null;
        var vat = new string(value.ToUpperInvariant().Where(character => character is not (' ' or '.' or '-' or '/')).ToArray());
        if (vat.Length > 2 && vat.StartsWith(country, StringComparison.Ordinal)) vat = vat[2..];
        return vat.Length is >= 2 and <= 20 && vat.All(char.IsAsciiLetterOrDigit)
            ? vat : throw new CatalogApiException(422, "invalid_vat_number");
    }

    public static string LikePattern(string value)
        => "%" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal) + "%";

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}
