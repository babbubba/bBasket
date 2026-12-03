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

    /// <summary>Pixel size of an encoded segment, without decoding its pixels; false when it is not a readable image.</summary>
    public static bool TryReadSize(byte[] source, out int width, out int height)
    {
        width = height = 0;
        try
        {
            using var data = SKData.CreateCopy(source);
            using var codec = SKCodec.Create(data);
            if (codec is null || codec.Info.Width is < 1 or > 4800 || codec.Info.Height is < 1 or > 4800) return false;
            (width, height) = (codec.Info.Width, codec.Info.Height);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Crops full-width horizontal bands of an encoded segment, decoding it once. Bands must lie inside the image.</summary>
    public static IReadOnlyList<byte[]> CropBands(byte[] source, IReadOnlyList<TranscriptionBand> bands)
    {
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data) ?? throw new IOException("Unable to read the receipt segment.");
        using var pixels = SKBitmap.Decode(codec) ?? throw new IOException("Unable to decode the receipt segment.");
        var crops = new List<byte[]>(bands.Count);
        foreach (var band in bands)
        {
            if (band.Top < 0 || band.Height < 1 || band.Top + band.Height > pixels.Height)
                throw new IOException("Invalid receipt tile bounds.");
            using var tile = new SKBitmap();
            if (!pixels.ExtractSubset(tile, new SKRectI(0, band.Top, pixels.Width, band.Top + band.Height)))
                throw new IOException("Unable to crop the receipt segment.");
            using var jpeg = tile.Encode(SKEncodedImageFormat.Jpeg, 90);
            crops.Add(jpeg?.ToArray() ?? throw new IOException("Unable to encode the receipt tile."));
        }
        return crops;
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

/// <summary>A tile's layout, boxes normalized to the tile, and where the tile sits in its segment.</summary>
internal sealed record TileLayout(TranscriptionBand Band, AiReceiptLayout Layout);

/// <summary>
/// Transcription of one segment: one call when the segment is not much taller than wide, otherwise balanced overlapping
/// tiles, one call each, whose layouts are merged deterministically. Nothing is deduplicated by text alone.
/// </summary>
internal static class ReceiptTranscription
{
    /// <summary>
    /// Reads the segment through <paramref name="read"/> (one transcriber call per image, parsed into a layout), refines every
    /// tile's boxes against its own image and returns the layout in segment coordinates. A failing tile fails the segment
    /// with that tile's failure, exactly like the single call of an untiled segment.
    /// <paramref name="observeTile"/> (optional, ADR-36 diagnostics seam) is called once per successfully read tile, in order,
    /// with the tile index (0 for an untiled segment), the layout as parsed and the layout after refinement, both in tile
    /// coordinates. It must not throw and cannot change the result.
    /// </summary>
    public static async Task<AiResult<AiReceiptLayout>> ReadAsync(AiImage segment, ReceiptTranscriptionOptions options,
        Func<AiImage, CancellationToken, Task<AiResult<AiReceiptLayout>>> read, CancellationToken ct,
        Action<int, AiReceiptLayout, AiReceiptLayout>? observeTile = null)
    {
        var bytes = segment.Bytes.ToArray();
        IReadOnlyList<TranscriptionBand> bands = [];
        var height = 0;
        if (ReceiptExtractionTiles.TryReadSize(bytes, out var width, out height)) bands = options.Plan(width, height);
        if (bands.Count < 2)
        {
            var whole = await read(segment, ct);
            if (whole.Value is not { } layout) return whole;
            var refined = ReceiptBoxRefiner.Refine(bytes, layout);
            observeTile?.Invoke(0, layout, refined);
            return AiResult<AiReceiptLayout>.Success(refined);
        }

        var crops = ReceiptExtractionTiles.CropBands(bytes, bands);
        var tiles = new List<TileLayout>(bands.Count);
        for (var index = 0; index < bands.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var part = await read(new AiImage(crops[index], "image/jpeg"), ct);
            if (part.Value is null) return part;
            var refined = ReceiptBoxRefiner.Refine(crops[index], part.Value);
            observeTile?.Invoke(index, part.Value, refined);
            tiles.Add(new TileLayout(bands[index], refined));
        }
        return AiResult<AiReceiptLayout>.Success(Merge(tiles, height));
    }

    private sealed class Entry(AiLayoutLine line, decimal? center, decimal height)
    {
        public AiLayoutLine Line { get; set; } = line;
        public decimal? Center { get; } = center;
        public decimal Height { get; } = height;
        public bool Keep { get; set; } = true;
    }

    /// <summary>
    /// Merges tile layouts (ordered from the top) into one layout in segment coordinates, boxes normalized to the segment.
    /// In an overlap the upper tile keeps the rows whose box center is above the middle of the band and the lower tile those
    /// below it. Rows are never merged because their text is equal: only a row read by both tiles at the cut, same normalized
    /// text and centers closer than half a row height, is one row; a row the cut would drop from both tiles is kept once.
    /// When the two reads of that same physical row differ only because one of them misses cells or words the other read (a
    /// price omitted at the top edge of the lower tile), the fuller read survives in the slot the cut assigned: evidence is
    /// fused, never invented; two reads that disagree on any text are left to the cut, unchanged.
    /// A row without a box that may lie in an overlap is kept and the layout is marked incomplete.
    /// </summary>
    public static AiReceiptLayout Merge(IReadOnlyList<TileLayout> tiles, int segmentHeight)
    {
        var height = (decimal)segmentHeight;
        var entries = tiles.Select(tile => tile.Layout.Lines.Select(line => ToSegment(line, tile.Band, height)).ToList()).ToList();
        var cuts = Enumerable.Range(0, tiles.Count - 1).Select(index =>
        {
            var top = tiles[index + 1].Band.Top / height;
            var bottom = (tiles[index].Band.Top + tiles[index].Band.Height) / height;
            return (Top: top, Bottom: bottom, Middle: (top + bottom) / 2);
        }).ToArray();

        var incomplete = tiles.Any(tile => tile.Layout.Incomplete);
        for (var index = 0; index < entries.Count; index++)
        {
            foreach (var entry in entries[index])
            {
                if (entry.Center is not { } center)
                {
                    incomplete |= MayLieInOverlap(entries[index], entry, cuts, index);
                    continue;
                }
                entry.Keep = (index == 0 || center >= cuts[index - 1].Middle) && (index == entries.Count - 1 || center < cuts[index].Middle);
            }
        }

        for (var cut = 0; cut < cuts.Length; cut++)
        {
            if (cuts[cut].Bottom <= cuts[cut].Top) continue;
            var upper = InBand(entries[cut], cuts[cut].Top, cuts[cut].Bottom);
            var lower = InBand(entries[cut + 1], cuts[cut].Top, cuts[cut].Bottom);
            var pairs = (from a in upper
                from b in lower
                let fuller = Fuller(a, b)
                where SamePlace(a, b) && (SameText(a, b) || fuller is not null)
                orderby Math.Abs(a.Center!.Value - b.Center!.Value)
                select (A: a, B: b, Fuller: fuller)).ToList();
            var used = new HashSet<Entry>();
            foreach (var (a, b, fuller) in pairs)
            {
                if (used.Contains(a) || used.Contains(b)) continue;
                used.Add(a);
                used.Add(b);
                if (fuller is not null)
                {
                    // Same physical row, one read a strict subset of the other: one row survives, carrying the fuller read.
                    // The slot is the one the cut kept (the upper tile's when both or neither were kept), so order is unchanged.
                    var slot = a.Keep || !b.Keep ? a : b;
                    slot.Line = fuller.Line;
                    (a.Keep, b.Keep) = (slot == a, slot == b);
                    continue;
                }
                // Read by both tiles and kept by both, or dropped by both: exactly one read survives (the taller box, the
                // upper tile's on a tie). Kept by one only is the normal case of the cut.
                if (a.Keep != b.Keep) continue;
                var survivor = b.Height > a.Height ? b : a;
                (a.Keep, b.Keep) = (survivor == a, survivor == b);
            }
        }

        return new AiReceiptLayout([.. entries.SelectMany(tile => tile.Where(entry => entry.Keep).Select(entry => entry.Line))], incomplete);
    }

    private static Entry[] InBand(List<Entry> entries, decimal top, decimal bottom)
        => [.. entries.Where(entry => entry.Center is { } center && center >= top && center <= bottom)];

    private static bool SamePlace(Entry a, Entry b)
        => a.Line.Role == b.Line.Role && Math.Abs(a.Center!.Value - b.Center!.Value) < Math.Min(a.Height, b.Height) / 2;

    private static bool SameText(Entry a, Entry b) => Normalize(a.Line.Text) == Normalize(b.Line.Text);

    /// <summary>
    /// The read that strictly contains the other, or null. Table rows with the same columns: every cell equal or empty in one of
    /// them, and one has more filled cells. Otherwise: the words of one are an ordered, non-empty, strict subsequence of the other's.
    /// </summary>
    private static Entry? Fuller(Entry a, Entry b)
    {
        if (SameText(a, b)) return null;
        if (a.Line.Cells is { } left && b.Line.Cells is { } right && left.Count == right.Count)
        {
            var (aOnly, bOnly) = (0, 0);
            for (var column = 0; column < left.Count; column++)
            {
                var (x, y) = (Normalize(left[column]), Normalize(right[column]));
                if (x == y) continue;
                if (x.Length == 0) bOnly++;
                else if (y.Length == 0) aOnly++;
                else return null;
            }
            return aOnly > 0 && bOnly == 0 && right.Any(cell => cell.Trim().Length > 0) ? a
                : bOnly > 0 && aOnly == 0 && left.Any(cell => cell.Trim().Length > 0) ? b
                : null;
        }

        var (wordsA, wordsB) = (Words(a.Line.Text), Words(b.Line.Text));
        return wordsA.Length > wordsB.Length && IsSubsequence(wordsB, wordsA) ? a
            : wordsB.Length > wordsA.Length && IsSubsequence(wordsA, wordsB) ? b
            : null;
    }

    private static string[] Words(string text) => Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool IsSubsequence(string[] part, string[] whole)
    {
        if (part.Length == 0) return false;
        var index = 0;
        foreach (var word in whole)
            if (index < part.Length && word == part[index]) index++;
        return index == part.Length;
    }

    private static string Normalize(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    /// <summary>A boxless row sits, in reading order, next to boxed rows: it may lie in an overlap when they do, or when nothing tells.</summary>
    private static bool MayLieInOverlap(List<Entry> tile, Entry entry, (decimal Top, decimal Bottom, decimal Middle)[] cuts, int index)
    {
        var position = tile.IndexOf(entry);
        var anchor = tile.Take(position).LastOrDefault(item => item.Center is not null) ?? tile.Skip(position + 1).FirstOrDefault(item => item.Center is not null);
        var overlaps = new List<(decimal Top, decimal Bottom)>();
        if (index > 0) overlaps.Add((cuts[index - 1].Top, cuts[index - 1].Bottom));
        if (index < cuts.Length) overlaps.Add((cuts[index].Top, cuts[index].Bottom));
        return anchor?.Center is not { } center ? overlaps.Count > 0 : overlaps.Any(overlap => center >= overlap.Top && center <= overlap.Bottom);
    }

    private static Entry ToSegment(AiLayoutLine line, TranscriptionBand band, decimal segmentHeight)
    {
        if (line.Bbox is not { } box) return new Entry(line, null, 0);
        var top = Math.Round((band.Top + box.Y * band.Height) / segmentHeight, 6);
        var tall = Math.Round(box.Height * band.Height / segmentHeight, 6);
        return new Entry(line with { Bbox = new AiBoundingBox(box.X, top, box.Width, tall) }, top + tall / 2, tall);
    }
}
