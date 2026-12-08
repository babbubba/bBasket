using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// Persisted <see cref="PageGeometry"/> of one page (contract C). Keyed by the content of the input derivative
/// (<see cref="DerivedSha256"/>) and the geometry version, inside the workspace: the analysis is deterministic, so every draft
/// that carries the same page reuses it, and a new version is computed next to the old one, never over it. The original and the
/// current derivative are never written; the normalized image is a separate object, present only when Applied. Geometry only:
/// no printed content.
/// </summary>
public sealed class ReceiptPageGeometryRecord : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public required string DerivedSha256 { get; set; }
    public required string GeometryVersion { get; set; }
    public PageGeometryStatus Status { get; set; }
    public string? Reason { get; set; }
    public int DerivativeWidth { get; set; }
    public int DerivativeHeight { get; set; }
    public Guid? NormalizedKey { get; set; }
    public string? NormalizedSha256 { get; set; }
    public long? NormalizedBytes { get; set; }
    public int? NormalizedWidth { get; set; }
    public int? NormalizedHeight { get; set; }
    /// <summary>3×3 row-major, derivative pixels → normalized pixels.</summary>
    public double[]? ToNormalized { get; set; }
    /// <summary>3×3 row-major, normalized pixels → derivative pixels.</summary>
    public double[]? ToDerivative { get; set; }
    /// <summary>Crop and measurements (<see cref="PageGeometryDetails"/>).</summary>
    public required string DetailsJson { get; set; }
    /// <summary>
    /// G5: version of the contract-A row detector (<see cref="ReceiptRowDetector.Version"/>) whose rows of the normalized image
    /// are stored in <see cref="RowsJson"/> (<see cref="NormalizedPageRows"/>, unit coordinates). Only on Applied rows; null for
    /// pages normalized before G5, when detection failed, and on every non-Applied row. Additive: the geometry version is
    /// unchanged, the rows carry their own version.
    /// </summary>
    public string? RowDetectorVersion { get; set; }
    public string? RowsJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>JSON column of the record: the crop and the metrics of the analysis.</summary>
public sealed record PageGeometryDetails(PageCrop? Crop, PageGeometryMetrics Metrics);

internal static class ImagingModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ReceiptPageGeometryRecord>(row =>
        {
            row.ToTable("receipt_page_geometries", BasketDbContext.Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_page_geometry_status", "status IN ('Applied', 'Skipped', 'Rejected')");
                table.HasCheckConstraint("ck_receipt_page_geometry_applied", """
                    (status = 'Applied' AND reason IS NULL AND normalized_key IS NOT NULL AND normalized_sha256 IS NOT NULL
                        AND normalized_bytes > 0 AND normalized_width > 0 AND normalized_height > 0
                        AND cardinality(to_normalized) = 9 AND cardinality(to_derivative) = 9)
                    OR (status <> 'Applied' AND reason IS NOT NULL AND normalized_key IS NULL AND normalized_sha256 IS NULL
                        AND normalized_bytes IS NULL AND normalized_width IS NULL AND normalized_height IS NULL
                        AND to_normalized IS NULL AND to_derivative IS NULL)
                    """);
                table.HasCheckConstraint("ck_receipt_page_geometry_size", "derivative_width > 0 AND derivative_height > 0");
            });
            row.HasKey(item => item.Id);
            row.HasIndex(item => new { item.WorkspaceId, item.DerivedSha256, item.GeometryVersion }).IsUnique();
            row.HasIndex(item => new { item.WorkspaceId, item.NormalizedKey }).IsUnique().HasFilter("normalized_key IS NOT NULL");
            row.Property(item => item.DerivedSha256).HasMaxLength(64);
            row.Property(item => item.NormalizedSha256).HasMaxLength(64);
            row.Property(item => item.GeometryVersion).HasMaxLength(32);
            row.Property(item => item.Status).HasConversion<string>().HasMaxLength(12);
            row.Property(item => item.Reason).HasMaxLength(48);
            row.Property(item => item.RowDetectorVersion).HasMaxLength(32);
            row.Property(item => item.DetailsJson).HasColumnType("jsonb");
            row.Property(item => item.RowsJson).HasColumnType("jsonb");
        });
    }
}
