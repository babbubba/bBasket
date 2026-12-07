using System.Globalization;
using bBasket.Api.Security;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace bBasket.Api.Storage;

internal static class ReceiptStorageEndpoints
{
    public static void MapReceiptStorage(this RouteGroupBuilder api)
    {
        var storage = api.MapGroup("").RequireAuthorization(BasketPolicies.Workspace)
            .WithTags("Receipt storage").AddEndpointFilter(HandleStorageErrorsAsync);
        var uploads = storage.MapGroup("/receipt-uploads");
        uploads.MapPost("/", CreateAsync).WithSummary("Open an upload stage.");
        uploads.MapGet("/{id:guid}", GetAsync).WithSummary("Read upload stage status and page hashes.");
        uploads.MapPut("/{id:guid}/pages/{pageIndex:int}", PutPageAsync)
            .Accepts<UploadPageForm>("multipart/form-data").WithSummary("Upload one original image into the stage.");
        uploads.MapGet("/{id:guid}/pages/{pageIndex:int}", GetPageAsync).WithSummary("Download a staged original image.");
        uploads.MapDelete("/{id:guid}", CancelAsync).WithSummary("Cancel an open upload stage.");
        storage.MapGet("/receipt-images/{id:guid}", GetImageAsync).WithSummary("Download an attached receipt original.");
        storage.MapGet("/receipt-images/{id:guid}/normalized", GetNormalizedImageAsync)
            .WithSummary("Download the normalized derivative of an attached page (only when its geometry is Applied).");
    }

    private static async Task<IResult> CreateAsync(UploadTarget target, RequestActor actor, HttpContext context,
        ReceiptUploadService uploads, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(configuration["Storage:RootPath"])) throw new ReceiptStorageException(503, "storage_unavailable");
        var key = ReadIdempotencyKey(context.Request);

        var hasTarget = target != new UploadTarget();
        if (hasTarget && (target.ReceiptId is null || target.ReceiptId == Guid.Empty || target.DraftId is null ||
                          target.DraftId == Guid.Empty || target.ExpectedDraftVersion is not > 0))
        {
            throw new ReceiptStorageException(400, "invalid_upload_target");
        }

        var upload = await uploads.CreateAsync(actor.WorkspaceId!.Value, actor.UserId, actor.SecurityStamp,
            key, target, cancellationToken);
        SetEtag(context, 1);
        return TypedResults.Created($"/api/v1/receipt-uploads/{upload.Id}", new UploadCreatedResponse(upload.Id,
            upload.CreatedAt.AddHours(24), new UploadLimits(ReceiptImageLimits.MaxPages, ReceiptImageLimits.MaxImageBytes,
                ReceiptImageLimits.MaxImagePixels, ReceiptImageLimits.MaxUploadBytes, ReceiptImageLimits.MaxUploadPixels)));
    }

    private static async Task<Ok<UploadStatusResponse>> GetAsync(Guid id, RequestActor actor, HttpContext context,
        ReceiptUploadService uploads, CancellationToken cancellationToken)
    {
        var upload = await uploads.GetAsync(id, actor.UserId, cancellationToken);
        uploads.RequireOpen(upload);
        var pages = await uploads.PagesAsync(id, cancellationToken);
        SetEtag(context, upload.Version);
        return TypedResults.Ok(new UploadStatusResponse(upload.Id, upload.ExpiresAt, upload.Version,
            pages.Select(page => new UploadPageResponse(page.PageIndex, page.Data.Sha256, page.Data.MimeType,
                page.Data.Bytes, page.Data.Width, page.Data.Height)).ToArray()));
    }

    private static async Task<IResult> PutPageAsync(Guid id, int pageIndex, RequestActor actor, HttpContext context,
        ReceiptUploadService uploads, CancellationToken cancellationToken)
    {
        if (pageIndex is < 0 or >= ReceiptImageLimits.MaxPages) throw new ReceiptStorageException(400, "invalid_page_index");
        var upload = await uploads.GetAsync(id, actor.UserId, cancellationToken);
        uploads.RequireOpen(upload);
        var expected = ReadEtag(context.Request);
        var media = MediaTypeHeaderValue.Parse(context.Request.ContentType ?? "application/octet-stream");
        if (!string.Equals(media.MediaType.Value, "multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            throw new ReceiptStorageException(415, "multipart_required");
        }
        var boundary = HeaderUtilities.RemoveQuotes(media.Boundary).Value;
        if (boundary is not { Length: > 0 and <= 70 }) throw new ReceiptStorageException(400, "invalid_multipart_boundary");
        var reader = new MultipartReader(boundary, context.Request.Body) { HeadersCountLimit = 8, HeadersLengthLimit = 8192 };
        var section = await reader.ReadNextSectionAsync(cancellationToken);
        var file = section?.AsFileSection();
        if (file?.FileStream is not { } stream || file.Name != "file")
            throw new ReceiptStorageException(400, "image_file_required");

        using var pending = await uploads.PreparePageAsync(actor.WorkspaceId!.Value, stream,
            section!.ContentType, cancellationToken);
        if (await reader.ReadNextSectionAsync(cancellationToken) is not null)
        {
            throw new ReceiptStorageException(400, "exactly_one_image_required");
        }

        var version = await uploads.PutPageAsync(actor.WorkspaceId!.Value, actor.UserId, actor.SecurityStamp, id,
            pageIndex, expected, pending, cancellationToken);
        SetEtag(context, version);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> CancelAsync(Guid id, RequestActor actor, HttpContext context,
        ReceiptUploadService uploads, CancellationToken cancellationToken)
    {
        uploads.RequireOpen(await uploads.GetAsync(id, actor.UserId, cancellationToken));
        await uploads.CancelAsync(actor.WorkspaceId!.Value, actor.UserId, actor.SecurityStamp, id,
            ReadEtag(context.Request), cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetPageAsync(Guid id, int pageIndex, RequestActor actor, HttpContext context,
        ReceiptUploadService uploads, BasketDbContext db, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var upload = await uploads.GetAsync(id, actor.UserId, cancellationToken);
        uploads.RequireOpen(upload);
        var data = await db.ReceiptUploadPages.AsNoTracking().Where(row => row.UploadId == id && row.PageIndex == pageIndex)
            .Select(row => row.Data).SingleOrDefaultAsync(cancellationToken);
        return Download(data, actor.WorkspaceId!.Value, context, storage);
    }

    private static async Task<IResult> GetImageAsync(Guid id, RequestActor actor, HttpContext context,
        BasketDbContext db, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var data = await db.ReceiptImages.AsNoTracking().Where(row => row.Id == id)
            .Select(row => row.Data).SingleOrDefaultAsync(cancellationToken);
        return Download(data, actor.WorkspaceId!.Value, context, storage);
    }

    /// <summary>
    /// Contract C (G4): the normalized derivative, with the same authorization and workspace isolation as the original (the
    /// image row and the geometry are both read through the workspace query filter). 404 when there is none or normalization
    /// is disabled. Served as stored, never re-encoded.
    /// </summary>
    private static async Task<IResult> GetNormalizedImageAsync(Guid id, RequestActor actor, HttpContext context,
        BasketDbContext db, IObjectStorage storage, ReceiptNormalizationOptions normalization, CancellationToken cancellationToken)
    {
        if (!normalization.Enabled) return TypedResults.NotFound();
        var derived = await db.ReceiptImages.AsNoTracking().Where(row => row.Id == id)
            .Select(row => row.Data.DerivedSha256).SingleOrDefaultAsync(cancellationToken);
        if (derived is null) return TypedResults.NotFound();
        var key = await db.ReceiptPageGeometries.AsNoTracking().Where(row => row.DerivedSha256 == derived &&
                row.GeometryVersion == PageGeometry.CurrentVersion && row.Status == PageGeometryStatus.Applied)
            .Select(row => row.NormalizedKey).SingleOrDefaultAsync(cancellationToken);
        if (key is not { } normalizedKey) return TypedResults.NotFound();
        Stream file;
        try { file = storage.OpenRead(actor.WorkspaceId!.Value, normalizedKey); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return TypedResults.NotFound(); }
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(file, "image/jpeg", "receipt-normalized.jpg", enableRangeProcessing: true);
    }

    private static IResult Download(ReceiptImageData? data, Guid workspace, HttpContext context, IObjectStorage storage)
    {
        if (data is null) return TypedResults.NotFound();
        Stream file;
        try { file = storage.OpenRead(workspace, data.OriginalKey); }
        // The bytes were removed by an explicit, authorized purge: the original no longer exists (not a transient storage fault).
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return TypedResults.NotFound(); }
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        var extension = data.MimeType switch { "image/jpeg" => "jpg", "image/png" => "png", _ => "webp" };
        return TypedResults.File(file, data.MimeType, $"receipt.{extension}", enableRangeProcessing: true);
    }

    internal static string ReadIdempotencyKey(HttpRequest request)
    {
        var values = request.Headers["Idempotency-Key"];
        if (values.Count != 1 || values[0] is not { Length: > 0 and <= 128 } key ||
            key.Any(character => character < 0x21 || character > 0x7e))
        {
            throw new ReceiptStorageException(400, "idempotency_key_required");
        }
        return key;
    }

    internal static long ReadEtag(HttpRequest request)
    {
        return IfMatchHeader.Read(request, out var version, minimum: 1) switch
        {
            IfMatchState.Missing => throw new ReceiptStorageException(428, "if_match_required"),
            IfMatchState.Invalid => throw new ReceiptStorageException(400, "invalid_if_match"),
            _ => version
        };
    }

    internal static void SetEtag(HttpContext context, long version)
        => context.Response.Headers.ETag = $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    private static async ValueTask<object?> HandleStorageErrorsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (ReceiptStorageException exception) { return Problem(exception.StatusCode, exception.Code); }
        catch (ObjectSizeLimitException) { return Problem(413, "image_byte_limit"); }
        catch (Exception exception) when (exception is InvalidDataException or FormatException)
        { return Problem(400, "invalid_multipart"); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        { return Problem(503, "storage_unavailable"); }
    }

    private static IResult Problem(int status, string code) => TypedResults.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });
}

internal sealed record UploadPageForm(IFormFile File);
internal sealed record UploadCreatedResponse(Guid Id, DateTimeOffset ExpiresAt, UploadLimits Limits);
internal sealed record UploadLimits(int MaxPages, long MaxImageBytes, long MaxImagePixels, long MaxUploadBytes, long MaxUploadPixels);
internal sealed record UploadStatusResponse(Guid Id, DateTimeOffset ExpiresAt, long Version, IReadOnlyList<UploadPageResponse> Pages);
internal sealed record UploadPageResponse(int PageIndex, string Sha256, string MimeType, long Bytes, int Width, int Height);
