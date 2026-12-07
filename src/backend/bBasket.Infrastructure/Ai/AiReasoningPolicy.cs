using System.Globalization;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// Reasoning capability of a catalog model as shown to the administrator (OpenRouter only; null for local providers).
/// Supported = the model accepts the unified reasoning parameter. Mandatory = reasoning cannot be turned off. DefaultEnabled = the model
/// reasons when the request does not say otherwise. SupportedEfforts = effort levels the model accepts for the Effort mode.
/// </summary>
public sealed record AiReasoningCapability(bool Supported, bool Mandatory, bool DefaultEnabled, bool SupportsMaxTokens,
    IReadOnlyList<string> SupportedEfforts);

/// <summary>
/// Single owner of the rules for the per-specialist reasoning setting and generation budget (P1/P7): which combinations an
/// administrator may pin on a model, and the stable text code of what a call requested (usage ledger, admin API). Reasoning and
/// visible output share the same token budget on most providers, so a reasoning model with an unbounded default can spend the whole
/// budget thinking and return nothing: bBasket therefore pins reasoning Off by default and never raises a budget by itself.
/// </summary>
internal static class AiReasoningPolicy
{
    /// <summary>Lowest generation budget an administrator may pin: below it no structured answer fits.</summary>
    public const int MinOutputTokens = 256;
    /// <summary>Server-side ceiling of the generation budget (it bounds the worst-case cost of one call).</summary>
    public const int MaxOutputTokensCeiling = 32768;
    /// <summary>Lowest reasoning token budget (Budget mode).</summary>
    public const int MinReasoningBudget = 256;
    /// <summary>Room that a reasoning token budget must leave inside the generation budget for the visible answer.</summary>
    public const int MinVisibleReserve = 256;

    // Stable text codes of the ledger column and the admin API.
    public const string CodeOff = "off";
    public const string CodeModelDefault = "model-default";
    public const string CodeLegacyUnset = "legacy-unset";
    public const string CodeSparkyDeploy = "sparky-deploy";

    // Error codes (sanitized, never provider text).
    public const string ReasoningInvalid = "reasoning_invalid";
    public const string ReasoningNotSupported = "reasoning_not_supported";
    public const string ReasoningOffUnsupported = "reasoning_off_unsupported";
    public const string ReasoningEffortUnsupported = "reasoning_effort_unsupported";
    public const string ReasoningBudgetUnsupported = "reasoning_budget_unsupported";
    public const string ReasoningBudgetOutOfRange = "reasoning_budget_out_of_range";
    public const string ReasoningBudgetNoRoom = "reasoning_budget_leaves_no_output_room";
    public const string OutputTokensOutOfRange = "max_output_tokens_out_of_range";
    public const string OutputTokensAboveModelLimit = "max_output_tokens_above_model_limit";
    public const string OutputTokensNotSupported = "max_output_tokens_not_supported";

    public static AiReasoningCapability? CapabilityOf(OpenRouterModel model)
        => new(model.SupportsReasoning, model.Reasoning is { Mandatory: true }, model.Reasoning is { DefaultEnabled: true },
            model.Reasoning is { SupportsMaxTokens: true }, SupportedEfforts(model));

    /// <summary>The model's declared efforts; without a declaration, models that list the reasoning_effort parameter accept low, medium and high.</summary>
    public static IReadOnlyList<string> SupportedEfforts(OpenRouterModel model)
        => model.Reasoning is { SupportedEfforts.Count: > 0 } declared ? declared.SupportedEfforts
            : model.Supports("reasoning_effort") ? ["low", "medium", "high"] : [];

    /// <summary>
    /// Text code of what a call requested. Fake calls have no reasoning concept (null). Sparky: the deployment's DisableThinking flag
    /// decides, always "sparky-deploy". OpenRouter: the pinned setting, "legacy-unset" for a revision saved before reasoning existed.
    /// </summary>
    public static string? Code(AiProviderKind provider, AiReasoningSetting? reasoning)
    {
        if (provider == AiProviderKind.Fake) return null;
        if (provider == AiProviderKind.Sparky) return CodeSparkyDeploy;
        return reasoning is null ? CodeLegacyUnset : reasoning.Mode switch
        {
            AiReasoningMode.Off => CodeOff,
            AiReasoningMode.Effort => "effort:" + reasoning.Effort,
            AiReasoningMode.Budget => "budget:" + (reasoning.MaxTokens ?? 0).ToString(CultureInfo.InvariantCulture),
            _ => CodeModelDefault
        };
    }

    /// <summary>The generation budget a call sends: the pinned value, else the contract's default.</summary>
    public static int EffectiveMaxOutputTokens(AiModelPin pin, int contractDefault) => pin.MaxOutputTokens ?? contractDefault;

    /// <summary>
    /// Validates a request for a NEW selection and returns what to pin. An absent reasoning means explicit Off; an absent budget the
    /// contract default. <paramref name="model"/> is the catalog entry (OpenRouter), null for local providers (Sparky and Fake keep the
    /// deployment's behaviour: only Off is accepted and nothing is pinned, so the deployment flag stays the only switch).
    /// </summary>
    public static (AiReasoningSetting? Reasoning, int MaxOutputTokens) ResolveForSave(AiProviderKind provider, AiSpecialist specialist,
        AiReasoningSetting? requested, int? maxOutputTokens, OpenRouterModel? model)
    {
        var budgetDefault = AiContracts.DefaultMaxOutputTokens(specialist, provider);
        var budget = maxOutputTokens ?? budgetDefault;
        if (budget is < MinOutputTokens or > MaxOutputTokensCeiling)
            throw new AiConfigurationException(400, OutputTokensOutOfRange);

        if (provider != AiProviderKind.OpenRouter)
        {
            // Local providers have no catalog limit to check a budget against: they keep the contract's default (null, or that same value).
            if (maxOutputTokens is { } custom && custom != budgetDefault) throw new AiConfigurationException(422, OutputTokensNotSupported);
            if (requested is not null && requested.Mode != AiReasoningMode.Off) throw new AiConfigurationException(422, ReasoningNotSupported);
            if (requested is { Effort: not null } or { MaxTokens: not null }) throw new AiConfigurationException(400, ReasoningInvalid);
            return (null, budget);
        }

        var setting = requested ?? new AiReasoningSetting(AiReasoningMode.Off);
        // Shape first (400): each mode carries exactly its own parameter.
        var shapeOk = setting.Mode switch
        {
            AiReasoningMode.Off or AiReasoningMode.ModelDefault => setting.Effort is null && setting.MaxTokens is null,
            AiReasoningMode.Effort => !string.IsNullOrEmpty(setting.Effort) && setting.MaxTokens is null,
            AiReasoningMode.Budget => setting.MaxTokens is not null && setting.Effort is null,
            _ => false
        };
        if (!shapeOk || !Enum.IsDefined(setting.Mode)) throw new AiConfigurationException(400, ReasoningInvalid);

        if (model is null) throw new AiConfigurationException(409, "model_unavailable");
        var capability = CapabilityOf(model)!;
        switch (setting.Mode)
        {
            case AiReasoningMode.Off when capability.Mandatory:
                throw new AiConfigurationException(422, ReasoningOffUnsupported);
            case AiReasoningMode.Effort when !capability.Supported || !capability.SupportedEfforts.Contains(setting.Effort!, StringComparer.Ordinal):
                throw new AiConfigurationException(422, ReasoningEffortUnsupported);
            case AiReasoningMode.Budget when !capability.Supported || !capability.SupportsMaxTokens:
                throw new AiConfigurationException(422, ReasoningBudgetUnsupported);
        }
        if (setting.Mode == AiReasoningMode.Budget)
        {
            var reasoningBudget = setting.MaxTokens!.Value;
            if (reasoningBudget < MinReasoningBudget) throw new AiConfigurationException(400, ReasoningBudgetOutOfRange);
            if (reasoningBudget > budget - MinVisibleReserve) throw new AiConfigurationException(400, ReasoningBudgetNoRoom);
        }
        if (model.MaxCompletionTokens is { } limit && budget > limit)
            throw new AiConfigurationException(422, OutputTokensAboveModelLimit);
        return (setting, budget);
    }
}
