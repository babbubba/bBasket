using System.Linq.Expressions;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Diagnostics;

/// <summary>
/// Index row of one stored diagnostic artifact (private workspace storage holds the content, never the database). Identifiers,
/// hash and size only: no printed content.
/// </summary>
public sealed class ExtractionDiagnosticArtifact : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid JobId { get; set; }
    public Guid DraftId { get; set; }
    public int Attempt { get; set; }
    public int PageIndex { get; set; }
    public int SegmentIndex { get; set; }
    public int? TileIndex { get; set; }
    public string Stage { get; set; } = "";
    /// <summary>Opaque key of the object in the workspace's private storage.</summary>
    public Guid ObjectKey { get; set; }
    public string Sha256 { get; set; } = "";
    public long Bytes { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Rows whose retention elapsed at <paramref name="now"/>; shared by the purge job and the read endpoints.</summary>
    public static Expression<Func<ExtractionDiagnosticArtifact, bool>> Expired(DateTimeOffset now) => row => row.ExpiresAt <= now;
}

/// <summary>Audit of a read of diagnostics: who, which job and artifact, when. Never content.</summary>
public sealed class ExtractionDiagnosticAccess : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ActorId { get; set; }
    public Guid ReceiptId { get; set; }
    public Guid JobId { get; set; }
    /// <summary>Null for the listing of a job's artifacts.</summary>
    public Guid? ArtifactId { get; set; }
    public string Action { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

internal static class ExtractionDiagnosticsModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ExtractionDiagnosticArtifact>(row =>
        {
            row.ToTable("receipt_extraction_diagnostics", "processing", table =>
                table.HasCheckConstraint("ck_receipt_extraction_diagnostics_size", "bytes >= 0 AND expires_at > created_at"));
            row.Property(item => item.Stage).HasMaxLength(32);
            row.Property(item => item.Sha256).HasMaxLength(64);
            row.HasIndex(item => new { item.WorkspaceId, item.JobId, item.CreatedAt });
            row.HasIndex(item => item.ExpiresAt);
            row.HasIndex(item => new { item.WorkspaceId, item.ObjectKey }).IsUnique();
        });
        model.Entity<ExtractionDiagnosticAccess>(row =>
        {
            row.ToTable("receipt_extraction_diagnostic_access", "processing");
            row.Property(item => item.Action).HasMaxLength(16);
            row.HasIndex(item => new { item.WorkspaceId, item.JobId, item.CreatedAt });
        });
    }
}
