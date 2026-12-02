using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

internal static class IdentityCatalogModel
{
    public static void Configure(ModelBuilder model)
    {
        model.Entity<Workspace>(workspace =>
        {
            workspace.ToTable("workspaces", Personal);
            workspace.Property(row => row.Name).HasMaxLength(120);
        });

        model.Entity<WorkspaceAccess>(access =>
        {
            access.ToTable("workspace_accesses", Personal);
            access.HasKey(row => new { row.WorkspaceId, row.UserId });
            access.HasOne<Workspace>().WithMany().HasForeignKey(row => row.WorkspaceId)
                .OnDelete(DeleteBehavior.Restrict);
            access.HasOne<BasketUser>().WithMany().HasForeignKey(row => row.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<AccountGrant>(grant =>
        {
            grant.ToTable("account_grants", Personal, table =>
                table.HasCheckConstraint("ck_account_grants_capability",
                    "capability IN ('CatalogCurator', 'AiConfigurationAdmin', 'ConfirmReceiptDiscrepancy')"));
            grant.HasKey(row => new { row.UserId, row.Capability });
            grant.Property(row => row.Capability).HasConversion<string>().HasMaxLength(32);
            grant.HasOne<BasketUser>().WithMany().HasForeignKey(row => row.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        model.Entity<RetailChain>(chain =>
        {
            chain.ToTable("retail_chains", Catalog, table =>
                table.HasCheckConstraint("ck_retail_chains_country", "country ~ '^[A-Z]{2}$'"));
            chain.Property(row => row.Country).HasMaxLength(2);
            chain.Property(row => row.CanonicalName).HasMaxLength(200);
            chain.HasIndex(row => new { row.Country, row.CanonicalName });
            chain.Property(row => row.Aliases).HasDefaultValueSql("'{}'::text[]");
        });

        model.Entity<RetailerLegalEntity>(legal =>
        {
            legal.ToTable("retailer_legal_entities", Catalog, table =>
            {
                table.HasCheckConstraint("ck_retailer_legal_entities_country", "country ~ '^[A-Z]{2}$'");
                table.HasCheckConstraint("ck_retailer_legal_entities_vat", "vat_number IS NULL OR vat_number ~ '^[A-Z0-9]{2,20}$'");
            });
            legal.Property(row => row.LegalName).HasMaxLength(240);
            legal.Property(row => row.Country).HasMaxLength(2);
            legal.Property(row => row.VatNumber).HasMaxLength(20);
            // VAT identifies the legal operator within a country; it is never a store key.
            legal.HasIndex(row => new { row.Country, row.VatNumber }).IsUnique().HasFilter("vat_number IS NOT NULL");
        });

        model.Entity<Store>(store =>
        {
            store.ToTable("stores", Catalog, table =>
            {
                table.HasCheckConstraint("ck_stores_verified_code",
                    "verified_store_code IS NULL OR (is_verified AND btrim(verified_store_code) <> '')");
                table.HasCheckConstraint("ck_stores_country", "country ~ '^[A-Z]{2}$'");
            });
            store.HasOne<RetailChain>().WithMany().HasForeignKey(row => row.ChainId)
                .OnDelete(DeleteBehavior.Restrict);
            store.HasOne<RetailerLegalEntity>().WithMany().HasForeignKey(row => row.LegalEntityId)
                .OnDelete(DeleteBehavior.Restrict);
            store.HasAlternateKey(row => new { row.ChainId, row.Id });
            store.Property(row => row.VerifiedStoreCode).HasMaxLength(96);
            store.Property(row => row.TimeZone).HasMaxLength(64);
            store.Property(row => row.Country).HasMaxLength(2);
            store.Property(row => row.NormalizedAddress).HasMaxLength(400);
            // Store codes are internal to a chain: the same code in another chain is a different store.
            store.HasIndex(row => new { row.ChainId, row.VerifiedStoreCode }).IsUnique()
                .HasFilter("verified_store_code IS NOT NULL");
            store.Property(row => row.AddressNormalizerVersion).HasMaxLength(32);
            store.HasIndex(row => new { row.ChainId, row.NormalizedAddress });
            // Fuzzy store candidates (suggestions only, never an automatic match) use pg_trgm similarity on the normalized address.
            store.HasIndex(row => row.NormalizedAddress).HasMethod("gin").HasOperators("gin_trgm_ops")
                .HasDatabaseName("ix_stores_address_trgm");
        });

        CatalogProductModel.Configure(model);
    }
}
