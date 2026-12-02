using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace bBasket.Infrastructure.Ai;

/// <summary>Prices are USD as published by the catalog (per token, per image, per request); null = missing, never zero.</summary>
internal sealed record OpenRouterPricing(decimal? Prompt, decimal? Completion, decimal? Image, decimal? Request, decimal? InputCacheRead);

internal sealed record OpenRouterModel(string Id, string Name, IReadOnlyList<string> InputModalities,
    IReadOnlyList<string> OutputModalities, IReadOnlyList<string> SupportedParameters, int? ContextLength,
    int? MaxCompletionTokens, OpenRouterPricing Pricing, DateTimeOffset? ExpirationDate)
{
    public bool Supports(string parameter) => SupportedParameters.Contains(parameter, StringComparer.Ordinal);
}

/// <summary>Stale = the last refresh failed and this is the previous answer; FetchedAt is when it was actually fetched.</summary>
internal sealed record OpenRouterCatalogSnapshot(IReadOnlyList<OpenRouterModel> Models, DateTimeOffset FetchedAt, bool Stale,
    string? ErrorCode);

internal sealed record OpenRouterRefreshResult(OpenRouterCatalogSnapshot? Snapshot, bool Throttled, TimeSpan RetryAfter);

internal sealed class OpenRouterCatalogException : Exception
{
    public OpenRouterCatalogException(string code) : base(code) => Code = code;
    public string Code { get; }
}

/// <summary>
/// Compatibility of a model with a specialist contract. Declared = the catalog says it fits, nothing proved it; the catalog alone
/// never yields Verified (only the server allowlist of local models or a probe may).
/// </summary>
public enum AiCompatibilityStatus { Incompatible, Declared, Verified }

public sealed record AiSpecialistCompatibility(AiSpecialist Specialist, AiCompatibilityStatus Status, string? Reason);

internal static class OpenRouterCompatibility
{
    private const int MinContextTokens = 8192;

    public static AiSpecialistCompatibility Evaluate(OpenRouterModel model, AiSpecialist specialist, DateTimeOffset now)
    {
        if (model.ExpirationDate is { } expiry && expiry <= now) return new(specialist, AiCompatibilityStatus.Incompatible, "model_expired");
        if (!model.InputModalities.Contains("text", StringComparer.Ordinal))
            return new(specialist, AiCompatibilityStatus.Incompatible, "text_input_missing");
        if (AiContracts.RequiresVision(specialist) && !model.InputModalities.Contains("image", StringComparer.Ordinal))
            return new(specialist, AiCompatibilityStatus.Incompatible, "image_input_missing");
        if (model.ContextLength is < MinContextTokens)
            return new(specialist, AiCompatibilityStatus.Incompatible, "context_too_small");
        if (specialist == AiSpecialist.ReceiptTranscriber)
            return new(specialist, AiCompatibilityStatus.Declared, "transcriber_contract_unverified");
        return new(specialist, AiCompatibilityStatus.Declared, model.Supports("structured_outputs") ? "structured_outputs"
            : model.Supports("response_format") ? "json_object" : "plain_text_json");
    }
}

/// <summary>
/// In-memory cache of the OpenRouter model list. Refreshed at most every 15 minutes on demand, never per invocation; a failed
/// refresh keeps serving the previous answer flagged Stale. Manual refresh is rate-limited.
/// </summary>
internal sealed partial class OpenRouterCatalog
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MinRefreshInterval = TimeSpan.FromSeconds(60);
    private readonly HttpClient http;
    private readonly Func<AiProviderConnection?> connection;
    private readonly TimeProvider clock;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile OpenRouterCatalogSnapshot? cache;
    private DateTimeOffset? lastAttempt;
    private string? lastError;
    private long generation;

    public OpenRouterCatalog(HttpClient http, string apiKey, TimeProvider clock)
        : this(http, () => new AiProviderConnection(OpenRouterProvider.BaseUrl, apiKey, 0), clock)
    {
    }

    /// <param name="connection">Resolved at every fetch from the current settings (ADR-34); null = not configured.</param>
    internal OpenRouterCatalog(HttpClient http, Func<AiProviderConnection?> connection, TimeProvider clock)
    {
        this.http = http;
        this.connection = connection;
        this.clock = clock;
    }

    /// <summary>Forgets the cached list and the last outcome: the URL or the key changed, so the old answer no longer applies.</summary>
    public void Reset()
    {
        // No gate: an in-flight fetch may hold it for the whole HTTP timeout. A fetch that started before the reset must not
        // repopulate the cache with an answer obtained with the old URL or key, hence the generation check in FetchAsync.
        Interlocked.Increment(ref generation);
        cache = null;
        lastAttempt = null;
        lastError = null;
    }

    /// <summary>The last known state without any network call (null before the first fetch).</summary>
    public OpenRouterCatalogSnapshot? Current => cache is { } snapshot ? snapshot with { ErrorCode = lastError, Stale = lastError is not null } : null;

    public bool SupportsTemperature(string modelId)
        => cache?.Models.FirstOrDefault(model => model.Id == modelId) is { } found && found.Supports("temperature");

    /// <summary>Fresh cache, or one refresh when the TTL expired. On failure returns the stale cache; without a cache throws.</summary>
    public async Task<OpenRouterCatalogSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        if (cache is { } fresh && lastError is null && clock.GetUtcNow() - fresh.FetchedAt < Ttl) return fresh;
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            if (cache is { } again && lastError is null && now - again.FetchedAt < Ttl) return again;
            // A failing upstream is not hammered: within the minimum interval the previous outcome is reported again.
            if (lastAttempt is { } attempt && now - attempt < MinRefreshInterval) return Fallback();
            return await FetchAsync(cancellationToken);
        }
        finally { gate.Release(); }
    }

    /// <summary>Manual refresh, at most once per minimum interval (any attempt counts).</summary>
    public async Task<OpenRouterRefreshResult> RefreshAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            if (lastAttempt is { } attempt && now - attempt < MinRefreshInterval)
                return new OpenRouterRefreshResult(Current, true, MinRefreshInterval - (now - attempt));
            try { return new OpenRouterRefreshResult(await FetchAsync(cancellationToken), false, TimeSpan.Zero); }
            catch (OpenRouterCatalogException) { return new OpenRouterRefreshResult(Current, false, TimeSpan.Zero); }
        }
        finally { gate.Release(); }
    }

    private OpenRouterCatalogSnapshot Fallback()
        => Current ?? throw new OpenRouterCatalogException(lastError ?? "catalog_unavailable");

    private async Task<OpenRouterCatalogSnapshot> FetchAsync(CancellationToken cancellationToken)
    {
        lastAttempt = clock.GetUtcNow();
        var started = Interlocked.Read(ref generation);
        try
        {
            // Not configured (no key, disabled): an explicit error, never a request without credentials.
            var current = connection() ?? throw new OpenRouterCatalogException("provider_not_configured");
            using var request = new HttpRequestMessage(HttpMethod.Get, current.BaseUrl + "/models");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.ApiKey!);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new OpenRouterCatalogException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "catalog_unauthorized",
                    HttpStatusCode.TooManyRequests => "catalog_rate_limited",
                    _ => "catalog_unavailable"
                });
            }
            var snapshot = new OpenRouterCatalogSnapshot(Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken)),
                clock.GetUtcNow(), false, null);
            // A reset while this fetch was in flight means the answer belongs to a previous URL or key.
            if (Interlocked.Read(ref generation) == started)
            {
                cache = snapshot;
                lastError = null;
            }
            return snapshot;
        }
        catch (OpenRouterCatalogException exception)
        {
            lastError = exception.Code;
            return Fallback();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            lastError = "catalog_timeout";
            return Fallback();
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            lastError = "catalog_unavailable";
            return Fallback();
        }
        catch (JsonException)
        {
            lastError = "catalog_malformed";
            return Fallback();
        }
    }

    /// <summary>Parses the /models answer, keeping only models an administrator may activate (see <see cref="IsActivatable"/>).</summary>
    internal static IReadOnlyList<OpenRouterModel> Parse(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array) throw new JsonException("Unexpected catalog shape.");
        var models = new List<OpenRouterModel>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || Text(item, "id") is not { } id) continue;
            var architecture = item.TryGetProperty("architecture", out var a) ? a : default;
            var topProvider = item.TryGetProperty("top_provider", out var t) ? t : default;
            var pricing = item.TryGetProperty("pricing", out var p) ? p : default;
            var model = new OpenRouterModel(id, Text(item, "name") ?? id, Strings(architecture, "input_modalities"),
                Strings(architecture, "output_modalities"), Strings(item, "supported_parameters"), Integer(item, "context_length"),
                Integer(topProvider, "max_completion_tokens"),
                new OpenRouterPricing(Price(pricing, "prompt"), Price(pricing, "completion"), Price(pricing, "image"),
                    Price(pricing, "request"), Price(pricing, "input_cache_read")), Expiry(item));
            if (IsActivatable(model)) models.Add(model);
        }
        return models;
    }

    /// <summary>
    /// A slash-qualified, bounded slug that produces text. Meta routers ("openrouter/..."), models without a vendor prefix and
    /// models whose output is not text (image-only generators) are never offered.
    /// </summary>
    internal static bool IsActivatable(OpenRouterModel model)
        => IsValidSlug(model.Id) && model.OutputModalities.Contains("text", StringComparer.Ordinal);

    internal static bool IsValidSlug(string id)
        => id.Contains('/', StringComparison.Ordinal) && !id.StartsWith("openrouter/", StringComparison.OrdinalIgnoreCase) &&
           SlugPattern().IsMatch(id);

    [GeneratedRegex("^[a-z0-9][a-z0-9._/:-]{2,255}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static string[] Strings(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!).ToArray() : [];

    private static int? Integer(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
           value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0 ? number : null;

    /// <summary>Prices arrive as decimal strings; an explicit "0" is free, a missing, negative (dynamic) or unparsable value is unknown.</summary>
    private static decimal? Price(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        decimal parsed;
        var ok = value.ValueKind switch
        {
            JsonValueKind.String => decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed),
            JsonValueKind.Number => value.TryGetDecimal(out parsed),
            _ => (parsed = 0) != 0
        };
        return ok && parsed >= 0 ? parsed : null;
    }

    private static DateTimeOffset? Expiry(JsonElement item)
        => Text(item, "expiration_date") is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : null;
}
