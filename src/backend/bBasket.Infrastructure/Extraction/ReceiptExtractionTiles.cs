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
internal static partial class ReceiptTranscription
{
    /// <summary>
    /// Reads the segment through <paramref name="read"/> (one transcriber call per image, parsed into a layout), refines every
    /// tile's boxes against its own image and returns the layout in segment coordinates. A failing tile fails the segment
    /// with that tile's failure, exactly like the single call of an untiled segment.
    /// <paramref name="observeTile"/> (optional, ADR-36 diagnostics seam) is called once per successfully read tile, in order,
    /// with the tile index (0 for an untiled segment), the layout as parsed and the layout after refinement, both in tile
    /// coordinates. It must not throw and cannot change the result. <paramref name="observeVetoes"/> (optional, diagnostics only)
    /// receives, per tile, why the refiner kept boxes Estimated (<see cref="RefinerVeto"/>: reasons and measures, never text).
    /// </summary>
    public static async Task<AiResult<AiReceiptLayout>> ReadAsync(AiImage segment, ReceiptTranscriptionOptions options,
        Func<AiImage, CancellationToken, Task<AiResult<AiReceiptLayout>>> read, CancellationToken ct,
        Action<int, AiReceiptLayout, AiReceiptLayout>? observeTile = null, Action<int, IReadOnlyList<RefinerVeto>>? observeVetoes = null)
    {
        var bytes = segment.Bytes.ToArray();
        IReadOnlyList<TranscriptionBand> bands = [];
        var height = 0;
        if (ReceiptExtractionTiles.TryReadSize(bytes, out var width, out height)) bands = options.Plan(width, height);
        if (bands.Count < 2)
        {
            var whole = await read(segment, ct);
            if (whole.Value is not { } layout) return whole;
            var vetoes = observeVetoes is null ? null : new List<RefinerVeto>();
            var refined = ReceiptBoxRefiner.Refine(bytes, layout, vetoes);
            observeTile?.Invoke(0, layout, refined);
            if (vetoes is { Count: > 0 }) observeVetoes!(0, vetoes);
            return AiResult<AiReceiptLayout>.Success(refined);
        }

        var crops = ReceiptExtractionTiles.CropBands(bytes, bands);
        var tiles = new List<TileLayout>(bands.Count);
        for (var index = 0; index < bands.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var part = await read(new AiImage(crops[index], "image/jpeg"), ct);
            if (part.Value is null) return part;
            var vetoes = observeVetoes is null ? null : new List<RefinerVeto>();
            var refined = ReceiptBoxRefiner.Refine(crops[index], part.Value, vetoes);
            observeTile?.Invoke(index, part.Value, refined);
            if (vetoes is { Count: > 0 }) observeVetoes!(index, vetoes);
            tiles.Add(new TileLayout(bands[index], refined));
        }
        return AiResult<AiReceiptLayout>.Success(Merge(tiles, height));
    }

    private sealed class Entry(AiLayoutLine line, decimal? center, decimal height, int tile, decimal tileTop, decimal tileBottom)
    {
        public AiLayoutLine Line { get; set; } = line;
        /// <summary>Box centre in segment coordinates, registered on the tile above (<see cref="Shift"/>) for every comparison.</summary>
        public decimal? Center => center + Shift;
        /// <summary>Offset of the tile's drawing against the tile above, measured on rows both read (GEO-INT review M1/R-D).</summary>
        public decimal Shift { get; set; }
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
    /// below it. Rows are never merged because their text is equal: only a row read by both tiles at the cut, centers closer
    /// than half a row height, is one row (the role is compared, not required). Two equal reads, or one strictly fuller than the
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

        for (var cut = 0; cut < cuts.Length; cut++)
            if (Register(entries[cut], entries[cut + 1], cuts[cut].Top, cuts[cut].Bottom) is { } offset)
                foreach (var entry in entries[cut + 1]) entry.Shift = offset;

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
                where SamePlace(a, b)
                orderby Math.Abs(a.Center!.Value - b.Center!.Value)
                select (A: a, B: b)).ToList();
            var used = new HashSet<Entry>();
            foreach (var (a, b) in pairs)
            {
                if (used.Contains(a) || used.Contains(b)) continue;
                // One physical row read whole by one tile and split into several boxes by the other (a table row against its
                // label and amount boxes): the reads of each side at the same place are compared as one row, so a difference
                // of structure alone is never an economic disagreement (EVR1 addendum A).
                // The boxes of one row split by a tile lie side by side: a read stacked on the other's (a neighbouring row whose
                // tall box reaches it, as on a tilted page) is another printed row, never part of the group (GEO-INT R2).
                var groupA = upper.Where(x => x == a || (!used.Contains(x) && x != a && SamePlace(x, b) && SideBySide(x, a) && !lower.Any(y => y != b && !used.Contains(y) && Closer(x, y, b)))).ToArray();
                var groupB = lower.Where(y => y == b || (!used.Contains(y) && y != b && SamePlace(a, y) && SideBySide(y, b) && !upper.Any(x => x != a && !used.Contains(x) && Closer(y, x, a)))).ToArray();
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

            incomplete |= RepeatedRowsUnpaired(upper, lower);

            // A read the cut drops that no kept read of the other tile can stand for (none at the same place, none with the same
            // text among those its box overlaps) is the only evidence of its row: kept, flagged. Misaligned tiles shift a row
            // onto its neighbour's box without making it the same row (m7). Only a kept read stands for it: two reads of one row
            // both dropped by the cut (on either side of the middle) would otherwise lose the row in silence (GEO-INT R2).
            foreach (var (side, others) in new[] { (upper, lower), (lower, upper) })
                foreach (var entry in side)
                    if (!entry.Keep && !used.Contains(entry) &&
                        !others.Any(other => other.Keep && Math.Abs(other.Center!.Value - entry.Center!.Value) < (other.Height + entry.Height) / 2 &&
                            SharedColumn(entry, other) && (SamePlace(entry, other) || SameText(entry, other))))
                    {
                        entry.Keep = true;
                        incomplete = true;
                    }
        }

        return new AiReceiptLayout([.. entries.SelectMany(tile => tile.Where(entry => entry.Keep).Select(Finish))], incomplete, tiles.Count);
    }

    /// <summary>
    /// The offset of the lower tile's drawing against the upper tile's (added to the lower tile's centres), or null. A model draws
    /// all the boxes of a call shifted alike, and two calls can differ by more than half a short box: rows then pair with their
    /// neighbours. Anchors are the texts read exactly once by each tile in the overlap, in one column, at most two box heights
    /// apart (their identity does not depend on the offset); at least three anchors agreeing within a quarter of the smallest
    /// anchor height give the offset (their median). Otherwise the tiles are compared as drawn.
    /// </summary>
    private static decimal? Register(List<Entry> upperTile, List<Entry> lowerTile, decimal top, decimal bottom)
    {
        if (bottom <= top) return null;
        var upper = InBand(upperTile, top, bottom);
        var lower = InBand(lowerTile, top, bottom);
        var offsets = new List<(decimal Offset, decimal Height)>();
        foreach (var group in upper.GroupBy(entry => Normalize(entry.Line.Text), StringComparer.Ordinal))
        {
            if (group.Count() != 1) continue;
            var others = lower.Where(entry => Normalize(entry.Line.Text) == group.Key).ToArray();
            if (others.Length != 1) continue;
            var (a, b) = (group.Single(), others[0]);
            if (!SharedColumn(a, b) || a.Line.Bbox is null || b.Line.Bbox is null) continue;
            var offset = a.Center!.Value - b.Center!.Value;
            if (Math.Abs(offset) > 2 * Math.Max(a.Height, b.Height)) continue;
            offsets.Add((offset, Math.Min(a.Height, b.Height)));
        }
        if (offsets.Count < 3) return null;
        var sorted = offsets.Select(item => item.Offset).Order().ToArray();
        if (sorted[^1] - sorted[0] > offsets.Min(item => item.Height) / 4) return null;
        var median = sorted[sorted.Length / 2];
        return median == 0 ? null : median;
    }

    /// <summary>
    /// GEO-INT review R-D: identical printed rows (the same article bought several times) read by both tiles in their overlap.
    /// With a tile drawn shifted as a whole, a read of one row lands on its identical neighbour's place and the cut keeps or drops
    /// the wrong copies: a row counted twice or lost, with nothing to tell. True (the layout is incomplete) when a text read at
    /// least twice by one tile in the overlap is read a different number of times by the other, or its reads do not pair one to
    /// one at the same place.
    /// </summary>
    private static bool RepeatedRowsUnpaired(Entry[] upper, Entry[] lower)
    {
        foreach (var text in upper.Concat(lower).Select(entry => Normalize(entry.Line.Text)).Distinct(StringComparer.Ordinal))
        {
            var a = upper.Where(entry => Normalize(entry.Line.Text) == text).ToList();
            var b = lower.Where(entry => Normalize(entry.Line.Text) == text).ToList();
            if (Math.Max(a.Count, b.Count) < 2) continue;
            if (a.Count != b.Count) return true;
            var pairs = (from x in a from y in b where SamePlace(x, y) orderby Math.Abs(x.Center!.Value - y.Center!.Value) select (x, y)).ToList();
            var used = new HashSet<Entry>();
            foreach (var (x, y) in pairs)
                if (!used.Contains(x) && !used.Contains(y)) { used.Add(x); used.Add(y); }
            if (used.Count != a.Count + b.Count) return true;
        }
        return false;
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

    /// <summary>True when <paramref name="entry"/> is closer to <paramref name="rival"/> than to <paramref name="partner"/>.</summary>
    private static bool Closer(Entry entry, Entry rival, Entry partner)
        => SamePlace(entry, rival) && Math.Abs(entry.Center!.Value - rival.Center!.Value) < Math.Abs(entry.Center!.Value - partner.Center!.Value);

    /// <summary>The printed money amounts of a text, signs included, by the evidence tokenizer (m1): a sorted multiset.</summary>
    private static decimal[] Money(string text)
        => [.. ReceiptEvidence.Read(text).Where(token => token.Form == "money").Select(token => token.Value!.Value).Order()];

    private static AiLayoutLine Finish(Entry entry) => entry.Line with
    {
        TileIndex = entry.Tile,
        MergeOutcome = entry.Outcome,
        Conflicts = entry.Conflicts.Count == 0 ? entry.Line.Conflicts : [.. entry.Line.Conflicts ?? [], .. entry.Conflicts]
    };

    private static Entry[] InBand(List<Entry> entries, decimal top, decimal bottom)
        => [.. entries.Where(entry => entry.Center is { } center && center >= top && center <= bottom)];

    /// <summary>
    /// Two reads at the same place: centres closer than half the smaller height, in a shared column (horizontal overlap). On a
    /// tilted page the cells of one column drift a row against another column's, so a cell of another column at the same height
    /// is another printed row, never the same read (GEO-INT R1/R2). Reads without a box horizontally are compared by height only.
    /// </summary>
    private static bool SamePlace(Entry a, Entry b)
        => Math.Abs(a.Center!.Value - b.Center!.Value) < Math.Min(a.Height, b.Height) / 2 && SharedColumn(a, b);

    private static bool SharedColumn(Entry a, Entry b)
        => a.Line.Bbox is not { } left || b.Line.Bbox is not { } right ||
           Math.Min(left.X + left.Width, right.X + right.Width) > Math.Max(left.X, right.X);

    /// <summary>Two reads of one tile that can be boxes of one printed row: they overlap horizontally by less than half the narrower one.</summary>
    private static bool SideBySide(Entry a, Entry b)
    {
        if (a.Line.Bbox is not { } left || b.Line.Bbox is not { } right) return false;
        var overlap = Math.Min(left.X + left.Width, right.X + right.Width) - Math.Max(left.X, right.X);
        return overlap < Math.Min(left.Width, right.Width) / 2;
    }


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
