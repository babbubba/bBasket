using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace bBasket.Infrastructure.Ai;

/// <summary>Prices are USD as published by the catalog (per token, per image, per request); null = missing, never zero.</summary>
internal sealed record OpenRouterPricing(decimal? Prompt, decimal? Completion, decimal? Image, decimal? Request, decimal? InputCacheRead);

/// <summary>
/// The catalog's <c>reasoning</c> object of a model: Mandatory = reasoning cannot be turned off, DefaultEnabled = the model reasons
/// when the request says nothing, SupportsMaxTokens = a reasoning token budget is accepted, SupportedEfforts = effort levels the
/// model declares (empty when it declares none).
/// </summary>
internal sealed record OpenRouterReasoning(bool Mandatory, bool DefaultEnabled, bool SupportsMaxTokens, IReadOnlyList<string> SupportedEfforts);

internal sealed record OpenRouterModel(string Id, string Name, IReadOnlyList<string> InputModalities,
    IReadOnlyList<string> OutputModalities, IReadOnlyList<string> SupportedParameters, int? ContextLength,
    int? MaxCompletionTokens, OpenRouterPricing Pricing, DateTimeOffset? ExpirationDate, string? CanonicalSlug = null,
    OpenRouterReasoning? Reasoning = null)
{
    public bool Supports(string parameter) => SupportedParameters.Contains(parameter, StringComparer.Ordinal);

    /// <summary>True when the model accepts the unified <c>reasoning</c> request parameter (declared object or parameter).</summary>
    public bool SupportsReasoning => Reasoning is not null || Supports("reasoning");
}

/// <summary>Stale = the last refresh failed and this is the previous answer; FetchedAt is when it was actually fetched.</summary>
internal sealed record OpenRouterCatalogSnapshot(IReadOnlyList<OpenRouterModel> Models, DateTimeOffset FetchedAt, bool Stale,
    string? ErrorCode);

/// <summary>One endpoint of <c>GET /endpoints/zdr</c>: ModelId is the model permaslug; Free = zero prompt and completion price.</summary>
internal sealed record OpenRouterZdrEndpoint(string ModelId, bool Free, IReadOnlyList<string> SupportedParameters);

/// <summary>
/// Whether a model can be served under the configured data policy (ADR-33, ADR-35): by default zdr and data_collection deny,
/// always require_parameters. Advisory only: Unknown when the ZDR list is not available or does not apply (permissive mode), never
/// a reason to refuse a selection.
/// </summary>
public enum AiDataPolicyStatus { Unknown, Compliant, NoCompliantEndpoint }

public sealed record AiDataPolicy(AiDataPolicyStatus Status, string? Reason);

internal static class OpenRouterDataPolicy
{
    /// <summary>
    /// The ZDR list is keyed by permaslug. A list entry belongs to the model when it equals the model id or canonical slug, or is that id
    /// followed by a date-like suffix ("vendor/model" vs "vendor/model-2026-05-01", "vendor/model-20260501"): a version-pinned permaslug of the same model.
    /// </summary>
    internal static bool ModelMatches(string endpointModelId, string baseId, string? canonicalSlug)
        => IsSame(endpointModelId, baseId) || (canonicalSlug is not null && IsSame(endpointModelId, canonicalSlug));

    private static bool IsSame(string endpointModelId, string id)
    {
        if (string.Equals(endpointModelId, id, StringComparison.OrdinalIgnoreCase)) return true;
        if (endpointModelId.Length <= id.Length + 1 || !endpointModelId.StartsWith(id + "-", StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = endpointModelId[(id.Length + 1)..];
        return suffix.Length >= 4 && suffix.All(character => char.IsAsciiDigit(character) || character == '-');
    }

    public static AiDataPolicy Evaluate(OpenRouterModel model, IReadOnlyList<OpenRouterZdrEndpoint>? zdr,
        AiDataMode mode = AiDataMode.Protected)
    {
        // Permissive: any endpoint of the model may serve it, so the ZDR list proves nothing either way. Never flagged as incompatible
        // (the public metadata gives no complete endpoint list without an extra call per model); a provider-side refusal still maps to
        // NoCompliantEndpoint at run time.
        if (mode == AiDataMode.Permissive) return new(AiDataPolicyStatus.Unknown, "data_policy_permissive");
        if (zdr is null) return new(AiDataPolicyStatus.Unknown, "zdr_list_unavailable");
        var variant = model.Id.IndexOf(':', StringComparison.Ordinal);
        var baseId = variant > 0 ? model.Id[..variant] : model.Id;
        var free = variant > 0 && string.Equals(model.Id[(variant + 1)..], "free", StringComparison.OrdinalIgnoreCase);
        // A ":free" variant is served only by the zero-priced endpoints of the model; the other variants route over the paid ones.
        var endpoints = zdr.Where(endpoint => ModelMatches(endpoint.ModelId, baseId, model.CanonicalSlug) && endpoint.Free == free).ToArray();
        if (endpoints.Length == 0) return new(AiDataPolicyStatus.NoCompliantEndpoint, free ? "no_zdr_endpoint_free_variant" : "no_zdr_endpoint");
        // require_parameters: the endpoint must accept what the adapter sends (response_format, json_schema, temperature).
        var required = new List<string> { "response_format" };
        if (model.Supports("structured_outputs")) required.Add("structured_outputs");
        if (model.Supports("temperature")) required.Add("temperature");
        return endpoints.Any(endpoint => required.All(parameter => endpoint.SupportedParameters.Contains(parameter, StringComparer.Ordinal)))
            ? new(AiDataPolicyStatus.Compliant, null)
            : new(AiDataPolicyStatus.NoCompliantEndpoint, "zdr_endpoint_parameters_unsupported");
    }
}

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

/// <summary>Warnings are advisory sanitized codes (reasoning default on, mandatory reasoning, budget above the model limit, ...); never blocking.</summary>
public sealed record AiSpecialistCompatibility(AiSpecialist Specialist, AiCompatibilityStatus Status, string? Reason,
    IReadOnlyList<string>? Warnings = null);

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
        var warnings = Warnings(model, specialist);
        if (specialist == AiSpecialist.ReceiptTranscriber)
            return new(specialist, AiCompatibilityStatus.Declared, "transcriber_contract_unverified", warnings);
        return new(specialist, AiCompatibilityStatus.Declared, model.Supports("structured_outputs") ? "structured_outputs"
            : model.Supports("response_format") ? "json_object" : "plain_text_json", warnings);
    }

    public const string ReasoningDefaultOn = "reasoning_default_on";
    public const string ReasoningMandatory = "reasoning_mandatory_off_incompatible";
    public const string MaxCompletionBelowBudget = "max_completion_below_contract_budget";
    public const string NoStructuredOutputs = "structured_outputs_unsupported";

    /// <summary>Warning codes of the reasoning and generation budget for a model on a specialist (advisory, never an incompatibility).</summary>
    public static string[] Warnings(OpenRouterModel model, AiSpecialist specialist)
    {
        var warnings = new List<string>();
        if (model.Reasoning is { Mandatory: true }) warnings.Add(ReasoningMandatory);
        else if (model.Reasoning is { DefaultEnabled: true }) warnings.Add(ReasoningDefaultOn);
        if (model.MaxCompletionTokens is { } max && max < AiContracts.DefaultMaxOutputTokens(specialist, AiProviderKind.OpenRouter))
            warnings.Add(MaxCompletionBelowBudget);
        if (!model.Supports("structured_outputs")) warnings.Add(NoStructuredOutputs);
        return warnings.ToArray();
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
    private readonly SemaphoreSlim zdrGate = new(1, 1);
    private (IReadOnlyList<OpenRouterZdrEndpoint>? Endpoints, DateTimeOffset At)? zdrCache;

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
        zdrCache = null;
    }

    /// <summary>
    /// The public list of zero-data-retention endpoints, cached like the model list (a failed fetch is cached as unknown for the
    /// minimum refresh interval). Only read for the admin listing, never per invocation; null = not known.
    /// </summary>
    public async Task<IReadOnlyList<OpenRouterZdrEndpoint>?> GetZdrEndpointsAsync(CancellationToken cancellationToken)
    {
        if (zdrCache is { } fresh && clock.GetUtcNow() - fresh.At < (fresh.Endpoints is null ? MinRefreshInterval : Ttl)) return fresh.Endpoints;
        await zdrGate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow();
            if (zdrCache is { } again && now - again.At < (again.Endpoints is null ? MinRefreshInterval : Ttl)) return again.Endpoints;
            var started = Interlocked.Read(ref generation);
            IReadOnlyList<OpenRouterZdrEndpoint>? endpoints = null;
            try
            {
                if (connection() is { } current)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, current.BaseUrl + "/endpoints/zdr");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.ApiKey!);
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
                    if (response.IsSuccessStatusCode) endpoints = ParseZdr(await response.Content.ReadAsByteArrayAsync(cancellationToken));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception) { endpoints = null; /* advisory data: any failure is "unknown" */ }
            if (Interlocked.Read(ref generation) == started) zdrCache = (endpoints, clock.GetUtcNow());
            return endpoints;
        }
        finally { zdrGate.Release(); }
    }

    /// <summary>Parses <c>{"data":[{"model_id","pricing":{"prompt","completion"},"supported_parameters"}]}</c>; null when the shape is not that.</summary>
    internal static IReadOnlyList<OpenRouterZdrEndpoint>? ParseZdr(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array) return null;
            var endpoints = new List<OpenRouterZdrEndpoint>();
            var items = 0;
            foreach (var item in data.EnumerateArray())
            {
                items++;
                if (item.ValueKind != JsonValueKind.Object || Text(item, "model_id") is not { } modelId) continue;
                var pricing = item.TryGetProperty("pricing", out var p) ? p : default;
                endpoints.Add(new OpenRouterZdrEndpoint(modelId, Price(pricing, "prompt") == 0 && Price(pricing, "completion") == 0,
                    Strings(item, "supported_parameters")));
            }
            // Items without a model id mean an unexpected shape, not "no endpoint": report unknown rather than a false warning.
            return items > 0 && endpoints.Count == 0 ? null : endpoints;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The last known state without any network call (null before the first fetch).</summary>
    public OpenRouterCatalogSnapshot? Current => cache is { } snapshot ? snapshot with { ErrorCode = lastError, Stale = lastError is not null } : null;

    public bool SupportsTemperature(string modelId)
        => cache?.Models.FirstOrDefault(model => model.Id == modelId) is { } found && found.Supports("temperature");

    /// <summary>True/false from the cached catalog entry; null = the model is not (yet) in the cache, which the adapter treats as "send it".</summary>
    public bool? SupportsReasoning(string modelId)
        => cache?.Models.FirstOrDefault(model => model.Id == modelId) is { } found ? found.SupportsReasoning : null;

    /// <summary>The cached catalog entry of a model, without any network call.</summary>
    public OpenRouterModel? CachedModel(string modelId) => cache?.Models.FirstOrDefault(model => model.Id == modelId);

    /// <summary>
    /// Protected-mode preflight (ADR-35). The public ZDR list is advisory (keyed by permaslug, may lag), and OpenRouter enforces
    /// zdr:true and data_collection:deny server-side on every request, so this refuses a call (false) only when the answer is definite:
    /// the catalog is fresh (not stale), the model is positively listed in it, the ZDR list was fetched fresh, and no ZDR endpoint
    /// matches the model (see <see cref="OpenRouterDataPolicy.ModelMatches"/>). Anything else (no cached entry, stale catalog, ZDR list
    /// unavailable or timed out, permissive mode) returns true and OpenRouter decides. A timeout is remembered for the minimum
    /// refresh interval so later calls do not wait again.
    /// </summary>
    public async Task<bool> HasCompliantEndpointAsync(string modelId, AiDataMode mode, CancellationToken cancellationToken)
    {
        if (mode == AiDataMode.Permissive) return true;
        if (Current is not { Stale: false }) return true;
        if (CachedModel(modelId) is not { } entry) return true;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        IReadOnlyList<OpenRouterZdrEndpoint>? zdr;
        try { zdr = await GetZdrEndpointsAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            zdrCache = (null, clock.GetUtcNow());
            return true;
        }
        var policy = OpenRouterDataPolicy.Evaluate(entry, zdr, mode);
        return !(policy.Status == AiDataPolicyStatus.NoCompliantEndpoint && policy.Reason is { } reason &&
                 reason.StartsWith("no_zdr_endpoint", StringComparison.Ordinal));
    }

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
                    Price(pricing, "request"), Price(pricing, "input_cache_read")), Expiry(item), Text(item, "canonical_slug"),
                ReadReasoning(item));
            if (IsActivatable(model)) models.Add(model);
        }
        return models;
    }

    /// <summary>The <c>reasoning</c> capability object; null when the model declares none (an absent or non-object value).</summary>
    internal static OpenRouterReasoning? ReadReasoning(JsonElement item)
    {
        if (!item.TryGetProperty("reasoning", out var reasoning) || reasoning.ValueKind != JsonValueKind.Object) return null;
        bool Flag(string name) => reasoning.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        // Effort names are lowercase words ("low", "medium", "high", "minimal", "xhigh", ...): anything else is ignored, never forwarded.
        var efforts = Strings(reasoning, "supported_efforts").Where(effort => EffortPattern().IsMatch(effort)).Distinct().ToArray();
        return new OpenRouterReasoning(Flag("mandatory"), Flag("default_enabled"), Flag("supports_max_tokens"), efforts);
    }

    [GeneratedRegex("^[a-z]{3,16}$", RegexOptions.CultureInvariant)]
    private static partial Regex EffortPattern();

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
