namespace bBasket.Domain.Catalog;

/// <summary>
/// Versioned grouping key of the merchant printed on a receipt (<c>pmk1</c>): <c>pmk1:</c> + normalized printed name
/// (<see cref="RetailerNormalizer.NameKey"/>) + <c>|</c> + street and civic number (<see cref="AddressNormalizer.Normalize"/>) +
/// <c>|</c> + locality (<see cref="AddressNormalizer.Locality"/>: the postal code, or the province code when no postal code is printed).
/// Missing address parts are empty segments, so the same name and street in two postal codes are two keys, never one.
/// It is a text key, never an identity: two receipts with the same key are only "printed the same way". It is computed once
/// when a revision is published and stored with its version; a new rule needs a new version and a backfill, never an in-place change.
/// The key is server-side only: clients group and filter by its opaque <see cref="Handle"/>.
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

    /// <summary>True when the text is shaped like a key of the current version.</summary>
    public static bool IsCurrent(string? key) => key is { Length: > 5 and <= MaxLength } && key.StartsWith(Prefix, StringComparison.Ordinal) &&
        !key.Any(char.IsControl);

    /// <summary>
    /// Key versions older than <see cref="Version"/> that the backfill may replace (a version only ever increases: the database refuses a
    /// lower one). Empty while <c>pmk1</c> is the only version.
    /// </summary>
    public static readonly string[] SupersededVersions = [];

    /// <summary>Length of a <see cref="Handle"/>: 128 bits in unpadded base64url.</summary>
    public const int HandleLength = 22;

    /// <summary>
    /// The opaque handle a client sees instead of the key (the key holds printed name and address and never leaves the server):
    /// base64url(SHA-256(workspace id | key)) truncated to 128 bits. Scoped by workspace, so equal keys of two workspaces have
    /// different handles; null when there is no key. Persisted next to the key and changed only together with it.
    /// </summary>
    public static string? Handle(Guid workspaceId, string? key)
    {
        if (key is null) return null;
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{workspaceId:D}|{key}"), hash);
        return System.Buffers.Text.Base64Url.EncodeToString(hash[..16]);
    }

    /// <summary>True when the text is shaped like a handle (22 base64url characters): what a client may send back as a group.</summary>
    public static bool IsHandle(string? value) => value is { Length: HandleLength } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        return cleaned.Length == 0 ? null : cleaned.Length > max ? cleaned[..max] : cleaned;
    }
}
