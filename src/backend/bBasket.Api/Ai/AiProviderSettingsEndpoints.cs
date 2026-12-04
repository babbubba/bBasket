using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using bBasket.Api.Security;
using bBasket.Infrastructure.Ai;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Ai;

/// <summary>
/// Admin panel settings of the AI providers (ADR-34): URL, enabled flag and a write-only API key for OpenRouter and Sparky.
/// The key is accepted on PUT and in the test body, stored protected, and never returned, logged or echoed in an error.
/// Concurrency follows the other AI admin endpoints: a strong ETag with the settings version, If-Match on writes.
/// </summary>
internal static class AiProviderSettingsEndpoints
{
    public const string TestRateLimit = "basket-ai-provider-test";

    public static IServiceCollection AddAiProviderSettingsRateLimit(this IServiceCollection services)
        => services.AddRateLimiter(options => options.AddPolicy(TestRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
            context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "no-address",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 6, QueueLimit = 0, Window = TimeSpan.FromMinutes(1) })));

    public static void MapAiProviderSettings(this RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/admin/ai/providers/{provider}/settings").RequireAuthorization(BasketPolicies.AiConfigurationAdmin)
            .WithTags("AI provider settings").AddEndpointFilter(HandleErrorAsync);
        settings.MapGet("", GetAsync).WithSummary("URL, enabled flag and key status of a provider (OpenRouter or Sparky); never the key.")
            .Produces<ProviderSettingsDto>().ProducesProblem(400).ProducesProblem(403);
        settings.MapPut("", SaveAsync).WithSummary(
                "Save URL, enabled flag and the key operation apiKeyAction (keep, replace with the write-only apiKey, remove, useDeployment); If-Match with the current version. Keeping the key on a URL with another host is refused (api_key_required). OpenRouter only: dataMode protected (default) or permissive; permissive needs acknowledgeDataMode=true (data_mode_ack_required) and lets endpoints that may retain or use the requests serve them.")
            .Produces<ProviderSettingsDto>().Accepts<SaveProviderSettings>("application/json")
            .ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428);
        settings.MapDelete("", ResetAsync).WithSummary("Drop the admin-panel override: the deployment configuration (ai.env, key file) applies again. If-Match with the current version.")
            .Produces<ProviderSettingsDto>().ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(412).ProducesProblem(428);
        settings.MapPost("/test", TestAsync).RequireRateLimiting(TestRateLimit).WithSummary(
                "Free connection test (OpenRouter GET /key, Sparky GET /models) of the saved settings, or of the url/apiKey in the body without saving them. Returns outcome and latency only. Rate limited.")
            .Produces<ConnectionTestDto>().Accepts<TestProviderConnection>("application/json")
            .ProducesProblem(400).ProducesProblem(403).ProducesProblem(409).ProducesProblem(422).ProducesProblem(429);
    }

    private static IResult GetAsync(string provider, AiProviderSettingsStore store, HttpContext http)
        => Result(store.Get(ParseProvider(provider)), http);

    private static JsonSerializerOptions? strictBodyJson;

    /// <summary>
    /// The application's JSON options with duplicate properties refused: on a consent flag such as acknowledgeDataMode, a body
    /// read "last one wins" here and "first one wins" by a proxy or a log would disagree about what the administrator sent.
    /// </summary>
    private static JsonSerializerOptions StrictBodyJson(HttpContext http)
        => strictBodyJson ??= new JsonSerializerOptions(http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions)
        {
            AllowDuplicateProperties = false
        };

    // The body is read here (not by parameter binding) so that a malformed document, an unknown apiKeyAction, an unexpected or a
    // repeated member is a 400 with a stable code like every other error of this API, and never reaches the generic exception handler.
    private static async Task<T?> ReadBodyAsync<T>(HttpContext http, CancellationToken token) where T : class
    {
        if (http.Request.ContentLength == 0 || !http.Request.HasJsonContentType()) return null;
        try { return await http.Request.ReadFromJsonAsync<T>(StrictBodyJson(http), token); }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or BadHttpRequestException)
        {
            throw new AiConfigurationException(400, "invalid_settings");
        }
    }

    private static async Task<IResult> SaveAsync(string provider, HttpContext http, RequestActor actor,
        AiProviderSettingsStore store, CancellationToken token)
    {
        var kind = ParseProvider(provider);
        var request = await ReadBodyAsync<SaveProviderSettings>(http, token);
        if (request is null) throw new AiConfigurationException(400, "invalid_settings");
        var version = ReadIfMatch(http);
        var action = (request.ApiKeyAction ?? ApiKeyActionDto.Keep) switch
        {
            ApiKeyActionDto.Replace => AiApiKeyAction.Replace,
            ApiKeyActionDto.Remove => AiApiKeyAction.Remove,
            ApiKeyActionDto.UseDeployment => AiApiKeyAction.UseDeployment,
            _ => AiApiKeyAction.Keep
        };
        var dataMode = request.DataMode switch
        {
            DataModeDto.Protected => AiDataMode.Protected,
            DataModeDto.Permissive => AiDataMode.Permissive,
            _ => (AiDataMode?)null
        };
        var change = new AiProviderSettingsChange(request.Url, request.Enabled, action, request.ApiKey, dataMode,
            request.AcknowledgeDataMode == true);
        return Result(await store.SaveAsync(kind, change, version, actor.UserId, actor.SecurityStamp, token), http);
    }

    private static async Task<IResult> ResetAsync(string provider, HttpContext http, RequestActor actor, AiProviderSettingsStore store,
        CancellationToken token)
    {
        var kind = ParseProvider(provider);
        return Result(await store.ResetAsync(kind, ReadIfMatch(http), actor.UserId, actor.SecurityStamp, token), http);
    }

    private static async Task<IResult> TestAsync(string provider, HttpContext http, AiProviderConnectionTester tester,
        CancellationToken token)
    {
        var kind = ParseProvider(provider);
        var request = await ReadBodyAsync<TestProviderConnection>(http, token);
        var result = await tester.TestAsync(kind, request?.Url, request?.ApiKey, token);
        return TypedResults.Ok(new ConnectionTestDto(result.Ok, result.Status, result.HttpStatus, result.LatencyMs));
    }

    private static IResult Result(AiProviderSettingsView view, HttpContext http)
    {
        http.Response.Headers.ETag = $"\"{view.Version.ToString(CultureInfo.InvariantCulture)}\"";
        return TypedResults.Ok(ProviderSettingsDto.From(view));
    }

    private static AiProviderKind ParseProvider(string value)
    {
        if (Enum.TryParse<AiProviderKind>(value, ignoreCase: true, out var kind) && Enum.IsDefined(kind) && !int.TryParse(value, out _))
        {
            return kind;
        }
        throw new AiConfigurationException(400, "invalid_provider");
    }

    private static long ReadIfMatch(HttpContext http) => IfMatchHeader.Read(http.Request, out var version) switch
    {
        IfMatchState.Missing => throw new AiConfigurationException(428, "if_match_required"),
        IfMatchState.Invalid => throw new AiConfigurationException(400, "invalid_if_match"),
        _ => version
    };

    private static async ValueTask<object?> HandleErrorAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        try { return await next(context); }
        catch (AiConfigurationException exception)
        {
            return TypedResults.Problem(statusCode: exception.Status,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
    }

    /// <summary>What to do with the stored API key.</summary>
    [JsonConverter(typeof(StrictApiKeyActionConverter))]
    private enum ApiKeyActionDto
    {
        /// <summary>Leave the key as it is.</summary>
        [JsonStringEnumMemberName("keep")] Keep,
        /// <summary>Store the key sent in apiKey.</summary>
        [JsonStringEnumMemberName("replace")] Replace,
        /// <summary>No key (llama.cpp without authentication).</summary>
        [JsonStringEnumMemberName("remove")] Remove,
        /// <summary>Use the key of the deployment (key file) again.</summary>
        [JsonStringEnumMemberName("useDeployment")] UseDeployment
    }

    private sealed class StrictApiKeyActionConverter : JsonStringEnumConverter<ApiKeyActionDto>
    {
        public StrictApiKeyActionConverter() : base(null, allowIntegerValues: false) { }
    }

    /// <summary>
    /// Data-retention policy of the OpenRouter provider (ADR-35): protected = data_collection deny + zdr true (default); permissive =
    /// data_collection allow + zdr false (endpoints that may retain or use the requests, receipt photos included).
    /// </summary>
    [JsonConverter(typeof(StrictDataModeConverter))]
    private enum DataModeDto
    {
        [JsonStringEnumMemberName("protected")] Protected,
        [JsonStringEnumMemberName("permissive")] Permissive
    }

    private sealed class StrictDataModeConverter : JsonStringEnumConverter<DataModeDto>
    {
        public StrictDataModeConverter() : base(null, allowIntegerValues: false) { }
    }

    /// <summary>
    /// ApiKey is write-only (only read with apiKeyAction=replace) and never appears in any response. apiKeyAction defaults to keep.
    /// dataMode (OpenRouter only; 400 data_mode_not_supported for Sparky) absent = keep the current mode (protected on a first save);
    /// moving to permissive requires acknowledgeDataMode=true (422 data_mode_ack_required otherwise).
    /// </summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SaveProviderSettings(string? Url, bool? Enabled, ApiKeyActionDto? ApiKeyAction, string? ApiKey,
        DataModeDto? DataMode = null, bool? AcknowledgeDataMode = null)
    {
        public override string ToString() => nameof(SaveProviderSettings);
    }

    /// <summary>Both fields optional: absent = the saved value. A candidate url/apiKey is used for this call only and never stored.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record TestProviderConnection(string? Url, string? ApiKey)
    {
        public override string ToString() => nameof(TestProviderConnection);
    }

    /// <summary>
    /// State is configured | notConfigured | disabled. Source and the per-value sources are database | deployment | default.
    /// The key is never returned: hasApiKey says whether a usable one exists, apiKeyUnreadable that a stored one can no longer be decrypted.
    /// </summary>
    private sealed record ProviderSettingsDto(string Provider, bool Applicable, string? Url, string? DefaultUrl, bool Enabled, string State,
        string Source, string UrlSource, string EnabledSource, string ApiKeySource, bool HasApiKey, bool ApiKeyUnreadable,
        bool Configured, bool Available, string[] AllowedHosts, long Version, DateTimeOffset? UpdatedAt, Guid? UpdatedBy,
        ConnectionTestRecordDto? LastTest, ProviderDataPolicyDto? DataPolicy)
    {
        public static ProviderSettingsDto From(AiProviderSettingsView view) => new(view.Provider.ToString(), view.Applicable, view.Url,
            view.DefaultUrl, view.Enabled, view.State switch
            {
                AiProviderConfigState.Configured => "configured",
                AiProviderConfigState.Disabled => "disabled",
                _ => "notConfigured"
            }, Lower(view.Source), Lower(view.UrlSource), Lower(view.EnabledSource), Lower(view.ApiKeySource), view.HasApiKey,
            view.ApiKeyUnreadable, view.Configured, view.Available, view.AllowedHosts.ToArray(), view.Version, view.UpdatedAt,
            view.UpdatedBy, view.LastTest is { } test ? new ConnectionTestRecordDto(test.At, test.Ok, test.Status, test.HttpStatus, test.LatencyMs) : null,
            view.DataMode is { } mode ? new ProviderDataPolicyDto(AiDataModes.Name(mode), AiDataModes.DataCollection(mode), AiDataModes.Zdr(mode),
                Lower(view.DataModeSource)) : null);

        private static string Lower(AiSettingsSource source) => source.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// The data-retention policy in force for OpenRouter (null for providers without one): mode protected | permissive, the values
    /// actually sent as provider.data_collection (deny | allow) and provider.zdr, and where the choice comes from (database = saved
    /// from the admin panel, default = protected default). allow_fallbacks=false and require_parameters=true hold in both modes.
    /// </summary>
    private sealed record ProviderDataPolicyDto(string Mode, string DataCollection, bool Zdr, string Source);

    /// <summary>Last test of the saved settings (memory only, cleared when the settings change).</summary>
    private sealed record ConnectionTestRecordDto(DateTimeOffset At, bool Ok, string Status, int? HttpStatus, int LatencyMs);

    private sealed record ConnectionTestDto(bool Ok, string Status, int? HttpStatus, int LatencyMs);
}
