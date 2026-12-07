using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace bBasket.Infrastructure.Ai;

public sealed record AiProbeCheck(string Name, bool Passed);

/// <summary>
/// Outcome of one manual probe. Metering fields are the provider's (never computed); Cost is null when the provider did not
/// report one. No prompt, answer text or key is included.
/// </summary>
public sealed record AiProbeResult(bool Passed, string? FailureCode, IReadOnlyList<AiProbeCheck> Checks, string ContractVersion,
    string? ActualModel, long? InputTokens, long? OutputTokens, decimal? CostUsd, int LatencyMs, string? GenerationId,
    string Kind = AiModelProbe.ReachabilityKind);

/// <summary>
/// Manual reachability probe (label "reachability", distinct from the contract verification) of ONE selected OpenRouter model for ONE specialist (OR08). One minimal billed call with the same
/// request path as production: the specialist's pin (structured output flag, response_format, fixed provider policy) and, for
/// vision specialists, one synthetic solid-colour image. It checks that the model answers valid JSON, honours the announced
/// schema and really sees the image; it does not prove extraction quality. No retry, no fallback to another model or provider.
/// Admin only; at most one probe at a time and one per <see cref="MinInterval"/>.
/// </summary>
/// <summary>Process-wide state of the probe limiter (registered as a singleton; the probe itself is scoped per request).</summary>
internal sealed class AiProbeThrottle
{
    public readonly SemaphoreSlim Gate = new(1, 1);
    public long LastStartedTicks;
}

public sealed class AiModelProbe
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(10);
    public const string ContractVersion = "probe-v1";
    /// <summary>Label of this check in the API: it proves the model answers a minimal request (reachability), not that it fits a specialist contract (see AiContractVerification).</summary>
    public const string ReachabilityKind = "reachability";
    private const int MaxOutputTokens = 512;
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(60);

    private static readonly JsonElement TextSchema = JsonDocument.Parse("""
        {"type":"object","properties":{"ok":{"type":"boolean"},"word":{"type":"string"}},"required":["ok","word"],"additionalProperties":false}
        """).RootElement.Clone();
    private static readonly JsonElement ImageSchema = JsonDocument.Parse("""
        {"type":"object","properties":{"ok":{"type":"boolean"},"color":{"type":"string","enum":["red","green","blue","yellow","black","white"]}},
         "required":["ok","color"],"additionalProperties":false}
        """).RootElement.Clone();

    private readonly AiConfigurationStore configuration;
    private readonly AiProviderRouter providers;
    private readonly AiUsageRecorder usage;
    private readonly TimeProvider clock;
    private readonly AiProbeThrottle throttle;
    private readonly ILogger<AiModelProbe> logger;

    internal AiModelProbe(AiConfigurationStore configuration, AiProviderRouter providers, AiUsageRecorder usage, TimeProvider clock,
        AiProbeThrottle throttle, ILogger<AiModelProbe> logger)
    {
        this.throttle = throttle;
        this.configuration = configuration;
        this.providers = providers;
        this.usage = usage;
        this.clock = clock;
        this.logger = logger;
    }

    public async Task<AiProbeResult> RunAsync(AiSpecialist specialist, AiProviderKind provider, string model, CancellationToken cancellationToken)
    {
        // Only the cloud provider is probed: a probe is a billed call and the local providers have an allowlist instead.
        if (provider != AiProviderKind.OpenRouter) throw new AiConfigurationException(422, "probe_provider_unsupported");
        if (!providers.IsAvailable(provider)) throw new AiConfigurationException(409, "provider_unavailable");
        // Same validation as saving a selection: valid slug, fresh catalog, model present, not incompatible with the specialist.
        var pin = await configuration.OpenRouterPinAsync(specialist, model, cancellationToken);

        if (!await throttle.Gate.WaitAsync(0, cancellationToken)) throw new AiConfigurationException(429, "probe_in_progress");
        try
        {
            var now = clock.GetUtcNow();
            var started = Interlocked.Read(ref throttle.LastStartedTicks);
            if (started != 0 && now - new DateTimeOffset(started, TimeSpan.Zero) < MinInterval) throw new AiConfigurationException(429, "probe_rate_limited");
            if (await usage.IsBudgetExhaustedAsync(provider)) throw new AiConfigurationException(409, "budget_exceeded");
            Interlocked.Exchange(ref throttle.LastStartedTicks, now.UtcTicks);
            return await ExecuteAsync(pin, cancellationToken);
        }
        finally { throttle.Gate.Release(); }
    }

    private async Task<AiProbeResult> ExecuteAsync(AiModelPin pin, CancellationToken cancellationToken)
    {
        var vision = AiContracts.RequiresVision(pin.Specialist);
        var operationId = Guid.NewGuid();
        var handle = await usage.BeginAsync(new AiUsageOperation(AiOperationKind.Probe, operationId), pin.Specialist, pin, ContractVersion,
                MaxOutputTokens)
            ?? throw new AiConfigurationException(503, "usage_ledger_unavailable");
        // Same metering as the harness: the policy the probe was sent with is recorded even when it times out (ADR-35).
        var trace = new AiDispatchTrace();
        var request = new AiRequest(pin, operationId,
            vision
                ? "Probe. Look at the image. Answer only the JSON object {\"ok\":true,\"color\":<the dominant colour of the image: red, green, blue, yellow, black or white>}."
                : "Probe. Answer only the JSON object {\"ok\":true,\"word\":\"basket\"}.",
            vision ? ImageSchema : TextSchema,
            new AiInput(vision ? "Which colour is the image?" : "Reply with the word basket.",
                vision ? [new AiImage(RedSquare(), "image/png")] : []),
            MaxOutputTokens, Trace: trace);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CallTimeout);
        var clockWatch = Stopwatch.StartNew();
        AiProviderResult response;
        try
        {
            response = await providers.InvokeAsync(request, timeout.Token);
        }
        catch (OperationCanceledException)
        {
            await usage.AbortAsync(handle, true, null, cancellationToken.IsCancellationRequested ? AiFailureCode.Cancelled : AiFailureCode.Timeout,
                clockWatch.ElapsedMilliseconds, trace.DataPolicy);
            throw;
        }
        catch (Exception)
        {
            await usage.AbortAsync(handle, true, null, AiFailureCode.ProviderFailure, clockWatch.ElapsedMilliseconds, trace.DataPolicy);
            throw;
        }
        clockWatch.Stop();

        var checks = new List<AiProbeCheck> { new("provider_accepted_request", response.Failure is null || response.Failure.Code is
            AiFailureCode.Truncated or AiFailureCode.UnsupportedCapability) };
        string? failureCode = response.Failure?.Code.ToString();
        if (response.Failure is null)
        {
            var (json, schema, answer) = Evaluate(response.Text, vision);
            checks.Add(new("finish_stop", true));
            checks.Add(new("valid_json", json));
            checks.Add(new("schema_honoured", schema));
            checks.Add(new(vision ? "image_understood" : "instruction_followed", answer));
            failureCode = !json ? nameof(AiFailureCode.MalformedOutput) : !schema ? nameof(AiFailureCode.InvalidSchema)
                : !answer ? "WrongAnswer" : null;
        }
        else if (response.Failure.Code == AiFailureCode.Truncated) checks.Add(new("finish_stop", false));

        var passed = failureCode is null && checks.All(check => check.Passed);
        AiFailure? validation = passed ? null : new AiFailure(response.Failure?.Code ?? AiFailureCode.InvalidSchema);
        await usage.CompleteAsync(handle, response, validation, clockWatch.ElapsedMilliseconds, trace.DataPolicy);
        logger.LogInformation("AI probe {Specialist} {Outcome}; provider {ProviderMs} ms.", pin.Specialist,
            passed ? "passed" : failureCode ?? "failed", clockWatch.ElapsedMilliseconds);
        var meta = response.Usage;
        return new AiProbeResult(passed, passed ? null : failureCode, checks, ContractVersion, meta?.ActualModel, response.InputTokens,
            response.OutputTokens, meta?.CostUsd, (int)Math.Min(clockWatch.ElapsedMilliseconds, int.MaxValue), meta?.ExternalGenerationId);
    }

    private static (bool Json, bool Schema, bool Answer) Evaluate(string? text, bool vision)
    {
        try
        {
            using var document = JsonDocument.Parse(text ?? string.Empty);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (true, false, false);
            var property = vision ? "color" : "word";
            var shape = root.EnumerateObject().Count() == 2 && root.TryGetProperty("ok", out var ok) &&
                        ok.ValueKind == JsonValueKind.True && root.TryGetProperty(property, out var value) &&
                        value.ValueKind == JsonValueKind.String;
            if (!shape) return (true, false, false);
            var answer = root.GetProperty(property).GetString()!.Trim();
            return (true, true, string.Equals(answer, vision ? "red" : "basket", StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return (false, false, false); }
    }

    /// <summary>96x96 solid red PNG: synthetic, no real content, tiny enough that its token cost is negligible.</summary>
    internal static byte[] RedSquare()
    {
        using var bitmap = new SKBitmap(96, 96);
        bitmap.Erase(new SKColor(220, 20, 20));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
