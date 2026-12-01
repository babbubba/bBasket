namespace bBasket.Infrastructure.Persistence;

/// <summary>Lifecycle of a global catalog identity. Only Verified rows are visible to ordinary reads.</summary>
public enum CatalogStatus { Proposed = 0, Verified = 1, Conflicting = 2, Rejected = 3, Deprecated = 4 }

public enum ComparisonBasis { Unknown = 0, PerKg = 1, PerLiter = 2, PerPiece = 3 }

/// <summary>Producer brand. Never inferred from the retail chain.</summary>
public sealed class Brand
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    public string? Country { get; set; }
    public string[] Aliases { get; set; } = [];
    public CatalogStatus Status { get; set; }
}

public sealed class MerchandiseCategory
{
    public Guid Id { get; set; }
    public Guid? ParentId { get; set; }
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public required string NormalizedName { get; set; }
    public string[] Synonyms { get; set; } = [];
    public CatalogStatus Status { get; set; }
}

/// <summary>Comparable merchandise ("Pomodori pelati"), a leaf of the taxonomy, not a generic category.</summary>
public sealed class MerchandiseProduct
{
    public Guid Id { get; set; }
    public Guid CategoryId { get; set; }
    public required string CanonicalName { get; set; }
    public required string NormalizedName { get; set; }
    public string[] Synonyms { get; set; } = [];
    public ComparisonBasis PreferredComparisonBasis { get; set; }
    public CatalogStatus Status { get; set; }
}

public sealed class CommercialProduct
{
    public Guid Id { get; set; }
    public required string CanonicalName { get; set; }
    public string NormalizedName { get; set; } = "";
    public Guid? MerchandiseProductId { get; set; }
    public Guid? BrandId { get; set; }
    public string? Variant { get; set; }
    public CatalogStatus Status { get; set; }
    /// <summary>Reserved for a future merge: a deprecated product points to its survivor.</summary>
    public Guid? RedirectId { get; set; }

    /// <summary>Compatibility view of <see cref="Status"/>; not a column.</summary>
    public bool IsVerified
    {
        get => Status == CatalogStatus.Verified;
        set => Status = value ? CatalogStatus.Verified : CatalogStatus.Proposed;
    }
}

/// <summary>Immutable pack description; a changed pack is a new version of the format.</summary>
public sealed class ProductFormat
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public int Version { get; set; } = 1;
    public decimal? NetQuantity { get; set; }
    public string? NetUnit { get; set; }
    public decimal? DrainedQuantity { get; set; }
    public string? DrainedUnit { get; set; }
    public int? PackCount { get; set; }
    public decimal? QuantityPerPiece { get; set; }
    public required string SaleUnit { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public CatalogStatus Status { get; set; }

    public bool IsVerified
    {
        get => Status == CatalogStatus.Verified;
        set => Status = value ? CatalogStatus.Verified : CatalogStatus.Proposed;
    }
}

/// <summary>Normalized GTIN (8/12/13/14 digits, valid check digit) of a product, optionally of one format.</summary>
public sealed class ProductIdentifier
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public Guid? FormatId { get; set; }
    public required string Gtin { get; set; }
    public CatalogStatus Status { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
}

/// <summary>Code printed by a retailer. Not a GTIN: scoped to a chain (and optionally a store).</summary>
public sealed class RetailerProductCode
{
    public Guid Id { get; set; }
    public Guid ChainId { get; set; }
    public Guid? StoreId { get; set; }
    public required string PrintedCode { get; set; }
    public Guid ProductId { get; set; }
    public Guid? FormatId { get; set; }
    public CatalogStatus Status { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
}
