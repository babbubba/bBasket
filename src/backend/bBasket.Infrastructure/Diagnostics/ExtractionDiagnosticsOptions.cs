using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Diagnostics;

/// <summary>
/// Deploy configuration of the structured extraction diagnostics (ADR-36, RECEIPT-EVIDENCE-PLAN section 9), section
/// <c>Diagnostics:ReceiptExtraction</c>. Disabled by default and never editable from the admin panel. Values are clamped, never rejected,
/// so a bad deploy value cannot disable the retention guarantee: a missing or non-positive retention is the default, a larger one the maximum.
/// </summary>
public sealed record ExtractionDiagnosticsOptions(bool Enabled, int RetentionHours, long MaxBytesPerJob)
{
    public const string SectionName = "Diagnostics:ReceiptExtraction";
    public const int DefaultRetentionHours = 72;
    public const int MaxRetentionHours = 336;
    public const long DefaultMaxBytesPerJob = 4L * 1024 * 1024;
    public const long MinMaxBytesPerJob = 64L * 1024;
    public const long MaxMaxBytesPerJob = 32L * 1024 * 1024;

    public static ExtractionDiagnosticsOptions Disabled { get; } = new(false, DefaultRetentionHours, DefaultMaxBytesPerJob);

    public TimeSpan Retention => TimeSpan.FromHours(RetentionHours);

    /// <summary>Largest single artifact: a quarter of the job budget, so one stage cannot starve the others.</summary>
    public long MaxBytesPerArtifact => MaxBytesPerJob / 4;

    public static ExtractionDiagnosticsOptions From(IConfiguration? configuration)
    {
        var section = configuration?.GetSection(SectionName);
        if (section is null) return Disabled;
        return Normalize(bool.TryParse(section["Enabled"], out var enabled) && enabled,
            int.TryParse(section["RetentionHours"], NumberStyles.None, CultureInfo.InvariantCulture, out var hours) ? hours : 0,
            long.TryParse(section["MaxBytesPerJob"], NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ? bytes : 0);
    }

    public static ExtractionDiagnosticsOptions Normalize(bool enabled, int retentionHours, long maxBytesPerJob) => new(enabled,
        retentionHours <= 0 ? DefaultRetentionHours : Math.Min(retentionHours, MaxRetentionHours),
        maxBytesPerJob <= 0 ? DefaultMaxBytesPerJob : Math.Clamp(maxBytesPerJob, MinMaxBytesPerJob, MaxMaxBytesPerJob));
}
