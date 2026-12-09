using System.Diagnostics;
using System.Text.Json;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using SkiaSharp;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// A page as the extraction stage transcribes it. <see cref="Source"/> is the image data tiling reads: the stored derivative, or
/// the normalized derivative when the page geometry is Applied (same original, same EXIF origin, other key, hash and size).
/// </summary>
public sealed record TranscriptionPage(ReceiptImage Image, ReceiptImageData Source, Homography? ToDerivative = null,
    string? GeometryVersion = null, byte[]? SourceBytes = null)
{
    public bool Normalized => ToDerivative is not null;

    /// <summary>
    /// The width segments and transcription tiles are planned against: always the current derivative's (G4c, ADR-37). A
    /// normalized page is narrower (background cropped) but must not cost more segments or calls than the derivative would.
    /// </summary>
    public int PlanningWidth => Image.Data.DerivedWidth;
}

/// <summary>
/// The single G4 hook before tiling: resolves, and computes once per derivative content and geometry version, the page geometry.
/// Never writes the original or the current derivative; the normalized derivative is a new private object of the workspace,
/// stored only when the geometry is Applied. Any failure (storage, decoding, native analysis) leaves the page on the current
/// derivative: preprocessing can never fail or block an extraction.
/// </summary>
public sealed class ReceiptPageNormalizer(BasketDbContext db, IObjectStorage objects, IReceiptGeometryAnalyzer analyzer,
    ReceiptNormalizationOptions options, TimeProvider time, ILogger<ReceiptPageNormalizer> logger)
{
    /// <summary>JPEG quality of the normalized derivative: the same as the current derivative.</summary>
    internal const int JpegQuality = 90;

    public async Task<TranscriptionPage> ResolveAsync(Guid workspaceId, ReceiptImage image, CancellationToken ct)
    {
        var unchanged = new TranscriptionPage(image, image.Data);
        if (!options.Enabled) return unchanged;
        try
        {
            var record = await FindAsync(image.Data.DerivedSha256, ct) ?? await AnalyzeAsync(workspaceId, image.Data, ct);
            if (record is not { Status: PageGeometryStatus.Applied }) return unchanged;
            // Read and hash-check the normalized object now, before the segmentation is fixed. G4c (review L5): an Applied row
            // whose object is missing or altered, or whose matrix is unusable, is replaced by a fresh analysis (deterministic:
            // the same geometry and pixels), so neither this page nor its review keep pointing at an object that is not there.
            if (Usable(record) && await ReadNormalizedAsync(workspaceId, record, ct) is { } bytes)
                return Page(image, record) with { SourceBytes = bytes };
            logger.LogWarning("Normalized derivative of image {ImageId} missing, altered or unusable: the page geometry is recomputed.",
                image.Id);
            await db.ReceiptPageGeometries.Where(row => row.Id == record.Id).ExecuteDeleteAsync(ct);
            record = await AnalyzeAsync(workspaceId, image.Data, ct);
            if (record is not { Status: PageGeometryStatus.Applied } || !Usable(record) ||
                await ReadNormalizedAsync(workspaceId, record, ct) is not { } fresh)
                return unchanged;
            return Page(image, record) with { SourceBytes = fresh };
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Never content: ids and the exception type only. Nothing is stored, so a later run analyzes the page again.
            logger.LogWarning("Page geometry of image {ImageId} unavailable ({Type}): the current derivative is used.", image.Id,
                exception.GetType().Name);
            return unchanged;
        }
    }

    /// <summary>
    /// G4c (ADR-37, M1): the page as the job fixed it (<see cref="PageSpacePin"/>), whatever the switch and the analyzer say now: a
    /// page pinned to its normalized derivative is planned from that geometry row (same version and object hash) so the job's
    /// checkpoints keep matching; if the object cannot be read now, the segments still to read fail as unavailable instead of
    /// moving the page to another space. Without a usable row (deleted, altered) the page falls back to its current derivative.
    /// </summary>
    public async Task<TranscriptionPage> ResolvePinnedAsync(Guid workspaceId, ReceiptImage image, PageSpacePin? pin,
        CancellationToken ct)
    {
        var unchanged = new TranscriptionPage(image, image.Data);
        if (pin is not { Normalized: true } || pin.DerivedSha256 != image.Data.DerivedSha256) return unchanged;
        try
        {
            var record = await db.ReceiptPageGeometries.AsNoTracking().SingleOrDefaultAsync(row =>
                row.DerivedSha256 == pin.DerivedSha256 && row.GeometryVersion == pin.GeometryVersion, ct);
            if (record is not { Status: PageGeometryStatus.Applied } || record.NormalizedSha256 != pin.NormalizedSha256 || !Usable(record))
            {
                logger.LogWarning("Pinned page geometry of image {ImageId} unavailable: the current derivative is used.", image.Id);
                return unchanged;
            }
            var page = Page(image, record);
            try
            {
                await using var source = objects.OpenRead(workspaceId, page.Source.DerivedKey);
                return page with { SourceBytes = await ReceiptExtractionTiles.ReadDerivedAsync(source, page.Source.DerivedSha256, ct) };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ReceiptStorageException)
            {
                logger.LogWarning("Normalized derivative of image {ImageId} unreadable ({Type}).", image.Id, exception.GetType().Name);
                return page;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Pinned page geometry of image {ImageId} unavailable ({Type}): the current derivative is used.", image.Id,
                exception.GetType().Name);
            return unchanged;
        }
    }

    /// <summary>
    /// The normalized object of a row, hash-checked; null when it is missing or its bytes are not the recorded ones. Other
    /// storage errors (permissions, I/O) propagate: they say nothing about the row.
    /// </summary>
    private async Task<byte[]?> ReadNormalizedAsync(Guid workspaceId, ReceiptPageGeometryRecord record, CancellationToken ct)
    {
        Stream source;
        try
        {
            source = objects.OpenRead(workspaceId, record.NormalizedKey!.Value);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        await using (source)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            int count;
            while ((count = await source.ReadAsync(chunk, ct)) != 0)
            {
                if (buffer.Length + count > ReceiptImageLimits.MaxImageBytes) return null;
                buffer.Write(chunk, 0, count);
            }
            var bytes = buffer.ToArray();
            return string.Equals(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), record.NormalizedSha256,
                StringComparison.Ordinal) ? bytes : null;
        }
    }

    /// <summary>An Applied row whose normalized object, sizes and finite invertible matrix can actually be used.</summary>
    public static bool Usable(ReceiptPageGeometryRecord record)
    {
        if (record is not { NormalizedKey: not null, NormalizedSha256.Length: > 0, NormalizedWidth: > 0, NormalizedHeight: > 0,
                DerivativeWidth: > 0, DerivativeHeight: > 0, ToDerivative: { Length: 9 } matrix } || !matrix.All(double.IsFinite))
            return false;
        try
        {
            Homography.FromArray(matrix).Inverse();
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            return false;
        }
    }

    private static TranscriptionPage Page(ReceiptImage image, ReceiptPageGeometryRecord record)
        => new(image, image.Data with
        {
            DerivedKey = record.NormalizedKey!.Value, DerivedSha256 = record.NormalizedSha256!,
            DerivedWidth = record.NormalizedWidth!.Value, DerivedHeight = record.NormalizedHeight!.Value
        }, Homography.FromArray(record.ToDerivative!), record.GeometryVersion);

    private Task<ReceiptPageGeometryRecord?> FindAsync(string derivedSha256, CancellationToken ct)
        => db.ReceiptPageGeometries.AsNoTracking().SingleOrDefaultAsync(row => row.DerivedSha256 == derivedSha256 &&
            row.GeometryVersion == PageGeometry.CurrentVersion, ct);

    private async Task<ReceiptPageGeometryRecord?> AnalyzeAsync(Guid workspaceId, ReceiptImageData data, CancellationToken ct)
    {
        byte[] derived;
        await using (var source = objects.OpenRead(workspaceId, data.DerivedKey))
            derived = await ReceiptExtractionTiles.ReadDerivedAsync(source, data.DerivedSha256, ct);
        // The derivative is our own JPEG (hash-checked above), decoded by SkiaSharp: OpenCV never sees encoded bytes (ADR-37).
        using var bitmap = SKBitmap.Decode(derived) ?? throw new InvalidDataException("Unreadable derivative.");
        if (bitmap.Width != data.DerivedWidth || bitmap.Height != data.DerivedHeight)
            throw new InvalidDataException("Derivative dimensions do not match the stored metadata.");
        var clock = Stopwatch.StartNew();
        using var analysis = analyzer.Analyze(bitmap);
        var geometry = analysis.Geometry;
        logger.LogInformation("Page geometry {Version} of derivative {Width}x{Height}: {Status} {Reason} in {Elapsed} ms.",
            geometry.Version, geometry.DerivativeWidth, geometry.DerivativeHeight, geometry.Status, geometry.Reason ?? "-",
            clock.ElapsedMilliseconds);
        var record = new ReceiptPageGeometryRecord
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, DerivedSha256 = data.DerivedSha256, GeometryVersion = geometry.Version,
            Status = geometry.Status, Reason = geometry.Reason, DerivativeWidth = geometry.DerivativeWidth,
            DerivativeHeight = geometry.DerivativeHeight,
            DetailsJson = JsonSerializer.Serialize(new PageGeometryDetails(geometry.Crop, geometry.Metrics), JsonSerializerOptions.Web),
            CreatedAt = time.GetUtcNow()
        };
        if (geometry.Status != PageGeometryStatus.Applied || analysis.Normalized is not { } normalized)
            return await InsertAsync(record, null, ct);

        byte[] jpeg;
        using (var encoded = normalized.Encode(SKEncodedImageFormat.Jpeg, JpegQuality)
                             ?? throw new InvalidDataException("Unable to encode the normalized derivative."))
            jpeg = encoded.ToArray();
        // G5: the physical rows of the stored normalized image (the one the transcriber and the UI see), detected once per page.
        var rows = DetectRows(jpeg);
        record.RowDetectorVersion = rows?.Version;
        record.RowsJson = rows is null ? null : JsonSerializer.Serialize(rows, JsonSerializerOptions.Web);
        using var pending = await objects.StageAsync(workspaceId, new MemoryStream(jpeg, writable: false),
            ReceiptImageLimits.MaxImageBytes, ct);
        record.NormalizedKey = pending.Key;
        record.NormalizedSha256 = pending.Sha256;
        record.NormalizedBytes = pending.Bytes;
        record.NormalizedWidth = geometry.NormalizedWidth;
        record.NormalizedHeight = geometry.NormalizedHeight;
        record.ToNormalized = geometry.ToNormalized;
        record.ToDerivative = geometry.ToDerivative;
        pending.Promote();
        return await InsertAsync(record, pending, ct);
    }

    /// <summary>Row detection is an addition: a failure leaves the rows unknown (null), never the page geometry.</summary>
    private NormalizedPageRows? DetectRows(byte[] jpeg)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            var rows = NormalizedPageRows.Detect(jpeg);
            logger.LogInformation("Printed rows {Version} of the normalized page: {Rows} rows in {Elapsed} ms.", rows?.Version ?? "-",
                rows?.Rows.Count ?? 0, clock.ElapsedMilliseconds);
            return rows;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning("Printed rows of the normalized page unavailable ({Type}).", exception.GetType().Name);
            return null;
        }
    }

    private async Task<ReceiptPageGeometryRecord?> InsertAsync(ReceiptPageGeometryRecord record, IPendingObject? stored,
        CancellationToken ct)
    {
        db.ReceiptPageGeometries.Add(record);
        try
        {
            await db.SaveChangesAsync(ct);
            return record;
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another run stored the same geometry first: keep that one (deterministic, same result) and drop our object.
            if (stored is not null) DeleteQuietly(record.WorkspaceId, stored.Key);
            return await FindAsync(record.DerivedSha256, ct);
        }
        catch
        {
            if (stored is not null) DeleteQuietly(record.WorkspaceId, stored.Key);
            throw;
        }
        finally
        {
            db.Entry(record).State = EntityState.Detached;
        }
    }

    private void DeleteQuietly(Guid workspaceId, Guid key)
    {
        try { objects.Delete(new StoredObject(workspaceId, key, Temporary: false)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { /* the sweep removes it later */ }
    }
}

public static class ReceiptNormalizationRegistration
{
    public static IServiceCollection AddReceiptNormalization(this IServiceCollection services, IConfiguration? configuration)
    {
        var options = ReceiptNormalizationOptions.From(configuration);
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IReceiptGeometryAnalyzer>(new OpenCvReceiptGeometryAnalyzer(options));
        services.AddScoped<ReceiptPageNormalizer>();
        return services;
    }
}
