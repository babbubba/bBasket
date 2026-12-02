using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace bBasket.Infrastructure.Ai;

public enum AiLookupStatus { Found, NotFound, Unavailable }

/// <summary>
/// Exact post-hoc metering of one generation (OpenRouter GET /generation). CostUsd is total_cost (the amount charged, same
/// meaning as usage.cost); UpstreamCostUsd is upstream_inference_cost (only for BYOK, otherwise usually null). Every field is
/// nullable: absent is unknown, never zero.
/// </summary>
public sealed record AiGenerationDetails(decimal? CostUsd, decimal? UpstreamCostUsd, long? InputTokens, long? OutputTokens,
    long? ReasoningTokens, long? CachedTokens, string? ActualModel, string? UpstreamProvider);

public sealed record AiGenerationLookupResult(AiLookupStatus Status, AiGenerationDetails? Details = null)
{
    public static AiGenerationLookupResult Unavailable { get; } = new(AiLookupStatus.Unavailable);
    public static AiGenerationLookupResult NotFound { get; } = new(AiLookupStatus.NotFound);
}

/// <summary>Consumption of the deployment's own key (OpenRouter GET /key). Limit remaining is the KEY limit, never the account credit.</summary>
public sealed record AiKeyStatus(decimal? UsageUsd, decimal? UsageDailyUsd, decimal? UsageMonthlyUsd, decimal? LimitUsd,
    decimal? LimitRemainingUsd, bool? IsFreeTier);

/// <summary>Reconciliation seam (OR08): exact cost per generation id and key-level consumption, both read with the deploy key.</summary>
public interface IAiGenerationCostLookup
{
    /// <summary>False for the no-op default (cloud provider not enabled in this deployment).</summary>
    bool Available { get; }
    Task<AiGenerationLookupResult> LookupAsync(string generationId, CancellationToken cancellationToken);
    Task<AiKeyStatus?> GetKeyStatusAsync(CancellationToken cancellationToken);
}

internal sealed class NoopAiGenerationCostLookup : IAiGenerationCostLookup
{
    public bool Available => false;
    public Task<AiGenerationLookupResult> LookupAsync(string generationId, CancellationToken cancellationToken)
        => Task.FromResult(AiGenerationLookupResult.Unavailable);

    public Task<AiKeyStatus?> GetKeyStatusAsync(CancellationToken cancellationToken) => Task.FromResult<AiKeyStatus?>(null);
}

/// <summary>
/// Real lookup against the fixed OpenRouter endpoint. Read-only GETs, never billed, never retried here (the Quartz job retries
/// later). The key is only sent as the Authorization header; bodies and key are never logged.
/// </summary>
internal sealed partial class OpenRouterGenerationLookup : IAiGenerationCostLookup, IDisposable
{
    private readonly HttpClient http;
    private readonly Func<AiProviderConnection?> connection;

    public OpenRouterGenerationLookup(HttpClient http, string apiKey)
        : this(http, () => new AiProviderConnection(OpenRouterProvider.BaseUrl, apiKey, 0))
    {
    }

    /// <param name="connection">Resolved at every call from the current settings (ADR-34); null = not configured.</param>
    public OpenRouterGenerationLookup(HttpClient http, Func<AiProviderConnection?> connection)
    {
        this.http = http;
        this.connection = connection;
    }

    /// <summary>True while the provider is enabled and has a key: a change in the admin panel applies to the next call.</summary>
    public bool Available => connection() is not null;
    public void Dispose() => http.Dispose();

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex GenerationIdPattern();

    public async Task<AiGenerationLookupResult> LookupAsync(string generationId, CancellationToken cancellationToken)
    {
        // The id is data that came from a provider response: never put an unvalidated value into a URL.
        if (!GenerationIdPattern().IsMatch(generationId)) return AiGenerationLookupResult.NotFound;
        var (status, body) = await GetAsync("/generation?id=" + Uri.EscapeDataString(generationId), cancellationToken);
        if (status == HttpStatusCode.NotFound) return AiGenerationLookupResult.NotFound;
        if (status != HttpStatusCode.OK || body is null) return AiGenerationLookupResult.Unavailable;
        try
        {
            using var document = JsonDocument.Parse(body);
            return Parse(document.RootElement);
        }
        catch (JsonException) { return AiGenerationLookupResult.Unavailable; }
    }

    public async Task<AiKeyStatus?> GetKeyStatusAsync(CancellationToken cancellationToken)
    {
        var (status, body) = await GetAsync("/key", cancellationToken);
        if (status != HttpStatusCode.OK || body is null) return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            var data = Data(document.RootElement);
            if (data.ValueKind != JsonValueKind.Object) return null;
            return new AiKeyStatus(Decimal(data, "usage"), Decimal(data, "usage_daily"), Decimal(data, "usage_monthly"),
                Decimal(data, "limit"), Decimal(data, "limit_remaining"),
                data.TryGetProperty("is_free_tier", out var free) && free.ValueKind is JsonValueKind.True or JsonValueKind.False
                    ? free.GetBoolean() : null);
        }
        catch (JsonException) { return null; }
    }

    internal static AiGenerationLookupResult Parse(JsonElement root)
    {
        var data = Data(root);
        if (data.ValueKind != JsonValueKind.Object) return AiGenerationLookupResult.Unavailable;
        var details = new AiGenerationDetails(Decimal(data, "total_cost"), Decimal(data, "upstream_inference_cost"),
            Long(data, "tokens_prompt") ?? Long(data, "native_tokens_prompt"),
            Long(data, "tokens_completion") ?? Long(data, "native_tokens_completion"),
            Long(data, "native_tokens_reasoning"), Long(data, "native_tokens_cached"),
            Text(data, "model"), Text(data, "provider_name"));
        // A record without any cost is not an answer: the generation may not be indexed yet.
        return details.CostUsd is null ? AiGenerationLookupResult.Unavailable : new AiGenerationLookupResult(AiLookupStatus.Found, details);
    }

    private async Task<(HttpStatusCode? Status, byte[]? Body)> GetAsync(string pathAndQuery, CancellationToken cancellationToken)
    {
        if (connection() is not { } current) return (null, null);
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, current.BaseUrl + pathAndQuery);
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.ApiKey!);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
            return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return (null, null); }
        catch (Exception exception) when (exception is HttpRequestException or IOException) { return (null, null); }
    }

    private static JsonElement Data(JsonElement root)
        => root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Long(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) &&
           number >= 0 ? number : null;

    private static decimal? Decimal(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind == JsonValueKind.Number) return value.TryGetDecimal(out var number) && number >= 0 ? number : null;
        return value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var parsed) && parsed >= 0 ? parsed : null;
    }
}
