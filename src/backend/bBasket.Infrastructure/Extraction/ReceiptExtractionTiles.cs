using System.Security.Cryptography;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Persistence;
using SkiaSharp;

namespace bBasket.Infrastructure.Extraction;

internal static class ReceiptExtractionTiles
{
    private const int MaxBytes = 8 * 1024 * 1024;

    public static IReadOnlyList<ReceiptSegmentGeometry> Plan(ReceiptImage image)
    {
        var data = image.Data;
        var maxHeight = Math.Max(1024, data.DerivedWidth * 2);
        var segments = new List<ReceiptSegmentGeometry>();
        for (var top = 0; top < data.DerivedHeight; top += maxHeight - 128)
        {
            var height = Math.Min(maxHeight, data.DerivedHeight - top);
            segments.Add(new ReceiptSegmentGeometry(image.PageIndex, segments.Count, data.DerivedHeight, top, height, data.EncodedOrigin));
            if (top + height == data.DerivedHeight) break;
        }
        return segments;
    }

    public static async Task<byte[]> ReadDerivedAsync(Stream stream, string expectedHash, CancellationToken ct)
    {
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct)) != 0)
        {
            if (output.Length + count > MaxBytes) throw new IOException("Derived receipt image exceeds the extraction limit.");
            await output.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        var bytes = output.ToArray();
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), expectedHash, StringComparison.Ordinal))
            throw new IOException("Derived receipt image checksum mismatch.");
        return bytes;
    }

    public static byte[] Crop(byte[] source, ReceiptImageData image, ReceiptSegmentGeometry geometry)
    {
        if (geometry.Top == 0 && geometry.Height == geometry.PageHeight) return source;
        if (image.DerivedWidth is < 1 or > 2400 || image.DerivedHeight is < 1 or > 2400)
            throw new IOException("Invalid derived receipt dimensions.");
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width != image.DerivedWidth || codec.Info.Height != image.DerivedHeight)
            throw new IOException("Derived receipt dimensions do not match the stored metadata.");
        using var pixels = SKBitmap.Decode(codec);
        using var tile = new SKBitmap();
        if (pixels is null || !pixels.ExtractSubset(tile,
                new SKRectI(0, geometry.Top, image.DerivedWidth, geometry.Top + geometry.Height)))
            throw new IOException("Unable to crop the derived receipt image.");
        using var jpeg = tile.Encode(SKEncodedImageFormat.Jpeg, 90);
        return jpeg?.ToArray() ?? throw new IOException("Unable to encode the derived receipt tile.");
    }

    public static AiBoundingBox? ToOriginal(AiBoundingBox? box, ReceiptSegmentGeometry segment)
    {
        if (box is null || segment.PageHeight <= 0 || box.X < 0 || box.Y < 0 || box.Width <= 0 || box.Height <= 0 ||
            box.X + box.Width > 1 || box.Y + box.Height > 1) return null;
        var left = box.X;
        var right = box.X + box.Width;
        var top = (segment.Top + box.Y * segment.Height) / segment.PageHeight;
        var bottom = (segment.Top + (box.Y + box.Height) * segment.Height) / segment.PageHeight;
        var points = new[] { Invert(left, top), Invert(left, bottom), Invert(right, top), Invert(right, bottom) };
        return new AiBoundingBox(points.Min(point => point.X), points.Min(point => point.Y),
            points.Max(point => point.X) - points.Min(point => point.X), points.Max(point => point.Y) - points.Min(point => point.Y));

        (decimal X, decimal Y) Invert(decimal x, decimal y) => segment.EncodedOrigin switch
        {
            2 => (1 - x, y), 3 => (1 - x, 1 - y), 4 => (x, 1 - y), 5 => (y, x),
            6 => (y, 1 - x), 7 => (1 - y, 1 - x), 8 => (1 - y, x), _ => (x, y)
        };
    }
}
