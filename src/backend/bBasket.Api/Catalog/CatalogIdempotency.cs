using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Api.Catalog;

/// <summary>
/// Optional <c>Idempotency-Key</c> for catalog writes (curator POSTs, proposals, decisions, authorizations). One
/// transaction takes a per-(actor, key) advisory lock, replays a stored result for the same operation (method, path and
/// the actor's workspace) and payload,
/// rejects the same key with another operation or payload (409), otherwise runs the handler and stores the result (status,
/// Location, ETag and body)
/// durably in the same commit. Failed attempts roll back entirely and are not stored, so they can be retried.
/// </summary>
internal sealed class CatalogIdempotencyFilter(BasketDbContext db, RequestActor actor, TimeProvider clock,
    IOptions<JsonOptions> json) : IEndpointFilter
{
    public const string Header = "Idempotency-Key";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (!http.Request.Headers.TryGetValue(Header, out var values)) return await next(context);
        if (values.Count != 1 || !IsValidKey(values[0])) throw new CatalogApiException(422, "invalid_idempotency_key");

        var ct = http.RequestAborted;
        var keyHash = Hex(values[0]!);
        // The workspace is part of the operation: the same key in another workspace of the same actor is never a replay (409 instead).
        var operation = $"{http.Request.Method} {http.Request.Path.Value?.ToLowerInvariant()}" +
            (actor.WorkspaceId is { } workspace ? $" ws:{workspace:N}" : "");
        var payloadHash = Hex(JsonSerializer.Serialize(context.Arguments.Where(IsPayload).ToArray(), json.Value.SerializerOptions));
        var options = json.Value.SerializerOptions;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lockKey = $"{actor.UserId:N}:{keyHash}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 17))", ct);
        var now = clock.GetUtcNow();
        var prior = await db.CatalogOperations.SingleOrDefaultAsync(row => row.ActorId == actor.UserId && row.KeyHash == keyHash, ct);
        if (prior is not null && prior.ExpiresAt > now)
        {
            if (!string.Equals(prior.Operation, operation, StringComparison.Ordinal) ||
                !string.Equals(prior.PayloadHash, payloadHash, StringComparison.Ordinal))
                throw new CatalogApiException(409, "idempotency_conflict");
            return new ReplayResult(prior.StatusCode, prior.Location, prior.ETag, prior.ResultJson);
        }

        var result = await next(context);
        var (status, location, value) = Describe(result);
        if (status >= 400) return result;
        var stored = JsonSerializer.Serialize(value, options);
        // Versioned writes answer with the new ETag (set by the handler): the replay must give the client the same one.
        var etag = http.Response.Headers.ETag.Count == 1 ? http.Response.Headers.ETag[0] : null;
        if (prior is null)
        {
            db.CatalogOperations.Add(new CatalogOperation
            {
                ActorId = actor.UserId, KeyHash = keyHash, Operation = operation, PayloadHash = payloadHash, StatusCode = status,
                Location = location, ETag = etag, ResultJson = stored, CreatedAt = now, ExpiresAt = now + Retention
            });
        }
        else
        {
            prior.Operation = operation; prior.PayloadHash = payloadHash; prior.StatusCode = status; prior.Location = location; prior.ETag = etag;
            prior.ResultJson = stored; prior.CreatedAt = now; prior.ExpiresAt = now + Retention;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static (int Status, string? Location, object? Value) Describe(object? result)
    {
        while (result is INestedHttpResult nested) result = nested.Result;
        if (result is not IResult)
            return (StatusCodes.Status200OK, null, result);
        var status = (result as IStatusCodeHttpResult)?.StatusCode ?? StatusCodes.Status200OK;
        var value = (result as IValueHttpResult)?.Value;
        var location = result.GetType().GetProperty("Location")?.GetValue(result) as string;
        return result is IStatusCodeHttpResult && (result is IValueHttpResult || status is 204)
            ? (status, location, value)
            : throw new InvalidOperationException("An idempotent endpoint must return a status code with an optional value.");
    }

    /// <summary>Request bodies and route/query scalars take part in the payload hash; services and tokens do not.</summary>
    private static bool IsPayload(object? argument)
        => argument is Guid or string or int or long or bool or DateOnly ||
           argument?.GetType().Name.EndsWith("Input", StringComparison.Ordinal) == true;

    internal static bool IsValidKey(string? key)
        => key is { Length: >= 8 and <= 128 } && key.All(character => character is > ' ' and < '\u007f');

    private static string Hex(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private sealed class ReplayResult(int status, string? location, string? etag, string body) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            http.Response.StatusCode = status;
            if (location is not null) http.Response.Headers.Location = location;
            if (etag is not null) http.Response.Headers.ETag = etag;
            http.Response.Headers["Idempotent-Replayed"] = "true";
            if (status == StatusCodes.Status204NoContent) return;
            http.Response.ContentType = "application/json; charset=utf-8";
            await http.Response.WriteAsync(body);
        }
    }
}
