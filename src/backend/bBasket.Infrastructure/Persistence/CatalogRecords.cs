namespace bBasket.Infrastructure.Persistence;

public sealed class RetailChain
{
    public Guid Id { get; set; }
    public required string CanonicalName { get; set; }
    public required string Country { get; set; }
}

public sealed class Store
{
    public Guid Id { get; set; }
    public Guid ChainId { get; set; }
    public string? VerifiedStoreCode { get; set; }
    public string? Address { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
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
