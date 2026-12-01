namespace bBasket.Infrastructure.Persistence;

public sealed class RetailChain
{
    public Guid Id { get; set; }
    public required string CanonicalName { get; set; }
    public required string Country { get; set; }
    /// <summary>Normalized banner aliases used only for exact lookup.</summary>
    public string[] Aliases { get; set; } = [];
}

/// <summary>Legal operator printed on receipts. Its VAT number identifies the company, never a store.</summary>
public sealed class RetailerLegalEntity
{
    public Guid Id { get; set; }
    public required string LegalName { get; set; }
    public required string Country { get; set; }
    public string? VatNumber { get; set; }
}

public sealed class Store
{
    public Guid Id { get; set; }
    public Guid ChainId { get; set; }
    public Guid? LegalEntityId { get; set; }
    public string? VerifiedStoreCode { get; set; }
    public string? Address { get; set; }
    public string? NormalizedAddress { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
    public required string Country { get; set; }
    public string? TimeZone { get; set; }
    public bool IsVerified { get; set; }
}

public sealed class CommercialProduct
{
    public Guid Id { get; set; }
    public required string CanonicalName { get; set; }
    public bool IsVerified { get; set; }
}

public sealed class ProductFormat
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public int Version { get; set; } = 1;
    public decimal? NetQuantity { get; set; }
    public string? NetUnit { get; set; }
    public required string SaleUnit { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public bool IsVerified { get; set; }
}
