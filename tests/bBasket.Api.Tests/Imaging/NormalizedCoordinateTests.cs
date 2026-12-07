using System.Reflection;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using Xunit;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// Contract C (G4): the coordinate chain original → oriented → derivative → normalized and back, and the conversion of every
/// box read on a normalized page into the space of the current derivative before anything is stored.
/// </summary>
public sealed class NormalizedCoordinateTests
{
    /// <summary>Derivative 1080×1920 (oriented original 2160×3840 scaled by 0.5), the tilted sheet of the analyzer tests.</summary>
    private const int DerivativeWidth = 1080, DerivativeHeight = 1920, OrientedScale = 2;

    private static readonly Homography ToNormalized = Homography.FromQuad(
            [(260, -40), (760, -10), (730, 1960), (300, 1940)], [(0, 0), (480, 0), (480, 1980), (0, 1980)])
        .Then(Homography.Translation(12, -6));
    private static readonly Homography ToDerivative = ToNormalized.Inverse();
    private const int NormalizedWidth = 504, NormalizedHeight = 1960;

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
    public void Box_read_on_the_normalized_page_returns_to_the_same_original_pixel_for_every_exif_origin(int origin)
    {
        // Raw (stored, un-oriented) original: width and height are swapped for the transposing origins 5..8.
        var transposed = origin >= 5;
        double rawWidth = (transposed ? DerivativeHeight : DerivativeWidth) * OrientedScale;
        double rawHeight = (transposed ? DerivativeWidth : DerivativeHeight) * OrientedScale;
        var normalizedSegment = new ReceiptSegmentGeometry(0, 1, NormalizedHeight, 896, 1024, origin);
        var band = NormalizedSegmentMapper.DerivativeBand(normalizedSegment, NormalizedWidth, DerivativeWidth, DerivativeHeight,
            ToDerivative);
        var worst = 0.0;
        var checkedPoints = 0;
        for (var u = 0.05; u <= 0.95; u += 0.1)
        for (var v = 0.05; v <= 0.95; v += 0.1)
        {
            // A raw original pixel → oriented fraction → derivative pixel → normalized pixel.
            double rawX = u * rawWidth, rawY = v * rawHeight;
            var (ox, oy) = Orient(rawX / rawWidth, rawY / rawHeight, origin);
            var (nx, ny) = ToNormalized.Map(ox * DerivativeWidth, oy * DerivativeHeight);
            // Only points that fall inside the normalized segment can be read on it.
            if (nx < 2 || nx > NormalizedWidth - 2 || ny < normalizedSegment.Top + 2 ||
                ny > normalizedSegment.Top + normalizedSegment.Height - 2) continue;

            // A 2 px box centred on it, as the transcriber reports it (fractions of the normalized segment image).
            var box = new AiBoundingBox((decimal)((nx - 1) / NormalizedWidth), (decimal)((ny - 1 - normalizedSegment.Top) /
                normalizedSegment.Height), (decimal)(2.0 / NormalizedWidth), (decimal)(2.0 / normalizedSegment.Height));
            var stored = NormalizedSegmentMapper.ToBand(box, normalizedSegment, NormalizedWidth, band, DerivativeWidth, ToDerivative);
            var original = ReceiptExtractionTiles.ToOriginal(Assert.IsType<AiBoundingBox>(stored), band);
            Assert.NotNull(original);
            var centreX = (double)(original.X + original.Width / 2) * rawWidth;
            var centreY = (double)(original.Y + original.Height / 2) * rawHeight;
            worst = Math.Max(worst, Math.Max(Math.Abs(centreX - rawX), Math.Abs(centreY - rawY)));
            checkedPoints++;
        }
        Assert.True(checkedPoints >= 10, $"only {checkedPoints} points inside the segment");
        Assert.True(worst < 0.5, $"origin {origin}: round trip error {worst:F4} px of the original");
    }

    [Fact]
    public void Homography_round_trip_is_below_half_a_pixel_over_the_frame()
    {
        var worst = 0.0;
        for (var y = 0.0; y <= DerivativeHeight; y += DerivativeHeight / 32.0)
        for (var x = 0.0; x <= DerivativeWidth; x += DerivativeWidth / 18.0)
        {
            var (nx, ny) = ToNormalized.Map(x, y);
            var (bx, by) = ToDerivative.Map(nx, ny);
            worst = Math.Max(worst, Math.Max(Math.Abs(bx - x), Math.Abs(by - y)));
        }
        Assert.True(worst < 1e-6, $"round trip {worst}");
        // Serialized as a 9-element row-major array and back: unchanged.
        Assert.Equal(ToNormalized, Homography.FromArray(ToNormalized.ToArray()));
    }

    [Fact]
    public void Mapped_box_is_the_enclosing_rectangle_of_the_mapped_corners_rounded_outwards()
    {
        var normalizedSegment = new ReceiptSegmentGeometry(0, 0, NormalizedHeight, 0, 1024, 1);
        var band = NormalizedSegmentMapper.DerivativeBand(normalizedSegment, NormalizedWidth, DerivativeWidth, DerivativeHeight,
            ToDerivative);
        Assert.Equal((0, 0, DerivativeHeight, 1), (band.PageIndex, band.SegmentIndex, band.PageHeight, band.EncodedOrigin));
        Assert.Equal(normalizedSegment.Id, band.Id);

        var box = new AiBoundingBox(0.1m, 0.4m, 0.5m, 0.03m);
        var stored = Assert.IsType<AiBoundingBox>(NormalizedSegmentMapper.ToBand(box, normalizedSegment, NormalizedWidth, band,
            DerivativeWidth, ToDerivative));
        double left = 0.1 * NormalizedWidth, right = 0.6 * NormalizedWidth, top = 0.4 * 1024, bottom = 0.43 * 1024;
        var corners = new[] { (left, top), (right, top), (right, bottom), (left, bottom) }
            .Select(point => ToDerivative.Map(point.Item1, point.Item2)).ToArray();
        var expected = (X0: corners.Min(p => p.X) / DerivativeWidth, X1: corners.Max(p => p.X) / DerivativeWidth,
            Y0: (corners.Min(p => p.Y) - band.Top) / band.Height, Y1: (corners.Max(p => p.Y) - band.Top) / band.Height);
        // Contains the exact rectangle, larger by at most the rounding step (1e-6 per side).
        Assert.InRange(expected.X0 - (double)stored.X, 0, 1.01e-6);
        Assert.InRange(expected.Y0 - (double)stored.Y, 0, 1.01e-6);
        Assert.InRange((double)(stored.X + stored.Width) - expected.X1, 0, 2.01e-6);
        Assert.InRange((double)(stored.Y + stored.Height) - expected.Y1, 0, 2.01e-6);
        Assert.Null(NormalizedSegmentMapper.ToBand((AiBoundingBox?)null, normalizedSegment, NormalizedWidth, band, DerivativeWidth, ToDerivative));
    }

    [Fact]
    public void Box_outside_the_photographed_frame_is_dropped_not_invented()
    {
        // A normalized page whose left part is white padding beyond the frame: anything read there has no derivative position.
        var shifted = Homography.Translation(-2000, 0);
        var segment = new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1);
        var band = new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1);
        Assert.Null(NormalizedSegmentMapper.ToBand(new AiBoundingBox(0.1m, 0.1m, 0.2m, 0.1m), segment, 1000, band, 1000, shifted));
    }

    [Fact]
    public void Every_box_of_an_extraction_is_mapped()
    {
        // Guard: the boxes the mapper rewrites (Bbox, RawBbox) and the exact boxes it produces (NormalizedBbox, GEO-G4b) are
        // exactly the boxes the extraction type graph can carry. A new box property must be handled too, or this test fails.
        var found = new SortedSet<string>(StringComparer.Ordinal);
        Collect(typeof(AiReceiptExtraction), found, []);
        Assert.Equal(["AiEvidence.Bbox", "AiEvidence.NormalizedBbox", "AiReceiptFragment.Bbox", "AiReceiptFragment.NormalizedBbox",
            "AiReceiptFragment.RawBbox"], found);

        var box = new AiBoundingBox(0.2m, 0.2m, 0.1m, 0.1m);
        AiEvidence[] Evidence() => [new AiEvidence("field", 0, "x", box, "Read")];
        var value = new AiReceiptExtraction(new AiReceiptMerchant(null, null, null, null, null, Evidence()),
            new AiReceiptDocument(null, null, null, null, null, null, null, Evidence()), new AiReceiptCoverage([0], false),
            [new AiReceiptFragment("f", 0, "p0-s0", 0, "x", "Line", box, RawBbox: box)],
            [new AiReceiptLine(1, "x", "Product", null, "Unknown", null, null, "Unknown", "1.00", null, null, 0, ["f"], Evidence())],
            [new AiReceiptAdjustment(["f"], "x", 1, "-0.10", "Discount", "Counted", "Unknown", Evidence())],
            [new AiReceiptPayment(["f"], "Cash", "1.00", null, null, "x", Evidence())], []);
        // Second segment of a 1000 px page: rows 500..1000.
        var segment = new ReceiptSegmentGeometry(0, 1, 1000, 500, 500, 1);
        var mapped = NormalizedSegmentMapper.ToBand(value, segment, 1000, segment, 1000, Homography.Translation(50, 0), "geometry-v1");
        var expected = new AiBoundingBox(0.25m, 0.2m, 0.1m, 0.1m);
        // The exact box as read, on the whole normalized page: y 500 + 0.2·500 = 600 → 0.6, height 0.1·500 = 50 → 0.05.
        var exact = new AiBoundingBox(0.2m, 0.6m, 0.1m, 0.05m);
        Assert.All(mapped.Merchant.Evidence.Concat(mapped.Document.Evidence).Concat(mapped.Lines.SelectMany(line => line.Evidence))
                .Concat(mapped.Adjustments.SelectMany(row => row.Evidence)).Concat(mapped.Payments.SelectMany(row => row.Evidence)),
            evidence =>
            {
                AssertClose(expected, evidence.Bbox);
                Assert.Equal(exact, evidence.NormalizedBbox);
                Assert.Equal("geometry-v1", evidence.GeometryVersion);
            });
        AssertClose(expected, mapped.Fragments[0].Bbox);
        AssertClose(expected, mapped.Fragments[0].RawBbox);
        Assert.Equal(exact, mapped.Fragments[0].NormalizedBbox);
        Assert.Equal("geometry-v1", mapped.Fragments[0].GeometryVersion);
        // Everything that is not a box is untouched.
        Assert.Equal(value.Lines[0] with { Evidence = mapped.Lines[0].Evidence }, mapped.Lines[0]);
    }

    [Fact]
    public void A_box_that_cannot_be_mapped_keeps_the_warning_and_no_exact_box()
    {
        // G4c (review L7): on the padding beyond the frame the box has no derivative position: it is dropped, the exact box with
        // it (never a normalizedBox without an originalBox), and the segment keeps the InvalidBoundingBox warning once.
        var outside = new AiBoundingBox(0.1m, 0.1m, 0.2m, 0.1m);
        AiEvidence[] Evidence() => [new AiEvidence("field", 0, "x", outside, "Read"), new AiEvidence("none", 0, "y", null, "Read")];
        var value = new AiReceiptExtraction(new AiReceiptMerchant(null, null, null, null, null, Evidence()),
            new AiReceiptDocument(null, null, null, null, null, null, null, []), new AiReceiptCoverage([0], false),
            [new AiReceiptFragment("f", 0, "p0-s0", 0, "x", "Line", outside)], [], [], [], ["SomeWarning"]);
        var segment = new ReceiptSegmentGeometry(0, 0, 1000, 0, 1000, 1);
        var mapped = NormalizedSegmentMapper.ToBand(value, segment, 1000, segment, 1000, Homography.Translation(-2000, 0), "geometry-v1");
        Assert.All(mapped.Merchant.Evidence, evidence => Assert.Equal((null, null, null),
            (evidence.Bbox, evidence.NormalizedBbox, evidence.GeometryVersion)));
        Assert.Equal((null, null, null), (mapped.Fragments[0].Bbox, mapped.Fragments[0].NormalizedBbox, mapped.Fragments[0].GeometryVersion));
        Assert.Equal(["SomeWarning", "InvalidBoundingBox"], mapped.Warnings);
        // Mapped again (idempotent warning) and a page without lost boxes: no warning added.
        Assert.Equal(["SomeWarning", "InvalidBoundingBox"], NormalizedSegmentMapper.ToBand(mapped with { Fragments = value.Fragments },
            segment, 1000, segment, 1000, Homography.Translation(-2000, 0), "geometry-v1").Warnings);
        Assert.Equal(["SomeWarning"], NormalizedSegmentMapper.ToBand(value, segment, 1000, segment, 1000, Homography.Identity, "geometry-v1").Warnings);
    }

    [Fact]
    public void Reads_of_a_normalized_page_are_matched_on_their_exact_boxes_when_versions_agree()
    {
        // G4c (review L1): two enclosing rectangles of a rotated row barely overlap, the exact boxes coincide.
        var priorBox = new AiBoundingBox(0.10m, 0.40m, 0.50m, 0.06m);
        var box = new AiBoundingBox(0.10m, 0.43m, 0.50m, 0.06m);
        var exact = new AiBoundingBox(0.10m, 0.41m, 0.50m, 0.02m);
        Assert.True(ReceiptExtractionMapper.PositionOverlap(priorBox, null, null, box, null, null) < 0.8m);
        Assert.Equal(1m, ReceiptExtractionMapper.PositionOverlap(priorBox, exact, "geometry-v1", box, exact, "geometry-v1"));
        // Different or missing versions fall back to the stored boxes.
        Assert.True(ReceiptExtractionMapper.PositionOverlap(priorBox, exact, "geometry-v1", box, exact, "geometry-v2") < 0.8m);
        Assert.True(ReceiptExtractionMapper.PositionOverlap(priorBox, exact, null, box, exact, null) < 0.8m);
        Assert.True(ReceiptExtractionMapper.PositionOverlap(priorBox, null, "geometry-v1", box, exact, "geometry-v1") < 0.8m);
    }

    [Fact]
    public void Exact_normalized_box_maps_inside_its_enclosing_original_box()
    {
        // GEO-G4b round trip: the corners of normalizedBox, taken through toDerivative, lie inside originalBox (the enclosing
        // rectangle), and touch it: originalBox is the tightest rectangle around them (up to the outward rounding).
        var normalizedSegment = new ReceiptSegmentGeometry(0, 1, NormalizedHeight, 896, 1024, 1);
        var band = NormalizedSegmentMapper.DerivativeBand(normalizedSegment, NormalizedWidth, DerivativeWidth, DerivativeHeight,
            ToDerivative);
        foreach (var read in new[] { new AiBoundingBox(0.1m, 0.4m, 0.5m, 0.03m), new AiBoundingBox(0.62m, 0.05m, 0.3m, 0.02m),
                     new AiBoundingBox(0.05m, 0.9m, 0.9m, 0.04m) })
        {
            var exact = Assert.IsType<AiBoundingBox>(NormalizedSegmentMapper.ToPage(read, normalizedSegment));
            var stored = NormalizedSegmentMapper.ToBand(read, normalizedSegment, NormalizedWidth, band, DerivativeWidth, ToDerivative);
            var original = Assert.IsType<AiBoundingBox>(ReceiptExtractionTiles.ToOriginal(stored, band));
            var corners = new[] { (exact.X, exact.Y), (exact.X + exact.Width, exact.Y), (exact.X + exact.Width, exact.Y + exact.Height),
                    (exact.X, exact.Y + exact.Height) }
                .Select(corner => ToDerivative.Map((double)corner.Item1 * NormalizedWidth, (double)corner.Item2 * NormalizedHeight))
                .Select(point => (X: point.X / DerivativeWidth, Y: point.Y / DerivativeHeight)).ToArray();
            const double tolerance = 1e-5; // 6-decimal rounding of both boxes, far below a pixel
            Assert.All(corners, point =>
            {
                Assert.InRange(point.X, (double)original.X - tolerance, (double)(original.X + original.Width) + tolerance);
                Assert.InRange(point.Y, (double)original.Y - tolerance, (double)(original.Y + original.Height) + tolerance);
            });
            Assert.InRange(corners.Min(point => point.X) - (double)original.X, -tolerance, tolerance);
            Assert.InRange((double)(original.Y + original.Height) - corners.Max(point => point.Y), -tolerance, tolerance);
        }
        Assert.Null(NormalizedSegmentMapper.ToPage(null, normalizedSegment));
        Assert.Null(NormalizedSegmentMapper.ToPage(new AiBoundingBox(0, 0, 0, 0), normalizedSegment));
    }

    /// <summary>Equal up to the outward rounding of the mapper (1e-6 per side).</summary>
    private static void AssertClose(AiBoundingBox expected, AiBoundingBox? actual)
    {
        Assert.NotNull(actual);
        Assert.All(new[] { expected.X - actual.X, expected.Y - actual.Y, expected.Width - actual.Width, expected.Height - actual.Height },
            difference => Assert.InRange(Math.Abs(difference), 0m, 0.000002m));
    }

    private static void Collect(Type type, SortedSet<string> found, HashSet<Type> seen)
    {
        if (!seen.Add(type) || type.IsPrimitive || type == typeof(string) || type == typeof(decimal) || type.IsEnum) return;
        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments()) Collect(argument, found, seen);
            return;
        }
        if (type.Namespace?.StartsWith("bBasket", StringComparison.Ordinal) != true) return;
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var propertyType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (propertyType == typeof(AiBoundingBox)) found.Add($"{type.Name}.{property.Name}");
            else Collect(propertyType, found, seen);
        }
    }

    /// <summary>Raw original fraction → displayed (oriented) fraction: the inverse of ReceiptExtractionTiles.ToOriginal.</summary>
    private static (double X, double Y) Orient(double x, double y, int origin) => origin switch
    {
        2 => (1 - x, y), 3 => (1 - x, 1 - y), 4 => (x, 1 - y), 5 => (y, x),
        6 => (1 - y, x), 7 => (1 - y, 1 - x), 8 => (y, 1 - x), _ => (x, y)
    };
}
