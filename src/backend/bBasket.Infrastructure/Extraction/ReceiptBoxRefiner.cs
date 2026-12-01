using bBasket.Infrastructure.Ai;
using SkiaSharp;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Deterministic refinement of Estimated layout boxes against the image actually sent to the transcriber (bands of printed
/// ink). Contract: returns a layout with the same lines in the same order and the same text; a line may only change from
/// Estimated to Refined, and only when the refinement is coherent. Detected boxes and lines without a box are never changed.
/// Coordinates are normalized to the given image.
///
/// A group is a run of contiguous Estimated lines sharing one region (same left edge and width, same share height, each
/// line starting where the previous one ends): the even split of one region by <see cref="ReceiptLayoutReader"/>. The group
/// is refined only when the region contains exactly as many ink bands as lines (small vertical tolerance) and every line
/// moves by at most half a line pitch; otherwise it is left Estimated, because a wrong region or fused bands (crumpled
/// paper) would otherwise silently snap lines onto the wrong row.
/// </summary>
internal static class ReceiptBoxRefiner
{
    private const int MaxSide = 2400;
    private const double MaxShiftPitch = 0.5;
    private const double EdgeTolerancePitch = 0.25;
    private const double MaxBandHeightPitch = 1.25;
    private const double MinBandHeightPitch = 0.2;
    private const double MaxSplitGapPitch = 0.1;
    private const double MaxSplitHeightPitch = 0.95;
    private const decimal Epsilon = 0.0005m;

    public static AiReceiptLayout Refine(byte[] jpeg, AiReceiptLayout layout)
    {
        var groups = FindGroups(layout.Lines);
        if (groups.Count == 0) return layout;
        try
        {
            using var data = SKData.CreateCopy(jpeg);
            using var codec = SKCodec.Create(data);
            if (codec is null) return layout;
            using var decoded = SKBitmap.Decode(codec);
            if (decoded is null || decoded.Width < 8 || decoded.Height < 8) return layout;
            using var scaled = Scale(decoded);
            var gray = new Gray(scaled ?? decoded);
            var lines = layout.Lines.ToList();
            var changed = false;
            foreach (var group in groups)
            {
                var refined = RefineGroup(gray, lines, group);
                if (refined is null) continue;
                for (var index = 0; index < group.Count; index++) lines[group.Start + index] = refined[index];
                changed = true;
            }
            return changed ? layout with { Lines = lines } : layout;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Refinement is an optional improvement: an undecodable image keeps the estimated boxes.
            return layout;
        }
    }

    private static SKBitmap? Scale(SKBitmap source)
    {
        var longest = Math.Max(source.Width, source.Height);
        if (longest <= MaxSide) return null;
        var factor = (double)MaxSide / longest;
        var info = new SKImageInfo(Math.Max(1, (int)Math.Round(source.Width * factor)), Math.Max(1, (int)Math.Round(source.Height * factor)),
            source.ColorType, source.AlphaType);
        return source.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
    }

    private readonly record struct Group(int Start, int Count);

    private static List<Group> FindGroups(IReadOnlyList<AiLayoutLine> lines)
    {
        var groups = new List<Group>();
        var start = -1;
        for (var index = 0; index <= lines.Count; index++)
        {
            var continues = index < lines.Count && IsEstimated(lines[index]) &&
                (start < 0 || SameRegion(lines[index - 1].Bbox!, lines[index].Bbox!));
            if (continues)
            {
                if (start < 0) start = index;
                continue;
            }
            if (start >= 0) groups.Add(new Group(start, index - start));
            start = index < lines.Count && IsEstimated(lines[index]) ? index : -1;
        }
        return groups;
    }

    private static bool IsEstimated(AiLayoutLine line) =>
        line.Quality == AiBoxQuality.Estimated && line.Bbox is { Width: > 0, Height: > 0 };

    private static bool SameRegion(AiBoundingBox previous, AiBoundingBox next) =>
        Math.Abs(previous.X - next.X) <= Epsilon && Math.Abs(previous.Width - next.Width) <= Epsilon &&
        Math.Abs(previous.Height - next.Height) <= Epsilon && Math.Abs(previous.Y + previous.Height - next.Y) <= Epsilon;

    private static AiLayoutLine[]? RefineGroup(Gray gray, List<AiLayoutLine> lines, Group group)
    {
        var first = lines[group.Start].Bbox!;
        var width = gray.Width;
        var height = gray.Height;
        var left = (int)Math.Floor((double)first.X * width);
        var right = (int)Math.Ceiling((double)(first.X + first.Width) * width);
        var pitch = (double)first.Height * height;
        var regionTop = (double)first.Y * height;
        var regionBottom = regionTop + pitch * group.Count;
        left = Math.Clamp(left, 0, width - 1);
        right = Math.Clamp(right, left + 1, width);
        if (pitch < 6 || regionTop < 0 || regionBottom > height + pitch || right - left < 8) return null;

        var margin = (int)Math.Ceiling(pitch * 0.75);
        var top = Math.Max(0, (int)Math.Floor(regionTop) - margin);
        var bottom = Math.Min(height, (int)Math.Ceiling(regionBottom) + margin);
        if (bottom - top < 4) return null;
        var mask = gray.InkMask(left, right, top, bottom);
        var bands = FindBands(mask, right - left, bottom - top, pitch)
            .Select(band => band with { Y0 = band.Y0 + top, Y1 = band.Y1 + top })
            .Where(band => (band.Y0 + band.Y1 + 1) / 2.0 >= regionTop - EdgeTolerancePitch * pitch &&
                (band.Y0 + band.Y1 + 1) / 2.0 <= regionBottom + EdgeTolerancePitch * pitch)
            .ToList();
        if (bands.Count != group.Count) return null;

        var result = new AiLayoutLine[group.Count];
        var padding = Math.Max(1, (int)Math.Round(pitch * 0.03));
        for (var index = 0; index < group.Count; index++)
        {
            var band = bands[index];
            var bandHeight = band.Y1 - band.Y0 + 1;
            var lineCenter = regionTop + pitch * (index + 0.5);
            var bandCenter = (band.Y0 + band.Y1 + 1) / 2.0;
            if (Math.Abs(bandCenter - lineCenter) > MaxShiftPitch * pitch || bandHeight > MaxBandHeightPitch * pitch ||
                bandHeight < MinBandHeightPitch * pitch) return null;
            var extent = InkExtent(mask, right - left, band.Y0 - top, band.Y1 - top);
            if (extent is null) return null;
            var x0 = Math.Max(0, left + extent.Value.Min - padding);
            var x1 = Math.Min(width, left + extent.Value.Max + 1 + padding);
            var y0 = Math.Max(0, band.Y0 - padding);
            var y1 = Math.Min(height, band.Y1 + 1 + padding);
            var source = lines[group.Start + index];
            result[index] = source with
            {
                Bbox = new AiBoundingBox((decimal)x0 / width, (decimal)y0 / height, (decimal)(x1 - x0) / width, (decimal)(y1 - y0) / height),
                Quality = AiBoxQuality.Refined
            };
        }
        return result;
    }

    private readonly record struct Band(int Y0, int Y1);

    /// <summary>Text bands of the horizontal ink projection: peaks above a quarter of the 90th percentile, close peaks and shallow valleys merged.</summary>
    private static List<Band> FindBands(bool[] mask, int width, int height, double pitch)
    {
        var profile = new float[height];
        for (var y = 0; y < height; y++)
        {
            var count = 0;
            var row = y * width;
            for (var x = 0; x < width; x++) if (mask[row + x]) count++;
            profile[y] = count;
        }
        var radius = Math.Max(1, (int)Math.Round(pitch / 14));
        var smooth = new float[height];
        for (var y = 0; y < height; y++)
        {
            float sum = 0;
            var count = 0;
            for (var k = -radius; k <= radius; k++)
            {
                var at = y + k;
                if (at < 0 || at >= height) continue;
                sum += profile[at];
                count++;
            }
            smooth[y] = sum / count;
        }
        var positive = smooth.Where(value => value > 0).Order().ToArray();
        if (positive.Length == 0) return [];
        var p90 = positive[(int)(positive.Length * 0.9)];
        var minPeakDistance = Math.Max(3, (int)Math.Round(pitch * 0.3));
        var peaks = new List<int>();
        for (var y = 1; y < height - 1; y++)
        {
            if (smooth[y] < smooth[y - 1] || smooth[y] <= smooth[y + 1] || smooth[y] <= 0.25f * p90) continue;
            if (peaks.Count > 0 && y - peaks[^1] < minPeakDistance)
            {
                if (smooth[y] > smooth[peaks[^1]]) peaks[^1] = y;
            }
            else peaks.Add(y);
        }
        for (var changed = true; changed;)
        {
            changed = false;
            for (var index = 0; index + 1 < peaks.Count; index++)
            {
                var valley = float.MaxValue;
                for (var y = peaks[index]; y <= peaks[index + 1]; y++) valley = Math.Min(valley, smooth[y]);
                if (valley <= 0.7f * Math.Min(smooth[peaks[index]], smooth[peaks[index + 1]])) continue;
                peaks.RemoveAt(smooth[peaks[index]] >= smooth[peaks[index + 1]] ? index + 1 : index);
                changed = true;
                break;
            }
        }
        var bands = new List<Band>();
        for (var index = 0; index < peaks.Count; index++)
        {
            var peak = peaks[index];
            var low = index == 0 ? 0 : ValleyBetween(smooth, peaks[index - 1], peak);
            var high = index == peaks.Count - 1 ? height - 1 : ValleyBetween(smooth, peak, peaks[index + 1]);
            var threshold = 0.18f * smooth[peak];
            var y0 = peak;
            while (y0 > low && smooth[y0 - 1] > threshold) y0--;
            var y1 = peak;
            while (y1 < high && smooth[y1 + 1] > threshold) y1++;
            bands.Add(new Band(y0, y1));
        }
        return MergeSplitLines(bands, pitch);
    }

    /// <summary>
    /// A faded or two-tone printed line can show two peaks. Neighbouring bands that touch (gap up to a tenth of the pitch) and
    /// together fit in less than one line pitch are one line; two real lines never fit in that space.
    /// </summary>
    private static List<Band> MergeSplitLines(List<Band> bands, double pitch)
    {
        for (var index = 0; index + 1 < bands.Count;)
        {
            var gap = bands[index + 1].Y0 - bands[index].Y1 - 1;
            var combined = bands[index + 1].Y1 - bands[index].Y0 + 1;
            if (gap <= MaxSplitGapPitch * pitch && combined <= MaxSplitHeightPitch * pitch)
            {
                bands[index] = new Band(bands[index].Y0, bands[index + 1].Y1);
                bands.RemoveAt(index + 1);
            }
            else index++;
        }
        return bands;
    }

    private static int ValleyBetween(float[] values, int from, int to)
    {
        var at = from;
        var low = float.MaxValue;
        for (var y = from; y <= to; y++)
        {
            if (values[y] >= low) continue;
            low = values[y];
            at = y;
        }
        return at;
    }

    private static (int Min, int Max)? InkExtent(bool[] mask, int width, int y0, int y1)
    {
        var min = -1;
        var max = -1;
        for (var x = 0; x < width; x++)
        {
            var count = 0;
            for (var y = y0; y <= y1; y++) if (mask[y * width + x]) count++;
            if (count < 2) continue;
            if (min < 0) min = x;
            max = x;
        }
        return min < 0 ? null : (min, max);
    }

    /// <summary>Luminance plane with an integral image, for a local-contrast ink mask (pixel clearly darker than its surroundings).</summary>
    private sealed class Gray
    {
        private readonly byte[] luminance;
        private readonly int[] integral;
        private readonly int radius;

        public Gray(SKBitmap bitmap)
        {
            Width = bitmap.Width;
            Height = bitmap.Height;
            luminance = new byte[Width * Height];
            var packed = bitmap.ColorType is SKColorType.Rgba8888 or SKColorType.Bgra8888;
            var swap = bitmap.ColorType == SKColorType.Bgra8888;
            var bytes = packed ? bitmap.GetPixelSpan() : default;
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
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
                        red = color.Red;
                        green = color.Green;
                        blue = color.Blue;
                    }
                    luminance[y * Width + x] = (byte)Math.Round(0.299 * red + 0.587 * green + 0.114 * blue);
                }
            }
            integral = new int[(Width + 1) * (Height + 1)];
            for (var y = 0; y < Height; y++)
            {
                var row = 0;
                for (var x = 0; x < Width; x++)
                {
                    row += luminance[y * Width + x];
                    integral[(y + 1) * (Width + 1) + x + 1] = integral[y * (Width + 1) + x + 1] + row;
                }
            }
            radius = Math.Clamp((int)Math.Round(Math.Max(Width, Height) / 100.0), 8, 30);
        }

        public int Width { get; }
        public int Height { get; }

        public bool[] InkMask(int left, int right, int top, int bottom)
        {
            var width = right - left;
            var mask = new bool[width * (bottom - top)];
            var stride = Width + 1;
            for (var y = top; y < bottom; y++)
            {
                var ya = Math.Max(0, y - radius);
                var yb = Math.Min(Height, y + radius + 1);
                for (var x = left; x < right; x++)
                {
                    var xa = Math.Max(0, x - radius);
                    var xb = Math.Min(Width, x + radius + 1);
                    var sum = integral[yb * stride + xb] - integral[ya * stride + xb] - integral[yb * stride + xa] + integral[ya * stride + xa];
                    var mean = (double)sum / ((xb - xa) * (yb - ya));
                    mask[(y - top) * width + x - left] = mean > 120 && luminance[y * Width + x] < mean - 40;
                }
            }
            return mask;
        }
    }
}
