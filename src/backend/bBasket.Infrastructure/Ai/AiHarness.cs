using System.Diagnostics;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Processing;
using Json.Schema;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Ai;

public sealed class AiHarness(IAiProvider provider, ILogger<AiHarness> logger,
    AiConfigurationStore? configuration = null, ProcessingJobStore? jobs = null, TimeProvider? clock = null,
    AiUsageRecorder? usage = null)
{
    // Whole-page vision extraction on the private Sparky model measures 60-120 s; transport limits sit just above this budget.
    internal static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(180);

    /// <summary>Input limit of the harness (UTF-8 bytes of the text input): a larger prompt is refused before dispatch. Single owner of the limit.</summary>
    public const int MaxPromptBytes = 32 * 1024;
    private static readonly JsonSerializerOptions OutputJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        Converters = { new AiBoundingBoxJsonConverter() }
    };

    /// <param name="observe">
    /// Optional diagnostics observer (ADR-36): receives the raw exchange of the call once the provider answered. Null when
    /// diagnostics are disabled. It cannot change the result: a failing observer is logged (type only) and ignored.
    /// </param>
    public async Task<AiResult<T>> RunForJobAsync<T>(ProcessingExecution execution, AiContract<T> contract,
        AiInput input, CancellationToken cancellationToken, Func<AiRawExchange, Task>? observe = null) where T : class
    {
        if (configuration is null || jobs is null) throw new InvalidOperationException("Processing budget is not configured.");
        if (cancellationToken.IsCancellationRequested) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        var time = clock ?? TimeProvider.System;
        if (execution.DeadlineAt <= time.GetUtcNow()) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Timeout));
        try
        {
            var pin = await configuration.ResolvePinAsync(execution.ConfigurationVersion, contract.Specialist, cancellationToken);
            if (pin is null) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Unavailable));
            if (SettingsChanged(execution.ConfigurationVersion, pin)) return AiResult<T>.Fail(SettingsChangedFailure);
            return await RunAsync(contract, pin, execution.JobId, input, execution.DeadlineAt - time.GetUtcNow(),
                token => jobs.ReserveCallAsync(execution, token), cancellationToken,
                new AiUsageOperation(AiOperationKind.ReceiptJob, execution.JobId, execution.WorkspaceId, execution.Attempt,
                    execution.Generation, null, execution.ConfigurationVersion),
                configuration.RecordedSettingsVersion(execution.ConfigurationVersion, pin), observe);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        }
    }

    /// <summary>
    /// Same job boundary as <see cref="RunForJobAsync{T}"/> for work that is not a receipt job (nutrition): the pinned
    /// configuration snapshot, the job deadline and a caller-owned durable reservation of one budget unit before the call.
    /// </summary>
    internal async Task<AiResult<T>> RunReservedAsync<T>(AiContract<T> contract, string configurationVersion, Guid correlationId,
        DateTimeOffset deadlineAt, AiInput input, Func<CancellationToken, Task<bool>> reserve, CancellationToken cancellationToken,
        Guid? workspaceId = null, int? attempt = null, long? generation = null, int? callOrdinal = null) where T : class
    {
        if (configuration is null) throw new InvalidOperationException("The AI configuration is not available.");
        if (cancellationToken.IsCancellationRequested) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        var time = clock ?? TimeProvider.System;
        if (deadlineAt <= time.GetUtcNow()) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Timeout));
        try
        {
            var pin = await configuration.ResolvePinAsync(configurationVersion, contract.Specialist, cancellationToken);
            if (pin is null) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Unavailable));
            if (SettingsChanged(configurationVersion, pin)) return AiResult<T>.Fail(SettingsChangedFailure);
            return await RunAsync(contract, pin, correlationId, input, deadlineAt - time.GetUtcNow(), reserve, cancellationToken,
                new AiUsageOperation(AiOperationKind.NutritionJob, correlationId, workspaceId, attempt,
                    generation, callOrdinal, configurationVersion),
                configuration.RecordedSettingsVersion(configurationVersion, pin));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        }
    }

    /// <summary>Detail of the failure of a call refused because the provider settings changed after the job was pinned (ADR-34).</summary>
    internal const string SettingsChangedDetail = "provider_settings_changed";
    private static AiFailure SettingsChangedFailure => new(AiFailureCode.Unavailable, Detail: SettingsChangedDetail);

    /// <summary>Version fence: the provider's URL, key or switch changed since the job was pinned. Nothing is sent and nothing falls back.</summary>
    private bool SettingsChanged(string snapshot, AiModelPin pin)
    {
        if (configuration!.ProviderSettingsCurrent(snapshot, pin)) return false;
        logger.LogWarning("AI call refused: the {Provider} settings changed after the job was pinned ({Detail}).", pin.Provider, SettingsChangedDetail);
        return true;
    }

    // Callers outside receipt processing must supply their own quota boundary; receipt work uses RunForJobAsync.
    public Task<AiResult<T>> RunAsync<T>(AiContract<T> contract, AiModelPin pin, Guid correlationId, AiInput input,
        CancellationToken cancellationToken, Func<AiRawExchange, Task>? observe = null) where T : class
        => RunAsync(contract, pin, correlationId, input, ProviderTimeout, _ => Task.FromResult(true), cancellationToken,
            new AiUsageOperation(AiOperationKind.Direct, correlationId), observe: observe);

    private async Task<AiResult<T>> RunAsync<T>(AiContract<T> contract, AiModelPin pin, Guid correlationId, AiInput input,
        TimeSpan deadline, Func<CancellationToken, Task<bool>> reserve, CancellationToken cancellationToken,
        AiUsageOperation operation, long? settingsVersion = null, Func<AiRawExchange, Task>? observe = null) where T : class
    {
        var inputBytes = Encoding.UTF8.GetByteCount(input.Text) + input.Images.Sum(image => (long)image.Bytes.Length);
        if (correlationId == Guid.Empty || pin.Specialist != contract.Specialist || pin.Version != contract.Version ||
            (contract.RequiresImage && input.Images.Count == 0) || (!contract.RequiresImage && input.Images.Count != 0) ||
            Encoding.UTF8.GetByteCount(input.Text) > MaxPromptBytes || input.Images.Count > 3 ||
            input.Images.Any(image => image.MimeType is not ("image/jpeg" or "image/png" or "image/webp") ||
                                      image.Bytes.Length is < 1 or > 8 * 1024 * 1024) ||
            input.Images.Sum(image => image.Bytes.Length) > 12 * 1024 * 1024 ||
            input.AllowedSubjectIds?.Count > 20 || input.AllowedCandidateIds?.Count > 200)
        {
            return AiResult<T>.Fail(new AiFailure(AiFailureCode.InvalidInput));
        }
        if (deadline <= TimeSpan.Zero) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Timeout));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(deadline < ProviderTimeout ? deadline : ProviderTimeout);
        var elapsed = Stopwatch.StartNew();
        AiUsageHandle? handle = null;
        AiProviderResult? response = null;
        var dispatched = false;
        // The provider writes what it sent (the data policy) here before the request leaves, so the ledger records it on every
        // ending of a call that went out, including a timeout or a cancellation without any result (ADR-35).
        var trace = new AiDispatchTrace();
        var providerDuration = new Stopwatch();
        // The pinned generation budget (reasoning + visible output); legacy pins and local defaults use the contract's. Never raised here.
        var maxOutputTokens = AiReasoningPolicy.EffectiveMaxOutputTokens(pin, contract.MaxOutputTokens);
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            // Local monthly budget applies to cloud calls only; the refusal is audited and consumes no call budget.
            if (usage is not null && await usage.IsBudgetExhaustedAsync(pin.Provider))
            {
                await usage.RecordNotDispatchedAsync(operation, contract.Specialist, pin, contract.Version, AiFailureCode.BudgetExceeded,
                    maxOutputTokens);
                return AiResult<T>.Fail(new AiFailure(AiFailureCode.BudgetExceeded));
            }
            if (!await reserve(timeout.Token)) return AiResult<T>.Fail(new AiFailure(AiFailureCode.BudgetExceeded));
            timeout.Token.ThrowIfCancellationRequested();
            if (usage is not null)
            {
                // Never dispatch without a durable ledger row.
                handle = await usage.BeginAsync(operation, contract.Specialist, pin, contract.Version, maxOutputTokens);
                if (handle is null) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Unavailable, true));
            }
            providerDuration.Start();
            dispatched = true;
            response = await provider.InvokeAsync(new AiRequest(pin, correlationId, contract.Instructions,
                contract.Schema, input, maxOutputTokens, settingsVersion, trace), timeout.Token);
            providerDuration.Stop();
            var (result, discarded) = Map(contract, input, response);
            if (observe is not null) await ObserveAsync(observe, contract, pin, input, response);
            if (handle is { } finished)
                await usage!.CompleteAsync(finished, response, result.Failure, providerDuration.ElapsedMilliseconds, trace.DataPolicy);
            logger.LogInformation("AI {Specialist} {Provider} {Outcome}. Provider {ProviderMs} ms; total {ElapsedMs} ms; input {InputBytes} bytes; output {OutputBytes} bytes; tokens {InputTokens}/{OutputTokens}; discarded items {Discarded}. {Detail}",
                contract.Specialist, pin.Provider, result.Failure?.Code.ToString() ?? "Validated", providerDuration.ElapsedMilliseconds,
                elapsed.ElapsedMilliseconds, inputBytes, response.Text is null ? 0 : Encoding.UTF8.GetByteCount(response.Text),
                response.InputTokens, response.OutputTokens, discarded, result.Failure?.Detail);
            return result;
        }
        catch (OperationCanceledException)
        {
            var code = cancellationToken.IsCancellationRequested ? AiFailureCode.Cancelled : AiFailureCode.Timeout;
            if (handle is { } aborted)
                await usage!.AbortAsync(aborted, dispatched, response, code, providerDuration.ElapsedMilliseconds, trace.DataPolicy);
            return AiResult<T>.Fail(code == AiFailureCode.Cancelled
                ? new AiFailure(AiFailureCode.Cancelled)
                : new AiFailure(AiFailureCode.Timeout, true));
        }
        catch (Exception) when (handle is not null)
        {
            await usage!.AbortAsync(handle.Value, dispatched, response, AiFailureCode.ProviderFailure, providerDuration.ElapsedMilliseconds,
                trace.DataPolicy);
            throw;
        }
    }

    private async Task ObserveAsync<T>(Func<AiRawExchange, Task> observe, AiContract<T> contract, AiModelPin pin, AiInput input,
        AiProviderResult response) where T : class
    {
        try
        {
            var schema = contract.Schema.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : contract.Schema.GetRawText();
            await observe(new AiRawExchange(contract.Specialist, contract.Version, pin.Provider, pin.Model, pin.ServerModelId,
                pin.StructuredOutput, contract.Instructions, schema, input.Text, response.Text, response.Failure?.Code.ToString()));
        }
        catch (Exception exception)
        {
            // Never the exchange content: the diagnostics observer is best effort and cannot change the job.
            logger.LogWarning("AI diagnostics observer failed ({Type}).", exception.GetType().Name);
        }
    }

    /// <summary>The validated result and the number of items discarded because they referenced an ID the request did not offer.</summary>
    internal static (AiResult<T> Result, int Discarded) Map<T>(AiContract<T> contract, AiInput input, AiProviderResult response) where T : class
    {
        if (response.Failure is not null) return (AiResult<T>.Fail(response.Failure), 0);
        if (string.IsNullOrWhiteSpace(response.Text)) return (AiResult<T>.Fail(new AiFailure(AiFailureCode.MalformedOutput)), 0);
        if (Encoding.UTF8.GetByteCount(response.Text) > 256 * 1024)
            return (AiResult<T>.Fail(new AiFailure(AiFailureCode.ContextLimit)), 0);
        if (contract.TextParser is { } parse) return (parse(response.Text), 0);
        try
        {
            using var json = JsonDocument.Parse(response.Text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var evaluation = contract.Validator!.Evaluate(json.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!evaluation.IsValid) return (AiResult<T>.Fail(new AiFailure(AiFailureCode.InvalidSchema, Detail: SchemaViolations(evaluation))), 0);
            var value = json.RootElement.Deserialize<T>(OutputJson);
            if (value is null) return (AiResult<T>.Fail(new AiFailure(AiFailureCode.MalformedOutput)), 0);
            var (kept, discarded) = KeepAllowedReferences(value, input);
            return kept is null ? (AiResult<T>.Fail(new AiFailure(AiFailureCode.InvalidOutputReference)), discarded)
                : (AiResult<T>.Success(kept), discarded);
        }
        catch (JsonException)
        {
            return (AiResult<T>.Fail(new AiFailure(AiFailureCode.MalformedOutput)), 0);
        }
    }

    // Schema paths come from the trusted contract. Instance paths can contain model-generated property names.
    private static string SchemaViolations(EvaluationResults evaluation) => string.Join("; ", (evaluation.Details ?? [])
        .Where(detail => !detail.IsValid && detail.Errors is { Count: > 0 } && !detail.EvaluationPath.ToString().Contains("/anyOf/"))
        .SelectMany(detail => detail.Errors!.Keys.Where(keyword => keyword is not ("properties" or "items"))
            .Select(keyword => $"{keyword}@{detail.EvaluationPath}"))
        .Distinct().Take(30));

    /// <summary>
    /// Reference check per item: an item whose subject ID the request did not offer is discarded (and counted), the others are
    /// kept, so one wrong ID costs its own item and not the batch. The schema stays strict; only when every item is discarded
    /// the whole answer is rejected (null). Candidate IDs are checked per item by ProductResolver and MerchandiseClassifier.
    /// </summary>
    private static (T? Value, int Discarded) KeepAllowedReferences<T>(T value, AiInput input) where T : class
    {
        switch (value)
        {
            case AiProductResolution response:
            {
                var kept = response.Decisions.Where(item => SubjectAllowed(input, item.LineId)).ToArray();
                var discarded = response.Decisions.Count - kept.Length;
                return (kept.Length == 0 && discarded > 0 ? null : discarded == 0 ? value : (T)(object)new AiProductResolution(kept), discarded);
            }
            case AiMerchandiseClassification response:
            {
                var kept = response.Decisions.Where(item => SubjectAllowed(input, item.CorrelationId)).ToArray();
                var discarded = response.Decisions.Count - kept.Length;
                return (kept.Length == 0 && discarded > 0 ? null : discarded == 0 ? value : (T)(object)new AiMerchandiseClassification(kept), discarded);
            }
            default:
                return (value, 0);
        }
    }

    private static bool SubjectAllowed(AiInput input, string id) => input.AllowedSubjectIds?.Contains(id) == true;
}

/// <summary>
/// One provider exchange as seen by the diagnostics observer. Instructions, schema and input text are the contract's and the
/// caller's own; RawText is what the provider returned (private printed content, no headers, no keys); never logged.
/// </summary>
public sealed record AiRawExchange(AiSpecialist Specialist, string ContractVersion, AiProviderKind Provider, string Model,
    string ServerModelId, bool StructuredOutput, string Instructions, string? SchemaJson, string InputText, string? RawText,
    string? FailureCode)
{
    public override string ToString() => nameof(AiRawExchange);
}