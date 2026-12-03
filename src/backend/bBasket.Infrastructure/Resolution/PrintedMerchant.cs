namespace bBasket.Infrastructure.Resolution;

/// <summary>The merchant facts printed on a receipt (or typed by its owner). Every field is optional; nothing is ever invented.</summary>
public sealed record PrintedMerchant(string? Name, string? Address, string? VatNumber = null, string? StoreCode = null,
    string? PostalCode = null);
