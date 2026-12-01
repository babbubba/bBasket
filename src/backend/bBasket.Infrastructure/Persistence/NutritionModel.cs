using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

/// <summary>
/// Global nutrition (catalog schema, no WorkspaceId) and private captures (personal schema). The unique indexes over a
/// nullable format and the immutability triggers of Verified versions are created by the migration (SQL).
/// </summary>
internal static class NutritionModel
{
    private const string Units = "'g', 'mg', 'ug', 'kJ', 'kcal'";

    public static void Configure(ModelBuilder model)
    {
        model.Entity<NutritionProfile>(profile =>
        {
            profile.ToTable("nutrition_profiles", Catalog, table =>
            {
                table.HasCheckConstraint("ck_nutrition_profiles_status", "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')");
                table.HasCheckConstraint("ck_nutrition_profiles_version", "version > 0");
                // A superseded version may be closed on the day it opened (it was never current), never before.
                table.HasCheckConstraint("ck_nutrition_profiles_validity", "valid_to IS NULL OR valid_to >= valid_from");
                table.HasCheckConstraint("ck_nutrition_profiles_source", "source_kind IN ('Manual', 'Photo')");
            });
            profile.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            profile.Property(row => row.SourceKind).HasConversion<string>().HasMaxLength(16);
            profile.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.Restrict);
            // A format named by a profile must belong to the same product.
            profile.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            profile.HasIndex(row => new { row.ProductId, row.Status }).HasDatabaseName("ix_nutrition_profiles_product");
        });

        model.Entity<NutritionBasis>(basis =>
        {
            basis.ToTable("nutrition_bases", Catalog, table =>
            {
                table.HasCheckConstraint("ck_nutrition_bases_kind", "kind IN ('Per100g', 'Per100ml', 'Portion', 'Per100gDrained')");
                table.HasCheckConstraint("ck_nutrition_bases_denominator", """
                    (kind IN ('Per100g', 'Per100gDrained') AND base_quantity = 100 AND base_unit = 'g')
                    OR (kind = 'Per100ml' AND base_quantity = 100 AND base_unit = 'ml')
                    OR (kind = 'Portion' AND ((base_quantity IS NULL AND base_unit IS NULL)
                        OR (base_quantity > 0 AND base_unit IN ('g', 'ml'))))
                    """);
            });
            basis.Property(row => row.Kind).HasConversion<string>().HasMaxLength(16);
            basis.Property(row => row.BaseQuantity).HasPrecision(18, 6);
            basis.Property(row => row.BaseUnit).HasMaxLength(4);
            basis.Property(row => row.Label).HasMaxLength(80);
            basis.HasOne<NutritionProfile>().WithMany().HasForeignKey(row => row.ProfileId).OnDelete(DeleteBehavior.Restrict);
            basis.HasIndex(row => new { row.ProfileId, row.Position }).IsUnique();
        });

        model.Entity<NutritionValue>(value =>
        {
            value.ToTable("nutrition_values", Catalog, table =>
            {
                table.HasCheckConstraint("ck_nutrition_values_unit", $"unit IN ({Units})");
                table.HasCheckConstraint("ck_nutrition_values_qualifier", "qualifier IN ('Exact', 'LessThan', 'Trace', 'Unknown')");
                // Exact has a value and no bound, LessThan only a positive bound, Trace/Unknown nothing: null is never zero.
                table.HasCheckConstraint("ck_nutrition_values_shape", """
                    (qualifier = 'Exact' AND value IS NOT NULL AND value >= 0 AND bound IS NULL)
                    OR (qualifier = 'LessThan' AND value IS NULL AND bound IS NOT NULL AND bound > 0)
                    OR (qualifier IN ('Trace', 'Unknown') AND value IS NULL AND bound IS NULL)
                    """);
            });
            value.Property(row => row.Nutrient).HasMaxLength(32);
            value.Property(row => row.Unit).HasMaxLength(4);
            value.Property(row => row.Qualifier).HasConversion<string>().HasMaxLength(12);
            value.Property(row => row.Value).HasPrecision(18, 6);
            value.Property(row => row.Bound).HasPrecision(18, 6);
            value.Property(row => row.OriginalText).HasMaxLength(120);
            value.HasOne<NutritionBasis>().WithMany().HasForeignKey(row => row.BasisId).OnDelete(DeleteBehavior.Restrict);
            value.HasIndex(row => new { row.BasisId, row.Nutrient, row.Unit }).IsUnique();
        });

        model.Entity<NutritionCapture>(capture =>
        {
            capture.ToTable("nutrition_captures", Personal, table =>
            {
                table.HasCheckConstraint("ck_nutrition_captures_status", "status IN ('Draft', 'Submitted', 'Discarded')");
                table.HasCheckConstraint("ck_nutrition_captures_origin", "origin IN ('Manual', 'Photo')");
                table.HasCheckConstraint("ck_nutrition_captures_version", "version > 0");
                table.HasCheckConstraint("ck_nutrition_captures_target", """
                    ((product_id IS NOT NULL) <> (proposal_id IS NOT NULL))
                    OR (origin = 'Photo' AND status <> 'Submitted' AND product_id IS NULL AND proposal_id IS NULL)
                    """);
                table.HasCheckConstraint("ck_nutrition_captures_format", "format_id IS NULL OR product_id IS NOT NULL");
                table.HasCheckConstraint("ck_nutrition_captures_bundle", "status <> 'Submitted' OR bundle_id IS NOT NULL");
            });
            capture.Property(row => row.Status).HasConversion<string>().HasMaxLength(12);
            capture.Property(row => row.Origin).HasConversion<string>().HasMaxLength(12);
            capture.Property(row => row.DraftJson).HasColumnType("jsonb");
            capture.Property(row => row.Version).IsConcurrencyToken();
            capture.HasAlternateKey(row => new { row.WorkspaceId, row.Id }).HasName("ak_nutrition_capture_workspace");
            capture.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            capture.HasOne<WorkspaceAccess>().WithMany()
                .HasForeignKey(row => new { row.WorkspaceId, UserId = row.CreatedByUserId })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_nutrition_captures_creator");
            capture.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.Restrict);
            capture.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_nutrition_captures_format");
            capture.HasOne<CatalogProposal>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.ProposalId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id }).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_nutrition_captures_proposal");
            capture.HasOne<CatalogProposalBundle>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.BundleId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id }).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_nutrition_captures_bundle");
            capture.HasIndex(row => new { row.WorkspaceId, row.ProductId, row.Status }).HasDatabaseName("ix_nutrition_captures_product");
            capture.HasIndex(row => new { row.WorkspaceId, row.BundleId }).HasFilter("bundle_id IS NOT NULL")
                .HasDatabaseName("ix_nutrition_captures_bundle");
        });

        model.Entity<NutritionImage>(image =>
        {
            image.ToTable("nutrition_images", Personal,
                table => table.HasCheckConstraint("ck_nutrition_images_index", "page_index >= 0 AND page_index < 10"));
            image.HasOne<NutritionCapture>().WithMany().HasForeignKey(row => new { row.WorkspaceId, row.CaptureId })
                .HasPrincipalKey(row => new { row.WorkspaceId, row.Id }).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_nutrition_images_capture");
            image.HasIndex(row => new { row.WorkspaceId, row.CaptureId, row.PageIndex }).IsUnique();
            StorageModel.ConfigureData(image.ComplexProperty(row => row.Data));
        });
    }
}
