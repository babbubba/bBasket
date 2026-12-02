using bBasket.Api.Catalog;
using bBasket.Domain.Catalog;

namespace bBasket.Api.Receipts;

/// <summary>
/// Grouping key of the merchant printed on a receipt that has no verified store: the normalized printed name plus, when
/// present, the address normalized by <see cref="AddressNormalizer"/>. It is a text key, never an identity: two receipts
/// with the same key are only "printed the same way", and the UI must say so (identity <c>PrintedUnverified</c>).
/// </summary>
internal static class PrintedMerchantKey
{
    public const int MaxKeyLength = 700;

    /// <summary>The key, or null when there is no printed merchant name to group on (the receipt stays in the unknown group).</summary>
    public static string? Of(string? name, string? address)
    {
        var nameKey = RetailerText.Key(Clean(name, 400), 400);
        if (nameKey is null) return null;
        var addressKey = AddressNormalizer.Normalize(Clean(address, 400));
        var key = addressKey is null ? nameKey : nameKey + "|" + addressKey;
        return key.Length > MaxKeyLength ? key[..MaxKeyLength] : key;
    }

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        return cleaned.Length == 0 ? null : cleaned.Length > max ? cleaned[..max] : cleaned;
    }
}
