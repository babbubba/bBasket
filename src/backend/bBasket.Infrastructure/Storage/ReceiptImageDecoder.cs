using SkiaSharp;

namespace bBasket.Infrastructure.Storage;

public static class ReceiptImageLimits
{
    public const int MaxPages = 10;
    public const long MaxImageBytes = 15 * 1024 * 1024;
    public const long MaxImagePixels = 40_000_000;
    public const long MaxUploadBytes = 100 * 1024 * 1024;
    public const long MaxUploadPixels = 160_000_000;
    public const int DerivedMaxSide = 2400;
}

public sealed class ReceiptStorageException(int statusCode, string code) : Exception
{
    public int StatusCode => statusCode;
    public string Code => code;
}

internal static class ReceiptImageDecoder
{
    public static DecodedImage Decode(Stream original, string? declaredMime)
    {
        using var codec = SKCodec.Create(original);
        var mime = codec?.EncodedFormat switch
        {
            SKEncodedImageFormat.Jpeg => "image/jpeg",
            SKEncodedImageFormat.Png => "image/png",
            SKEncodedImageFormat.Webp => "image/webp",
            _ => null
        };
        // Browsers may supply a generic file part type. A declared image subtype must match the signature.
        if (codec is null || mime is null || (declaredMime is not null && declaredMime != "application/octet-stream" &&
                                             !string.Equals(declaredMime, mime, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ReceiptStorageException(415, "unsupported_image_type");
        }

        var size = codec.Info.Size;
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > ReceiptImageLimits.MaxImagePixels)
        {
            throw new ReceiptStorageException(413, "image_pixel_limit");
        }
        if (codec.FrameCount > 1)
        {
            throw new ReceiptStorageException(422, "animated_image");
        }

        using var pixels = new SKBitmap(size.Width, size.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
        {
            throw new ReceiptStorageException(422, "invalid_image");
        }

        var origin = codec.EncodedOrigin;
        var swapped = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var orientedWidth = swapped ? size.Height : size.Width;
        var orientedHeight = swapped ? size.Width : size.Height;
        var ratio = Math.Min(1f, (float)ReceiptImageLimits.DerivedMaxSide / Math.Max(orientedWidth, orientedHeight));
        var derivedWidth = Math.Max(1, (int)Math.Round(orientedWidth * ratio));
        var derivedHeight = Math.Max(1, (int)Math.Round(orientedHeight * ratio));
        using var derived = new SKBitmap(derivedWidth, derivedHeight);
        using var canvas = new SKCanvas(derived);
        canvas.Clear(SKColors.White);
        canvas.Scale((float)derivedWidth / orientedWidth, (float)derivedHeight / orientedHeight);
        var transform = Orientation(origin, size.Width, size.Height);
        canvas.Concat(in transform);
        canvas.DrawBitmap(pixels, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
        using var encoded = derived.Encode(SKEncodedImageFormat.Jpeg, 90);
        return new DecodedImage(mime, size.Width, size.Height, (int)origin, derivedWidth, derivedHeight, encoded.ToArray());
    }

    private static SKMatrix Orientation(SKEncodedOrigin origin, int width, int height) => origin switch
    {
        SKEncodedOrigin.TopRight => Matrix(-1, 0, width, 0, 1, 0),
        SKEncodedOrigin.BottomRight => Matrix(-1, 0, width, 0, -1, height),
        SKEncodedOrigin.BottomLeft => Matrix(1, 0, 0, 0, -1, height),
        SKEncodedOrigin.LeftTop => Matrix(0, 1, 0, 1, 0, 0),
        SKEncodedOrigin.RightTop => Matrix(0, -1, height, 1, 0, 0),
        SKEncodedOrigin.RightBottom => Matrix(0, -1, height, -1, 0, width),
        SKEncodedOrigin.LeftBottom => Matrix(0, 1, 0, -1, 0, width),
        _ => SKMatrix.Identity
    };

    private static SKMatrix Matrix(float x, float xy, float tx, float yx, float y, float ty) => new()
    {
        ScaleX = x, SkewX = xy, TransX = tx, SkewY = yx, ScaleY = y, TransY = ty, Persp2 = 1
    };

    internal sealed record DecodedImage(string Mime, int Width, int Height, int Origin, int DerivedWidth,
        int DerivedHeight, byte[] Bytes);
}
