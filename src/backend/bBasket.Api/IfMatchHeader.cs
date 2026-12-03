using System.Globalization;

namespace bBasket.Api;

/// <summary>Outcome of reading the strong <c>If-Match</c> version header.</summary>
internal enum IfMatchState { Present, Missing, Invalid }

/// <summary>
/// The one parser of the strong <c>If-Match: "&lt;version&gt;"</c> header used by every versioned write (catalog, AI settings, budget,
/// storage). Each module maps <see cref="IfMatchState.Missing"/> to 428 <c>if_match_required</c> and <see cref="IfMatchState.Invalid"/> to
/// 400 <c>invalid_if_match</c> with its own exception type; the ETag written back is <see cref="Format"/>.
/// </summary>
internal static class IfMatchHeader
{
    public static IfMatchState Read(HttpRequest request, out long version, long minimum = 0)
    {
        version = 0;
        var values = request.Headers.IfMatch;
        if (values.Count == 0) return IfMatchState.Missing;
        if (values.Count != 1 || values[0] is not { Length: >= 3 } value || value[0] != '"' || value[^1] != '"' ||
            !long.TryParse(value.AsSpan(1, value.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out version) || version < minimum)
            return IfMatchState.Invalid;
        return IfMatchState.Present;
    }

    /// <summary>The strong ETag of a version: the number between double quotes.</summary>
    public static string Format(long version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";
}
