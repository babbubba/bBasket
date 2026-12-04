using System.Text.Json;
using bBasket.Api.Catalog;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace bBasket.Api;

/// <summary>
/// Reads a JSON request body with a size bound before it is parsed: a body over the bound is refused (413 <c>payload_too_large</c>)
/// on its declared length or on the bytes actually read (chunked), without buffering more; an empty, malformed or <c>null</c> body,
/// an unknown member or another content type is a 400 <c>invalid_body</c>. Binding runs before endpoint filters, so the outcome is
/// kept and raised by the handler inside the error filter.
/// </summary>
internal static class BoundedJsonBody
{
    public static async ValueTask<(T? Value, int Status, string? Code)> ReadAsync<T>(HttpContext http, int maxBytes) where T : class
    {
        if (http.Request.ContentLength > maxBytes) return (null, StatusCodes.Status413PayloadTooLarge, "payload_too_large");
        if (!http.Request.HasJsonContentType()) return (null, StatusCodes.Status400BadRequest, "invalid_body");
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, http.RequestAborted)) > 0)
        {
            if (buffer.Length + read > maxBytes) return (null, StatusCodes.Status413PayloadTooLarge, "payload_too_large");
            buffer.Write(chunk, 0, read);
        }
        if (buffer.Length == 0) return (null, StatusCodes.Status400BadRequest, "invalid_body");
        try
        {
            var options = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
            var value = JsonSerializer.Deserialize<T>(buffer.ToArray(), options);
            return value is null ? (null, StatusCodes.Status400BadRequest, "invalid_body") : (value, 0, null);
        }
        catch (JsonException)
        {
            return (null, StatusCodes.Status400BadRequest, "invalid_body");
        }
    }
}

/// <summary>
/// The body of a POST read (store or chain search): at most <see cref="MaxBodyBytes"/>, read with <see cref="BoundedJsonBody"/>.
/// <see cref="Body"/> raises the bound or parse error as a catalog problem (400/413) inside the endpoint's error filter.
/// </summary>
internal sealed class SearchBody<T> where T : class
{
    /// <summary>A query of 200 characters, a chain id and a cursor fit in well under 4 KiB.</summary>
    public const int MaxBodyBytes = 4 * 1024;

    private T? value;
    private int status;
    private string? code;

    public T Body() => code is null ? value! : throw new CatalogApiException(status, code);

    public static async ValueTask<SearchBody<T>> BindAsync(HttpContext http)
    {
        var (value, status, code) = await BoundedJsonBody.ReadAsync<T>(http, MaxBodyBytes);
        return new SearchBody<T> { value = value, status = status, code = code };
    }
}
