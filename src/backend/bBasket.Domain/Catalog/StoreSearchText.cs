namespace bBasket.Domain.Catalog;

/// <summary>
/// The single normalized search column of a store and the words of a search query, folded the same way
/// (<see cref="AddressNormalizer.SearchWords"/>): the address key, then the city, postal code and store code words, space separated.
/// A query matches a store when every query word is a substring of this text (one trigram-indexed column, no OR across columns).
/// Words shorter than <see cref="MinWordLength"/> are ignored: they cannot use the trigram index and match almost everything.
/// Search only: never an identity or a lookup key.
/// </summary>
public static class StoreSearchText
{
    public const int MinWordLength = 2;
    public const int MaxWords = 8;
    /// <summary>Upper bound of the column: a 400-character address key plus city, postal code and code words.</summary>
    public const int MaxLength = 700;

    /// <summary>The search text of a store; empty (never null) when it has none of the parts, so a computed row is never visited again.</summary>
    public static string Of(string? normalizedAddress, string? city, string? postalCode, string? storeCode)
    {
        var words = AddressNormalizer.SearchWords(normalizedAddress)
            .Concat(AddressNormalizer.SearchWords(city))
            .Concat(AddressNormalizer.SearchWords(postalCode))
            .Concat(AddressNormalizer.SearchWords(storeCode));
        var text = string.Join(' ', words);
        return text.Length > MaxLength ? text[..MaxLength] : text;
    }

    /// <summary>The distinct usable words of a query (at least <see cref="MinWordLength"/> characters, at most <see cref="MaxWords"/>).</summary>
    public static string[] QueryWords(string? query)
        => AddressNormalizer.SearchWords(query).Where(word => word.Length >= MinWordLength)
            .Distinct(StringComparer.Ordinal).Take(MaxWords).ToArray();
}
