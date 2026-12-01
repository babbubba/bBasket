using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Persistence;

internal static class PriceObservationModel
{
    public const string Pricing = "pricing";

    public static void Configure(ModelBuilder model)
    {
        model.Entity<PriceObservation>(observation =>
        {
            observation.ToTable("price_observations", Pricing, table =>
            {
                table.HasCheckConstraint("ck_price_observations_currency", "currency ~ '^[A-Z]{3}$'");
                table.HasCheckConstraint("ck_price_observations_amounts",
                    "sale_quantity > 0 AND market_comparable_amount > 0 AND unit_sale_price > 0 AND normalized_value > 0 AND denominator > 0 " +
                    "AND (printed_unit_price IS NULL OR printed_unit_price >= 0) AND (physical_total_quantity IS NULL OR physical_total_quantity > 0)");
                // Pack prices have no physical quantity; physical bases always do and share the denominator.
                table.HasCheckConstraint("ck_price_observations_basis",
                    "(basis = 'Pack' AND denominator_unit = 'Pack' AND physical_total_quantity IS NULL AND quality_status = 'PackPrice') OR " +
                    "(basis <> 'Pack' AND denominator_unit <> 'Pack' AND physical_total_quantity = denominator AND quality_status = 'Normalized')");
                table.HasCheckConstraint("ck_price_observations_promotion", "promotion_kind IN ('Regular', 'GeneralPromotion', 'Personal')");
                table.HasCheckConstraint("ck_price_observations_attribution",
                    "attribution_status IN ('Documented', 'PersonalDiscountSeparated') AND " +
                    "(promotion_kind <> 'Personal' OR attribution_status = 'PersonalDiscountSeparated')");
                table.HasCheckConstraint("ck_price_observations_rule", "btrim(derivation_rule_version) <> ''");
            });
            observation.Property(row => row.Currency).HasMaxLength(3);
            observation.Property(row => row.SaleUnit).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.AttributionStatus).HasConversion<string>().HasMaxLength(32);
            observation.Property(row => row.PromotionKind).HasConversion<string>().HasMaxLength(24);
            observation.Property(row => row.Basis).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.DenominatorUnit).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.QualityStatus).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.FormatNetUnit).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.FormatDrainedUnit).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.FormatPerPieceUnit).HasConversion<string>().HasMaxLength(16);
            observation.Property(row => row.DerivationRuleVersion).HasMaxLength(64);
            foreach (var quantity in new[] { nameof(PriceObservation.SaleQuantity), nameof(PriceObservation.FormatNetQuantity),
                         nameof(PriceObservation.FormatDrainedQuantity), nameof(PriceObservation.FormatQuantityPerPiece) })
                observation.Property(quantity).HasPrecision(18, 6);
            observation.Property(row => row.PrintedUnitPrice).HasPrecision(18, 4);
            observation.Property(row => row.MarketComparableAmount).HasPrecision(18, 4);
            observation.Property(row => row.UnitSalePrice).HasPrecision(24, 10);
            observation.Property(row => row.NormalizedValue).HasPrecision(24, 10);
            observation.Property(row => row.Denominator).HasPrecision(24, 10);
            observation.Property(row => row.PhysicalTotalQuantity).HasPrecision(24, 10);
            observation.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_price_observations_product");
            observation.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_price_observations_format");
            observation.HasOne<Store>().WithMany().HasForeignKey(row => row.StoreId).OnDelete(DeleteBehavior.Restrict)
                .HasConstraintName("fk_price_observations_store");
            observation.HasIndex(row => new { row.ProductId, row.LocalDay }).HasFilter("is_active").HasDatabaseName("ix_price_observations_product_day");
            observation.HasIndex(row => new { row.StoreId, row.LocalDay }).HasFilter("is_active").HasDatabaseName("ix_price_observations_store_day");
            observation.HasIndex(row => new { row.FormatId, row.Basis }).HasFilter("is_active AND format_id IS NOT NULL")
                .HasDatabaseName("ix_price_observations_format_basis");
        });
    }
}
