using System.Diagnostics;
using OpenCvSharp;
using SkiaSharp;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// Deterministic geometric analysis of one page (GEO-UX phase A, ADR-37). The input is the current derivative, already decoded
/// and EXIF-oriented by SkiaSharp (<c>ReceiptImageDecoder</c>): the analyzer never sees uploaded bytes.
/// </summary>
public interface IReceiptGeometryAnalyzer
{
    ReceiptGeometryAnalysis Analyze(SKBitmap derivative);
}

/// <summary>The geometry and, only when Applied, the normalized pixels (owned: dispose the analysis).</summary>
public sealed class ReceiptGeometryAnalysis(PageGeometry geometry, SKBitmap? normalized = null) : IDisposable
{
    public PageGeometry Geometry => geometry;
    public SKBitmap? Normalized => normalized;
    public void Dispose() => normalized?.Dispose();
}

/// <summary>
/// geometry-v1: paper mask (V−S Otsu, morphology, largest component), two side edges (robust line fit on the row extents of
/// the mask: the classic four-corner contour fails on long receipts that leave the frame), row direction per horizontal strip
/// (projection profile of glyph-sized ink), one homography that maps the side edges to verticals and the fitted pencil of row
/// directions to horizontals, and a conservative crop outside the paper. Scale (ADR-37): 1 at the paper centre, local scale
/// bounded to [0.7, 1.35] (a perspective cannot be undone without stretching the far end) and never more output pixels than the
/// derivative, so no resolution is invented overall. Every check of GEO-UX-PLAN §6 is
/// enforced; any failure leaves the page on the current derivative. Linear interpolation only: no contrast change, no
/// binarization of the output, no non-smooth warp, nothing that reconstructs characters.
/// </summary>
internal sealed class OpenCvReceiptGeometryAnalyzer(ReceiptNormalizationOptions options) : IReceiptGeometryAnalyzer
{
    internal const int Strips = 8;
    private const double MinCoverage = 0.15, MaxCoverage = 0.95;
    private const double MinEdgeInliers = 0.80, MaxEdgeAngleDifference = 6.0;
    /// <summary>
    /// Largest accepted side-edge angle from vertical (G4c, review L1): beyond it the enclosing rectangles of the boxes mapped back
    /// to the derivative grow too much, and such a photo is better retaken than rotated.
    /// </summary>
    internal const double MaxEdgeAngle = 15.0;
    private const double MinWidthRatio = 0.75, MaxWidthRatio = 1.33;
    private const double MaxCentreResidual = 1.0, SpreadTolerance = 0.2;
    private const double CropMarginRatio = 0.02;
    /// <summary>Bounds of the local scale over the paper (1 at its centre); outside them the model is not plausible.</summary>
    private const double MinLocalScale = 0.7, MaxLocalScale = 1.35;
    private const double MaskMaxSide = 800;
    private const double AngleRange = 8.0;
    private const int MaxOutputSide = 2400;
    /// <summary>Ink pixels per strip used by the angle search (see Thin).</summary>
    private const int MaxStripPoints = 20_000;
    /// <summary>Fewest points a thinned strip keeps (the strip needs 60 ink pixels to be measured at all).</summary>
    private const int MinThinnedPoints = 60;

    /// <summary>One native analysis at a time: bounded memory and a fixed thread count (process-wide OpenCV setting).</summary>
    private static readonly Lock Gate = new();
    private static int configuredThreads;

    public ReceiptGeometryAnalysis Analyze(SKBitmap derivative)
    {
        var clock = Stopwatch.StartNew();
        int width = derivative.Width, height = derivative.Height;
        if (width < 64 || height < 64) return Skip(PageGeometryReasons.ImageTooSmall);
        if ((long)width * height > options.MaxPixels) return Skip(PageGeometryReasons.ImageTooLarge);
        lock (Gate)
        {
            if (configuredThreads != options.Threads)
            {
                Cv2.SetNumThreads(options.Threads);
                configuredThreads = options.Threads;
            }
            using var bgr = ToBgr(derivative);
            try
            {
                return new Run(bgr, clock).Execute();
            }
            catch (ArithmeticException)
            {
                // Last line of defence behind the explicit guards (review L4): arithmetic on a crafted page is an outcome of
                // that page, recorded like any other rejection instead of failing (and being retried) every time.
                return new ReceiptGeometryAnalysis(new PageGeometry(PageGeometry.CurrentVersion, PageGeometryStatus.Rejected,
                    PageGeometryReasons.DegenerateTransform, width, height, null, null, null, null, null, EmptyMetrics(clock)));
            }
        }

        ReceiptGeometryAnalysis Skip(string reason) => new(new PageGeometry(PageGeometry.CurrentVersion, PageGeometryStatus.Skipped,
            reason, width, height, null, null, null, null, null, EmptyMetrics(clock)));
    }

    private static PageGeometryMetrics EmptyMetrics(Stopwatch clock) => new(0, false, false, false, false, null, null, null, null,
        null, [], null, null, null, null, null, null, null, clock.ElapsedMilliseconds);

    /// <summary>Copies the decoded pixels into a BGR matrix (the bitmap memory is only borrowed for the conversion).</summary>
    private static Mat ToBgr(SKBitmap bitmap)
    {
        SKBitmap? copy = null;
        var source = bitmap;
        if (bitmap.ColorType is not (SKColorType.Rgba8888 or SKColorType.Bgra8888))
        {
            copy = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (!bitmap.CopyTo(copy, SKColorType.Rgba8888))
            {
                copy.Dispose();
                throw new InvalidOperationException("Unsupported pixel format.");
            }
            source = copy;
        }
        try
        {
            using var wrapped = Mat.FromPixelData(source.Height, source.Width, MatType.CV_8UC4, source.GetPixels(), source.RowBytes);
            var bgr = new Mat();
            Cv2.CvtColor(wrapped, bgr, source.ColorType == SKColorType.Bgra8888
                ? ColorConversionCodes.BGRA2BGR : ColorConversionCodes.RGBA2BGR);
            return bgr;
        }
        finally
        {
            copy?.Dispose();
        }
    }

    private static SKBitmap ToBitmap(Mat bgr)
    {
        using var rgba = new Mat();
        Cv2.CvtColor(bgr, rgba, ColorConversionCodes.BGR2RGBA);
        var bitmap = new SKBitmap(new SKImageInfo(rgba.Width, rgba.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var rowBytes = rgba.Width * 4;
        var row = new byte[rowBytes];
        var target = bitmap.GetPixels();
        var rows = rgba.Height;
        for (var y = 0; y < rows; y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(rgba.Ptr(y), row, 0, rowBytes);
            System.Runtime.InteropServices.Marshal.Copy(row, 0, target + y * bitmap.RowBytes, rowBytes);
        }
        bitmap.NotifyPixelsChanged();
        return bitmap;
    }

    /// <summary>x = A·y + B in full-resolution pixels of the derivative.</summary>
    private readonly record struct EdgeLine(double A, double B)
    {
        public double X(double y) => A * y + B;
        public double AngleDegrees => Math.Atan(A) * 180 / Math.PI;
    }

    private sealed record StripAngle(int Index, double CentreX, double CentreY, double Degrees);

    internal sealed class Run(Mat bgr, Stopwatch clock)
    {
        private readonly int width = bgr.Width, height = bgr.Height;

        private double coverage;
        private bool touchesTop, touchesBottom, touchesLeft, touchesRight;
        private double? leftAngle, rightAngle, leftInliers, rightInliers, widthRatio, spreadBefore, spreadAfter, centre, scaleMin, scaleMax, roundTrip;
        private double?[] before = [];
        private double?[]? after;

        public ReceiptGeometryAnalysis Execute()
        {
            // 1. Paper mask at reduced resolution (the mask only has to be accurate to the crop margin).
            var factor = Math.Min(1.0, MaskMaxSide / Math.Max(width, height));
            int maskWidth = Math.Max(1, (int)Math.Round(width * factor)), maskHeight = Math.Max(1, (int)Math.Round(height * factor));
            var mask = PaperMask(maskWidth, maskHeight, out var paperPixels);
            coverage = paperPixels / (double)(maskWidth * maskHeight);
            if (coverage is < MinCoverage or > MaxCoverage) return Skipped(PageGeometryReasons.PaperCoverage);

            // 2. Row extents of the mask: side points (where the paper does not touch the frame side) and the vertical extent.
            var leftPoints = new List<Point2f>();
            var rightPoints = new List<Point2f>();
            var boundary = new List<(double X, double Y)>();
            int top = -1, bottom = -1, rows = 0;
            var widths = new List<int>();
            for (var y = 0; y < maskHeight; y++)
            {
                int left = -1, right = -1;
                var offset = y * maskWidth;
                for (var x = 0; x < maskWidth; x++) if (mask[offset + x] != 0) { left = x; break; }
                if (left < 0) continue;
                for (var x = maskWidth - 1; x >= left; x--) if (mask[offset + x] != 0) { right = x; break; }
                if (right - left + 1 < 0.15 * maskWidth) continue;
                rows++;
                if (top < 0) top = y;
                bottom = y;
                widths.Add(right - left + 1);
                var fullY = (y + 0.5) / factor;
                boundary.Add((left / factor, fullY));
                boundary.Add(((right + 1) / factor, fullY));
                if (left <= 1) touchesLeft = true; else leftPoints.Add(new Point2f((float)fullY, (float)(left / factor)));
                if (right >= maskWidth - 2) touchesRight = true; else rightPoints.Add(new Point2f((float)fullY, (float)((right + 1) / factor)));
            }
            if (rows == 0) return Skipped(PageGeometryReasons.PaperCoverage);
            touchesTop = top <= 1;
            touchesBottom = bottom >= maskHeight - 2;
            var paperTop = top / factor;
            var paperBottom = (bottom + 1) / factor;
            // Rows that reach the mask's top and bottom boundary close the paper polygon used for the crop.
            var (firstLeft, firstRight, lastLeft, lastRight) = (boundary[0].X, boundary[1].X, boundary[^2].X, boundary[^1].X);
            boundary.AddRange([(firstLeft, paperTop), (firstRight, paperTop), (lastLeft, paperBottom), (lastRight, paperBottom)]);
            widths.Sort();
            var paperWidth = widths[widths.Count / 2] / factor;
            if (paperBottom - paperTop < paperWidth) return Skipped(PageGeometryReasons.LandscapePaper);
            if (leftPoints.Count < Math.Max(10, 0.4 * rows) || rightPoints.Count < Math.Max(10, 0.4 * rows))
                return Skipped(PageGeometryReasons.EdgeMissing);

            // 3. Side edges (Huber fit of x as a function of y).
            var tolerance = Math.Max(0.006 * width, 1.5 / factor);
            var leftEdge = Fit(leftPoints, tolerance, out var leftShare);
            var rightEdge = Fit(rightPoints, tolerance, out var rightShare);
            if (!Finite(leftEdge.A, leftEdge.B, rightEdge.A, rightEdge.B)) return Skipped(PageGeometryReasons.EdgeAngle);
            (leftAngle, rightAngle, leftInliers, rightInliers) = (leftEdge.AngleDegrees, rightEdge.AngleDegrees, leftShare, rightShare);
            // NaN-safe comparisons (review L4): a value that is not a number fails every range check.
            if (leftShare is not >= MinEdgeInliers || rightShare is not >= MinEdgeInliers) return Skipped(PageGeometryReasons.EdgeInliers);
            if (Math.Abs(leftEdge.AngleDegrees - rightEdge.AngleDegrees) is not <= MaxEdgeAngleDifference ||
                Math.Abs(leftEdge.AngleDegrees) is not <= MaxEdgeAngle || Math.Abs(rightEdge.AngleDegrees) is not <= MaxEdgeAngle)
                return Skipped(PageGeometryReasons.EdgeAngle);
            var widthTop = rightEdge.X(paperTop) - leftEdge.X(paperTop);
            var widthBottom = rightEdge.X(paperBottom) - leftEdge.X(paperBottom);
            if (widthTop is not > 0 || widthBottom is not > 0) return Skipped(PageGeometryReasons.EdgeAngle);
            widthRatio = widthTop / widthBottom;
            if (widthRatio is not (>= MinWidthRatio and <= MaxWidthRatio)) return Skipped(PageGeometryReasons.WidthRatio);

            // 4. Row direction per strip, searched around the direction perpendicular to the edges.
            var expected = -(leftEdge.AngleDegrees + rightEdge.AngleDegrees) / 2;
            var measured = MeasureStrips(bgr, paperTop, paperBottom, leftEdge, rightEdge, expected,
                (x, y) => mask[Math.Clamp((int)(y * factor), 0, maskHeight - 1) * maskWidth + Math.Clamp((int)(x * factor), 0, maskWidth - 1)] != 0);
            before = measured.Angles;
            var detected = measured.Detected;
            spreadBefore = Spread(before);
            if (detected.Count < 2) return Skipped(PageGeometryReasons.RowAngleUndetected);

            // Nothing to correct: straight rows, vertical edges and less than 10% of the frame to crop.
            var identityCrop = CropFor(Homography.Identity, boundary, leftEdge, rightEdge, paperTop, paperBottom, paperWidth);
            if (detected.All(strip => Math.Abs(strip.Degrees) <= 0.3) && Math.Abs(leftEdge.AngleDegrees) <= 0.3 &&
                Math.Abs(rightEdge.AngleDegrees) <= 0.3 && identityCrop.Width * identityCrop.Height >= 0.9 * width * height)
                return Skipped(PageGeometryReasons.NotNeeded);

            // 5. Model: tan(row angle) linear in y, i.e. row lines concurrent in one vanishing point, which one homography maps to
            // horizontals while the two side edges become verticals (a 4-line quad).
            var (alpha, beta) = FitSlopes(detected, (paperTop + paperBottom) / 2, (paperBottom - paperTop) / 2);
            if (!Finite(alpha, beta)) return Rejected(PageGeometryReasons.DegenerateTransform);
            var middle = (paperTop + paperBottom) / 2;
            var centreX = (leftEdge.X(middle) + rightEdge.X(middle)) / 2;
            var upper = paperTop + 0.25 * (paperBottom - paperTop);
            var lower = paperTop + 0.75 * (paperBottom - paperTop);
            var slopeUpper = alpha + beta * (upper - middle);
            var slopeLower = alpha + beta * (lower - middle);
            var quad = new[]
            {
                Cross(upper, slopeUpper, centreX, leftEdge), Cross(upper, slopeUpper, centreX, rightEdge),
                Cross(lower, slopeLower, centreX, rightEdge), Cross(lower, slopeLower, centreX, leftEdge)
            };
            var targetWidth = (Distance(quad[0], quad[1]) + Distance(quad[3], quad[2])) / 2;
            var targetHeight = Distance(Mid(quad[0], quad[1]), Mid(quad[3], quad[2]));
            if (targetWidth is not > 1 || targetHeight is not > 1 || !quad.All(point => Finite(point.X, point.Y)))
                return Rejected(PageGeometryReasons.DegenerateTransform);
            Homography rectify;
            try
            {
                rectify = Homography.FromQuad(quad, [(0, 0), (targetWidth, 0), (targetWidth, targetHeight), (0, targetHeight)]);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                return Rejected(PageGeometryReasons.DegenerateTransform);
            }
            var frame = new (double X, double Y)[] { (0, 0), (width, 0), (width, height), (0, height) };
            var paperCorners = new (double X, double Y)[]
            {
                (leftEdge.X(paperTop), paperTop), (rightEdge.X(paperTop), paperTop),
                (rightEdge.X(paperBottom), paperBottom), (leftEdge.X(paperBottom), paperBottom)
            };
            if (frame.Concat(paperCorners).Concat(boundary).Any(point => rectify.Denominator(point.X, point.Y) <= 1e-6))
                return Rejected(PageGeometryReasons.DegenerateTransform);

            // 6. No upscaling of the page: scale 1 at the centre of the paper (native resolution where the rows are checked). The
            // perspective correction itself enlarges the far end and reduces the near end by the measured foreshortening; that
            // range is bounded (an extreme range means an implausible model) instead of shrinking the whole page to the far end.
            var samples = PaperSamples(leftEdge, rightEdge, paperTop, paperBottom);
            var uniform = 1 / rectify.LocalScale(centreX, middle);
            if (uniform is not > 0 || !double.IsFinite(uniform)) return Rejected(PageGeometryReasons.DegenerateTransform);
            var scaled = rectify.Then(Homography.Scale(uniform, uniform));

            // 7. Conservative crop: outside the paper with a margin, never beyond the photographed frame.
            var crop = CropFor(scaled, boundary, leftEdge, rightEdge, paperTop, paperBottom, paperWidth * uniform);
            if (!Finite(crop.X, crop.Y, crop.Width, crop.Height) || crop.Width is not (>= 32 and <= MaxOutputSide) ||
                crop.Height is not (>= 32 and <= MaxOutputSide))
                return Rejected(PageGeometryReasons.OutputSize);
            int outputWidth = (int)crop.Width, outputHeight = (int)crop.Height;
            if (outputWidth < 32 || outputHeight < 32 || outputWidth > MaxOutputSide || outputHeight > MaxOutputSide ||
                (long)outputWidth * outputHeight > (long)width * height)
                return Rejected(PageGeometryReasons.OutputSize);
            var transform = scaled.Then(Homography.Translation(-crop.X, -crop.Y));
            Homography inverse;
            try
            {
                inverse = transform.Inverse();
            }
            catch (InvalidOperationException)
            {
                return Rejected(PageGeometryReasons.DegenerateTransform);
            }

            (scaleMin, scaleMax) = (samples.Min(point => transform.LocalScale(point.X, point.Y)),
                samples.Max(point => transform.LocalScale(point.X, point.Y)));
            if (scaleMax is not <= MaxLocalScale || scaleMin is not >= MinLocalScale) return Rejected(PageGeometryReasons.ScaleRange);
            if (Math.Abs(transform.LocalScale(centreX, middle) - 1) is not <= 0.001) return Rejected(PageGeometryReasons.Upscale);
            if (boundary.Concat(paperCorners.Where(point => point.Y >= 0 && point.Y <= height)).Any(point =>
                {
                    var (x, y) = transform.Map(point.X, point.Y);
                    return x < -0.5 || y < -0.5 || x > outputWidth + 0.5 || y > outputHeight + 0.5;
                }))
                return Rejected(PageGeometryReasons.CropInsidePaper);
            roundTrip = frame.Concat(boundary).Max(point =>
            {
                var (x, y) = transform.Map(point.X, point.Y);
                var (bx, by) = inverse.Map(x, y);
                return Math.Max(Math.Abs(bx - point.X), Math.Abs(by - point.Y));
            });
            if (roundTrip is not < 0.5) return Rejected(PageGeometryReasons.RoundTrip);

            // 8. Render (linear interpolation, white outside the photographed frame) and verify the rows on the result.
            using var output = new Mat();
            using (var matrix = ToMat(transform))
                Cv2.WarpPerspective(bgr, output, matrix, new Size(outputWidth, outputHeight), InterpolationFlags.Linear,
                    BorderTypes.Constant, Scalar.White);
            var mappedLeft = new[] { transform.Map(leftEdge.X(paperTop), paperTop), transform.Map(leftEdge.X(paperBottom), paperBottom) };
            var mappedRight = new[] { transform.Map(rightEdge.X(paperTop), paperTop), transform.Map(rightEdge.X(paperBottom), paperBottom) };
            var outLeft = new EdgeLine(0, Math.Max(0, mappedLeft.Max(point => point.X)));
            var outRight = new EdgeLine(0, Math.Min(outputWidth, mappedRight.Min(point => point.X)));
            var outTop = Math.Clamp(Math.Min(mappedLeft[0].Y, mappedRight[0].Y), 0, outputHeight);
            var outBottom = Math.Clamp(Math.Max(mappedLeft[1].Y, mappedRight[1].Y), 0, outputHeight);
            if (outRight.B - outLeft.B < 16 || outBottom - outTop < 64) return Rejected(PageGeometryReasons.OutputSize);
            var check = MeasureStrips(output, outTop, outBottom, outLeft, outRight, 0, (_, _) => true);
            after = check.Angles;
            spreadAfter = Spread(after);
            if (check.Detected.Count < 2) return Rejected(PageGeometryReasons.RowAngleUndetected);
            var central = check.Detected.Where(strip => strip.Index is > 0 and < Strips - 1).ToArray();
            if (central.Length == 0) return Rejected(PageGeometryReasons.ResidualAngle);
            centre = central.Max(strip => Math.Abs(strip.Degrees));
            if (centre is not <= MaxCentreResidual) return Rejected(PageGeometryReasons.ResidualAngle);
            if (spreadAfter is { } afterSpread && spreadBefore is { } beforeSpread && !(afterSpread <= beforeSpread + SpreadTolerance))
                return Rejected(PageGeometryReasons.AngleSpread);
            if (!Finite(transform.ToArray()) || !Finite(inverse.ToArray())) return Rejected(PageGeometryReasons.DegenerateTransform);

            var geometry = new PageGeometry(PageGeometry.CurrentVersion, PageGeometryStatus.Applied, null, width, height, outputWidth,
                outputHeight, transform.ToArray(), inverse.ToArray(), crop, Metrics());
            return new ReceiptGeometryAnalysis(geometry, ToBitmap(output));
        }

        private ReceiptGeometryAnalysis Skipped(string reason) => Outcome(PageGeometryStatus.Skipped, reason);
        private ReceiptGeometryAnalysis Rejected(string reason) => Outcome(PageGeometryStatus.Rejected, reason);

        private ReceiptGeometryAnalysis Outcome(PageGeometryStatus status, string reason) => new(new PageGeometry(
            PageGeometry.CurrentVersion, status, reason, width, height, null, null, null, null, null, Metrics()));

        private PageGeometryMetrics Metrics() => new(Math.Round(coverage, 4), touchesTop, touchesBottom, touchesLeft, touchesRight,
            Round(leftAngle), Round(rightAngle), Round(leftInliers), Round(rightInliers), Round(widthRatio), before.Select(Round).ToArray(),
            after?.Select(Round).ToArray(), Round(spreadBefore), Round(spreadAfter), Round(centre), Round(scaleMin), Round(scaleMax), roundTrip,
            clock.ElapsedMilliseconds);

        private static double? Round(double? value) => value is { } number && double.IsFinite(number) ? Math.Round(number, 4) : null;

        private static bool Finite(params double[] values) => values.All(double.IsFinite);

        private byte[] PaperMask(int maskWidth, int maskHeight, out int area)
        {
            using var small = new Mat();
            Cv2.Resize(bgr, small, new Size(maskWidth, maskHeight), 0, 0, InterpolationFlags.Area);
            using var hsv = new Mat();
            Cv2.CvtColor(small, hsv, ColorConversionCodes.BGR2HSV);
            var channels = Cv2.Split(hsv);
            using var whiteness = new Mat();
            try { Cv2.Subtract(channels[2], channels[1], whiteness); }
            finally { foreach (var channel in channels) channel.Dispose(); }
            using var binary = new Mat();
            Cv2.Threshold(whiteness, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            var side = Math.Max(maskWidth, maskHeight);
            using (var close = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(Odd(0.013 * side), Odd(0.013 * side))))
                Cv2.MorphologyEx(binary, binary, MorphTypes.Close, close);
            using (var open = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(Odd(0.0047 * side), Odd(0.0047 * side))))
                Cv2.MorphologyEx(binary, binary, MorphTypes.Open, open);
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            var count = Cv2.ConnectedComponentsWithStats(binary, labels, stats, centroids, PixelConnectivity.Connectivity8, MatType.CV_32S);
            int best = -1;
            area = 0;
            for (var label = 1; label < count; label++)
            {
                var size = stats.At<int>(label, (int)ConnectedComponentsTypes.Area);
                if (size > area) (area, best) = (size, label);
            }
            var result = new byte[maskWidth * maskHeight];
            if (best < 0) return result;
            var values = Ints(labels);
            for (var index = 0; index < values.Length; index++) result[index] = values[index] == best ? (byte)1 : (byte)0;
            return result;
        }

        private static EdgeLine Fit(List<Point2f> points, double tolerance, out double inliers)
        {
            // Points are (y, x): the fitted direction gives x as a function of y, well conditioned for near-vertical edges.
            var line = Cv2.FitLine(points, DistanceTypes.Huber, 0, 0.01, 0.01);
            var slope = line.Vy / line.Vx;
            var edge = new EdgeLine(slope, line.Y1 - slope * line.X1);
            inliers = points.Count(point => Math.Abs(point.Y - edge.X(point.X)) <= tolerance) / (double)points.Count;
            return edge;
        }

        /// <summary>
        /// tan(angle) = α + β·(y − middle), weighted minimax over the detected strips: the central strips (the ones the ≤1° check
        /// covers) weigh 1, the two outermost 0.5 (they may keep twice the error, often a logo, a QR code or a curled end).
        /// The cost is convex in (α, β): nested ternary searches give the optimum deterministically.
        /// </summary>
        private static (double Alpha, double Beta) FitSlopes(IReadOnlyList<StripAngle> strips, double middle, double half)
        {
            var u = strips.Select(strip => (strip.CentreY - middle) / half).ToArray();
            var t = strips.Select(strip => Math.Tan(strip.Degrees * Math.PI / 180)).ToArray();
            var w = strips.Select(strip => strip.Index is > 0 and < Strips - 1 ? 1.0 : 0.5).ToArray();
            if (strips.Count == 1) return (t[0], 0);
            var alphaRange = (Low: t.Min() - 0.05, High: t.Max() + 0.05);
            double Cost(double alpha, double beta)
            {
                var worst = 0.0;
                for (var i = 0; i < t.Length; i++) worst = Math.Max(worst, w[i] * Math.Abs(t[i] - alpha - beta * u[i]));
                return worst;
            }
            double BestAlpha(double beta) => Ternary(alphaRange.Low, alphaRange.High, alpha => Cost(alpha, beta));
            var bestBeta = Ternary(-0.3, 0.3, beta => Cost(BestAlpha(beta), beta));
            return (BestAlpha(bestBeta), bestBeta / half);
        }

        private static double Ternary(double low, double high, Func<double, double> cost)
        {
            for (var iteration = 0; iteration < 80; iteration++)
            {
                var a = low + (high - low) / 3;
                var b = high - (high - low) / 3;
                if (cost(a) <= cost(b)) high = b; else low = a;
            }
            return (low + high) / 2;
        }

        /// <summary>Intersection of the row line through (cx, y0) with slope t and the edge x = A·y + B.</summary>
        private static (double X, double Y) Cross(double y0, double slope, double cx, EdgeLine edge)
        {
            var y = (y0 + (edge.B - cx) * slope) / (1 - edge.A * slope);
            return (edge.X(y), y);
        }

        private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        private static (double X, double Y) Mid((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        private static List<(double X, double Y)> PaperSamples(EdgeLine left, EdgeLine right, double top, double bottom)
        {
            var samples = new List<(double X, double Y)>();
            for (var i = 0; i <= 8; i++)
            {
                var y = top + (bottom - top) * i / 8;
                for (var j = 0; j <= 4; j++) samples.Add((left.X(y) + (right.X(y) - left.X(y)) * j / 4, y));
            }
            return samples;
        }

        private PageCrop CropFor(Homography transform, IReadOnlyList<(double X, double Y)> boundary, EdgeLine left, EdgeLine right,
            double top, double bottom, double paperWidth)
        {
            var corners = new (double X, double Y)[] { (left.X(top), top), (right.X(top), top), (left.X(bottom), bottom), (right.X(bottom), bottom) };
            var paper = boundary.Concat(corners)
                .Select(point => transform.Map(point.X, point.Y)).ToArray();
            var frame = new (double X, double Y)[] { (0, 0), (width, 0), (width, height), (0, height) }
                .Select(point => transform.Map(point.X, point.Y)).ToArray();
            var margin = Math.Max(4, CropMarginRatio * paperWidth);
            var x0 = Math.Max(paper.Min(point => point.X) - margin, frame.Min(point => point.X));
            var x1 = Math.Min(paper.Max(point => point.X) + margin, frame.Max(point => point.X));
            var y0 = Math.Max(paper.Min(point => point.Y) - margin, frame.Min(point => point.Y));
            var y1 = Math.Min(paper.Max(point => point.Y) + margin, frame.Max(point => point.Y));
            var left0 = Math.Floor(x0);
            var top0 = Math.Floor(y0);
            return new PageCrop(left0, top0, Math.Ceiling(x1) - left0, Math.Ceiling(y1) - top0);
        }

        private sealed record StripMeasurement(double?[] Angles, IReadOnlyList<StripAngle> Detected);

        /// <summary>
        /// Row direction in <see cref="Strips"/> horizontal strips of the paper: glyph-sized connected components of an adaptive
        /// threshold (QR codes, logos, rules and paper texture are excluded by size relative to the median glyph), projected along
        /// candidate directions; the direction with the sharpest profile wins. Null where the profile has no clear peak.
        /// </summary>
        private static StripMeasurement MeasureStrips(Mat image, double top, double bottom, EdgeLine left, EdgeLine right,
            double expected, Func<double, double, bool> onPaper)
        {
            var angles = new double?[Strips];
            var detected = new List<StripAngle>();
            var x0 = (int)Math.Clamp(Math.Floor(Math.Min(left.X(top), left.X(bottom))), 0, image.Width - 1);
            var x1 = (int)Math.Clamp(Math.Ceiling(Math.Max(right.X(top), right.X(bottom))), x0 + 1, image.Width);
            var y0 = (int)Math.Clamp(Math.Floor(top), 0, image.Height - 1);
            var y1 = (int)Math.Clamp(Math.Ceiling(bottom), y0 + 1, image.Height);
            var paperWidth = (right.X((top + bottom) / 2) - left.X((top + bottom) / 2));
            if (paperWidth < 16 || y1 - y0 < Strips * 4) return new StripMeasurement(angles, detected);

            using var region = new Mat(image, new Rect(x0, y0, x1 - x0, y1 - y0));
            using var gray = new Mat();
            Cv2.CvtColor(region, gray, ColorConversionCodes.BGR2GRAY);
            using var ink = new Mat();
            Cv2.AdaptiveThreshold(gray, ink, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.BinaryInv,
                Odd(Math.Clamp(paperWidth / 15, 15, 99)), 15);
            using var labels = new Mat();
            using var stats = new Mat();
            using var centroids = new Mat();
            var count = Cv2.ConnectedComponentsWithStats(ink, labels, stats, centroids, PixelConnectivity.Connectivity8, MatType.CV_32S);
            var box = Ints(stats);
            // Median glyph height among plausible glyphs (relative bounds only: no absolute pixel threshold).
            var limit = paperWidth / 6;
            var heights = new List<int>();
            for (var label = 1; label < count; label++)
            {
                int w = box[label * 5 + 2], h = box[label * 5 + 3];
                if (h >= 3 && h <= limit && w <= limit) heights.Add(h);
            }
            if (heights.Count < 8) return new StripMeasurement(angles, detected);
            heights.Sort();
            var glyph = heights[heights.Count / 2];
            var keep = new bool[count];
            var regionWidth = x1 - x0;
            for (var label = 1; label < count; label++)
            {
                int bx = box[label * 5], by = box[label * 5 + 1], w = box[label * 5 + 2], h = box[label * 5 + 3];
                keep[label] = h >= Math.Max(3, 0.4 * glyph) && h <= 2.2 * glyph && w <= 4 * glyph && bx > 1 &&
                              bx + w < regionWidth - 1 && onPaper(x0 + bx + w / 2.0, y0 + by + h / 2.0);
            }
            var stripHeight = (bottom - top) / Strips;
            var xs = new List<float>[Strips];
            var ys = new List<float>[Strips];
            var components = new HashSet<int>[Strips];
            for (var strip = 0; strip < Strips; strip++) (xs[strip], ys[strip], components[strip]) = ([], [], []);
            var values = Ints(labels);
            var regionHeight = y1 - y0;
            for (var y = 0; y < regionHeight; y++)
            {
                var fullY = y0 + y + 0.5;
                var strip = (int)Math.Floor((fullY - top) / stripHeight);
                if (strip < 0 || strip >= Strips) continue;
                var centreX = (left.X(fullY) + right.X(fullY)) / 2;
                var half = (right.X(fullY) - left.X(fullY)) * 0.47; // 3% inset from each edge
                var offset = y * regionWidth;
                for (var x = 0; x < regionWidth; x++)
                {
                    var label = values[offset + x];
                    if (label == 0 || !keep[label]) continue;
                    var fullX = x0 + x + 0.5;
                    if (Math.Abs(fullX - centreX) > half) continue;
                    xs[strip].Add((float)fullX);
                    ys[strip].Add((float)fullY);
                    components[strip].Add(label);
                }
            }
            for (var strip = 0; strip < Strips; strip++)
            {
                if (components[strip].Count < 6 || xs[strip].Count < 60) continue;
                Thin(xs[strip], ys[strip]);
                var centreY = top + (strip + 0.5) * stripHeight;
                var centreX = (left.X(centreY) + right.X(centreY)) / 2;
                if (Direction(xs[strip], ys[strip], centreX, centreY, expected) is not { } degrees) continue;
                angles[strip] = degrees;
                detected.Add(new StripAngle(strip, centreX, centreY, degrees));
            }
            return new StripMeasurement(angles, detected);
        }

        /// <summary>
        /// Keeps the ink pixels of every k-th image column (deterministic) so that a strip has about <see cref="MaxStripPoints"/>:
        /// every row of pixels is still represented, so the projection profile keeps its vertical resolution, while the cost of
        /// the angle search no longer grows with the amount of ink.
        /// </summary>
        internal static void Thin(List<float> xs, List<float> ys)
        {
            if (xs.Count <= MaxStripPoints) return;
            var stride = (xs.Count + MaxStripPoints - 1) / MaxStripPoints;
            // Columns are the unit while enough points remain; ink concentrated in skipped columns falls back to every stride-th
            // point (review L4: a strip must never be thinned to nothing).
            var byColumn = 0;
            for (var i = 0; i < xs.Count; i++) if ((int)xs[i] % stride == 0) byColumn++;
            var columns = byColumn >= MinThinnedPoints;
            var kept = 0;
            for (var i = 0; i < xs.Count; i++)
            {
                if (columns ? (int)xs[i] % stride != 0 : i % stride != 0) continue;
                (xs[kept], ys[kept]) = (xs[i], ys[i]);
                kept++;
            }
            xs.RemoveRange(kept, xs.Count - kept);
            ys.RemoveRange(kept, ys.Count - kept);
        }

        /// <summary>
        /// Projection-profile search: coarse 0.5° steps over ±8° around <paramref name="expected"/>, then 0.1° around the best.
        /// The score is the energy of the profile's first differences (sharp row boundaries). Null when the best coarse angle is
        /// at the border of the range or does not stand out of the median score by at least 30%.
        /// </summary>
        private static double? Direction(List<float> xs, List<float> ys, double centreX, double centreY, double expected)
        {
            var coarse = new List<(double Angle, double Score)>();
            for (var step = -16; step <= 16; step++)
            {
                var angle = expected + step * 0.5;
                coarse.Add((angle, Score(xs, ys, centreX, centreY, angle)));
            }
            var best = coarse.MaxBy(item => item.Score);
            if (Math.Abs(best.Angle - expected) > AngleRange - 0.75) return null;
            var scores = coarse.Select(item => item.Score).Order().ToArray();
            var median = scores[scores.Length / 2];
            if (median <= 0 || best.Score < 1.3 * median) return null;
            var refined = best;
            for (var step = -5; step <= 5; step++)
            {
                var angle = best.Angle + step * 0.1;
                var score = Score(xs, ys, centreX, centreY, angle);
                if (score > refined.Score) refined = (angle, score);
            }
            return Math.Round(refined.Angle, 2);
        }

        internal static double Score(List<float> xs, List<float> ys, double centreX, double centreY, double angle)
        {
            if (xs.Count == 0 || xs.Count != ys.Count || !Finite(centreX, centreY, angle)) return 0;
            var slope = Math.Tan(angle * Math.PI / 180);
            double minimum = double.MaxValue, maximum = double.MinValue;
            var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(xs);
            var spanY = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(ys);
            for (var i = 0; i < span.Length; i++)
            {
                var v = spanY[i] - centreY - (span[i] - centreX) * slope;
                if (v < minimum) minimum = v;
                if (v > maximum) maximum = v;
            }
            // Empty or non-finite projections score nothing (review L4); the span is bounded by the image diagonal otherwise.
            var range = maximum - minimum;
            if (!double.IsFinite(range) || range < 0 || range > 1_000_000) return 0;
            var bins = new int[(int)range + 2];
            for (var i = 0; i < span.Length; i++)
                bins[(int)(spanY[i] - centreY - (span[i] - centreX) * slope - minimum)]++;
            double energy = 0;
            for (var i = 1; i < bins.Length; i++)
            {
                double difference = bins[i] - bins[i - 1];
                energy += difference * difference;
            }
            return energy;
        }

        private static double? Spread(double?[] angles)
        {
            var values = angles.Where(angle => angle.HasValue).Select(angle => angle!.Value).ToArray();
            return values.Length < 2 ? null : values.Max() - values.Min();
        }

        private static int Odd(double value) => Math.Max(3, (int)Math.Round(value) | 1);

        private static int[] Ints(Mat mat)
        {
            int rows = mat.Rows, columns = mat.Cols;
            var values = new int[rows * columns];
            for (var row = 0; row < rows; row++)
                System.Runtime.InteropServices.Marshal.Copy(mat.Ptr(row), values, row * columns, columns);
            return values;
        }

        private static Mat ToMat(Homography transform)
        {
            var matrix = new Mat(3, 3, MatType.CV_64FC1);
            var values = transform.ToArray();
            for (var row = 0; row < 3; row++)
            for (var column = 0; column < 3; column++)
                matrix.Set(row, column, values[row * 3 + column]);
            return matrix;
        }
    }
}
