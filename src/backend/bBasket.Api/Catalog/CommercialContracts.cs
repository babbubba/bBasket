using System.Text.Json.Serialization;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Api.Catalog;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record BrandInput(string? Name, string? Country, string[]? Aliases, string? Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CategoryInput(Guid? ParentId, string? Name, string? Slug, string[]? Synonyms, string? Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CategoryMoveInput(Guid? ParentId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record MerchandiseProductInput(Guid CategoryId, string? CanonicalName, string[]? Synonyms,
    string? PreferredComparisonBasis, string? Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record CommercialProductInput(string? CanonicalName, Guid? MerchandiseProductId, Guid? BrandId,
    string? Variant, string? Status);

/// <summary>
/// A new immutable format. <c>SupersedesFormatId</c> closes the previous open format of the same product at
/// <c>ValidFrom</c> (a changed pack, e.g. 400 g to 380 g, is a new format and never an edit).
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProductFormatInput(decimal? NetQuantity, string? NetUnit, decimal? DrainedQuantity,
    string? DrainedUnit, int? PackCount, decimal? QuantityPerPiece, string? SaleUnit, DateOnly? ValidFrom,
    Guid? SupersedesFormatId, string? Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ProductIdentifierInput(Guid? FormatId, string? Gtin, DateOnly? ValidFrom, DateOnly? ValidTo,
    string? Status);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record RetailerProductCodeInput(Guid ChainId, Guid? StoreId, string? PrintedCode, Guid ProductId,
    Guid? FormatId, DateOnly? ValidFrom, DateOnly? ValidTo, string? Status);

internal sealed record BrandView(Guid Id, string Name, string? Country, string[] Aliases, string Status);

internal sealed record CategoryNodeView(Guid Id, Guid? ParentId, string Name, string Slug, string[] Synonyms, string Status,
    CategoryNodeView[] Children);

internal sealed record MerchandiseProductView(Guid Id, Guid CategoryId, string CanonicalName, string[] Synonyms,
    string PreferredComparisonBasis, string Status);

internal sealed record CommercialProductView(Guid Id, string CanonicalName, Guid? MerchandiseProductId, Guid? BrandId,
    string? Variant, string Status);

internal sealed record ProductFormatView(Guid Id, Guid ProductId, int Version, decimal? NetQuantity, string? NetUnit,
    decimal? DrainedQuantity, string? DrainedUnit, int? PackCount, decimal? QuantityPerPiece, string SaleUnit,
    DateOnly ValidFrom, DateOnly? ValidTo, string Status);

internal sealed record ProductIdentifierView(Guid Id, Guid ProductId, Guid? FormatId, string Gtin, string Status,
    DateOnly ValidFrom, DateOnly? ValidTo);

internal sealed record CommercialProductDetailView(Guid Id, string CanonicalName, Guid? MerchandiseProductId, Guid? BrandId,
    string? Variant, string Status, ProductFormatView[] Formats, ProductIdentifierView[] Identifiers);

/// <summary>A code printed by a retailer: scoped to a chain (and optionally one store), never a GTIN.</summary>
internal sealed record RetailerProductCodeView(Guid Id, Guid ChainId, Guid? StoreId, string PrintedCode, Guid ProductId,
    Guid? FormatId, string Status, DateOnly ValidFrom, DateOnly? ValidTo);

internal static class CatalogText
{
    private static readonly int[] GtinLengths = [8, 12, 13, 14];

    /// <summary>Digits only, valid GTIN-8/12/13/14 check digit; returned left-padded to the canonical 14 digits.</summary>
    public static string Gtin(string? value)
    {
        var digits = new string((value ?? "").Where(character => character is not (' ' or '-')).ToArray());
        if (!GtinLengths.Contains(digits.Length) || !digits.All(char.IsAsciiDigit))
            throw new CatalogApiException(422, "invalid_gtin");
        var sum = 0;
        for (var index = 0; index < digits.Length - 1; index++)
        {
            // Weights alternate 3,1 starting from the digit next to the check digit.
            var weight = (digits.Length - 1 - index) % 2 == 1 ? 3 : 1;
            sum += (digits[index] - '0') * weight;
        }
        if ((10 - sum % 10) % 10 != digits[^1] - '0') throw new CatalogApiException(422, "invalid_gtin");
        return digits.PadLeft(14, '0');
    }

    public static string[] Keys(string[]? values, int max = 200)
    {
        var keys = (values ?? []).Select(value => RetailerText.Key(value, max)
            ?? throw new CatalogApiException(422, "invalid_catalog_text")).Distinct(StringComparer.Ordinal).ToArray();
        return keys.Length <= 20 ? keys : throw new CatalogApiException(422, "invalid_catalog_text");
    }

    public static string Slug(string value)
        => (RetailerText.Key(value, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"))
            .ToLowerInvariant().Replace(' ', '-');

    /// <summary>Curators publish Verified records or park a Proposed one; other states are lifecycle outcomes.</summary>
    public static CatalogStatus CreateStatus(string? value) => value switch
    {
        null or "" or nameof(CatalogStatus.Verified) => CatalogStatus.Verified,
        nameof(CatalogStatus.Proposed) => CatalogStatus.Proposed,
        _ => throw new CatalogApiException(422, "invalid_status")
    };

    public static string Unit(string? value, bool required = false)
    {
        var unit = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(unit))
            return required ? throw new CatalogApiException(422, "invalid_unit") : "";
        return unit.Length <= 16 && unit.All(char.IsAsciiLetterLower) ? unit : throw new CatalogApiException(422, "invalid_unit");
    }

    /// <summary>Quantities fit numeric(18,6) and stay decimal end to end.</summary>
    public static decimal? Quantity(decimal? value)
        => value is null ? null : value > 0 && value < 1_000_000_000_000m && decimal.Round(value.Value, 6) == value
            ? value : throw new CatalogApiException(422, "invalid_quantity");
}
