namespace bBasket.Domain.Catalog;

/// <summary>
/// Versioned grouping key of the merchant printed on a receipt (<c>pmk1</c>): <c>pmk1:</c> + normalized printed name
/// (<see cref="RetailerNormalizer.NameKey"/>) + <c>|</c> + street and civic number (<see cref="AddressNormalizer.Normalize"/>) +
/// <c>|</c> + locality (<see cref="AddressNormalizer.Locality"/>: the postal code, or the province code when no postal code is printed).
/// Missing address parts are empty segments, so the same name and street in two postal codes are two keys, never one.
/// It is a text key, never an identity: two receipts with the same key are only "printed the same way". It is computed once
/// when a revision is published and stored with its version; a new rule needs a new version and a backfill, never an in-place change.
/// </summary>
public static class PrintedMerchantKey
{
    public const string Version = "pmk1";
    public const string Prefix = Version + ":";
    /// <summary>Upper bound of a key: a 240-character printed name and a 400-character printed address fit.</summary>
    public const int MaxLength = 700;

    /// <summary>The key, or null when there is no printed merchant name to group on (the receipt stays in the unknown group).</summary>
    public static string? Of(string? name, string? address)
    {
        var nameKey = RetailerNormalizer.NameKey(Clean(name, 240));
        if (nameKey is null) return null;
        var printedAddress = Clean(address, 400);
        var key = $"{Prefix}{nameKey}|{AddressNormalizer.Normalize(printedAddress)}|{AddressNormalizer.Locality(printedAddress)}";
        return key.Length > MaxLength ? key[..MaxLength] : key;
    }

    /// <summary>True when the text is shaped like a key of the current version (what a client may send back as a group).</summary>
    public static bool IsCurrent(string? key) => key is { Length: > 5 and <= MaxLength } && key.StartsWith(Prefix, StringComparison.Ordinal) &&
        !key.Any(char.IsControl);

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        return cleaned.Length == 0 ? null : cleaned.Length > max ? cleaned[..max] : cleaned;
    }
}
