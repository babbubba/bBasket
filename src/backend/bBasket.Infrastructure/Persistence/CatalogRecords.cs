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
    /// <summary>Version of the address normalizer that produced <see cref="NormalizedAddress"/> (null: not computed yet).</summary>
    public string? AddressNormalizerVersion { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
    public required string Country { get; set; }
    public string? TimeZone { get; set; }
    public bool IsVerified { get; set; }
}

