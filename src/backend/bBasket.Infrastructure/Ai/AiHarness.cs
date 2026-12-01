using System.Diagnostics;
using System.Text;
using System.Text.Json;
using bBasket.Infrastructure.Processing;
using Json.Schema;
using Microsoft.Extensions.Logging;

namespace bBasket.Infrastructure.Ai;

public sealed class AiHarness(IAiProvider provider, ILogger<AiHarness> logger,
    AiConfigurationStore? configuration = null, ProcessingJobStore? jobs = null, TimeProvider? clock = null)
{
    // Whole-page vision extraction on the private Sparky model measures 60-120 s; transport limits sit just above this budget.
    internal static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(180);
    private static readonly JsonSerializerOptions OutputJson = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        Converters = { new AiBoundingBoxJsonConverter() }
    };

    public async Task<AiResult<T>> RunForJobAsync<T>(ProcessingExecution execution, AiContract<T> contract,
        AiInput input, CancellationToken cancellationToken) where T : class
    {
        if (configuration is null || jobs is null) throw new InvalidOperationException("Processing budget is not configured.");
        if (cancellationToken.IsCancellationRequested) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        var time = clock ?? TimeProvider.System;
        if (execution.DeadlineAt <= time.GetUtcNow()) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Timeout));
        try
        {
            var pin = await configuration.ResolvePinAsync(execution.ConfigurationVersion, contract.Specialist, cancellationToken);
            if (pin is null) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Unavailable));
            return await RunAsync(contract, pin, execution.JobId, input, execution.DeadlineAt - time.GetUtcNow(),
                token => jobs.ReserveCallAsync(execution, token), cancellationToken);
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
        DateTimeOffset deadlineAt, AiInput input, Func<CancellationToken, Task<bool>> reserve, CancellationToken cancellationToken)
        where T : class
    {
        if (configuration is null) throw new InvalidOperationException("The AI configuration is not available.");
        if (cancellationToken.IsCancellationRequested) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        var time = clock ?? TimeProvider.System;
        if (deadlineAt <= time.GetUtcNow()) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Timeout));
        try
        {
            var pin = await configuration.ResolvePinAsync(configurationVersion, contract.Specialist, cancellationToken);
            if (pin is null) return AiResult<T>.Fail(new AiFailure(AiFailureCode.Unavailable));
            return await RunAsync(contract, pin, correlationId, input, deadlineAt - time.GetUtcNow(), reserve, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return AiResult<T>.Fail(new AiFailure(AiFailureCode.Cancelled));
        }
    }

    // Callers outside receipt processing must supply their own quota boundary; receipt work uses RunForJobAsync.
    public Task<AiResult<T>> RunAsync<T>(AiContract<T> contract, AiModelPin pin, Guid correlationId, AiInput input,
        CancellationToken cancellationToken) where T : class
        => RunAsync(contract, pin, correlationId, input, ProviderTimeout, _ => Task.FromResult(true), cancellationToken);

    private async Task<AiResult<T>> RunAsync<T>(AiContract<T> contract, AiModelPin pin, Guid correlationId, AiInput input,
        TimeSpan deadline, Func<CancellationToken, Task<bool>> reserve, CancellationToken cancellationToken) where T : class
    {
        var inputBytes = Encoding.UTF8.GetByteCount(input.Text) + input.Images.Sum(image => (long)image.Bytes.Length);
        if (correlationId == Guid.Empty || pin.Specialist != contract.Specialist || pin.Version != contract.Version ||
            (contract.RequiresImage && input.Images.Count == 0) || (!contract.RequiresImage && input.Images.Count != 0) ||
            Encoding.UTF8.GetByteCount(input.Text) > 32 * 1024 || input.Images.Count > 3 ||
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
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (!await reserve(timeout.Token)) return AiResult<T>.Fail(new AiFailure(AiFailureCode.BudgetExceeded));
            timeout.Token.ThrowIfCancellationRequested();
            var providerDuration = Stopwatch.StartNew();
            var response = await provider.InvokeAsync(new AiRequest(pin, correlationId, contract.Instructions,
                contract.Schema, input, contract.MaxOutputTokens), timeout.Token);
            providerDuration.Stop();
            var result = Map(contract, input, response);
            logger.LogInformation("AI {Specialist} {Provider} {Outcome}. Provider {ProviderMs} ms; total {ElapsedMs} ms; input {InputBytes} bytes; output {OutputBytes} bytes; tokens {InputTokens}/{OutputTokens}. {Detail}",
                contract.Specialist, pin.Provider, result.Failure?.Code.ToString() ?? "Validated", providerDuration.ElapsedMilliseconds,
                elapsed.ElapsedMilliseconds, inputBytes, response.Text is null ? 0 : Encoding.UTF8.GetByteCount(response.Text),
                response.InputTokens, response.OutputTokens, result.Failure?.Detail);
            return result;
        }
        catch (OperationCanceledException)
        {
            return AiResult<T>.Fail(cancellationToken.IsCancellationRequested
                ? new AiFailure(AiFailureCode.Cancelled)
                : new AiFailure(AiFailureCode.Timeout, true));
        }
    }

    private static AiResult<T> Map<T>(AiContract<T> contract, AiInput input, AiProviderResult response) where T : class
    {
        if (response.Failure is not null) return AiResult<T>.Fail(response.Failure);
        if (string.IsNullOrWhiteSpace(response.Text)) return AiResult<T>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
        if (Encoding.UTF8.GetByteCount(response.Text) > 256 * 1024)
            return AiResult<T>.Fail(new AiFailure(AiFailureCode.ContextLimit));
        if (contract.TextParser is { } parse) return parse(response.Text);
        try
        {
            using var json = JsonDocument.Parse(response.Text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var evaluation = contract.Validator!.Evaluate(json.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (!evaluation.IsValid) return AiResult<T>.Fail(new AiFailure(AiFailureCode.InvalidSchema, Detail: SchemaViolations(evaluation)));
            var value = json.RootElement.Deserialize<T>(OutputJson);
            if (value is null) return AiResult<T>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
            return HasAllowedReferences(value, input) ? AiResult<T>.Success(value)
                : AiResult<T>.Fail(new AiFailure(AiFailureCode.InvalidOutputReference));
        }
        catch (JsonException)
        {
            return AiResult<T>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
        }
    }

    // Schema paths come from the trusted contract. Instance paths can contain model-generated property names.
    private static string SchemaViolations(EvaluationResults evaluation) => string.Join("; ", (evaluation.Details ?? [])
        .Where(detail => !detail.IsValid && detail.Errors is { Count: > 0 } && !detail.EvaluationPath.ToString().Contains("/anyOf/"))
        .SelectMany(detail => detail.Errors!.Keys.Where(keyword => keyword is not ("properties" or "items"))
            .Select(keyword => $"{keyword}@{detail.EvaluationPath}"))
        .Distinct().Take(30));

    private static bool HasAllowedReferences<T>(T value, AiInput input) => value switch
    {
        // Candidate IDs are checked per item by ProductResolver and MerchandiseClassifier so one invented ID rejects only that item, not the batch.
        AiProductResolution response => response.Decisions.All(item => SubjectAllowed(input, item.LineId)),
        AiMerchandiseClassification response => response.Decisions.All(item => SubjectAllowed(input, item.CorrelationId)),
        _ => true
    };

    private static bool SubjectAllowed(AiInput input, string id) => input.AllowedSubjectIds?.Contains(id) == true;
}
