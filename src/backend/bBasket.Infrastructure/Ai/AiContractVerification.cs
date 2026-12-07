using System.Diagnostics;
using System.Globalization;
using bBasket.Infrastructure.Extraction;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Ai;

/// <summary>
/// Outcome of one contract verification (not the reachability probe): the pinned reasoning and generation budget were used with a small
/// SYNTHETIC input of the specialist's contract, and the answer went through the contract's own validation. Tokens, cost and generation id
/// are the provider's (never computed); HeadroomTokens = requested budget minus the output tokens the call used (reasoning + visible).
/// No prompt, answer text or key is included.
/// </summary>
public sealed record AiVerificationResult(string Kind, bool Passed, string? FailureCode, IReadOnlyList<AiProbeCheck> Checks,
    IReadOnlyList<string> Warnings, string Specialist, string ContractVersion, string Reasoning, int MaxOutputTokens, string? FinishReason,
    bool SchemaValid, string? ActualModel, string? UpstreamProvider, long? InputTokens, long? OutputTokens, long? ReasoningTokens,
    long? VisibleOutputTokens, bool? VisibleOutputMeasured, long? HeadroomTokens, int? HeadroomPercent, decimal? CostUsd, int LatencyMs,
    string? GenerationId);

/// <summary>
/// Manual contract verification of ONE OpenRouter model for ONE specialist with the reasoning setting and generation budget an
/// administrator is about to pin (or has pinned). One billed call, explicit admin action only (never automatic), metered in the ledger
/// (operation kind Verification). The input is synthetic and built in the same format the production stage builds: for ReceiptExtractor
/// a made-up receipt layout goes through the canonical evidence builder and the contract's interpreter prompt. The answer is validated
/// by the same path as production (AiHarness.Map: JSON schema, deserialization, reference checks). No retry, no fallback. Shares the
/// probe's limiter: one call in flight and one per <see cref="AiModelProbe.MinInterval"/> for probe and verification together.
/// </summary>
public sealed class AiContractVerification
{
    public const string Kind = "contract-verification";
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(120);

    private readonly AiConfigurationStore configuration;
    private readonly AiProviderRouter providers;
    private readonly AiUsageRecorder usage;
    private readonly TimeProvider clock;
    private readonly AiProbeThrottle throttle;
    private readonly ILogger<AiContractVerification> logger;

    internal AiContractVerification(AiConfigurationStore configuration, AiProviderRouter providers, AiUsageRecorder usage,
        TimeProvider clock, AiProbeThrottle throttle, ILogger<AiContractVerification> logger)
    {
        this.configuration = configuration;
        this.providers = providers;
        this.usage = usage;
        this.clock = clock;
        this.throttle = throttle;
        this.logger = logger;
    }

    public async Task<AiVerificationResult> RunAsync(AiSpecialist specialist, AiProviderKind provider, string model,
        AiReasoningSetting? reasoning, int? maxOutputTokens, CancellationToken cancellationToken)
    {
        // Only the cloud provider (a billed call) and only specialists whose synthetic input exists.
        if (provider != AiProviderKind.OpenRouter) throw new AiConfigurationException(422, "verification_provider_unsupported");
        if (specialist != AiSpecialist.ReceiptExtractor) throw new AiConfigurationException(422, "verification_specialist_unsupported");
        if (!providers.IsAvailable(provider)) throw new AiConfigurationException(409, "provider_unavailable");
        // Same validation as saving the selection: catalog capabilities, reasoning combination, generation budget.
        var pin = await configuration.OpenRouterPinAsync(specialist, model, reasoning, maxOutputTokens, cancellationToken);

        if (!await throttle.Gate.WaitAsync(0, cancellationToken)) throw new AiConfigurationException(429, "probe_in_progress");
        try
        {
            var now = clock.GetUtcNow();
            var started = Interlocked.Read(ref throttle.LastStartedTicks);
            if (started != 0 && now - new DateTimeOffset(started, TimeSpan.Zero) < AiModelProbe.MinInterval)
                throw new AiConfigurationException(429, "probe_rate_limited");
            if (await usage.IsBudgetExhaustedAsync(provider)) throw new AiConfigurationException(409, "budget_exceeded");
            Interlocked.Exchange(ref throttle.LastStartedTicks, now.UtcTicks);
            return await ExecuteAsync(pin, cancellationToken);
        }
        finally { throttle.Gate.Release(); }
    }

    private async Task<AiVerificationResult> ExecuteAsync(AiModelPin pin, CancellationToken cancellationToken)
    {
        var contract = AiContracts.Receipt;
        var budget = AiReasoningPolicy.EffectiveMaxOutputTokens(pin, contract.MaxOutputTokens);
        var input = new AiInput(SyntheticReceiptPrompt(contract), []);
        var operationId = Guid.NewGuid();
        var handle = await usage.BeginAsync(new AiUsageOperation(AiOperationKind.Verification, operationId), pin.Specialist, pin,
            contract.Version, budget) ?? throw new AiConfigurationException(503, "usage_ledger_unavailable");
        var trace = new AiDispatchTrace();
        var request = new AiRequest(pin, operationId, contract.Instructions, contract.Schema, input, budget, Trace: trace);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CallTimeout);
        var watch = Stopwatch.StartNew();
        AiProviderResult response;
        try
        {
            response = await providers.InvokeAsync(request, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            await usage.AbortAsync(handle, true, null, cancellationToken.IsCancellationRequested ? AiFailureCode.Cancelled : AiFailureCode.Timeout,
                watch.ElapsedMilliseconds, trace.DataPolicy);
            throw;
        }
        catch (Exception)
        {
            await usage.AbortAsync(handle, true, null, AiFailureCode.ProviderFailure, watch.ElapsedMilliseconds, trace.DataPolicy);
            throw;
        }
        watch.Stop();

        // The very validation of a production call.
        var (mapped, _) = AiHarness.Map(contract, input, response);
        await usage.CompleteAsync(handle, response, mapped.Failure, watch.ElapsedMilliseconds, trace.DataPolicy);

        var meta = response.Usage;
        var finish = meta?.FinishReason;
        var schemaValid = mapped.Value is not null;
        var checks = new List<AiProbeCheck>
        {
            new("provider_accepted_request", response.Failure is null || response.Failure.Code is AiFailureCode.Truncated
                or AiFailureCode.ReasoningBudgetExhausted or AiFailureCode.UnsupportedCapability),
            new("finish_stop", finish == "stop"),
            new("schema_valid", schemaValid),
            // Informational (not part of the verdict): the synthetic receipt prints three purchase rows.
            new("items_found", mapped.Value is { } answer && answer.Events.Count(e => e.Kind == "Item") >= 3)
        };
        var failureCode = mapped.Failure?.Code.ToString();
        var passed = failureCode is null && checks.Take(3).All(check => check.Passed);
        if (!passed && failureCode is null) failureCode = nameof(AiFailureCode.UnsupportedCapability);

        var output = response.OutputTokens;
        var reasoningTokens = meta?.ReasoningTokens;
        long? visible = output is { } o && reasoningTokens is { } r ? Math.Max(0, o - r) : null;
        long? headroom = output is { } used ? budget - used : null;
        int? headroomPercent = headroom is { } room ? (int)Math.Round(room * 100m / budget, MidpointRounding.AwayFromZero) : null;
        var warnings = new List<string>();
        if (pin.Reasoning is { Mode: AiReasoningMode.Off } && reasoningTokens is > 0) warnings.Add("reasoning_tokens_despite_off");
        if (reasoningTokens is > 0 && output is > 0 && reasoningTokens * 2 > output) warnings.Add("reasoning_over_half_of_output");
        if (headroomPercent is < 25) warnings.Add("headroom_low");
        if (finish == "length") warnings.Add("budget_exhausted");

        logger.LogInformation("AI contract verification {Specialist} {Outcome}; provider {ProviderMs} ms.", pin.Specialist,
            passed ? "passed" : failureCode ?? "failed", watch.ElapsedMilliseconds);
        return new AiVerificationResult(Kind, passed, passed ? null : failureCode, checks, warnings, pin.Specialist.ToString(), contract.Version,
            AiReasoningPolicy.Code(pin.Provider, pin.Reasoning) ?? AiReasoningPolicy.CodeLegacyUnset, budget, finish, schemaValid,
            meta?.ActualModel, meta?.UpstreamProvider, response.InputTokens, output, reasoningTokens, visible, visible is null ? null : false,
            headroom, headroomPercent, meta?.CostUsd, (int)Math.Min(watch.ElapsedMilliseconds, int.MaxValue), meta?.ExternalGenerationId);
    }

    /// <summary>
    /// Synthetic receipt (made-up shop, three purchase rows, total, cash and change) in the exact input format of HarnessReceiptExtractor:
    /// the layout goes through the canonical evidence builder and the interpreter prompt of the contract. Never a real receipt.
    /// </summary>
    internal static string SyntheticReceiptPrompt(AiContract<AiReceiptReferences> contract)
    {
        string[] rows =
        [
            "SUPERMERCATO ESEMPIO SRL", "VIA ESEMPIO 1 00100 ROMA", "P.IVA 01234567897", "DOCUMENTO COMMERCIALE",
            "LATTE INTERO 1L 1,29", "PANE 500G 2,40", "BANANE KG 0,520 x 1,99 1,03",
            "TOTALE EURO 4,72", "CONTANTI 5,00", "RESTO 0,28", "07/12/2026 10:15"
        ];
        var lines = rows.Select((text, index) => new AiLayoutLine(text,
            new AiBoundingBox(50, 30 + index * 70, 900, 40))).ToArray();
        var evidence = ReceiptReferenceAssembler.Prepare(new AiReceiptLayout(lines, false), new AiEvidenceProvenance("synthetic-verification"))
            ?? throw new InvalidOperationException("The synthetic receipt must fit the evidence limits.");
        return HarnessReceiptExtractor.InterpreterPrompt(evidence, contract)
            ?? throw new InvalidOperationException("The synthetic receipt must fit the prompt limit.");
    }
}
