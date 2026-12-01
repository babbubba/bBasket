using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

/// <summary>Global commercial catalog and taxonomy (no WorkspaceId anywhere in this schema).</summary>
internal static class CatalogProductModel
{
    private const string StatusCheck = "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')";

    public static void Configure(ModelBuilder model)
    {
        model.Entity<Brand>(brand =>
        {
            brand.ToTable("brands", Catalog, table => table.HasCheckConstraint("ck_brands_status", StatusCheck));
            brand.Property(row => row.Name).HasMaxLength(200);
            brand.Property(row => row.NormalizedName).HasMaxLength(200);
            brand.Property(row => row.Country).HasMaxLength(2);
            brand.Property(row => row.Aliases).HasDefaultValueSql("'{}'::text[]");
            brand.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            brand.HasIndex(row => row.NormalizedName);
        });

        model.Entity<MerchandiseCategory>(category =>
        {
            category.ToTable("merchandise_categories", Catalog, table =>
                table.HasCheckConstraint("ck_merchandise_categories_status", StatusCheck));
            category.Property(row => row.Name).HasMaxLength(200);
            category.Property(row => row.Slug).HasMaxLength(200);
            category.Property(row => row.NormalizedName).HasMaxLength(200);
            category.Property(row => row.Synonyms).HasDefaultValueSql("'{}'::text[]");
            category.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            category.HasOne<MerchandiseCategory>().WithMany().HasForeignKey(row => row.ParentId)
                .OnDelete(DeleteBehavior.Restrict);
            // Sibling names are unique after normalization; roots are siblings of each other (NULL parent).
            category.HasIndex(row => new { row.ParentId, row.NormalizedName }).IsUnique().HasFilter("parent_id IS NOT NULL");
            category.HasIndex(row => row.NormalizedName).IsUnique().HasFilter("parent_id IS NULL")
                .HasDatabaseName("ix_merchandise_categories_root_normalized_name");
            category.HasIndex(row => row.Slug).IsUnique();
        });

        model.Entity<MerchandiseProduct>(merchandise =>
        {
            merchandise.ToTable("merchandise_products", Catalog, table =>
            {
                table.HasCheckConstraint("ck_merchandise_products_status", StatusCheck);
                table.HasCheckConstraint("ck_merchandise_products_basis",
                    "preferred_comparison_basis IN ('Unknown', 'PerKg', 'PerLiter', 'PerPiece')");
            });
            merchandise.Property(row => row.CanonicalName).HasMaxLength(200);
            merchandise.Property(row => row.NormalizedName).HasMaxLength(200);
            merchandise.Property(row => row.Synonyms).HasDefaultValueSql("'{}'::text[]");
            merchandise.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            merchandise.Property(row => row.PreferredComparisonBasis).HasConversion<string>().HasMaxLength(16);
            merchandise.HasOne<MerchandiseCategory>().WithMany().HasForeignKey(row => row.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            merchandise.HasIndex(row => new { row.CategoryId, row.NormalizedName }).IsUnique();
        });

        model.Entity<CommercialProduct>(product =>
        {
            product.ToTable("commercial_products", Catalog, table =>
            {
                table.HasCheckConstraint("ck_commercial_products_status", StatusCheck);
                // A redirect exists only on a merged (Deprecated) product and never points at itself.
                table.HasCheckConstraint("ck_commercial_products_redirect",
                    "redirect_id IS NULL OR (status = 'Deprecated' AND redirect_id <> id)");
            });
            product.Ignore(row => row.IsVerified);
            product.Property(row => row.CanonicalName).HasMaxLength(240);
            product.Property(row => row.NormalizedName).HasMaxLength(240);
            product.Property(row => row.Variant).HasMaxLength(120);
            product.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            product.HasOne<MerchandiseProduct>().WithMany().HasForeignKey(row => row.MerchandiseProductId)
                .OnDelete(DeleteBehavior.Restrict);
            product.HasOne<Brand>().WithMany().HasForeignKey(row => row.BrandId).OnDelete(DeleteBehavior.Restrict);
            product.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.RedirectId)
                .OnDelete(DeleteBehavior.Restrict);
            product.HasIndex(row => row.NormalizedName);
            product.HasIndex(row => row.NormalizedName).HasMethod("gin").HasOperators("gin_trgm_ops")
                .HasDatabaseName("ix_commercial_products_normalized_name_trgm");
            product.HasIndex(row => row.RedirectId).HasFilter("redirect_id IS NOT NULL").HasDatabaseName("ix_commercial_products_redirect");
            product.HasIndex(row => row.BrandId);
            product.HasIndex(row => row.MerchandiseProductId);
        });

        model.Entity<ProductFormat>(format =>
        {
            format.ToTable("product_formats", Catalog, table =>
            {
                table.HasCheckConstraint("ck_product_formats_validity", "valid_to IS NULL OR valid_from < valid_to");
                table.HasCheckConstraint("ck_product_formats_version", "version > 0");
                table.HasCheckConstraint("ck_product_formats_net",
                    "(net_quantity IS NULL AND net_unit IS NULL) OR (net_quantity IS NOT NULL AND net_quantity > 0 AND net_unit IS NOT NULL)");
                table.HasCheckConstraint("ck_product_formats_drained",
                    "(drained_quantity IS NULL AND drained_unit IS NULL) OR (drained_quantity IS NOT NULL AND drained_quantity > 0 AND drained_unit IS NOT NULL)");
                table.HasCheckConstraint("ck_product_formats_pack",
                    "(pack_count IS NULL OR pack_count > 0) AND (quantity_per_piece IS NULL OR quantity_per_piece > 0)");
                table.HasCheckConstraint("ck_product_formats_status", StatusCheck);
            });
            format.Ignore(row => row.IsVerified);
            format.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            format.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            format.HasAlternateKey(row => new { row.ProductId, row.Id });
            format.HasIndex(row => new { row.ProductId, row.Version }).IsUnique();
            format.Property(row => row.NetQuantity).HasPrecision(18, 6);
            format.Property(row => row.DrainedQuantity).HasPrecision(18, 6);
            format.Property(row => row.QuantityPerPiece).HasPrecision(18, 6);
            format.Property(row => row.NetUnit).HasMaxLength(16);
            format.Property(row => row.DrainedUnit).HasMaxLength(16);
            format.Property(row => row.SaleUnit).HasMaxLength(16);
        });

        model.Entity<ProductIdentifier>(identifier =>
        {
            identifier.ToTable("product_identifiers", Catalog, table =>
            {
                table.HasCheckConstraint("ck_product_identifiers_status", StatusCheck);
                table.HasCheckConstraint("ck_product_identifiers_gtin", "gtin ~ '^[0-9]{14}$'");
                table.HasCheckConstraint("ck_product_identifiers_validity", "valid_to IS NULL OR valid_from < valid_to");
            });
            identifier.Property(row => row.Gtin).HasMaxLength(14);
            identifier.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            identifier.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            // A format referenced by an identifier must belong to the same product.
            identifier.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            identifier.HasIndex(row => row.Gtin);
            identifier.HasIndex(row => row.ProductId);
            // Unique active verified GTIN is an exclusion constraint on (gtin, validity) added by the migration.
        });

        model.Entity<RetailerProductCode>(code =>
        {
            code.ToTable("retailer_product_codes", Catalog, table =>
            {
                table.HasCheckConstraint("ck_retailer_product_codes_status", StatusCheck);
                table.HasCheckConstraint("ck_retailer_product_codes_code", "btrim(printed_code) <> ''");
                table.HasCheckConstraint("ck_retailer_product_codes_validity", "valid_to IS NULL OR valid_from < valid_to");
            });
            code.Property(row => row.PrintedCode).HasMaxLength(96);
            code.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            code.HasOne<RetailChain>().WithMany().HasForeignKey(row => row.ChainId).OnDelete(DeleteBehavior.Restrict);
            // The store must belong to the chain of the code.
            code.HasOne<Store>().WithMany().HasForeignKey(row => new { row.ChainId, row.StoreId })
                .HasPrincipalKey(row => new { row.ChainId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            code.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            code.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            code.HasIndex(row => new { row.ChainId, row.PrintedCode });
            code.HasIndex(row => row.ProductId);
            // No overlapping verified mapping per (chain, store, code) is an exclusion constraint (migration).
        });
    }
}
