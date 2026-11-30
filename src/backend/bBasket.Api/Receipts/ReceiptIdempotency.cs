using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Receipts;

internal sealed class ReceiptIdempotency(BasketDbContext db, RequestActor actor, TimeProvider clock)
{
    internal async Task<ReceiptOperationResult<T>> RunAsync<T>(string operation, string key, string payloadHash,
        Func<CancellationToken, Task<ReceiptOperationResult<T>>> mutate, CancellationToken ct)
    {
        var workspace = actor.WorkspaceId!.Value;
        var keyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var lockKey = $"{workspace:N}:{actor.UserId:N}:{operation}:{keyHash}";

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var locked = await db.Database.SqlQuery<bool>($"""
            SELECT pg_try_advisory_xact_lock(hashtextextended({lockKey}, 13)) AS "Value"
            """).SingleAsync(ct);
        if (!locked) throw new ReceiptApiException(409, "idempotency_in_progress");
        await RequireActiveActorAsync(db, actor, ct);

        var prior = await db.ReceiptOperations.SingleOrDefaultAsync(row => row.WorkspaceId == workspace &&
            row.ActorId == actor.UserId && row.Operation == operation && row.KeyHash == keyHash, ct);
        var now = clock.GetUtcNow();
        if (prior is not null && prior.ExpiresAt > now)
        {
            if (!string.Equals(payloadHash, prior.PayloadHash, StringComparison.Ordinal))
                throw new ReceiptApiException(409, "idempotency_conflict");
            return JsonSerializer.Deserialize<ReceiptOperationResult<T>>(prior.ResultJson, ReceiptInput.Json)
                ?? throw new InvalidOperationException("A durable receipt result could not be read.");
        }

        var result = await mutate(ct);
        var resultJson = JsonSerializer.Serialize(result, ReceiptInput.Json);
        if (prior is null)
        {
            db.ReceiptOperations.Add(new ReceiptOperation
            {
                WorkspaceId = workspace, ActorId = actor.UserId, Operation = operation, KeyHash = keyHash,
                PayloadHash = payloadHash, ResultJson = resultJson, ExpiresAt = now.AddDays(7)
            });
        }
        else
        {
            prior.PayloadHash = payloadHash;
            prior.ResultJson = resultJson;
            prior.ExpiresAt = now.AddDays(7);
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    internal static async Task RequireActiveActorAsync(BasketDbContext db, RequestActor actor, CancellationToken ct)
    {
        if (!await WorkspaceWriteGuard.IsActiveAsync(db, actor.WorkspaceId!.Value, actor.UserId, actor.SecurityStamp, ct))
            throw new ReceiptApiException(403, "forbidden");
    }
}
