using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Imaging;

/// <summary>Outcome of the geometric analysis of one page (contract C, GEO-UX).</summary>
public enum PageGeometryStatus
{
    /// <summary>Every quality check passed: a normalized derivative exists and is what was transcribed.</summary>
    Applied,
    /// <summary>An input check failed (or nothing needed correcting): the current derivative is used unchanged.</summary>
    Skipped,
    /// <summary>A normalization was computed but failed an output check: the current derivative is used unchanged.</summary>
    Rejected
}

/// <summary>Crop rectangle, in pixels of the rectified (uncropped) page the normalized image was cut from.</summary>
public sealed record PageCrop(double X, double Y, double Width, double Height);

/// <summary>
/// Measurements behind the decision. Geometry only: no pixel values, no printed content. Angles are row slopes in degrees,
/// positive when the row descends to the right; strip angles are null where no row direction was detected.
/// </summary>
public sealed record PageGeometryMetrics(
    double PaperCoverage, bool TouchesTop, bool TouchesBottom, bool TouchesLeft, bool TouchesRight,
    double? LeftEdgeAngle, double? RightEdgeAngle, double? LeftEdgeInliers, double? RightEdgeInliers, double? WidthRatio,
    IReadOnlyList<double?> StripAnglesBefore, IReadOnlyList<double?>? StripAnglesAfter, double? SpreadBefore, double? SpreadAfter,
    double? CentreResidual, double? ScaleMin, double? ScaleMax, double? RoundTripError, long ElapsedMilliseconds);

/// <summary>
/// Geometry of one page (contract C, <see cref="Version"/>). Matrices are 3×3 row-major in pixel coordinates:
/// <see cref="ToNormalized"/> maps the current derivative (EXIF-oriented, scaled) to the normalized image, <see cref="ToDerivative"/>
/// is its inverse. Both are null unless <see cref="Status"/> is Applied. <see cref="RowDetectorVersion"/> is not set by the analyzer: the rows are detected on the stored normalized image and recorded on the page geometry record (G5).
/// </summary>
public sealed record PageGeometry(string Version, PageGeometryStatus Status, string? Reason, int DerivativeWidth,
    int DerivativeHeight, int? NormalizedWidth, int? NormalizedHeight, double[]? ToNormalized, double[]? ToDerivative,
    PageCrop? Crop, PageGeometryMetrics Metrics, string? RowDetectorVersion = null)
{
    public const string CurrentVersion = "geometry-v1";
}

/// <summary>Reason codes (constants, never content). Input checks give Skipped, output checks Rejected.</summary>
public static class PageGeometryReasons
{
    public const string ImageTooSmall = "image_too_small";
    public const string ImageTooLarge = "image_too_large";
    public const string PaperCoverage = "paper_coverage";
    public const string LandscapePaper = "landscape_paper";
    public const string EdgeMissing = "edge_missing";
    public const string EdgeInliers = "edge_inliers";
    public const string EdgeAngle = "edge_angle";
    public const string WidthRatio = "width_ratio";
    public const string RowAngleUndetected = "row_angle_undetected";
    public const string NotNeeded = "not_needed";
    public const string DegenerateTransform = "degenerate_transform";
    public const string OutputSize = "output_size";
    public const string CropInsidePaper = "crop_inside_paper";
    public const string Upscale = "upscale";
    public const string ScaleRange = "scale_range";
    public const string RoundTrip = "round_trip";
    public const string ResidualAngle = "residual_angle";
    public const string AngleSpread = "angle_spread";
}

/// <summary>
/// <c>Imaging:Normalization</c>. <see cref="Enabled"/> (default true) is the rollback switch: false = no analysis, every page is
/// transcribed from the current derivative exactly as before G4 (stored geometries are ignored, never deleted).
/// </summary>
/// <summary>
/// Section <c>Imaging:Normalization</c>: <c>Enabled</c> (<c>true</c>/<c>false</c>, default true: the rollback switch), <c>Threads</c>
/// (1–4, default 1), <c>MaxPixels</c> (largest derivative analysed, 4 096–6 000 000, default 6 000 000). Parsed strictly (G4c,
/// review L2): any other value stops the startup instead of silently keeping normalization on.
/// </summary>
public sealed record ReceiptNormalizationOptions(bool Enabled = true, int Threads = 1, long MaxPixels = 6_000_000)
{
    public const string SectionName = "Imaging:Normalization";
    public const long MaxPixelsLimit = 6_000_000;

    public static ReceiptNormalizationOptions From(IConfiguration? configuration)
    {
        var section = configuration?.GetSection(SectionName);
        var defaults = new ReceiptNormalizationOptions();
        var enabled = section?[nameof(Enabled)] is not { Length: > 0 } flag ? defaults.Enabled
            : bool.TryParse(flag.Trim(), out var parsed) ? parsed
            : throw new InvalidOperationException($"{SectionName}:{nameof(Enabled)} must be true or false.");
        var threads = section?[nameof(Threads)] is not { Length: > 0 } count ? defaults.Threads
            : int.TryParse(count, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var t) && t is >= 1 and <= 4 ? t
            : throw new InvalidOperationException($"{SectionName}:{nameof(Threads)} must be an integer between 1 and 4.");
        var maxPixels = section?[nameof(MaxPixels)] is not { Length: > 0 } pixels ? defaults.MaxPixels
            : long.TryParse(pixels, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p) &&
              p is >= 4096 and <= MaxPixelsLimit ? p
            : throw new InvalidOperationException($"{SectionName}:{nameof(MaxPixels)} must be an integer between 4096 and {MaxPixelsLimit}.");
        return new ReceiptNormalizationOptions(enabled, threads, maxPixels);
    }
}
