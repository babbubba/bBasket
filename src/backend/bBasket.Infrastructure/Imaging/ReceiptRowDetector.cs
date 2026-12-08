namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// The single detector of printed rows (GEO-UX contract A), managed code on decoded luminance, deterministic. Used by the box
/// refiner (G1, inside a region), by the tile planner (G2, whole segment) and later on the normalized page (G5).
/// <list type="number">
/// <item>Ink: a pixel clearly darker than its neighbourhood, whose neighbourhood is paper. Both thresholds come from the region:
/// Otsu splits paper from ink, the required local contrast is a quarter of the paper/ink contrast and at least three robust
/// standard deviations of the paper (no absolute grey level).</item>
/// <item>Glyphs: 8-connected ink components. The typical glyph height is the median height of the components; components far
/// too tall (QR codes, logos, paper edges), too thin (rules, specks) or too sparse are not text and are ignored.</item>
/// <item>Local angle: the region is cut into overlapping horizontal strips; in each strip the angle whose sheared projection
/// profile is sharpest is the local slope, interpolated between strips. It is reported within ±3°; a strip whose sharpest angle
/// lies beyond (curled paper) gives its rows confidence 0.</item>
/// <item>Rows: bands of the deskewed projection profile; a band is split at an ink valley when both halves are glyph-tall and
/// the valley does not cut through the glyphs (fused rows of crumpled paper, not the thin middle of a row of digits), and two
/// pieces too thin to be rows are joined (accents, two-tone print). A split through glyphs much taller than the typical glyph
/// (a double-height row, or rows fused through blur) is uncertain: both pieces get at most <see cref="UncertainConfidence"/>
/// and no gap between them. Glyphs that no band holds (a row of one or two characters, too light for the profile) make a row
/// of their own: a missed row is worse than a doubtful one. Bands far taller than the others and denser than text (QR, logo)
/// are dropped.</item>
/// </list>
/// Any change of behaviour bumps <see cref="Version"/>.
/// </summary>
public static class ReceiptRowDetector
{
    public const string Version = "rows-v2";

    /// <summary>Highest confidence of the pieces of a row split through glyphs much taller than the typical glyph.</summary>
    public const double UncertainConfidence = 0.1;

    private const double MaxAngleDegrees = 3.0;
    /// <summary>
    /// The angle search looks further than the reported range: a strip whose sharpest angle lies beyond ±3° (curled paper) is
    /// out of range, its angle is reported at the limit and its rows get confidence 0 (their deskewed profile is not reliable).
    /// </summary>
    private const double ScanAngleDegrees = 8.0;
    private const double AngleStepDegrees = 0.25;
    /// <summary>Resolution floor: a glyph lower than this many pixels cannot be told from noise (a size, not a grey level).</summary>
    private const int MinGlyphPixels = 4;
    private const int MinGlyphs = 6;

    public static PrintedRowModel Detect(GrayImage image, PixelRect? region = null)
    {
        ArgumentNullException.ThrowIfNull(image);
        var rect = Clamp(region ?? new PixelRect(0, 0, image.Width, image.Height), image);
        if (rect.Width < 8 || rect.Height < 8) return Empty;
        var ink = InkMask(image, rect);
        if (ink is null) return Empty;
        var glyphs = Glyphs(ink, rect, out var glyphHeight);
        if (glyphs is null) return Empty;
        var angles = LocalAngles(ink, rect, glyphHeight);
        return Rows(ink, rect, glyphs, glyphHeight, angles);
    }

    private static readonly PrintedRowModel Empty = new(Version, [], [], 0, 0);

    private static PixelRect Clamp(PixelRect rect, GrayImage image)
    {
        var x0 = Math.Clamp(rect.X, 0, image.Width);
        var y0 = Math.Clamp(rect.Y, 0, image.Height);
        var x1 = Math.Clamp(rect.X + Math.Max(0, rect.Width), x0, image.Width);
        var y1 = Math.Clamp(rect.Y + Math.Max(0, rect.Height), y0, image.Height);
        return new PixelRect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>Ink of the region: labels of glyph components (0 = no ink), filled by <see cref="Glyphs"/>.</summary>
    private sealed class Ink(int width, int height)
    {
        public readonly int Width = width;
        public readonly int Height = height;
        public readonly bool[] Mask = new bool[width * height];
        public int[] Label = [];
    }

    private sealed record Glyph(int Left, int Top, int Right, int Bottom, int Pixels, double CenterX, double CenterY)
    {
        public int Height => Bottom - Top + 1;
        public int Width => Right - Left + 1;
    }

    /// <summary>Bins of the reflectance histogram (luminance over local mean, 0..<see cref="MaxRatio"/>).</summary>
    private const int RatioBins = 300;
    private const double MaxRatio = 1.5;

    private static Ink? InkMask(GrayImage image, PixelRect rect)
    {
        var pixels = image.Span;
        // Local mean on a window about a glyph cluster wide (integral image over the region plus that margin).
        var radius = Math.Clamp((int)Math.Round(Math.Max(image.Width, image.Height) / 100.0), 8, 30);
        var ox = Math.Max(0, rect.X - radius);
        var oy = Math.Max(0, rect.Y - radius);
        var ex = Math.Min(image.Width, rect.X + rect.Width + radius);
        var ey = Math.Min(image.Height, rect.Y + rect.Height + radius);
        var iw = ex - ox + 1;
        var integral = new long[iw * (ey - oy + 1)];
        for (var y = oy; y < ey; y++)
        {
            long running = 0;
            var source = pixels.Slice(y * image.Width + ox, ex - ox);
            var target = (y - oy + 1) * iw;
            var previous = (y - oy) * iw;
            for (var x = 0; x < source.Length; x++)
            {
                running += source[x];
                integral[target + x + 1] = integral[previous + x + 1] + running;
            }
        }
        // Reflectance: luminance over the local mean, so that a shadow or a gradient across the paper darkens paper and ink alike.
        var means = new float[rect.Width * rect.Height];
        var ratios = new long[RatioBins];
        var brightness = new long[256];
        for (var y = rect.Y; y < rect.Y + rect.Height; y++)
        {
            var ya = Math.Max(oy, y - radius) - oy;
            var yb = Math.Min(ey, y + radius + 1) - oy;
            for (var x = rect.X; x < rect.X + rect.Width; x++)
            {
                var xa = Math.Max(ox, x - radius) - ox;
                var xb = Math.Min(ex, x + radius + 1) - ox;
                var sum = integral[yb * iw + xb] - integral[ya * iw + xb] - integral[yb * iw + xa] + integral[ya * iw + xa];
                var mean = (float)sum / ((xb - xa) * (yb - ya));
                means[(y - rect.Y) * rect.Width + x - rect.X] = mean;
                var value = pixels[y * image.Width + x];
                brightness[value]++;
                ratios[RatioBin(value, mean)]++;
            }
        }
        // Otsu on the reflectance splits paper from ink; the ink must stand out of the paper by a fifth of their contrast and by
        // three robust standard deviations of the paper texture.
        var threshold = Otsu(ratios);
        var (inkMean, paperMean) = (ClassMean(ratios, 0, threshold), ClassMean(ratios, threshold + 1, RatioBins - 1));
        if (inkMean is null || paperMean is null || paperMean <= inkMean) return null;
        var paperMedian = Percentile(ratios, threshold + 1, RatioBins - 1, 0.5);
        var deviations = new long[RatioBins];
        for (var bin = threshold + 1; bin < RatioBins; bin++) deviations[Math.Abs(bin - (int)Math.Round(paperMedian))] += ratios[bin];
        var paperSigma = 1.4826 * Percentile(deviations, 0, RatioBins - 1, 0.5);
        var cut = paperMedian - Math.Max(0.2 * (paperMean.Value - inkMean.Value), 3 * paperSigma);
        // A neighbourhood whose paper (its bright end, not its mean: dense text darkens the mean) is much darker than the bright
        // paper of the region is not paper (background around the receipt). The floor is low enough for paper in a shadow
        // (about a third of the brightest paper still counts): a row lost in a shadow is a row the refiner cannot see, while
        // background mistaken for paper only adds doubtful rows.
        var paperFloor = 0.35 * Percentile(brightness, 0, 255, 0.95);
        var paper = BlockPaper(image, rect, radius);
        var columns = (rect.Width + radius - 1) / radius;
        var ink = new Ink(rect.Width, rect.Height);
        for (var y = rect.Y; y < rect.Y + rect.Height; y++)
        {
            for (var x = rect.X; x < rect.X + rect.Width; x++)
            {
                var at = (y - rect.Y) * rect.Width + x - rect.X;
                ink.Mask[at] = paper[(y - rect.Y) / radius * columns + (x - rect.X) / radius] > paperFloor &&
                    RatioBin(pixels[y * image.Width + x], means[at]) < cut;
            }
        }
        return ink;
    }

    /// <summary>The paper of each block (radius x radius) of the region: the 90th percentile of its luminance.</summary>
    private static byte[] BlockPaper(GrayImage image, PixelRect rect, int radius)
    {
        var pixels = image.Span;
        var columns = (rect.Width + radius - 1) / radius;
        var rows = (rect.Height + radius - 1) / radius;
        var paper = new byte[columns * rows];
        var histogram = new int[256];
        for (var by = 0; by < rows; by++)
        {
            for (var bx = 0; bx < columns; bx++)
            {
                Array.Clear(histogram);
                var (x0, y0) = (rect.X + bx * radius, rect.Y + by * radius);
                var (x1, y1) = (Math.Min(rect.X + rect.Width, x0 + radius), Math.Min(rect.Y + rect.Height, y0 + radius));
                for (var y = y0; y < y1; y++)
                    for (var x = x0; x < x1; x++)
                        histogram[pixels[y * image.Width + x]]++;
                var target = 0.9 * (x1 - x0) * (y1 - y0);
                var seen = 0;
                var level = 0;
                for (; level < 255; level++)
                {
                    seen += histogram[level];
                    if (seen >= target) break;
                }
                paper[by * columns + bx] = (byte)level;
            }
        }
        return paper;
    }

    private static int RatioBin(byte value, float mean)
        => mean <= 0 ? 0 : Math.Min(RatioBins - 1, (int)(value / mean / MaxRatio * RatioBins));

    private static int Otsu(long[] histogram)
    {
        long total = 0;
        double sumAll = 0;
        for (var bin = 0; bin < histogram.Length; bin++)
        {
            total += histogram[bin];
            sumAll += bin * (double)histogram[bin];
        }
        double bestVariance = -1, sumBelow = 0;
        long below = 0;
        var threshold = 0;
        for (var bin = 0; bin < histogram.Length - 1; bin++)
        {
            below += histogram[bin];
            sumBelow += bin * (double)histogram[bin];
            if (below == 0 || below == total) continue;
            var difference = (sumAll - sumBelow) / (total - below) - sumBelow / below;
            var variance = (double)below * (total - below) * difference * difference;
            if (variance > bestVariance) (bestVariance, threshold) = (variance, bin);
        }
        return threshold;
    }

    private static double? ClassMean(long[] histogram, int from, int to)
    {
        long count = 0;
        double sum = 0;
        for (var bin = from; bin <= to; bin++)
        {
            count += histogram[bin];
            sum += bin * (double)histogram[bin];
        }
        return count == 0 ? null : sum / count;
    }

    private static double Percentile(long[] histogram, int from, int to, double fraction)
    {
        long count = 0;
        for (var level = from; level <= to; level++) count += histogram[level];
        if (count == 0) return from;
        var target = fraction * count;
        long seen = 0;
        for (var level = from; level <= to; level++)
        {
            seen += histogram[level];
            if (seen >= target) return level;
        }
        return to;
    }

    /// <summary>Glyph components (8-connected) and the typical glyph height; null when the region holds too few glyphs.</summary>
    private static List<Glyph>? Glyphs(Ink ink, PixelRect rect, out double glyphHeight)
    {
        glyphHeight = 0;
        var (width, height) = (ink.Width, ink.Height);
        var parent = new List<int> { 0 };
        var labels = new int[width * height];
        int Find(int label)
        {
            while (parent[label] != label)
            {
                parent[label] = parent[parent[label]];
                label = parent[label];
            }
            return label;
        }
        void Union(int a, int b)
        {
            var (ra, rb) = (Find(a), Find(b));
            if (ra != rb) parent[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = y * width + x;
                if (!ink.Mask[at]) continue;
                var label = 0;
                // Already visited neighbours: left, and the three above.
                ReadOnlySpan<(int Dx, int Dy)> neighbours = [(-1, 0), (-1, -1), (0, -1), (1, -1)];
                foreach (var (dx, dy) in neighbours)
                {
                    var (nx, ny) = (x + dx, y + dy);
                    if (nx < 0 || ny < 0 || nx >= width) continue;
                    var other = labels[ny * width + nx];
                    if (other == 0) continue;
                    if (label == 0) label = other;
                    else if (other != label) Union(label, other);
                }
                if (label == 0)
                {
                    label = parent.Count;
                    parent.Add(label);
                }
                labels[at] = label;
            }
        }
        var boxes = new Dictionary<int, (int L, int T, int R, int B, int N, long Sx, long Sy)>();
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var at = y * width + x;
                if (labels[at] == 0) continue;
                var root = Find(labels[at]);
                labels[at] = root;
                boxes[root] = boxes.TryGetValue(root, out var box)
                    ? (Math.Min(box.L, x), Math.Min(box.T, y), Math.Max(box.R, x), Math.Max(box.B, y), box.N + 1, box.Sx + x, box.Sy + y)
                    : (x, y, x, y, 1, x, y);
            }
        }
        var candidates = boxes.OrderBy(pair => pair.Key).Select(pair => (Label: pair.Key, Glyph: new Glyph(pair.Value.L + rect.X,
            pair.Value.T + rect.Y, pair.Value.R + rect.X, pair.Value.B + rect.Y, pair.Value.N,
            (double)pair.Value.Sx / pair.Value.N + rect.X, (double)pair.Value.Sy / pair.Value.N + rect.Y))).ToList();
        // Typical glyph height: median of components that look like glyphs (not specks, not long horizontal strokes).
        var heights = candidates.Select(item => item.Glyph)
            .Where(glyph => glyph.Height >= MinGlyphPixels && glyph.Pixels >= MinGlyphPixels && glyph.Width <= 4 * glyph.Height)
            .Select(glyph => glyph.Height).Order().ToArray();
        if (heights.Length < MinGlyphs) return null;
        glyphHeight = heights[heights.Length / 2];
        var m = glyphHeight;
        var kept = new List<Glyph>();
        var keptLabels = new HashSet<int>();
        foreach (var (label, glyph) in candidates)
        {
            var fill = (double)glyph.Pixels / (glyph.Width * glyph.Height);
            // Glyphs of neighbouring rows touching through blur stay (the profile separates the rows); a block several rows
            // tall and dense (QR code, logo), a paper edge or a long rule does not.
            if (glyph.Height < Math.Max(MinGlyphPixels - 1, 0.4 * m) || glyph.Height > 4.5 * m || glyph.Width > 25 * m ||
                (glyph.Height > 2.6 * m && fill > 0.35) || glyph.Pixels < Math.Max(3, 0.03 * m * m) || fill < 0.06) continue;
            kept.Add(glyph);
            keptLabels.Add(label);
        }
        if (kept.Count < MinGlyphs) return null;
        // Keep only glyph pixels in the label plane, indexed by position in `kept` (1-based), for the profiles.
        var index = new Dictionary<int, int>();
        var position = 0;
        foreach (var (label, _) in candidates)
            if (keptLabels.Contains(label)) index[label] = ++position;
        for (var at = 0; at < labels.Length; at++)
            labels[at] = labels[at] != 0 && index.TryGetValue(labels[at], out var value) ? value : 0;
        ink.Label = labels;
        return kept;
    }

    /// <summary>
    /// Local angle (degrees, within ±3°) as a function of y, from the sharpest sheared profile of overlapping strips, and whether
    /// it is in range (false where the sharpest angle lies beyond ±3°).
    /// </summary>
    private static Func<double, (double Angle, bool InRange)> LocalAngles(Ink ink, PixelRect rect, double glyphHeight)
    {
        var stripHeight = Math.Max(10 * glyphHeight, 48);
        var step = stripHeight / 2;
        var centerX = rect.X + rect.Width / 2.0;
        var candidates = (int)Math.Round(2 * ScanAngleDegrees / AngleStepDegrees) + 1;
        var tangents = Enumerable.Range(0, candidates)
            .Select(k => Math.Tan((-ScanAngleDegrees + k * AngleStepDegrees) * Math.PI / 180)).ToArray();
        var anchors = new List<(double Y, double Angle, bool InRange)>();
        for (var top = (double)rect.Y; top < rect.Y + rect.Height; top += step)
        {
            var bottom = Math.Min(rect.Y + rect.Height, top + stripHeight);
            if (bottom - top < stripHeight / 2 && anchors.Count > 0) break;
            var pad = (int)Math.Ceiling(rect.Width / 2.0 * tangents[^1]) + 1;
            var size = (int)Math.Ceiling(bottom - top) + 2 * pad + 2;
            var profiles = new double[candidates, size];
            var inkPixels = 0;
            for (var y = (int)top; y < (int)bottom; y++)
            {
                var row = (y - rect.Y) * ink.Width;
                for (var x = 0; x < ink.Width; x++)
                {
                    if (ink.Label[row + x] == 0) continue;
                    inkPixels++;
                    var dx = rect.X + x - centerX;
                    for (var k = 0; k < candidates; k++)
                    {
                        var shifted = y - top - tangents[k] * dx + pad;
                        var bin = (int)Math.Floor(shifted);
                        if (bin < 0 || bin + 1 >= size) continue;
                        var fraction = shifted - bin;
                        profiles[k, bin] += 1 - fraction;
                        profiles[k, bin + 1] += fraction;
                    }
                }
            }
            if (inkPixels < 4 * glyphHeight * glyphHeight) continue;
            var scores = new double[candidates];
            for (var k = 0; k < candidates; k++)
            {
                double score = 0;
                for (var bin = 0; bin < size; bin++) score += profiles[k, bin] * profiles[k, bin];
                scores[k] = score;
            }
            var best = 0;
            for (var k = 1; k < candidates; k++) if (scores[k] > scores[best]) best = k;
            var median = scores.Order().ElementAt(candidates / 2);
            // A flat score curve (no text rows, or a single blob) gives no angle.
            if (scores[best] <= median * 1.02) continue;
            var angle = -ScanAngleDegrees + best * AngleStepDegrees;
            if (best > 0 && best < candidates - 1)
            {
                var (a, b, c) = (scores[best - 1], scores[best], scores[best + 1]);
                var denominator = a - 2 * b + c;
                if (denominator < 0) angle += Math.Clamp(0.5 * (a - c) / denominator, -0.5, 0.5) * AngleStepDegrees;
            }
            var inRange = Math.Abs(angle) <= MaxAngleDegrees + AngleStepDegrees / 2;
            anchors.Add(((top + bottom) / 2, Math.Clamp(angle, -MaxAngleDegrees, MaxAngleDegrees), inRange));
        }
        if (anchors.Count == 0) return _ => (0, true);
        // A strip disagreeing with both neighbours (logo, QR remains) takes their median.
        var smoothed = anchors.Select((anchor, index) => index == 0 || index == anchors.Count - 1 ? anchor
            : anchor with { Angle = new[] { anchors[index - 1].Angle, anchor.Angle, anchors[index + 1].Angle }.Order().ElementAt(1) }).ToArray();
        return y =>
        {
            if (y <= smoothed[0].Y) return (smoothed[0].Angle, smoothed[0].InRange);
            if (y >= smoothed[^1].Y) return (smoothed[^1].Angle, smoothed[^1].InRange);
            for (var index = 1; index < smoothed.Length; index++)
            {
                if (y > smoothed[index].Y) continue;
                var (a, b) = (smoothed[index - 1], smoothed[index]);
                return (a.Angle + (b.Angle - a.Angle) * (y - a.Y) / (b.Y - a.Y), a.InRange && b.InRange);
            }
            return (smoothed[^1].Angle, smoothed[^1].InRange);
        };
    }

    private sealed class Band(int top, int bottom)
    {
        public int Top = top;
        public int Bottom = bottom;
        public double Peak;
        public double Valley;
        public int Pixels;
        public int AmountPixels;
        public int Left = int.MaxValue;
        public int Right = int.MinValue;
        /// <summary>A dropped band (QR, logo) lies between this band and the previous kept one: no whitespace between them.</summary>
        public bool AfterDropped;
        /// <summary>Split from the next band through glyphs much taller than the typical glyph: one row or two, not known.</summary>
        public bool FusedBelow;
        public bool FusedAbove;
        public double Center => (Top + Bottom + 1) / 2.0;
        public int Height => Bottom - Top + 1;
    }

    private static PrintedRowModel Rows(Ink ink, PixelRect rect, IReadOnlyList<Glyph> glyphs, double glyphHeight,
        Func<double, (double Angle, bool InRange)> angleAt)
    {
        var centerX = rect.X + rect.Width / 2.0;
        var pad = (int)Math.Ceiling(rect.Width / 2.0 * Math.Tan(MaxAngleDegrees * Math.PI / 180)) + 2;
        var size = rect.Height + 2 * pad;
        var origin = rect.Y - pad;
        // Deskewed projection: every glyph pixel moved along the local slope to the region's centre column.
        var tangentOfRow = new double[rect.Height];
        for (var y = 0; y < rect.Height; y++) tangentOfRow[y] = Math.Tan(angleAt(rect.Y + y).Angle * Math.PI / 180);
        var profile = new double[size];
        for (var y = 0; y < rect.Height; y++)
        {
            var row = y * ink.Width;
            for (var x = 0; x < ink.Width; x++)
            {
                if (ink.Label[row + x] == 0) continue;
                var shifted = y + pad - tangentOfRow[y] * (rect.X + x - centerX);
                var bin = (int)Math.Floor(shifted);
                if (bin < 0 || bin + 1 >= size) continue;
                var fraction = shifted - bin;
                profile[bin] += 1 - fraction;
                profile[bin + 1] += fraction;
            }
        }
        var radius = Math.Max(1, (int)Math.Round(glyphHeight / 8));
        var smooth = new double[size];
        for (var y = 0; y < size; y++)
        {
            double sum = 0;
            var count = 0;
            for (var k = -radius; k <= radius; k++)
            {
                if (y + k < 0 || y + k >= size) continue;
                sum += profile[y + k];
                count++;
            }
            smooth[y] = sum / count;
        }
        var positive = smooth.Where(value => value > 0).Order().ToArray();
        if (positive.Length == 0) return Empty;
        var high = positive[(int)(positive.Length * 0.9)];
        var floor = 0.08 * high;

        // Single glyphs on the deskewed axis: where their centres lie and which bins they cross. A valley crossed by most of the
        // glyphs around it is the inside of one row of text (digits are thin in the middle), never a boundary between two rows.
        // Components much taller than a glyph (two rows fused through blur) are no evidence either way.
        // Glyphs much taller than the typical one (a double-height row, or two rows fused through blur) are counted apart: a
        // valley they cross may be either, so a split there is uncertain.
        var centers = new int[size];
        var crossing = new int[size];
        var tallCenters = new int[size];
        var tallCrossing = new int[size];
        foreach (var glyph in glyphs.Where(glyph => glyph.Height >= 0.5 * glyphHeight && glyph.Height <= 2.6 * glyphHeight))
        {
            var (top, bottom) = Deskewed(glyph);
            var tall = glyph.Height > 1.5 * glyphHeight;
            var middle = (int)Math.Round((top + bottom) / 2);
            if (middle >= 0 && middle < size) (tall ? tallCenters : centers)[middle]++;
            for (var bin = Math.Max(0, (int)Math.Ceiling(top + 1)); bin <= Math.Min(size - 1, (int)Math.Floor(bottom - 1)); bin++)
                (tall ? tallCrossing : crossing)[bin]++;
        }
        (double Top, double Bottom) Deskewed(Glyph glyph)
        {
            var dy = rect.Y - pad + tangentOfRow[Math.Clamp((int)Math.Round(glyph.CenterY) - rect.Y, 0, rect.Height - 1)] * (glyph.CenterX - centerX);
            return (glyph.Top - dy, glyph.Bottom + 1 - dy);
        }

        // Runs above the floor, then split at deep valleys while both pieces stay glyph-tall.
        var bands = new List<Band>();
        for (var y = 0; y < size;)
        {
            if (smooth[y] <= floor) { y++; continue; }
            var start = y;
            while (y < size && smooth[y] > floor) y++;
            bands.AddRange(Split(smooth, new Crossings(centers, crossing, tallCenters, tallCrossing), start, y - 1, glyphHeight));
        }
        bands = JoinThin(bands, glyphHeight);
        foreach (var band in bands)
        {
            band.Peak = Max(smooth, band.Top, band.Bottom);
            // Trim the tails to where the profile reaches a sixth of the peak: the edges of the glyphs, not their halo.
            var edge = band.Peak / 6;
            while (band.Top < band.Bottom && smooth[band.Top] < edge) band.Top++;
            while (band.Bottom > band.Top && smooth[band.Bottom] < edge) band.Bottom--;
        }
        bands = AddGlyphRows(bands, [.. glyphs.Where(glyph => glyph.Height >= 0.5 * glyphHeight && glyph.Height <= 1.5 * glyphHeight)
            .Select(Deskewed)], smooth, glyphHeight);

        // Every glyph pixel belongs to the band holding its deskewed position (or the nearest one within half a glyph).
        var owner = new int[size];
        Array.Fill(owner, -1);
        for (var bin = 0; bin < size; bin++)
        {
            var distance = double.MaxValue;
            for (var index = 0; index < bands.Count; index++)
            {
                var band = bands[index];
                var d = bin < band.Top ? band.Top - bin : bin > band.Bottom ? bin - band.Bottom : 0;
                if (d < distance) (owner[bin], distance) = (index, d);
            }
            if (distance > glyphHeight / 2) owner[bin] = -1;
        }
        var amountColumn = rect.X + 0.8 * rect.Width;
        for (var y = 0; y < rect.Height; y++)
        {
            var row = y * ink.Width;
            for (var x = 0; x < ink.Width; x++)
            {
                if (ink.Label[row + x] == 0) continue;
                var bin = (int)Math.Round(y + pad - tangentOfRow[y] * (rect.X + x - centerX));
                if (bin < 0 || bin >= size || owner[bin] < 0) continue;
                var band = bands[owner[bin]];
                band.Pixels++;
                band.Left = Math.Min(band.Left, rect.X + x);
                band.Right = Math.Max(band.Right, rect.X + x + 1);
                if (rect.X + x >= amountColumn) band.AmountPixels++;
            }
        }
        bands = bands.Where(band => band.Pixels > 0 && band.Height >= Math.Max(2, 0.4 * glyphHeight)).ToList();
        if (bands.Count == 0) return Empty;

        // QR codes and logos: bands much taller than the rows and much denser than text.
        var medianHeight = bands.Select(band => (double)band.Height).Order().ElementAt(bands.Count / 2);
        var densities = bands.Select(band => band.Pixels / ((double)Math.Max(1, band.Right - band.Left) * band.Height)).ToArray();
        var medianDensity = densities.Order().ElementAt(bands.Count / 2);
        var kept = new List<Band>(bands.Count);
        var dropped = false;
        for (var index = 0; index < bands.Count; index++)
        {
            var band = bands[index];
            if (band.Height > 2.2 * medianHeight || (band.Height > 1.5 * medianHeight && densities[index] > 2 * medianDensity))
            {
                dropped = true;
                continue;
            }
            band.AfterDropped = dropped && kept.Count > 0;
            if (dropped && kept.Count > 0) kept[^1].FusedBelow = false;
            if (dropped) band.FusedAbove = false;
            dropped = false;
            kept.Add(band);
        }
        bands = kept;
        if (bands.Count == 0) return Empty;

        for (var index = 0; index < bands.Count; index++)
        {
            var above = index == 0 ? 0 : Min(smooth, bands[index - 1].Bottom, bands[index].Top);
            var below = index == bands.Count - 1 ? 0 : Min(smooth, bands[index].Bottom, bands[index + 1].Top);
            bands[index].Valley = Math.Max(above, below);
        }
        var rows = new List<PrintedRow>(bands.Count);
        foreach (var band in bands)
        {
            var middle = (band.Left + band.Right) / 2.0;
            var (angle, inRange) = angleAt(band.Center + origin);
            var shift = Math.Tan(angle * Math.PI / 180) * (middle - centerX);
            // Confidence: how clearly the row stands apart from its neighbours (1 - valley / peak), 0 where the paper is tilted
            // beyond ±3° (the deskewed profile mixes neighbouring rows there), at most UncertainConfidence for a piece of a split
            // through tall glyphs. Amount column: a couple of glyphs' worth of pixels.
            var confidence = inRange ? Math.Clamp(1 - band.Valley / band.Peak, 0, 1) : 0;
            if (band.FusedAbove || band.FusedBelow) confidence = Math.Min(confidence, UncertainConfidence);
            rows.Add(new PrintedRow(rows.Count, band.Top + origin + shift, band.Bottom + 1 + origin + shift, band.Left, band.Right,
                Math.Round(angle, 3), Math.Round(confidence, 3), band.AmountPixels >= 0.4 * glyphHeight * glyphHeight));
        }
        // Whitespace between consecutive rows; none across a dropped band (a logo is not paper to cut through blindly), none
        // inside what may be one double-height row.
        var gaps = new List<RowGap>();
        for (var index = 0; index + 1 < bands.Count; index++)
        {
            if (bands[index + 1].AfterDropped || bands[index].FusedBelow) continue;
            var top = bands[index].Bottom + 1;
            var bottom = Math.Max(top, bands[index + 1].Top);
            gaps.Add(new RowGap(top + origin, bottom + origin, index));
        }
        var spacing = new List<double>();
        for (var index = 0; index + 1 < bands.Count; index++) spacing.Add(bands[index + 1].Center - bands[index].Center);
        var pitch = spacing.Count == 0 ? bands[0].Height * 1.5 : Median(spacing.Where(value => value <= 2.5 * medianHeight).DefaultIfEmpty(spacing.Min()));
        return new PrintedRowModel(Version, rows, gaps, Math.Round(pitch, 3), Math.Round(Median(rows.Select(row => row.AngleDegrees)), 3));
    }

    /// <summary>Per deskewed bin: centres of typical and of tall glyphs, and how many of each cross the bin.</summary>
    private sealed record Crossings(int[] Centers, int[] Crossing, int[] TallCenters, int[] TallCrossing);

    /// <summary>
    /// A run of ink split at its deepest valley while the valley is clearly lower than both sides, both pieces are glyph-tall and
    /// the typical glyphs of the run do not cross it (at most a quarter of them). When a quarter of the tall glyphs of the run
    /// (at least two) cross the valley, the split is kept but marked uncertain on both sides.
    /// </summary>
    private static List<Band> Split(double[] profile, Crossings glyphs, int top, int bottom, double glyphHeight)
    {
        var minimum = (int)Math.Ceiling(0.6 * glyphHeight);
        if (bottom - top + 1 < 2 * minimum) return [new Band(top, bottom)];
        // A band about two glyphs tall is two rows touching (crumpled paper, blur): a shallower valley is enough there.
        var depth = bottom - top + 1 >= 1.8 * glyphHeight ? 0.8 : 0.5;
        var at = -1;
        var deepest = double.MaxValue;
        for (var y = top + minimum; y <= bottom - minimum; y++)
        {
            if (profile[y] > profile[y - 1] || profile[y] > profile[y + 1] || profile[y] >= deepest) continue;
            var peakAbove = Max(profile, top, y);
            var peakBelow = Max(profile, y, bottom);
            if (profile[y] > depth * Math.Min(peakAbove, peakBelow)) continue;
            var glyphsOfRun = 0;
            for (var bin = top; bin <= bottom; bin++) glyphsOfRun += glyphs.Centers[bin];
            if (glyphs.Crossing[y] > 0.25 * glyphsOfRun) continue;
            (at, deepest) = (y, profile[y]);
        }
        if (at < 0) return [new Band(top, bottom)];
        var tallOfRun = 0;
        for (var bin = top; bin <= bottom; bin++) tallOfRun += glyphs.TallCenters[bin];
        var uncertain = tallOfRun >= 2 && glyphs.TallCrossing[at] >= 0.25 * tallOfRun;
        var upper = Split(profile, glyphs, top, at - 1, glyphHeight);
        var lower = Split(profile, glyphs, at, bottom, glyphHeight);
        if (uncertain) (upper[^1].FusedBelow, lower[0].FusedAbove) = (true, true);
        return [.. upper, .. lower];
    }

    /// <summary>
    /// Glyphs (deskewed top and bottom) that no band holds, not even within half a glyph of its edges, grouped by their centres
    /// into rows of their own: a row of one or two characters is too light for the profile, but it is a printed row.
    /// </summary>
    private static List<Band> AddGlyphRows(List<Band> bands, List<(double Top, double Bottom)> glyphs, double[] profile, double glyphHeight)
    {
        var size = profile.Length;
        // A band trimmed thinner than a row (the faint profile of one or two glyphs) takes the extent of the glyphs it holds.
        for (var index = 0; index < bands.Count; index++)
        {
            var band = bands[index];
            if (band.Height >= Math.Max(2, 0.4 * glyphHeight)) continue;
            var held = glyphs.Where(glyph => (glyph.Top + glyph.Bottom) / 2 >= band.Top - 0.5 * glyphHeight &&
                (glyph.Top + glyph.Bottom) / 2 <= band.Bottom + 1 + 0.5 * glyphHeight).ToArray();
            if (held.Length == 0) continue;
            var floor = index > 0 ? bands[index - 1].Bottom + 1 : 0;
            var ceiling = index + 1 < bands.Count ? bands[index + 1].Top - 1 : size - 1;
            band.Top = Math.Clamp(Math.Min(band.Top, (int)Math.Floor(held.Min(glyph => glyph.Top))), floor, band.Top);
            band.Bottom = Math.Clamp(Math.Max(band.Bottom, (int)Math.Ceiling(held.Max(glyph => glyph.Bottom)) - 1), band.Bottom, ceiling);
        }
        var loose = glyphs.Where(glyph =>
        {
            var middle = (glyph.Top + glyph.Bottom) / 2;
            return middle >= 0 && middle < size &&
                !bands.Any(band => middle >= band.Top - 0.5 * glyphHeight && middle <= band.Bottom + 1 + 0.5 * glyphHeight);
        }).OrderBy(glyph => (glyph.Top + glyph.Bottom) / 2).ToList();
        if (loose.Count == 0) return bands;
        var added = new List<Band>();
        for (var index = 0; index < loose.Count;)
        {
            var first = (loose[index].Top + loose[index].Bottom) / 2;
            var (top, bottom) = (loose[index].Top, loose[index].Bottom);
            var next = index + 1;
            while (next < loose.Count && (loose[next].Top + loose[next].Bottom) / 2 - first <= 0.6 * glyphHeight)
            {
                (top, bottom) = (Math.Min(top, loose[next].Top), Math.Max(bottom, loose[next].Bottom));
                next++;
            }
            index = next;
            var band = new Band(Math.Clamp((int)Math.Floor(top), 0, size - 1), Math.Clamp((int)Math.Ceiling(bottom) - 1, 0, size - 1));
            // Never inside or across a profile band (the glyph is then that band's).
            if (band.Bottom < band.Top || bands.Any(other => band.Top <= other.Bottom && band.Bottom >= other.Top) ||
                added.Any(other => band.Top <= other.Bottom && band.Bottom >= other.Top)) continue;
            band.Peak = Math.Max(Max(profile, band.Top, band.Bottom), double.Epsilon);
            added.Add(band);
        }
        return [.. bands.Concat(added).OrderBy(band => band.Top)];
    }

    /// <summary>Neighbouring pieces with a tiny gap that together are no taller than a glyph row are one printed row.</summary>
    private static List<Band> JoinThin(List<Band> bands, double glyphHeight)
    {
        for (var index = 0; index + 1 < bands.Count;)
        {
            var (upper, lower) = (bands[index], bands[index + 1]);
            var gap = lower.Top - upper.Bottom - 1;
            var thin = upper.Height < 0.6 * glyphHeight || lower.Height < 0.6 * glyphHeight;
            if (thin && gap <= Math.Max(1, 0.15 * glyphHeight) && lower.Bottom - upper.Top + 1 <= 1.4 * glyphHeight)
            {
                upper.Bottom = lower.Bottom;
                upper.FusedBelow = lower.FusedBelow;
                bands.RemoveAt(index + 1);
            }
            else index++;
        }
        return bands;
    }

    private static double Max(double[] values, int from, int to)
    {
        var max = double.MinValue;
        for (var y = Math.Max(0, from); y <= Math.Min(values.Length - 1, to); y++) max = Math.Max(max, values[y]);
        return max;
    }

    private static double Min(double[] values, int from, int to)
    {
        var min = double.MaxValue;
        for (var y = Math.Max(0, from); y <= Math.Min(values.Length - 1, to); y++) min = Math.Min(min, values[y]);
        return min == double.MaxValue ? 0 : min;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }
}
