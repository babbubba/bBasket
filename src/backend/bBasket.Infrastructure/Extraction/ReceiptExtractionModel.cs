using bBasket.Infrastructure.Processing;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Extraction;

internal static class ReceiptExtractionModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ProcessingJob>().HasAlternateKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.Id });
        model.Entity<ReceiptExtractionSegment>(segment =>
        {
            segment.ToTable("receipt_extraction_segments", "processing", table =>
                table.HasCheckConstraint("ck_receipt_extraction_segment_position", "page_index >= 0 AND segment_index >= 0"));
            segment.HasKey(row => new { row.WorkspaceId, row.JobId, row.PageIndex, row.SegmentIndex });
            segment.Property(row => row.ParsedJson).HasColumnType("jsonb");
            segment.HasOne<ProcessingJob>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, Id = row.JobId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ReceiptDraftExtraction>(summary =>
        {
            summary.ToTable("receipt_draft_extractions", "personal", table =>
                table.HasCheckConstraint("ck_receipt_extraction_draft_version", "applied_draft_version > 0"));
            summary.HasKey(row => new { row.WorkspaceId, row.JobId });
            summary.HasIndex(row => new { row.WorkspaceId, row.DraftId, row.AppliedDraftVersion });
            summary.Property(row => row.ReviewJson).HasColumnType("jsonb");
            summary.HasOne<ProcessingJob>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, Id = row.JobId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
