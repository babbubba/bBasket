using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using bBasket.Api.Security;
using bBasket.Infrastructure.Ai;

namespace bBasket.Api.Ai;

internal static partial class AiConfigurationEndpoints
{
    public static void MapAiConfiguration(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin/ai").RequireAuthorization(BasketPolicies.AiConfigurationAdmin)
            .WithTags("AI configuration").AddEndpointFilter(HandleConfigurationErrorAsync);
        admin.MapGet("/providers", (AiConfigurationStore store) =>
            TypedResults.Ok(store.GetProviders().Select(ProviderDto.From).ToArray()))
            .WithSummary("Provider availability, sanitized reason and catalog freshness; never keys or endpoints.");
        admin.MapGet("/models", async (string? provider, AiConfigurationStore store, CancellationToken token) =>
        {
            var entries = await store.DiscoverAsync(ParseProvider(provider), token);
            return TypedResults.Ok(entries.Select(ModelDto.From).ToArray());
        }).WithSummary("List selectable models per provider with capabilities, prices and per-specialist compatibility.");
        admin.MapPost("/models/refresh", async (string? provider, AiConfigurationStore store, HttpContext http, CancellationToken token) =>
        {
            var outcome = await store.RefreshCatalogAsync(ParseProvider(provider) ?? throw new AiConfigurationException(400, "invalid_provider"), token);
            if (outcome.Throttled)
            {
                http.Response.Headers.RetryAfter = outcome.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                return Results.Problem(statusCode: 429, extensions: new Dictionary<string, object?> { ["code"] = "refresh_rate_limited" });
            }
            return Results.Ok(ProviderDto.From(outcome.Status));
        }).WithSummary("Refresh a provider's model catalog (rate-limited; a failure keeps the stale cache).");
        admin.MapPost("/models/probe", ProbeAsync).Produces<AiProbeResult>()
            .WithSummary("Reachability check (kind \"reachability\"): one minimal billed call to the selected OpenRouter model, checking response_format and image support; it does not prove the model fits a specialist contract. No retry, no fallback.");
        admin.MapPost("/models/verify-contract", VerifyContractAsync).Produces<AiVerificationResult>()
            .WithSummary("Contract verification (kind \"contract-verification\"): one billed call with the given reasoning setting and generation budget on a small synthetic input of the specialist's contract (ReceiptExtractor), validated like a production answer; reports finish reason, schema validity, reasoning vs output tokens and headroom. Explicit admin action only.");
        admin.MapGet("/specialists", async (AiConfigurationStore store, HttpContext http, CancellationToken token) =>
            Configuration(await store.GetAsync(token), http)).WithSummary("Get current specialist selections.");
        admin.MapPut("/specialists/{specialist}", SaveAsync).Produces<ConfigurationDto>()
            .WithSummary("Replace a specialist's model selection with an expected configuration version.");
    }

    private static async Task<IResult> ProbeAsync(ProbeRequest? request, AiModelProbe probe, RequestActor actor, ILoggerFactory loggers,
        CancellationToken token)
    {
        if (request is not { Specialist.Length: > 0, Model.Length: > 0 } ||
            !Enum.GetNames<AiSpecialist>().Contains(request.Specialist, StringComparer.Ordinal) ||
            request.Model.Length > 256 || !SlugCharacters().IsMatch(request.Model))
            throw new AiConfigurationException(400, "invalid_model_selection");
        var provider = ParseProvider(request.Provider ?? nameof(AiProviderKind.OpenRouter))!.Value;
        // Billed admin action: who asked, for which specialist and model (no secrets, no content).
        loggers.CreateLogger("bBasket.Api.Ai.Admin").LogInformation("AI reachability probe requested by {ActorId}: {Specialist} on {Model}.",
            actor.UserId, request.Specialist, request.Model);
        return TypedResults.Ok(await probe.RunAsync(Enum.Parse<AiSpecialist>(request.Specialist), provider, request.Model, token));
    }

    private static async Task<IResult> VerifyContractAsync(VerifyRequest? request, AiContractVerification verification, RequestActor actor,
        ILoggerFactory loggers, CancellationToken token)
    {
        if (request is not { Specialist.Length: > 0, Model.Length: > 0 } ||
            !Enum.GetNames<AiSpecialist>().Contains(request.Specialist, StringComparer.Ordinal) ||
            request.Model.Length > 256 || !SlugCharacters().IsMatch(request.Model))
            throw new AiConfigurationException(400, "invalid_model_selection");
        var provider = ParseProvider(request.Provider ?? nameof(AiProviderKind.OpenRouter))!.Value;
        loggers.CreateLogger("bBasket.Api.Ai.Admin").LogInformation("AI contract verification requested by {ActorId}: {Specialist} on {Model}.",
            actor.UserId, request.Specialist, request.Model);
        return TypedResults.Ok(await verification.RunAsync(Enum.Parse<AiSpecialist>(request.Specialist), provider, request.Model,
            ParseReasoning(request.Reasoning), request.MaxOutputTokens, token));
    }

    /// <summary>Absent = null (the store applies the default: explicit Off). Unknown modes are a shape error.</summary>
    private static AiReasoningSetting? ParseReasoning(ReasoningRequest? request)
    {
        if (request is null) return null;
        if (request.Mode is not { Length: > 0 } || !Enum.GetNames<AiReasoningMode>().Contains(request.Mode, StringComparer.Ordinal))
            throw new AiConfigurationException(400, "reasoning_invalid");
        return new AiReasoningSetting(Enum.Parse<AiReasoningMode>(request.Mode), request.Effort, request.MaxTokens);
    }

    private static async Task<IResult> SaveAsync(string specialist, SaveSelection request, HttpContext http,
        RequestActor actor, AiConfigurationStore store, CancellationToken token)
    {
        if (!Enum.GetNames<AiSpecialist>().Contains(specialist, StringComparer.Ordinal) || request.Model is not { Length: > 0 })
            throw new AiConfigurationException(400, "invalid_model_selection");
        AiProviderKind? provider = null;
        if (request.Provider is not null)
        {
            provider = ParseProvider(request.Provider);
            if (provider is null) throw new AiConfigurationException(400, "invalid_model_selection");
        }
        // Local aliases stay short; OpenRouter slugs are vendor/model[:variant] up to 256 characters of a bounded charset.
        var limit = provider == AiProviderKind.OpenRouter ? 256 : 64;
        if (request.Model.Length > limit || (provider == AiProviderKind.OpenRouter && !SlugCharacters().IsMatch(request.Model)))
            throw new AiConfigurationException(400, "invalid_model_selection");

        var state = IfMatchHeader.Read(http.Request, out var version);
        if (state == IfMatchState.Missing) throw new AiConfigurationException(428, "if_match_required");
        if (state == IfMatchState.Invalid) throw new AiConfigurationException(400, "invalid_if_match");

        var updated = await store.SaveAsync(Enum.Parse<AiSpecialist>(specialist), provider, request.Model, ParseReasoning(request.Reasoning),
            request.MaxOutputTokens, version, actor.UserId, actor.SecurityStamp, token);
        return Configuration(updated, http);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.Ok<ConfigurationDto> Configuration(AiConfigurationView value, HttpContext http)
    {
        http.Response.Headers.ETag = $"\"{value.Version.ToString(CultureInfo.InvariantCulture)}\"";
        return TypedResults.Ok(new ConfigurationDto(value.Version,
            value.Selections.Select(row => new SelectionDto(row.Specialist.ToString(), row.Model, row.Provider?.ToString(),
                row.ContractVersion, row.Reasoning is { } reasoning ? new ReasoningDto(reasoning.Mode.ToString(), reasoning.Effort, reasoning.MaxTokens) : null,
                row.MaxOutputTokens, row.ReasoningCode, row.EffectiveMaxOutputTokens)).ToArray()));
    }

    private static async ValueTask<object?> HandleConfigurationErrorAsync(EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (AiConfigurationException exception)
        {
            return TypedResults.Problem(statusCode: exception.Status,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
    }

    private static AiProviderKind? ParseProvider(string? value)
    {
        if (value is null) return null;
        if (Enum.TryParse<AiProviderKind>(value, ignoreCase: true, out var kind) && Enum.IsDefined(kind) &&
            !int.TryParse(value, out _)) return kind;
        throw new AiConfigurationException(400, "invalid_provider");
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._/:-]{0,255}$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugCharacters();

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record SaveSelection(string? Provider, string? Model, ReasoningRequest? Reasoning = null, int? MaxOutputTokens = null);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ReasoningRequest(string? Mode, string? Effort = null, int? MaxTokens = null);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record ProbeRequest(string? Specialist, string? Provider, string? Model);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record VerifyRequest(string? Specialist, string? Provider, string? Model, ReasoningRequest? Reasoning = null,
        int? MaxOutputTokens = null);
    private sealed record PricingDto(decimal? PromptPerMillion, decimal? CompletionPerMillion, decimal? InputCacheReadPerMillion,
        decimal? ImageUsd, decimal? RequestUsd);
    /// <summary>Advisory warning codes: reasoning_default_on, reasoning_mandatory_off_incompatible, max_completion_below_contract_budget, structured_outputs_unsupported.</summary>
    private sealed record CompatibilityDto(string Specialist, string Status, string? Reason, string[] Warnings);
    /// <summary>OpenRouter only (null for local providers). SupportedEfforts = the levels valid for the Effort mode ([] = Effort not available).</summary>
    private sealed record ReasoningCapabilityDto(bool Supported, bool Mandatory, bool DefaultEnabled, bool SupportsMaxTokens, string[] SupportedEfforts);
    /// <summary>OpenRouter only (null for local providers): Unknown | Compliant | NoCompliantEndpoint, advisory, never blocking.</summary>
    private sealed record DataPolicyDto(string Status, string? Reason);
    private sealed record ModelDto(string Model, string Provider, string? Name, string[] Specialists, bool VisionVerified,
        bool StructuredOutput, string[] InputModalities, string[] OutputModalities, int? ContextLength, int? MaxCompletionTokens,
        PricingDto? Pricing, CompatibilityDto[] Compatibility, DataPolicyDto? DataPolicy, ReasoningCapabilityDto? Reasoning)
    {
        public static ModelDto From(AiModelEntry entry) => new(entry.Model, entry.Provider.ToString(), entry.Name,
            entry.Specialists.Select(specialist => specialist.ToString()).ToArray(), entry.VisionVerified, entry.StructuredOutput,
            entry.InputModalities.ToArray(), entry.OutputModalities.ToArray(), entry.ContextLength, entry.MaxCompletionTokens,
            entry.Pricing is { } price ? new PricingDto(price.PromptPerMillion, price.CompletionPerMillion,
                price.InputCacheReadPerMillion, price.ImageUsd, price.RequestUsd) : null,
            entry.Compatibility.Select(row => new CompatibilityDto(row.Specialist.ToString(), row.Status.ToString(), row.Reason,
                (row.Warnings ?? []).ToArray())).ToArray(),
            entry.DataPolicy is { } policy ? new DataPolicyDto(policy.Status.ToString(), policy.Reason) : null,
            entry.Reasoning is { } reasoning ? new ReasoningCapabilityDto(reasoning.Supported, reasoning.Mandatory, reasoning.DefaultEnabled,
                reasoning.SupportsMaxTokens, reasoning.SupportedEfforts.ToArray()) : null);
    }
    private sealed record ProviderDto(string Kind, bool Enabled, bool Configured, bool Available, string? Reason,
        DateTimeOffset? CatalogFetchedAt, bool Stale)
    {
        public static ProviderDto From(AiProviderStatus status) => new(status.Kind.ToString(), status.Enabled, status.Configured,
            status.Available, status.Reason, status.CatalogFetchedAt, status.Stale);
    }
    /// <summary>Mode: Off | Effort | Budget | ModelDefault. Effort for Effort, MaxTokens (reasoning budget) for Budget; null otherwise.</summary>
    private sealed record ReasoningDto(string Mode, string? Effort, int? MaxTokens);
    /// <summary>
    /// Reasoning = what the revision pinned (null = legacy revision, or a local provider: Sparky keeps the deployment's DisableThinking flag).
    /// ReasoningCode: off | effort:{level} | budget:{tokens} | model-default | legacy-unset | sparky-deploy (null for Fake).
    /// MaxOutputTokens = pinned generation budget (null = legacy); EffectiveMaxOutputTokens = what a call sends (pinned, else the contract default).
    /// </summary>
    private sealed record SelectionDto(string Specialist, string? Model, string? Provider, string? ContractVersion, ReasoningDto? Reasoning,
        int? MaxOutputTokens, string? ReasoningCode, int? EffectiveMaxOutputTokens);
    private sealed record ConfigurationDto(long Version, SelectionDto[] Selections);
}