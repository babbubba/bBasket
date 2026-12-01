using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace bBasket.Infrastructure.Persistence;

internal static class StorageModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<ReceiptUpload>(upload =>
        {
            upload.ToTable("receipt_uploads", BasketDbContext.Personal, table =>
            {
                table.HasCheckConstraint("ck_receipt_upload_target", """
                    (receipt_id IS NULL AND draft_id IS NULL AND expected_draft_version IS NULL)
                    OR (receipt_id IS NOT NULL AND draft_id IS NOT NULL AND expected_draft_version > 0
                        AND expected_draft_version IS NOT NULL)
                    """);
                table.HasCheckConstraint("ck_receipt_upload_version", "version > 0");
            });
            upload.HasAlternateKey(row => new { row.WorkspaceId, row.Id });
            upload.HasOne<WorkspaceAccess>().WithMany().HasForeignKey(row => new { row.WorkspaceId, UserId = row.ActorId })
                .OnDelete(DeleteBehavior.Restrict);
            upload.HasOne<ReceiptDraft>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, Id = row.DraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            upload.HasIndex(row => new { row.WorkspaceId, row.ActorId, row.IdempotencyKeyHash }).IsUnique();
            upload.HasIndex(row => new { row.ExpiresAt, row.Status });
            upload.Property(row => row.IdempotencyKeyHash).HasMaxLength(64);
            upload.Property(row => row.Status).HasConversion<string>().HasMaxLength(12);
            upload.Property(row => row.Version).IsConcurrencyToken();
        });
        model.Entity<ReceiptUploadPage>(page =>
        {
            page.ToTable("receipt_upload_pages", BasketDbContext.Personal,
                table => table.HasCheckConstraint("ck_receipt_upload_page_index", "page_index >= 0 AND page_index < 10"));
            page.HasKey(row => new { row.WorkspaceId, row.UploadId, row.PageIndex });
            page.HasOne<ReceiptUpload>().WithMany().HasForeignKey(row => new { row.WorkspaceId, Id = row.UploadId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id }).OnDelete(DeleteBehavior.Cascade);
            ConfigureData(page.ComplexProperty(row => row.Data));
        });
        model.Entity<ReceiptImage>(image =>
        {
            image.ToTable("receipt_images", BasketDbContext.Personal,
                table => table.HasCheckConstraint("ck_receipt_image_index", "page_index >= 0 AND page_index < 10"));
            image.HasOne<ReceiptDraft>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ReceiptId, Id = row.DraftId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.ReceiptId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            image.HasIndex(row => new { row.WorkspaceId, row.ReceiptId, row.DraftId, row.PageIndex }).IsUnique();
            ConfigureData(image.ComplexProperty(row => row.Data));
        });
    }

    internal static void ConfigureData(ComplexPropertyBuilder<ReceiptImageData> data)
    {
        // These explicit names also apply in the snapshot for the complex property.
        data.Property(row => row.OriginalKey).HasColumnName("original_key");
        data.Property(row => row.DerivedKey).HasColumnName("derived_key");
        data.Property(row => row.Sha256).HasColumnName("sha256").HasMaxLength(64);
        data.Property(row => row.DerivedSha256).HasColumnName("derived_sha256").HasMaxLength(64);
        data.Property(row => row.MimeType).HasColumnName("mime_type").HasMaxLength(16);
        data.Property(row => row.Bytes).HasColumnName("bytes");
        data.Property(row => row.Width).HasColumnName("width");
        data.Property(row => row.Height).HasColumnName("height");
        data.Property(row => row.EncodedOrigin).HasColumnName("encoded_origin");
        data.Property(row => row.DerivedWidth).HasColumnName("derived_width");
        data.Property(row => row.DerivedHeight).HasColumnName("derived_height");
    }
}
