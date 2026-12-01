using Microsoft.EntityFrameworkCore;
using static bBasket.Infrastructure.Persistence.BasketDbContext;

namespace bBasket.Infrastructure.Persistence;

/// <summary>Receipt alias mappings: global (catalog schema) and private overrides (personal schema, per workspace).</summary>
internal static class AliasModel
{
    private const string StatusCheck = "status IN ('Proposed', 'Verified', 'Conflicting', 'Rejected', 'Deprecated')";

    public static void Configure(ModelBuilder model)
    {
        model.Entity<GlobalReceiptAlias>(alias =>
        {
            alias.ToTable("global_receipt_aliases", Catalog, table =>
            {
                table.HasCheckConstraint("ck_global_receipt_aliases_status", StatusCheck);
                table.HasCheckConstraint("ck_global_receipt_aliases_validity", "valid_to IS NULL OR valid_from < valid_to");
                table.HasCheckConstraint("ck_global_receipt_aliases_text", "btrim(normalized_text) <> ''");
                table.HasCheckConstraint("ck_global_receipt_aliases_code", "printed_code IS NULL OR btrim(printed_code) <> ''");
            });
            alias.Property(row => row.PrintedCode).HasMaxLength(96);
            alias.Property(row => row.RawExample).HasMaxLength(160);
            alias.Property(row => row.NormalizedText).HasMaxLength(400);
            alias.Property(row => row.NormalizerVersion).HasMaxLength(32);
            alias.Property(row => row.Status).HasConversion<string>().HasMaxLength(16);
            alias.Property(row => row.Version).IsConcurrencyToken();
            alias.HasOne<RetailChain>().WithMany().HasForeignKey(row => row.ChainId).OnDelete(DeleteBehavior.Restrict);
            // The store must belong to the chain of the alias.
            alias.HasOne<Store>().WithMany().HasForeignKey(row => new { row.ChainId, row.StoreId })
                .HasPrincipalKey(row => new { row.ChainId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            alias.HasOne<CommercialProduct>().WithMany().HasForeignKey(row => row.ProductId).OnDelete(DeleteBehavior.Restrict);
            // A format must belong to the product of the alias.
            alias.HasOne<ProductFormat>().WithMany().HasForeignKey(row => new { row.ProductId, row.FormatId })
                .HasPrincipalKey(row => new { row.ProductId, row.Id }).OnDelete(DeleteBehavior.Restrict);
            alias.HasIndex(row => new { row.ChainId, row.StoreId, row.NormalizedText })
                .HasDatabaseName("ix_global_receipt_aliases_scope_text");
            alias.HasIndex(row => new { row.ChainId, row.PrintedCode, row.ValidFrom, row.ValidTo })
                .HasDatabaseName("ix_global_receipt_aliases_code");
            alias.HasIndex(row => row.ProductId);
            alias.HasIndex(row => row.NormalizedText).HasMethod("gin").HasOperators("gin_trgm_ops")
                .HasDatabaseName("ix_global_receipt_aliases_text_trgm");
            // Verified collisions (same scope/text/validity, different target) are an exclusion constraint (migration).
        });

        model.Entity<PrivateAliasOverride>(row =>
        {
            row.ToTable("private_alias_overrides", Personal, table =>
            {
                table.HasCheckConstraint("ck_private_alias_overrides_status", "status IN ('Active', 'Retired')");
                table.HasCheckConstraint("ck_private_alias_overrides_validity", "valid_to IS NULL OR valid_from < valid_to");
                table.HasCheckConstraint("ck_private_alias_overrides_text", "btrim(normalized_text) <> ''");
                table.HasCheckConstraint("ck_private_alias_overrides_target",
                    "(product_id IS NOT NULL OR proposal_id IS NOT NULL) AND (format_id IS NULL OR product_id IS NOT NULL)");
            });
            row.Property(item => item.PrintedCode).HasMaxLength(96);
            row.Property(item => item.NormalizedText).HasMaxLength(400);
            row.Property(item => item.NormalizerVersion).HasMaxLength(32);
            row.Property(item => item.Status).HasConversion<string>().HasMaxLength(16);
            row.HasOne<Workspace>().WithMany().HasForeignKey(item => item.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<RetailChain>().WithMany().HasForeignKey(item => item.ChainId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<Store>().WithMany().HasForeignKey(item => new { item.ChainId, item.StoreId })
                .HasPrincipalKey(store => new { store.ChainId, store.Id }).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<CommercialProduct>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
            row.HasOne<ProductFormat>().WithMany().HasForeignKey(item => new { item.ProductId, item.FormatId })
                .HasPrincipalKey(format => new { format.ProductId, format.Id }).OnDelete(DeleteBehavior.Restrict);
            // TODO(T24): add the foreign key (workspace_id, proposal_id) to CatalogProposal when that table exists.
            row.HasIndex(item => new { item.WorkspaceId, item.ChainId, item.StoreId, item.NormalizedText })
                .HasDatabaseName("ix_private_alias_overrides_scope_text");
            row.HasIndex(item => new { item.WorkspaceId, item.ChainId, item.PrintedCode })
                .HasDatabaseName("ix_private_alias_overrides_code");
            // One active override per workspace/scope/text/validity is an exclusion constraint (migration).
        });
    }
}
