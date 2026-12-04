using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using bBasket.Domain.Catalog;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Api.Catalog;

/// <summary>A dependency of a proposal item: another item of the bundle (local key) or an existing global record (id).</summary>
internal sealed record PayloadRef(string? Key, Guid? Id);

internal sealed record BrandPayload(string Name, string NormalizedName, string? Country, string[] Aliases);

internal sealed record MerchandisePayload(string CanonicalName, string NormalizedName, Guid CategoryId, string[] Synonyms, string Basis);

internal sealed record ProductPayload(string CanonicalName, string NormalizedName, string? Variant, PayloadRef? Brand, PayloadRef? Merchandise);

internal sealed record FormatPayload(PayloadRef Product, decimal? NetQuantity, string? NetUnit, decimal? DrainedQuantity,
    string? DrainedUnit, int? PackCount, decimal? QuantityPerPiece, string SaleUnit, DateOnly? ValidFrom, Guid? SupersedesFormatId);

internal sealed record IdentifierPayload(PayloadRef Product, PayloadRef? Format, string Gtin, DateOnly? ValidFrom, DateOnly? ValidTo);

/// <summary>A validated nutrition table for a verified product (and format). The only source is a private capture; ids are global.</summary>
internal sealed record NutritionPayload(PayloadRef Product, PayloadRef? Format, string SourceKind, NutritionProfileData Profile);

/// <summary>A global retail chain: the printed banner name, its normalized key and the normalized aliases that also resolve to it.</summary>
internal sealed record ChainPayload(string Name, string NormalizedName, string Country, string[] Aliases);

/// <summary>A legal operator: VAT (normalized, per country) identifies it; without a VAT the normalized name does.</summary>
internal sealed record LegalEntityPayload(string LegalName, string NormalizedName, string Country, string? VatNumber);

/// <summary>
/// A physical store of a chain. Identity: chain plus verified code, or chain plus the address-norm-v1 key (and postal code).
/// <c>Address</c> is the printed text; <c>NormalizedAddress</c> and <c>AddressVersion</c> are the shared key it was derived with.
/// A null <c>Country</c> is inherited from the chain on approval.
/// </summary>
internal sealed record StorePayload(PayloadRef Chain, PayloadRef? LegalEntity, string? StoreCode, string? Address, string? NormalizedAddress,
    string? AddressVersion, string? City, string? PostalCode, string? Country, string? TimeZone);

internal sealed record AliasPayload(Guid ChainId, Guid? StoreId, string? PrintedCode, string RawExample, string NormalizedText,
    PayloadRef Product, PayloadRef? Format, DateOnly? ValidFrom, DateOnly? ValidTo);

/// <summary>A parsed item: normalized payload plus the local keys it depends on.</summary>
internal sealed record ParsedProposal(string Key, ProposalTargetType Type, object Payload, string[] DependsOn, Guid? TargetCanonicalId,
    long? ExpectedGlobalVersion, string? EvidenceKind, Guid? EvidenceId);

internal static class EvidenceKinds
{
    public const string ReceiptLine = nameof(ReceiptLine);
    public const string Receipt = nameof(Receipt);
    public const string NutritionCapture = nameof(NutritionCapture);
}

/// <summary>
/// Validation and normalization of typed proposal payloads. Each type accepts only its own fields, text goes through the
/// same normalizers as curator writes, and dependencies are checked for the right type and a consistent product.
/// </summary>
internal static class ProposalPayloads
{
    public const int MaxItems = 50;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private static readonly string[] Common = [nameof(ProposalItemInput.Key), nameof(ProposalItemInput.Type),
        nameof(ProposalItemInput.Evidence), nameof(ProposalItemInput.TargetCanonicalId), nameof(ProposalItemInput.ExpectedGlobalVersion)];

    private static readonly Dictionary<ProposalTargetType, string[]> Allowed = new()
    {
        [ProposalTargetType.Brand] = [nameof(ProposalItemInput.Name), nameof(ProposalItemInput.Country), nameof(ProposalItemInput.Aliases)],
        [ProposalTargetType.MerchandiseProduct] = [nameof(ProposalItemInput.Name), nameof(ProposalItemInput.CategoryId),
            nameof(ProposalItemInput.Synonyms), nameof(ProposalItemInput.PreferredComparisonBasis)],
        [ProposalTargetType.CommercialProduct] = [nameof(ProposalItemInput.Name), nameof(ProposalItemInput.Variant),
            nameof(ProposalItemInput.BrandKey), nameof(ProposalItemInput.BrandId), nameof(ProposalItemInput.MerchandiseKey),
            nameof(ProposalItemInput.MerchandiseProductId)],
        [ProposalTargetType.ProductFormat] = [nameof(ProposalItemInput.ProductKey), nameof(ProposalItemInput.ProductId),
            nameof(ProposalItemInput.NetQuantity), nameof(ProposalItemInput.NetUnit), nameof(ProposalItemInput.DrainedQuantity),
            nameof(ProposalItemInput.DrainedUnit), nameof(ProposalItemInput.PackCount), nameof(ProposalItemInput.QuantityPerPiece),
            nameof(ProposalItemInput.SaleUnit), nameof(ProposalItemInput.ValidFrom), nameof(ProposalItemInput.SupersedesFormatId)],
        [ProposalTargetType.ProductIdentifier] = [nameof(ProposalItemInput.ProductKey), nameof(ProposalItemInput.ProductId),
            nameof(ProposalItemInput.FormatKey), nameof(ProposalItemInput.FormatId), nameof(ProposalItemInput.Gtin),
            nameof(ProposalItemInput.ValidFrom), nameof(ProposalItemInput.ValidTo)],
        [ProposalTargetType.RetailChain] = [nameof(ProposalItemInput.Name), nameof(ProposalItemInput.Country), nameof(ProposalItemInput.Aliases)],
        [ProposalTargetType.RetailerLegalEntity] = [nameof(ProposalItemInput.Name), nameof(ProposalItemInput.Country), nameof(ProposalItemInput.VatNumber)],
        [ProposalTargetType.Store] = [nameof(ProposalItemInput.ChainKey), nameof(ProposalItemInput.ChainId), nameof(ProposalItemInput.LegalEntityKey),
            nameof(ProposalItemInput.LegalEntityId), nameof(ProposalItemInput.StoreCode), nameof(ProposalItemInput.Address), nameof(ProposalItemInput.City),
            nameof(ProposalItemInput.PostalCode), nameof(ProposalItemInput.Country), nameof(ProposalItemInput.TimeZone)],
        [ProposalTargetType.GlobalReceiptAlias] = [nameof(ProposalItemInput.ChainId), nameof(ProposalItemInput.StoreId),
            nameof(ProposalItemInput.PrintedCode), nameof(ProposalItemInput.RawExample), nameof(ProposalItemInput.ProductKey),
            nameof(ProposalItemInput.ProductId), nameof(ProposalItemInput.FormatKey), nameof(ProposalItemInput.FormatId),
            nameof(ProposalItemInput.ValidFrom), nameof(ProposalItemInput.ValidTo)]
    };

    private static readonly PropertyInfo[] InputProperties = typeof(ProposalItemInput).GetProperties();

    /// <summary>Dependencies come before their dependents; equal ranks are independent.</summary>
    public static int Rank(ProposalTargetType type) => type switch
    {
        ProposalTargetType.Brand or ProposalTargetType.MerchandiseProduct or ProposalTargetType.RetailChain or
            ProposalTargetType.RetailerLegalEntity => 0,
        ProposalTargetType.CommercialProduct or ProposalTargetType.Store => 1,
        ProposalTargetType.ProductFormat => 2,
        _ => 3
    };

    public static ParsedProposal Parse(ProposalItemInput item)
    {
        var key = item.Key?.Trim();
        if (!IsKey(key)) throw new CatalogApiException(422, "invalid_proposal_key");
        if (!Enum.TryParse<ProposalTargetType>(item.Type, false, out var type) || !Enum.IsDefined(type))
            throw new CatalogApiException(422, "invalid_proposal_type");
        // Nutrition proposals come only from a private capture (the typed table is validated there), never from the generic input.
        if (type == ProposalTargetType.NutritionProfile) throw new CatalogApiException(422, "invalid_proposal_type");
        var allowed = Allowed[type];
        foreach (var property in InputProperties)
        {
            if (property.GetValue(item) is not null && !allowed.Contains(property.Name) && !Common.Contains(property.Name))
                throw new CatalogApiException(422, "invalid_payload_field");
        }
        if (item.ExpectedGlobalVersion is not null && (item.TargetCanonicalId is null || item.ExpectedGlobalVersion <= 0))
            throw new CatalogApiException(422, "invalid_expected_version");

        object payload = type switch
        {
            ProposalTargetType.Brand => Brand(item),
            ProposalTargetType.MerchandiseProduct => Merchandise(item),
            ProposalTargetType.CommercialProduct => Product(item),
            ProposalTargetType.ProductFormat => Format(item),
            ProposalTargetType.ProductIdentifier => Identifier(item),
            ProposalTargetType.RetailChain => Chain(item),
            ProposalTargetType.RetailerLegalEntity => LegalEntity(item),
            ProposalTargetType.Store => Store(item),
            _ => Alias(item)
        };
        var depends = References(payload).Select(reference => reference.Key).Where(local => local is not null)
            .Distinct(StringComparer.Ordinal).Cast<string>().ToArray();
        string? evidenceKind = null;
        Guid? evidenceId = null;
        if (item.Evidence is { } evidence)
        {
            if (evidence.Kind is not (EvidenceKinds.ReceiptLine or EvidenceKinds.Receipt) || evidence.Id is null || evidence.Id == Guid.Empty)
                throw new CatalogApiException(422, "invalid_evidence");
            evidenceKind = evidence.Kind;
            evidenceId = evidence.Id;
        }
        return new ParsedProposal(key!, type, payload, depends, item.TargetCanonicalId, item.ExpectedGlobalVersion, evidenceKind, evidenceId);
    }

    /// <summary>Dependencies of a payload with the type each must have.</summary>
    public static IEnumerable<(PayloadRef Reference, ProposalTargetType Expected)> TypedReferences(object payload)
    {
        switch (payload)
        {
            case ProductPayload product:
                if (product.Brand is not null) yield return (product.Brand, ProposalTargetType.Brand);
                if (product.Merchandise is not null) yield return (product.Merchandise, ProposalTargetType.MerchandiseProduct);
                break;
            case FormatPayload format:
                yield return (format.Product, ProposalTargetType.CommercialProduct);
                break;
            case IdentifierPayload identifier:
                yield return (identifier.Product, ProposalTargetType.CommercialProduct);
                if (identifier.Format is not null) yield return (identifier.Format, ProposalTargetType.ProductFormat);
                break;
            case NutritionPayload nutrition:
                yield return (nutrition.Product, ProposalTargetType.CommercialProduct);
                if (nutrition.Format is not null) yield return (nutrition.Format, ProposalTargetType.ProductFormat);
                break;
            case StorePayload store:
                yield return (store.Chain, ProposalTargetType.RetailChain);
                if (store.LegalEntity is not null) yield return (store.LegalEntity, ProposalTargetType.RetailerLegalEntity);
                break;
            case AliasPayload alias:
                yield return (alias.Product, ProposalTargetType.CommercialProduct);
                if (alias.Format is not null) yield return (alias.Format, ProposalTargetType.ProductFormat);
                break;
        }
    }

    public static IEnumerable<PayloadRef> References(object payload) => TypedReferences(payload).Select(item => item.Reference);

    public static object Deserialize(ProposalTargetType type, string json) => type switch
    {
        ProposalTargetType.Brand => JsonSerializer.Deserialize<BrandPayload>(json, Json)!,
        ProposalTargetType.MerchandiseProduct => JsonSerializer.Deserialize<MerchandisePayload>(json, Json)!,
        ProposalTargetType.CommercialProduct => JsonSerializer.Deserialize<ProductPayload>(json, Json)!,
        ProposalTargetType.ProductFormat => JsonSerializer.Deserialize<FormatPayload>(json, Json)!,
        ProposalTargetType.ProductIdentifier => JsonSerializer.Deserialize<IdentifierPayload>(json, Json)!,
        ProposalTargetType.NutritionProfile => JsonSerializer.Deserialize<NutritionPayload>(json, Json)!,
        ProposalTargetType.RetailChain => JsonSerializer.Deserialize<ChainPayload>(json, Json)!,
        ProposalTargetType.RetailerLegalEntity => JsonSerializer.Deserialize<LegalEntityPayload>(json, Json)!,
        ProposalTargetType.Store => JsonSerializer.Deserialize<StorePayload>(json, Json)!,
        _ => JsonSerializer.Deserialize<AliasPayload>(json, Json)!
    };

    /// <summary>
    /// Stable identity of an item independent of local keys and display text: normalized names, global ids, and the
    /// fingerprints of the items it depends on. Equal fingerprints are the same proposal.
    /// </summary>
    public static string Fingerprint(ProposalTargetType type, object payload, IReadOnlyDictionary<string, string> fingerprintsByKey)
    {
        var node = JsonSerializer.SerializeToNode(payload, payload.GetType(), Json)!.AsObject();
        foreach (var display in new[] { "name", "canonicalName", "rawExample", "legalName", "address" }) node.Remove(display);
        foreach (var name in new[] { "brand", "merchandise", "product", "format", "chain", "legalEntity" })
        {
            if (node[name] is not JsonObject reference || reference["key"]?.GetValue<string>() is not { } local) continue;
            node[name] = new JsonObject { ["fp"] = fingerprintsByKey[local] };
        }
        return Hash($"{type}|{node.ToJsonString()}");
    }

    public static string BundleFingerprint(IEnumerable<string> itemFingerprints)
        => Hash(string.Join('|', itemFingerprints.Order(StringComparer.Ordinal)));

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // ---- Per-type parsing ------------------------------------------------------------------------------------

    private static BrandPayload Brand(ProposalItemInput item)
    {
        var name = RetailerText.Required(item.Name, 200);
        return new BrandPayload(name, RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            item.Country is null ? null : RetailerText.Country(item.Country), CatalogText.Keys(item.Aliases));
    }

    private static MerchandisePayload Merchandise(ProposalItemInput item)
    {
        var name = RetailerText.Required(item.Name, 200);
        var basis = item.PreferredComparisonBasis is null ? nameof(ComparisonBasis.Unknown)
            : Enum.TryParse<ComparisonBasis>(item.PreferredComparisonBasis, false, out var parsed) && Enum.IsDefined(parsed)
                ? parsed.ToString() : throw new CatalogApiException(422, "invalid_comparison_basis");
        return new MerchandisePayload(name, RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            item.CategoryId ?? throw new CatalogApiException(422, "unknown_category"), CatalogText.Keys(item.Synonyms), basis);
    }

    private static ProductPayload Product(ProposalItemInput item)
    {
        var name = RetailerText.Required(item.Name, 240);
        return new ProductPayload(name, RetailerText.Key(name, 240) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            RetailerText.Optional(item.Variant, 120), Reference(item.BrandKey, item.BrandId, false),
            Reference(item.MerchandiseKey, item.MerchandiseProductId, false));
    }

    private static FormatPayload Format(ProposalItemInput item)
    {
        var net = CatalogText.Quantity(item.NetQuantity);
        var drained = CatalogText.Quantity(item.DrainedQuantity);
        var perPiece = CatalogText.Quantity(item.QuantityPerPiece);
        var netUnit = CatalogText.Unit(item.NetUnit, net is not null);
        var drainedUnit = CatalogText.Unit(item.DrainedUnit, drained is not null);
        if (net is null && netUnit != "" || drained is null && drainedUnit != "") throw new CatalogApiException(422, "invalid_unit");
        if (item.PackCount is <= 0 or > 10_000) throw new CatalogApiException(422, "invalid_quantity");
        if (net is null && drained is null && item.PackCount is null && perPiece is null)
            throw new CatalogApiException(422, "invalid_quantity");
        return new FormatPayload(Reference(item.ProductKey, item.ProductId, true)!, net, net is null ? null : netUnit, drained,
            drained is null ? null : drainedUnit, item.PackCount, perPiece, CatalogText.Unit(item.SaleUnit, true), item.ValidFrom,
            item.SupersedesFormatId);
    }

    private static IdentifierPayload Identifier(ProposalItemInput item)
    {
        if (item.ValidFrom is { } from && item.ValidTo is { } to && to <= from) throw new CatalogApiException(422, "invalid_validity");
        return new IdentifierPayload(Reference(item.ProductKey, item.ProductId, true)!, Reference(item.FormatKey, item.FormatId, false),
            CatalogText.Gtin(item.Gtin), item.ValidFrom, item.ValidTo);
    }

    private static ChainPayload Chain(ProposalItemInput item)
    {
        var name = RetailerText.Required(item.Name, 200);
        var normalized = RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text");
        var aliases = CatalogText.Keys(item.Aliases).Where(alias => alias != normalized).ToArray();
        if (aliases.Length > 20) throw new CatalogApiException(422, "invalid_catalog_text");
        return new ChainPayload(name, normalized, RetailerText.Country(item.Country), aliases);
    }

    private static LegalEntityPayload LegalEntity(ProposalItemInput item)
    {
        var name = RetailerText.Required(item.Name, 240);
        var country = RetailerText.Country(item.Country);
        return new LegalEntityPayload(name, RetailerText.Key(name, 240) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            country, RetailerText.VatNumber(item.VatNumber, country));
    }

    private static StorePayload Store(ProposalItemInput item)
    {
        var code = RetailerText.StoreCode(item.StoreCode);
        var address = RetailerText.Optional(item.Address, 400);
        if (code is null && address is null) throw new CatalogApiException(422, "store_requires_code_or_address");
        var timeZone = RetailerText.Optional(item.TimeZone, 64);
        if (timeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _)) throw new CatalogApiException(422, "invalid_time_zone");
        var normalized = AddressNormalizer.Normalize(address);
        return new StorePayload(Reference(item.ChainKey, item.ChainId, true)!, Reference(item.LegalEntityKey, item.LegalEntityId, false), code,
            address, normalized, normalized is null ? null : AddressNormalizer.Version, RetailerText.Optional(item.City, 120),
            RetailerText.PostalCode(item.PostalCode), item.Country is null ? null : RetailerText.Country(item.Country), timeZone);
    }

    private static AliasPayload Alias(ProposalItemInput item)
    {
        if (item.ValidFrom is { } from && item.ValidTo is { } to && to <= from) throw new CatalogApiException(422, "invalid_validity");
        if (item.ChainId is null || item.ChainId == Guid.Empty) throw new CatalogApiException(422, "unknown_retail_chain");
        var example = RetailerText.Required(item.RawExample, 160);
        var normalized = AliasNormalizer.Normalize(example);
        if (AliasNormalizer.IsGeneric(normalized)) throw new CatalogApiException(422, "generic_alias_text");
        return new AliasPayload(item.ChainId.Value, item.StoreId, RetailerText.Optional(item.PrintedCode, 96)?.ToUpperInvariant(), example,
            normalized, Reference(item.ProductKey, item.ProductId, true)!, Reference(item.FormatKey, item.FormatId, false),
            item.ValidFrom, item.ValidTo);
    }

    private static PayloadRef? Reference(string? key, Guid? id, bool required)
    {
        if (key is not null && id is not null) throw new CatalogApiException(422, "ambiguous_reference");
        if (key is not null)
        {
            key = key.Trim();
            return IsKey(key) ? new PayloadRef(key, null) : throw new CatalogApiException(422, "invalid_proposal_key");
        }
        if (id is { } value)
            return value == Guid.Empty ? throw new CatalogApiException(422, "unknown_catalog_reference") : new PayloadRef(null, value);
        return required ? throw new CatalogApiException(422, "reference_required") : null;
    }

    private static bool IsKey(string? key)
        => key is { Length: > 0 and <= 64 } && key.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
