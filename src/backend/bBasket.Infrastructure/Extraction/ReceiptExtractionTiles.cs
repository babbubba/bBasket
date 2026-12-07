using System.Security.Cryptography;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.Persistence;
using SkiaSharp;

namespace bBasket.Infrastructure.Extraction;

internal static class ReceiptExtractionTiles
{
    private const int MaxBytes = 8 * 1024 * 1024;

    /// <summary>
    /// Segments of the page image: at most max(1024, 2 × <paramref name="planningWidth"/>) tall, overlapping by 128 px.
    /// <paramref name="planningWidth"/> defaults to the image width; a normalized page is planned against the width of its current
    /// derivative (G4c, ADR-37), so cropping the background never makes a page cost more segments or calls.
    /// </summary>
    public static IReadOnlyList<ReceiptSegmentGeometry> Plan(ReceiptImage image, int? planningWidth = null)
    {
        var data = image.Data;
        var maxHeight = Math.Max(1024, (planningWidth ?? data.DerivedWidth) * 2);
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
        using var pixels = Decode(source);
        return CropBands(pixels, bands);
    }

    /// <summary>The decoded pixels of an encoded segment.</summary>
    public static SKBitmap Decode(byte[] source)
    {
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data) ?? throw new IOException("Unable to read the receipt segment.");
        return SKBitmap.Decode(codec) ?? throw new IOException("Unable to decode the receipt segment.");
    }

    /// <summary>Crops full-width horizontal bands of a decoded segment, each encoded as the transcriber receives it (JPEG 90).</summary>
    public static IReadOnlyList<byte[]> CropBands(SKBitmap pixels, IReadOnlyList<TranscriptionBand> bands)
    {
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
/// Where the tiles of a tall segment are cut (tiling tiles-v2, GEO G2). The balanced plan of <see cref="ReceiptTranscriptionOptions"/>
/// fixes how many tiles and roughly where; each cut is then moved into the whitespace between two printed rows, found by
/// <see cref="ReceiptRowDetector"/> on the whole segment before cropping: the bottom edge of the upper tile and the top edge of
/// the lower tile each lie inside a row gap. A horizontal edge in a gap is clean when no printed row crosses it (tilt across the
/// row included); on tilted dense print the ends of the neighbouring rows may still reach it, and the edge with the least
/// clipping wins, never one that cuts deeper than half a row (that is cutting through the row, as the planned cut may). The
/// tile count never changes (the call budget is fixed from it); an edge moves outward only within the slack the aspect limit
/// leaves, and the overlap keeps at least half of its configured height, so a row clipped at an edge lies near it and belongs,
/// by the middle rule of the merge, to the other tile, which sees it whole. When no gap qualifies the planned cut is kept, and
/// the trace says why.
/// </summary>
internal static class ReceiptTileCuts
{
    public const string Version = "tiles-v2";
    /// <summary>Both edges of the overlap in whitespace that no printed row crosses.</summary>
    public const string Gap = "gap";
    /// <summary>Both edges in a row gap, but the ends of tilted rows reach an edge (less than half a row, the least possible).</summary>
    public const string ClippedGap = "gap:tilted-rows-clipped";
    public const string NoRows = "fixed:no-rows";
    public const string NoGap = "fixed:no-gap";
    /// <summary>Rows on paper curled beyond the detector's angle range may tilt this much: their envelope is taken this wide.</summary>
    private const double CurledAngleDegrees = 8;
    /// <summary>An edge cutting a row deeper than this share of its height cuts through the row.</summary>
    private const double MaxClip = 0.5;

    public static (IReadOnlyList<TranscriptionBand> Bands, AiTilingTrace Trace) Place(GrayImage segment, IReadOnlyList<TranscriptionBand> planned,
        ReceiptTranscriptionOptions options)
    {
        if (planned.Count < 2) return (planned, new AiTilingTrace(Version, []));
        var model = ReceiptRowDetector.Detect(segment);
        if (model.Rows.Count == 0 || model.Gaps.Count == 0) return (planned, new AiTilingTrace(Version, [.. Enumerable.Repeat(NoRows, planned.Count - 1)]));
        var height = segment.Height;
        var (inGap, clip) = Lines(model, height);
        var tile = planned.Max(band => band.Height);
        var maxTile = Math.Max(tile, (int)Math.Floor(segment.Width * options.MaxAspect));
        var overlap = options.OverlapPixels;
        var minOverlap = (overlap + 1) / 2;
        var slack = Math.Min(overlap / 4, Math.Max(0, (maxTile - tile) / 2));
        var tops = planned.Select(band => band.Top).ToArray();
        var bottoms = planned.Select(band => band.Top + band.Height).ToArray();
        var cuts = new string[planned.Count - 1];
        for (var cut = 0; cut < cuts.Length; cut++)
        {
            var (plannedBottom, plannedTop) = (bottoms[cut], tops[cut + 1]);
            (double Worst, double Sum, int Distance, int Bottom, int Top)? best = null;
            for (var bottom = Math.Max(tops[cut] + 1, plannedBottom - overlap / 2); bottom <= Math.Min(height - 1, plannedBottom + slack); bottom++)
            {
                if (!inGap[bottom] || clip[bottom] >= MaxClip) continue;
                for (var top = Math.Max(tops[cut] + 1, plannedTop - slack); top <= Math.Min(plannedTop + overlap / 2, bottom - minOverlap); top++)
                {
                    if (!inGap[top] || clip[top] >= MaxClip) continue;
                    var candidate = (Math.Max(clip[bottom], clip[top]), clip[bottom] + clip[top],
                        Math.Abs(bottom - plannedBottom) + Math.Abs(top - plannedTop), bottom, top);
                    if (best is null || candidate.CompareTo(best.Value) < 0) best = candidate;
                }
            }
            // The planned edges stay when no gap does better than them.
            if (best is not { } found || found.Worst >= Math.Max(clip[plannedBottom], clip[plannedTop]))
            {
                cuts[cut] = clip[plannedBottom] == 0 && clip[plannedTop] == 0 ? Gap : NoGap;
                continue;
            }
            (bottoms[cut], tops[cut + 1]) = (found.Bottom, found.Top);
            cuts[cut] = found.Worst == 0 ? Gap : ClippedGap;
        }
        var bands = tops.Select((top, index) => new TranscriptionBand(top, bottoms[index] - top)).ToArray();
        return (bands, new AiTilingTrace(Version, cuts));
    }

    /// <summary>
    /// For every horizontal line y (the boundary above pixel row y): whether it lies inside a gap between two printed rows at the
    /// centre of the segment, and how deep it cuts into the rows it crosses (the deepest, as a share of the row height), each row
    /// taken with its ink extent widened by its tilt across its width.
    /// </summary>
    private static (bool[] InGap, double[] Clip) Lines(PrintedRowModel model, int height)
    {
        var inGap = new bool[height + 1];
        foreach (var gap in model.Gaps)
            for (var y = Math.Max(0, (int)Math.Ceiling(gap.Top)); y <= Math.Min(height, (int)Math.Floor(gap.Bottom)); y++)
                inGap[y] = true;
        var clip = new double[height + 1];
        foreach (var row in model.Rows)
        {
            var angle = row.Confidence > 0 ? row.AngleDegrees : CurledAngleDegrees;
            var drift = Math.Abs(Math.Tan(angle * Math.PI / 180)) * (row.Right - row.Left) / 2;
            var (top, bottom) = (row.Top - drift, row.Bottom + drift);
            var rowHeight = Math.Max(1, row.Bottom - row.Top);
            for (var y = Math.Max(0, (int)Math.Floor(top) + 1); y <= Math.Min(height, (int)Math.Ceiling(bottom) - 1); y++)
                clip[y] = Math.Max(clip[y], Math.Min(y - top, bottom - y) / rowHeight);
        }
        return (inGap, clip);
    }
}

/// <summary>
/// Transcription of one segment: one call when the segment is not much taller than wide, otherwise balanced overlapping
/// tiles, one call each, whose layouts are merged deterministically. Nothing is deduplicated by text alone.
/// </summary>
internal static partial class ReceiptTranscription
{
    /// <summary>
    /// Reads the segment through <paramref name="read"/> (one transcriber call per image, parsed into a layout), refines every
    /// tile's boxes against its own image and returns the layout in segment coordinates. The tiles are cut in the whitespace
    /// between printed rows where possible (<see cref="ReceiptTileCuts"/>); the merged layout carries the tiling trace. A failing tile fails the segment
    /// with that tile's failure, exactly like the single call of an untiled segment.
    /// <paramref name="observeTile"/> (optional, ADR-36 diagnostics seam) is called once per successfully read tile, in order,
    /// with the tile index (0 for an untiled segment), the layout as parsed and the layout after refinement, both in tile
    /// coordinates. It must not throw and cannot change the result. <paramref name="planningWidth"/>: see the remark in the body.
    /// </summary>
    public static async Task<AiResult<AiReceiptLayout>> ReadAsync(AiImage segment, ReceiptTranscriptionOptions options,
        Func<AiImage, CancellationToken, Task<AiResult<AiReceiptLayout>>> read, CancellationToken ct,
        Action<int, AiReceiptLayout, AiReceiptLayout>? observeTile = null, int? planningWidth = null)
    {
        var bytes = segment.Bytes.ToArray();
        IReadOnlyList<TranscriptionBand> bands = [];
        var height = 0;
        // planningWidth (G4c): a segment of a normalized page is banded against its current derivative's width, like the segment
        // plan, so the narrower crop never needs more tiles (calls) than the derivative would; null = the image's own width.
        if (ReceiptExtractionTiles.TryReadSize(bytes, out var width, out height)) bands = options.Plan(planningWidth ?? width, height);
        if (bands.Count < 2)
        {
            var whole = await read(segment, ct);
            if (whole.Value is not { } layout) return whole;
            var refined = ReceiptBoxRefiner.Refine(bytes, layout);
            observeTile?.Invoke(0, layout, refined);
            return AiResult<AiReceiptLayout>.Success(refined);
        }

        // One decode of the segment: the cuts are placed in the whitespace between printed rows, then the tiles are cropped.
        IReadOnlyList<byte[]> crops;
        AiTilingTrace trace;
        using (var pixels = ReceiptExtractionTiles.Decode(bytes))
        {
            (bands, trace) = ReceiptTileCuts.Place(GrayImage.FromBitmap(pixels), bands, options);
            crops = ReceiptExtractionTiles.CropBands(pixels, bands);
        }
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
        return AiResult<AiReceiptLayout>.Success(Merge(tiles, height) with { Tiling = trace });
    }

    private sealed class Entry(AiLayoutLine line, decimal? center, decimal height, int tile, decimal tileTop, decimal tileBottom)
    {
        public AiLayoutLine Line { get; set; } = line;
        public decimal? Center { get; } = center;
        public decimal Height { get; } = height;
        public bool Keep { get; set; } = true;
        public int Tile { get; set; } = tile;
        public AiMergeOutcome Outcome { get; set; } = AiMergeOutcome.Single;
        public List<AiEvidenceConflict> Conflicts { get; } = [];

        /// <summary>Distance of the box center from the nearest edge of the tile that read it: larger = better seen.</summary>
        public decimal Depth { get; } = center is { } c ? Math.Min(c - tileTop, tileBottom - c) : 0;
    }

    /// <summary>
    /// Merges tile layouts (ordered from the top) into one layout in segment coordinates, boxes normalized to the segment.
    /// In an overlap the upper tile keeps the rows whose box center is above the middle of the band and the lower tile those
    /// below it. Rows are never merged because their text is equal: the reads of the two tiles in the overlap are paired by
    /// sequence (see <see cref="Align"/>): two precise boxes whose centers are closer than half a row height are one row
    /// whatever their text (the role is compared, not required); a pair with an Estimated box needs a similar text too. Two equal reads, or one strictly fuller than the
    /// other (a price omitted at the top edge of the lower tile), give one row without conflict. Two discordant reads of the same
    /// physical row always give exactly one row, whichever side of the cut their boxes fall on: the one the cut kept, or, when the
    /// cut kept both or neither, the one seen farther from its own tile edge (the upper on a tie); the other read travels as a
    /// conflict (TileReadDisagreement, TileEconomicDisagreement when the printed money amounts differ as a multiset, read by the
    /// evidence tokenizer with their signs, TileRowDuplicated when both were kept) and the layout is incomplete whenever the
    /// conflict is economic or the cut could not decide. A row read as one box by a tile and as several boxes by the other is
    /// compared as one row (joined left to right): a structural difference alone is never economic. A read in an overlap that no
    /// read of the other tile can stand for (none at the same place or with the same text) is kept even on the wrong side of the
    /// cut, and the layout is incomplete.
    /// A row without a box that may lie in an overlap is kept and the layout is marked incomplete.
    /// </summary>
    public static AiReceiptLayout Merge(IReadOnlyList<TileLayout> tiles, int segmentHeight)
    {
        var height = (decimal)segmentHeight;
        var entries = tiles.Select((tile, index) => tile.Layout.Lines.Select(line => ToSegment(line, tile.Band, height, index)).ToList()).ToList();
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
            var pairs = Align(upper, lower);
            var partner = new Dictionary<Entry, Entry>();
            foreach (var (a, b) in pairs) (partner[a], partner[b]) = (b, a);
            var used = new HashSet<Entry>();
            foreach (var (a, b) in pairs)
            {
                if (used.Contains(a) || used.Contains(b)) continue;
                // One physical row read whole by one tile and split into several boxes by the other (a table row against its
                // label and amount boxes): the reads of each side at the same place are compared as one row, so a difference
                // of structure alone is never an economic disagreement (EVR1 addendum A). The boxes of a row are found in their
                // own tile (same place as the paired read), never through the other tile's position, and a box the sequence
                // paired with a read of another row stays with that row.
                bool Sibling(Entry x, Entry own, Entry other)
                    => x != own && !used.Contains(x) && SamePlace(x, own) && (!partner.TryGetValue(x, out var mate) || mate == other || SamePlace(mate, other));
                var groupA = upper.Where(x => x == a || Sibling(x, a, b)).ToArray();
                var groupB = lower.Where(y => y == b || Sibling(y, b, a)).ToArray();
                if (groupA.Length > 1 || groupB.Length > 1)
                {
                    foreach (var entry in groupA.Concat(groupB)) used.Add(entry);
                    incomplete |= ResolveGroups(groupA, groupB);
                    continue;
                }
                used.Add(a);
                used.Add(b);
                var sameRole = a.Line.Role == b.Line.Role;
                var fuller = sameRole ? Fuller(a, b) : null;
                if (fuller is not null)
                {
                    // Same physical row, one read a strict subset of the other: one row survives, carrying the fuller read.
                    // The slot is the one the cut kept (the upper tile's when both or neither were kept), so order is unchanged.
                    var slot = a.Keep || !b.Keep ? a : b;
                    slot.Line = fuller.Line;
                    slot.Tile = fuller.Tile;
                    slot.Outcome = AiMergeOutcome.FusedFuller;
                    (a.Keep, b.Keep) = (slot == a, slot == b);
                    continue;
                }
                if (sameRole && SameText(a, b))
                {
                    // Equal reads kept by both tiles, or dropped by both: exactly one survives (the taller box, the upper
                    // tile's on a tie). Kept by one only is the normal case of the cut.
                    var survivor = a.Keep != b.Keep ? (a.Keep ? a : b) : b.Height > a.Height ? b : a;
                    (a.Keep, b.Keep) = (survivor == a, survivor == b);
                    survivor.Outcome = AiMergeOutcome.CutKept;
                    continue;
                }
                incomplete |= ResolveDiscordant(a, b);
            }

            // A read the cut drops that no read of the other tile can stand for (none at the same place, none with the same
            // text among those its box overlaps) is the only evidence of its row: kept, flagged. Misaligned tiles shift a row
            // onto its neighbour's box without making it the same row (m7): a read the sequence paired with another row never
            // stands for this one, and an Estimated place alone (an even share) never makes two different texts one row.
            foreach (var (side, others) in new[] { (upper, lower), (lower, upper) })
                foreach (var entry in side)
                    if (!entry.Keep && !used.Contains(entry) &&
                        !others.Any(other => !partner.ContainsKey(other) &&
                            Math.Abs(other.Center!.Value - entry.Center!.Value) < (other.Height + entry.Height) / 2 &&
                            ((SamePlace(entry, other) && entry.Line.Quality != AiBoxQuality.Estimated && other.Line.Quality != AiBoxQuality.Estimated) ||
                                SameText(entry, other))))
                    {
                        entry.Keep = true;
                        incomplete = true;
                    }
        }

        return new AiReceiptLayout([.. entries.SelectMany(tile => tile.Where(entry => entry.Keep).Select(Finish))], incomplete, tiles.Count);
    }

    /// <summary>Two discordant reads of one physical row: exactly one survives and carries the other as a conflict. True when the layout must be incomplete.</summary>
    private static bool ResolveDiscordant(Entry a, Entry b)
    {
        var economic = !Money(a.Line.Text).SequenceEqual(Money(b.Line.Text));
        var decidedByCut = a.Keep != b.Keep;
        var survivor = decidedByCut ? (a.Keep ? a : b) : b.Depth > a.Depth ? b : a;
        var other = survivor == a ? b : a;
        var code = economic ? AiEvidenceConflictCodes.TileEconomicDisagreement
            : !decidedByCut && a.Keep ? AiEvidenceConflictCodes.TileRowDuplicated
            : AiEvidenceConflictCodes.TileReadDisagreement;
        (a.Keep, b.Keep) = (survivor == a, survivor == b);
        survivor.Outcome = AiMergeOutcome.ConflictKept;
        survivor.Conflicts.Add(new AiEvidenceConflict(code, other.Line.Text));
        return economic || !decidedByCut;
    }

    /// <summary>
    /// Several reads of one physical row on at least one side: one side survives whole (the one the cut kept when each side
    /// was kept uniformly and oppositely, else the side seen farther from its tile edge, the upper on a tie) and its first read
    /// carries the other side's joined text as a conflict unless the two sides read the same words (as a multiset: boxes of one
    /// row may come in another order). As for a pair (round 2, mn5), a side whose words strictly contain the other's is the fuller
    /// read and survives without conflict. Economic only when the multisets of printed money amounts differ. True when the
    /// layout must be incomplete.
    /// </summary>
    private static bool ResolveGroups(Entry[] upper, Entry[] lower)
    {
        var (wordsUpper, wordsLower) = (Words(Joined(upper)), Words(Joined(lower)));
        var fuller = Contains(wordsUpper, wordsLower) ? upper : Contains(wordsLower, wordsUpper) ? lower : null;
        if (fuller is not null && wordsUpper.Length != wordsLower.Length)
        {
            foreach (var entry in upper.Concat(lower)) entry.Keep = fuller.Contains(entry);
            foreach (var entry in fuller) entry.Outcome = AiMergeOutcome.FusedFuller;
            return false;
        }
        bool? Kept(Entry[] group) => group.All(entry => entry.Keep) ? true : group.All(entry => !entry.Keep) ? false : null;
        var (keptUpper, keptLower) = (Kept(upper), Kept(lower));
        var decidedByCut = keptUpper is { } ku && keptLower is { } kl && ku != kl;
        var upperWins = decidedByCut ? keptUpper == true : upper.Max(entry => entry.Depth) >= lower.Max(entry => entry.Depth);
        var (survivors, losers) = upperWins ? (upper, lower) : (lower, upper);
        foreach (var entry in survivors) entry.Keep = true;
        foreach (var entry in losers) entry.Keep = false;
        var (kept, lost) = (Joined(survivors), Joined(losers));
        if (wordsUpper.Order(StringComparer.Ordinal).SequenceEqual(wordsLower.Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            foreach (var entry in survivors) entry.Outcome = AiMergeOutcome.CutKept;
            return false;
        }
        var economic = !Money(kept).SequenceEqual(Money(lost));
        var first = survivors.OrderBy(entry => entry.Line.Bbox?.X ?? 0).First();
        first.Outcome = AiMergeOutcome.ConflictKept;
        first.Conflicts.Add(new AiEvidenceConflict(
            economic ? AiEvidenceConflictCodes.TileEconomicDisagreement : AiEvidenceConflictCodes.TileReadDisagreement, lost));
        return economic || !decidedByCut;
    }

    /// <summary>The multiset <paramref name="whole"/> contains every word of the non-empty multiset <paramref name="part"/>.</summary>
    private static bool Contains(string[] whole, string[] part)
    {
        if (part.Length == 0) return false;
        var left = whole.GroupBy(word => word, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        foreach (var word in part)
        {
            if (!left.TryGetValue(word, out var count) || count == 0) return false;
            left[word] = count - 1;
        }
        return true;
    }

    private static string Joined(IEnumerable<Entry> group)
        => string.Join(' ', group.OrderBy(entry => entry.Line.Bbox?.X ?? 0).Select(entry => entry.Line.Text));

    /// <summary>The printed money amounts of a text, signs included, by the evidence tokenizer (m1): a sorted multiset.</summary>
    private static decimal[] Money(string text)
        => [.. ReceiptEvidence.Read(text).Where(token => token.Form == "money").Select(token => token.Value!.Value).Order()];

    private static AiLayoutLine Finish(Entry entry) => entry.Line with
    {
        TileIndex = entry.Tile,
        MergeOutcome = entry.Outcome,
        Conflicts = entry.Conflicts.Count == 0 ? entry.Line.Conflicts : [.. entry.Line.Conflicts ?? [], .. entry.Conflicts]
    };

    /// <summary>
    /// Reads of a tile that may show a row of the overlap: centre inside it, or, for an Estimated box (an even share of its
    /// region, off by up to a row), within its own height of it.
    /// </summary>
    private static Entry[] InBand(List<Entry> entries, decimal top, decimal bottom)
        => [.. entries.Where(entry => entry.Center is { } center && (entry.Line.Quality == AiBoxQuality.Estimated
            ? center >= top - entry.Height && center <= bottom + entry.Height : center >= top && center <= bottom))];

    /// <summary>
    /// Pairs the reads of the two tiles in an overlap by sequence (tiling tiles-v2): an ordered alignment, top to bottom, that never
    /// crosses (the k-th row of one tile can only pair with the row the k-th row of the other is on, never with a later one).
    /// Two precise boxes (Detected, Refined) pair when they are at the same place, whatever their text: their positions are
    /// trusted. A pair with an Estimated box needs a similar text as well (equal, fuller, or most words in common) within a
    /// wider position tolerance, because an even share can be off by a row: equal text alone never pairs two reads far apart, and
    /// a neighbouring row at the same estimated place is never taken for the same row. Among the alignments the one with most
    /// pairs wins, then the most similar texts, then the closest positions.
    /// </summary>
    private static List<(Entry A, Entry B)> Align(Entry[] upper, Entry[] lower)
    {
        var u = upper.OrderBy(entry => entry.Center).ThenBy(entry => entry.Line.Bbox?.X ?? 0).ToArray();
        var l = lower.OrderBy(entry => entry.Center).ThenBy(entry => entry.Line.Bbox?.X ?? 0).ToArray();
        var score = new decimal[u.Length + 1, l.Length + 1];
        var gain = new decimal?[u.Length, l.Length];
        for (var i = 0; i < u.Length; i++)
            for (var j = 0; j < l.Length; j++)
                gain[i, j] = Gain(u[i], l[j]);
        for (var i = 1; i <= u.Length; i++)
            for (var j = 1; j <= l.Length; j++)
            {
                var best = Math.Max(score[i - 1, j], score[i, j - 1]);
                if (gain[i - 1, j - 1] is { } value) best = Math.Max(best, score[i - 1, j - 1] + value);
                score[i, j] = best;
            }
        var pairs = new List<(Entry A, Entry B)>();
        for (int i = u.Length, j = l.Length; i > 0 && j > 0;)
        {
            if (gain[i - 1, j - 1] is { } value && score[i, j] == score[i - 1, j - 1] + value)
            {
                pairs.Add((u[i - 1], l[j - 1]));
                (i, j) = (i - 1, j - 1);
            }
            else if (score[i, j] == score[i - 1, j]) i--;
            else j--;
        }
        pairs.Reverse();
        return pairs;
    }

    /// <summary>What pairing two reads is worth (null = they cannot be one row): one per pair, plus text similarity and closeness.</summary>
    private static decimal? Gain(Entry a, Entry b)
    {
        var distance = Math.Abs(a.Center!.Value - b.Center!.Value);
        var estimated = a.Line.Quality == AiBoxQuality.Estimated || b.Line.Quality == AiBoxQuality.Estimated;
        var tolerance = estimated ? EstimatedTolerance * Math.Max(a.Height, b.Height) : Math.Min(a.Height, b.Height) / 2;
        if (tolerance <= 0 || distance >= tolerance) return null;
        var similarity = Similarity(a, b);
        if (estimated && similarity < MinSimilarity) return null;
        return 1 + similarity + 0.25m * (1 - distance / tolerance);
    }

    /// <summary>An Estimated read may lie this many box heights from the other read of its row.</summary>
    private const decimal EstimatedTolerance = 1.25m;
    /// <summary>Least text similarity for a pair with an Estimated box (Dice coefficient of the words; equal or fuller = 1).</summary>
    private const decimal MinSimilarity = 0.5m;

    /// <summary>1 for equal or fuller reads, otherwise the share of words in common (Dice coefficient of the word multisets).</summary>
    private static decimal Similarity(Entry a, Entry b)
    {
        if (SameText(a, b) || (a.Line.Role == b.Line.Role && Fuller(a, b) is not null)) return 1;
        var (left, right) = (Words(a.Line.Text), Words(b.Line.Text));
        if (left.Length + right.Length == 0) return 0;
        var counts = left.GroupBy(word => word, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var common = 0;
        foreach (var word in right)
            if (counts.TryGetValue(word, out var count) && count > 0)
            {
                counts[word] = count - 1;
                common++;
            }
        return 2m * common / (left.Length + right.Length);
    }

    private static bool SamePlace(Entry a, Entry b)
        => Math.Abs(a.Center!.Value - b.Center!.Value) < Math.Min(a.Height, b.Height) / 2;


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

    private static Entry ToSegment(AiLayoutLine line, TranscriptionBand band, decimal segmentHeight, int tile)
    {
        var (bandTop, bandBottom) = (band.Top / segmentHeight, (band.Top + band.Height) / segmentHeight);
        var raw = line.RawBbox is { } rawBox ? Convert(rawBox) : null;
        if (line.Bbox is not { } box) return new Entry(line with { RawBbox = raw }, null, 0, tile, bandTop, bandBottom);
        var moved = Convert(box);
        return new Entry(line with { Bbox = moved, RawBbox = raw }, moved.Y + moved.Height / 2, moved.Height, tile, bandTop, bandBottom);

        AiBoundingBox Convert(AiBoundingBox source) => new(source.X,
            Math.Round((band.Top + source.Y * band.Height) / segmentHeight, 6), source.Width,
            Math.Round(source.Height * band.Height / segmentHeight, 6));
    }
}
