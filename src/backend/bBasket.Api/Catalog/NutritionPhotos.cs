using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using bBasket.Api.Security;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.NutritionExtraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

internal sealed class NutritionPhotoService(BasketDbContext db, PrivateWriter writer, RequestActor actor,
    NutritionCaptureService captures, ReceiptUploadService uploads, IObjectStorage objects, AiConfigurationStore configuration,
    NutritionJobStore? jobs = null, NutritionJobDispatcher? dispatcher = null)
{
    public async Task<(NutritionCaptureView View, bool Replay)> CreateAsync(NutritionPhotoForm input, string? idempotencyKey, CancellationToken ct)
    {
        if (jobs is null || dispatcher is null) throw new CatalogApiException(503, "processing_unavailable");
        if (input.File.Length is < 1 or > NutritionExtractionDefaults.MaxImages)
            throw new CatalogApiException(422, "nutrition_image_count");
        if (input.File.Any(file => file.Length > ReceiptImageLimits.MaxImageBytes) ||
            input.File.Sum(file => file.Length) > NutritionExtractionDefaults.MaxUploadBytes)
            throw new CatalogApiException(413, "image_byte_limit");

        var workspace = writer.Workspace;
        var keyHash = Hash(idempotencyKey ?? Guid.NewGuid().ToString("N"));
        var staged = new List<PendingReceiptPage>();
        var unique = new List<PendingReceiptPage>();
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var file in input.File)
            {
                await using var stream = file.OpenReadStream();
                var page = await uploads.PreparePageAsync(workspace, stream, file.ContentType, ct);
                staged.Add(page);
                if (hashes.Add(page.Data.Sha256)) unique.Add(page);
            }
            var payloadHash = Hash(JsonSerializer.Serialize(new
            {
                input.ProductId, input.ProposalId, input.FormatId, Images = unique.Select(page => page.Data.Sha256).ToArray()
            }));
            var (captureId, jobId, replay) = await writer.RunAsync(async () =>
            {
                var lockKey = $"{workspace:N}:{actor.UserId:N}:{keyHash}";
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 31))", ct);
                var prior = await db.NutritionJobs.AsNoTracking().SingleOrDefaultAsync(row => row.RequestedByUserId == actor.UserId &&
                    row.IdempotencyKeyHash == keyHash, ct);
                if (prior is not null)
                {
                    if (prior.PayloadHash != payloadHash) throw new CatalogApiException(409, "idempotency_conflict");
                    return (prior.CaptureId, prior.Id, true);
                }

                var newJobId = Guid.NewGuid();
                var capture = await captures.AddAsync(new NutritionCaptureInput(input.ProductId, input.ProposalId, input.FormatId, null),
                    NutritionOrigin.Photo, newJobId, null, ct);
                var pin = await configuration.PinCurrentAsync([AiSpecialist.NutritionExtractor], ct);
                jobs.Add(workspace, capture.Id, capture.Version, actor.UserId, pin, keyHash, payloadHash, newJobId, db);
                await uploads.AttachNutritionImagesAsync(workspace, capture.Id, unique, ct);
                return (capture.Id, newJobId, false);
            }, ct);
            await dispatcher.DispatchAfterCommitAsync(jobId, workspace, ct);
            return (await captures.GetAsync(captureId, ct) ?? throw new CatalogApiException(404, "not_found"), replay);
        }
        finally
        {
            foreach (var page in staged) page.Dispose();
        }
    }

    public async Task<Stream?> OpenImageAsync(Guid id, Guid imageId, CancellationToken ct)
    {
        var key = await (from image in db.NutritionImages.AsNoTracking()
                         join capture in db.NutritionCaptures.AsNoTracking() on image.CaptureId equals capture.Id
                         where capture.Id == id && capture.Status != NutritionCaptureStatus.Discarded && image.Id == imageId
                         select (Guid?)image.Data.DerivedKey).SingleOrDefaultAsync(ct);
        return key is { } objectKey ? objects.OpenRead(writer.Workspace, objectKey) : null;
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
