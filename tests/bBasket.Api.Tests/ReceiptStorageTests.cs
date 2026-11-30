using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;
using bBasket.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests;

[Collection(nameof(IdentityDatabase))]
public sealed class ReceiptStorageTests(IdentityDatabase factory)
{
    [PostgresFact]
    public async Task Upload_is_idempotent_private_and_preserves_oriented_original_through_attachment_and_sweep()
    {
        using var a = factory.CreateBrowser();
        using var b = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(a, factory.AccountA);
        await IdentityHttpTests.LoginAsync(b, factory.AccountB);
        var csrf = await IdentityHttpTests.GetCsrfAsync(a);
        var key = Guid.NewGuid().ToString("N");
        using var stage = await CreateAsync(a, csrf, key);
        Assert.Equal(HttpStatusCode.Created, stage.StatusCode);
        var location = stage.Headers.Location!.OriginalString;
        var uploadId = Guid.Parse(location.Split('/')[^1]);
        var original = MakeReceipt(includeExif: true);
        var hash = Convert.ToHexStringLower(SHA256.HashData(original));

        using var stored = await PutAsync(a, location, original, csrf);
        Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);
        Assert.Equal("\"2\"", stored.Headers.ETag?.Tag);
        using var repeated = await PutAsync(a, location, original, csrf);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        Assert.Equal(stored.Headers.ETag, repeated.Headers.ETag);
        using var stale = await PutAsync(a, location, MakeReceipt(includeExif: false), csrf);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var createReplay = await CreateAsync(a, csrf, key);
        Assert.Equal(stage.Headers.Location, createReplay.Headers.Location);
        Assert.Equal(await stage.Content.ReadAsStringAsync(), await createReplay.Content.ReadAsStringAsync());
        using var foreignStage = await b.GetAsync(location);
        Assert.Equal(HttpStatusCode.NotFound, foreignStage.StatusCode);
        using var foreignPage = await b.GetAsync($"{location}/pages/0");
        Assert.Equal(HttpStatusCode.NotFound, foreignPage.StatusCode);
        using var ownerPage = await a.GetAsync($"{location}/pages/0");
        Assert.Equal(HttpStatusCode.OK, ownerPage.StatusCode);
        Assert.True(ownerPage.Headers.CacheControl?.NoStore);
        Assert.Equal("attachment", ownerPage.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal(original, await ownerPage.Content.ReadAsByteArrayAsync());

        await using var attachmentScope = factory.Services.CreateAsyncScope();
        var db = attachmentScope.ServiceProvider.GetRequiredService<BasketDbContext>();
        var workspace = factory.AccountA.WorkspaceId!.Value;
        attachmentScope.ServiceProvider.GetRequiredService<WorkspaceScope>().Bind(workspace);
        var uploads = attachmentScope.ServiceProvider.GetRequiredService<ReceiptUploadService>();
        var storage = attachmentScope.ServiceProvider.GetRequiredService<IObjectStorage>();
        var page = Assert.Single(await uploads.PagesAsync(uploadId, default));
        Assert.Equal(hash, page.Data.Sha256);
        Assert.Equal(6, page.Data.EncodedOrigin);
        Assert.Equal((48, 24, 24, 48), (page.Data.Width, page.Data.Height, page.Data.DerivedWidth, page.Data.DerivedHeight));
        using var derivative = storage.OpenRead(workspace, page.Data.DerivedKey);
        using var buffer = new MemoryStream();
        await derivative.CopyToAsync(buffer);
        Assert.True(buffer.ToArray().AsSpan().IndexOf("Exif\0\0"u8) < 0);
        using var bitmap = SKBitmap.Decode(buffer.ToArray());
        Assert.Equal((24, 48), (bitmap.Width, bitmap.Height));
        Assert.True(bitmap.GetPixel(10, 8).Red > 200);
        Assert.True(bitmap.GetPixel(10, 40).Blue > 200);

        using var expiredStage = await CreateAsync(a, csrf, Guid.NewGuid().ToString("N"));
        var expiredLocation = expiredStage.Headers.Location!.OriginalString;
        var expiredId = Guid.Parse(expiredLocation.Split('/')[^1]);
        using var expiredPage = await PutAsync(a, expiredLocation, original, csrf);
        Assert.Equal(HttpStatusCode.NoContent, expiredPage.StatusCode);
        await db.ReceiptUploads.Where(row => row.Id == expiredId).ExecuteUpdateAsync(set =>
            set.SetProperty(row => row.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        using var expiredOwner = await a.GetAsync(expiredLocation);
        Assert.Equal(HttpStatusCode.Gone, expiredOwner.StatusCode);
        using var expiredForeign = await b.GetAsync(expiredLocation);
        Assert.Equal(HttpStatusCode.NotFound, expiredForeign.StatusCode);

        // Simulate a crash after a blob promotion and before the database commit.
        using var orphan = await storage.StageAsync(workspace, new MemoryStream(original), original.Length, default);
        orphan.Promote();
        var directory = Path.Combine(factory.StorageRoot, workspace.ToString("N"));
        foreach (var file in Directory.EnumerateFiles(directory, "*.blob"))
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));

        await using var transaction = await db.Database.BeginTransactionAsync();
        var locked = await uploads.LockOpenUploadAsync(workspace, factory.AccountA.Id, uploadId, default);
        var draft = new ReceiptDraft
        {
            Id = Guid.NewGuid(), WorkspaceId = workspace, ReceiptId = factory.AccountA.ReceiptId,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        db.ReceiptDrafts.Add(draft);
        await uploads.AttachAsync(locked, draft, 2, [hash], default);
        await db.SaveChangesAsync();

        await using var maintenanceScope = factory.Services.CreateAsyncScope();
        var sweep = maintenanceScope.ServiceProvider.GetRequiredService<StorageMaintenance>().SweepAsync();
        await Assert.ThrowsAsync<TimeoutException>(() => sweep.WaitAsync(TimeSpan.FromMilliseconds(150)));
        await transaction.CommitAsync();
        var outcome = await sweep.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, outcome.ExpiredStages);
        Assert.Equal(3, outcome.RemovedObjects);
        Assert.False(File.Exists(Path.Combine(directory, $"{orphan.Key:N}.blob")));
        var image = Assert.Single(await db.ReceiptImages.Where(item => item.DraftId == draft.Id).ToListAsync());
        using var attached = await a.GetAsync($"/api/v1/receipt-images/{image.Id}");
        Assert.Equal(HttpStatusCode.OK, attached.StatusCode);
        Assert.Equal(original, await attached.Content.ReadAsByteArrayAsync());
        using var foreign = await b.GetAsync($"/api/v1/receipt-images/{image.Id}");
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    [PostgresFact]
    public async Task Rejects_missing_csrf_stale_preconditions_mime_mismatch_byte_pixel_limits_and_link_paths()
    {
        using var client = factory.CreateBrowser();
        await IdentityHttpTests.LoginAsync(client, factory.AccountB);
        var token = await IdentityHttpTests.GetCsrfAsync(client);
        using var stage = await CreateAsync(client, token, Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Created, stage.StatusCode);
        var location = stage.Headers.Location!.OriginalString;
        var image = MakeReceipt(includeExif: false);
        using var noCsrf = await PutAsync(client, location, image, null);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
        using var noVersion = await PutAsync(client, location, image, token, version: null);
        Assert.Equal((HttpStatusCode)428, noVersion.StatusCode);
        using var badMime = await PutAsync(client, location, image, token, mime: "image/png");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, badMime.StatusCode);
        using var tooLarge = await PutAsync(client, location, new byte[(int)ReceiptImageLimits.MaxImageBytes + 1], token);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        var sizeMarker = image.AsSpan().IndexOf(new byte[] { 0xff, 0xc0 });
        Assert.True(sizeMarker >= 0);
        image.AsSpan(sizeMarker + 5, 4).Fill(0x23); // Baseline JPEG SOF advertises 8995 × 8995 pixels.
        using var pixelLimit = await PutAsync(client, location, image, token);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, pixelLimit.StatusCode);

        var storage = factory.Services.GetRequiredService<IObjectStorage>();
        var workspace = Guid.NewGuid();
        var linkedRoot = Path.Combine(factory.StorageRoot, workspace.ToString("N"));
        if (OperatingSystem.IsLinux())
        {
            using var target = new MemoryStream(MakeReceipt(includeExif: false));
            Directory.CreateSymbolicLink(linkedRoot, factory.KeyDirectory);
            await Assert.ThrowsAsync<IOException>(() => storage.StageAsync(workspace, target, target.Length, default));
            Directory.Delete(linkedRoot);
        }

        using var cancel = new HttpRequestMessage(HttpMethod.Delete, location);
        cancel.Headers.Add("X-CSRF-TOKEN", token);
        cancel.Headers.IfMatch.Add(new EntityTagHeaderValue("\"1\""));
        using var cancelled = await client.SendAsync(cancel);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        using var closed = await client.GetAsync(location);
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
    }

    internal static async Task<HttpResponseMessage> CreateAsync(HttpClient client, string token, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/receipt-uploads")
        { Content = JsonContent.Create(new { }) };
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    internal static async Task<HttpResponseMessage> PutAsync(HttpClient client, string location, byte[] bytes,
        string? token, string? version = "\"1\"", string mime = "image/jpeg", int pageIndex = 0)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(file, "file", "../../outside.jpg");
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{location}/pages/{pageIndex}") { Content = form };
        if (token is not null) request.Headers.Add("X-CSRF-TOKEN", token);
        if (version is not null) request.Headers.IfMatch.Add(new EntityTagHeaderValue(version));
        return await client.SendAsync(request);
    }

    internal static byte[] MakeReceipt(bool includeExif)
    {
        using var bitmap = new SKBitmap(48, 24);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Blue);
        using var paint = new SKPaint { Color = SKColors.Red };
        canvas.DrawRect(0, 0, 24, 24, paint);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 95);
        var bytes = jpeg.ToArray();
        if (!includeExif) return bytes;

        byte[] orientation = [0xff, 0xe1, 0, 34, 69, 120, 105, 102, 0, 0,
            73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0];
        return [.. bytes.AsSpan(0, 2), .. orientation, .. bytes.AsSpan(2)];
    }
}
