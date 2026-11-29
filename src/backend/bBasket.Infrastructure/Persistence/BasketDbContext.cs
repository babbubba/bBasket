using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Persistence;

public sealed class BasketDbContext(DbContextOptions<BasketDbContext> options)
    : IdentityDbContext<BasketUser, IdentityRole<Guid>, Guid>(options)
{
    public const string ConnectionStringName = "Basket";
    internal const string Personal = "personal";
    internal const string Catalog = "catalog";

    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceAccess> WorkspaceAccesses => Set<WorkspaceAccess>();
    public DbSet<AccountGrant> AccountGrants => Set<AccountGrant>();

    public DbSet<RetailChain> RetailChains => Set<RetailChain>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<CommercialProduct> CommercialProducts => Set<CommercialProduct>();
    public DbSet<ProductFormat> ProductFormats => Set<ProductFormat>();

    public DbSet<Receipt> Receipts => Set<Receipt>();
    public DbSet<ReceiptDraft> ReceiptDrafts => Set<ReceiptDraft>();
    public DbSet<ReceiptRevision> ReceiptRevisions => Set<ReceiptRevision>();
    public DbSet<ReceiptLineIdentity> ReceiptLineIdentities => Set<ReceiptLineIdentity>();
    public DbSet<ReceiptLineVersion> ReceiptLineVersions => Set<ReceiptLineVersion>();
    public DbSet<ReceiptLineLineage> ReceiptLineage => Set<ReceiptLineLineage>();
    public DbSet<RawPrintedFragment> RawPrintedFragments => Set<RawPrintedFragment>();
    public DbSet<ReceiptEconomicComponent> EconomicComponents => Set<ReceiptEconomicComponent>();
    public DbSet<EconomicEvidence> EconomicEvidence => Set<EconomicEvidence>();
    public DbSet<ReceiptPayment> ReceiptPayments => Set<ReceiptPayment>();

    public DbSet<ContributionAuthorization> ContributionAuthorizations => Set<ContributionAuthorization>();
    public DbSet<PriceObservationSource> PriceObservationSources => Set<PriceObservationSource>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        base.OnModelCreating(model);
        model.Entity<BasketUser>().ToTable("asp_net_users", Personal);
        model.Entity<IdentityRole<Guid>>().ToTable("asp_net_roles", Personal);
        model.Entity<IdentityUserRole<Guid>>().ToTable("asp_net_user_roles", Personal);
        model.Entity<IdentityUserClaim<Guid>>().ToTable("asp_net_user_claims", Personal);
        model.Entity<IdentityUserLogin<Guid>>().ToTable("asp_net_user_logins", Personal);
        model.Entity<IdentityUserToken<Guid>>().ToTable("asp_net_user_tokens", Personal);
        model.Entity<IdentityRoleClaim<Guid>>().ToTable("asp_net_role_claims", Personal);
        model.HasPostgresExtension("pg_trgm");
        model.HasPostgresExtension("btree_gist");
        IdentityCatalogModel.Configure(model);
        ReceiptModel.Configure(model);
        LedgerModel.Configure(model);
        ContributionModel.Configure(model);

        foreach (var property in model.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
        {
            property.SetColumnName(ToSnakeCase(property.Name));
        }
    }

    private static string ToSnakeCase(string name)
        => Regex.Replace(name, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant();
}
