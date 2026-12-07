using SkiaSharp;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// 8-bit luminance (BT.601), row by row, of an image already decoded by SkiaSharp (GEO-UX contract A). Created once from a
/// decoded <see cref="SKBitmap"/>; never from uploaded bytes, so decoding stays behind the existing image limits.
/// </summary>
public sealed class GrayImage
{
    private readonly byte[] pixels;

    private GrayImage(int width, int height, byte[] pixels)
    {
        Width = width;
        Height = height;
        this.pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public ReadOnlyMemory<byte> Pixels => pixels;

    /// <summary>Luminance of a decoded bitmap (any color type SkiaSharp can read a pixel of).</summary>
    public static GrayImage FromBitmap(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        var width = bitmap.Width;
        var height = bitmap.Height;
        var luminance = new byte[width * height];
        var packed = bitmap.ColorType is SKColorType.Rgba8888 or SKColorType.Bgra8888;
        var swap = bitmap.ColorType == SKColorType.Bgra8888;
        var bytes = packed ? bitmap.GetPixelSpan() : default;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double red, green, blue;
                if (packed)
                {
                    var at = y * bitmap.RowBytes + x * 4;
                    red = bytes[at + (swap ? 2 : 0)];
                    green = bytes[at + 1];
                    blue = bytes[at + (swap ? 0 : 2)];
                }
                else
                {
                    var color = bitmap.GetPixel(x, y);
                    (red, green, blue) = (color.Red, color.Green, color.Blue);
                }
                luminance[y * width + x] = (byte)Math.Round(0.299 * red + 0.587 * green + 0.114 * blue);
            }
        }
        return new GrayImage(width, height, luminance);
    }

    internal byte this[int x, int y] => pixels[y * Width + x];

    internal ReadOnlySpan<byte> Span => pixels;
}
