using System.Linq.Expressions;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Diagnostics;
using bBasket.Infrastructure.Extraction;
using bBasket.Infrastructure.Imaging;
using bBasket.Infrastructure.NutritionExtraction;
using bBasket.Infrastructure.Processing;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace bBasket.Infrastructure.Persistence;

public sealed class BasketDbContext(DbContextOptions<BasketDbContext> options, WorkspaceScope? workspaceScope = null)
    : IdentityDbContext<BasketUser, IdentityRole<Guid>, Guid>(options)
{
    public const string ConnectionStringName = "Basket";
    internal const string Personal = "personal";
    internal const string Catalog = "catalog";
    private Guid? CurrentWorkspaceId => workspaceScope?.WorkspaceId;
    private Guid? reviewWorkspaceId;

    /// <summary>
    /// Lets a curator decision write the private rows of the proposing workspace (bundle, proposals, sources) in the
    /// same transaction as the global records. Only that one workspace is writable, only until the scope is disposed;
    /// reads of other workspaces still need an explicit IgnoreQueryFilters and a sanitized projection.
    /// </summary>
    public IDisposable AllowWritesToWorkspace(Guid workspaceId)
    {
        if (workspaceId == Guid.Empty || reviewWorkspaceId.HasValue)
            throw new InvalidOperationException("A review write scope is already open.");
        reviewWorkspaceId = workspaceId;
        return new ReviewWriteScope(this);
    }

    private sealed class ReviewWriteScope(BasketDbContext context) : IDisposable
    {
        public void Dispose() => context.reviewWorkspaceId = null;
    }

    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceAccess> WorkspaceAccesses => Set<WorkspaceAccess>();
    public DbSet<AccountGrant> AccountGrants => Set<AccountGrant>();

    public DbSet<RetailChain> RetailChains => Set<RetailChain>();
    public DbSet<RetailerLegalEntity> RetailerLegalEntities => Set<RetailerLegalEntity>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<CommercialProduct> CommercialProducts => Set<CommercialProduct>();
    public DbSet<ProductFormat> ProductFormats => Set<ProductFormat>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<MerchandiseCategory> MerchandiseCategories => Set<MerchandiseCategory>();
    public DbSet<MerchandiseProduct> MerchandiseProducts => Set<MerchandiseProduct>();
    public DbSet<ProductIdentifier> ProductIdentifiers => Set<ProductIdentifier>();
    public DbSet<RetailerProductCode> RetailerProductCodes => Set<RetailerProductCode>();
    public DbSet<GlobalReceiptAlias> GlobalReceiptAliases => Set<GlobalReceiptAlias>();
    public DbSet<PrivateAliasOverride> PrivateAliasOverrides => Set<PrivateAliasOverride>();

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
    public DbSet<ReceiptOperation> ReceiptOperations => Set<ReceiptOperation>();
    public DbSet<ReceiptDuplicateAudit> ReceiptDuplicateAudits => Set<ReceiptDuplicateAudit>();
    public DbSet<ReceiptAmountAttestationAudit> ReceiptAmountAttestationAudits => Set<ReceiptAmountAttestationAudit>();
    public DbSet<ReceiptLifecycleAudit> ReceiptLifecycleAudits => Set<ReceiptLifecycleAudit>();
    public DbSet<ProcessingJob> ProcessingJobs => Set<ProcessingJob>();
    public DbSet<ReceiptExtractionSegment> ReceiptExtractionSegments => Set<ReceiptExtractionSegment>();
    public DbSet<ReceiptDraftExtraction> ReceiptDraftExtractions => Set<ReceiptDraftExtraction>();

    public DbSet<ContributionAuthorization> ContributionAuthorizations => Set<ContributionAuthorization>();
    public DbSet<PriceObservationSource> PriceObservationSources => Set<PriceObservationSource>();
    public DbSet<PriceObservation> PriceObservations => Set<PriceObservation>();
    public DbSet<CatalogProposalBundle> CatalogProposalBundles => Set<CatalogProposalBundle>();
    public DbSet<CatalogProposal> CatalogProposals => Set<CatalogProposal>();
    public DbSet<CatalogContributionSource> CatalogContributionSources => Set<CatalogContributionSource>();
    public DbSet<CatalogRecordMeta> CatalogRecordMetas => Set<CatalogRecordMeta>();
    public DbSet<CatalogReviewItem> CatalogReviewItems => Set<CatalogReviewItem>();
    public DbSet<CatalogAuditEvent> CatalogAuditEvents => Set<CatalogAuditEvent>();
    public DbSet<CatalogOperation> CatalogOperations => Set<CatalogOperation>();
    public DbSet<CatalogLinkEvent> CatalogLinkEvents => Set<CatalogLinkEvent>();
    public DbSet<ReceiptUpload> ReceiptUploads => Set<ReceiptUpload>();
    public DbSet<ReceiptUploadPage> ReceiptUploadPages => Set<ReceiptUploadPage>();
    public DbSet<ReceiptImage> ReceiptImages => Set<ReceiptImage>();
    public DbSet<NutritionProfile> NutritionProfiles => Set<NutritionProfile>();
    public DbSet<NutritionBasis> NutritionBases => Set<NutritionBasis>();
    public DbSet<NutritionValue> NutritionValues => Set<NutritionValue>();
    public DbSet<NutritionCapture> NutritionCaptures => Set<NutritionCapture>();
    public DbSet<NutritionImage> NutritionImages => Set<NutritionImage>();
    public DbSet<NutritionJob> NutritionJobs => Set<NutritionJob>();
    public DbSet<ExtractionDiagnosticArtifact> ExtractionDiagnosticArtifacts => Set<ExtractionDiagnosticArtifact>();
    public DbSet<ExtractionDiagnosticAccess> ExtractionDiagnosticAccesses => Set<ExtractionDiagnosticAccess>();
    public DbSet<ReceiptPageGeometryRecord> ReceiptPageGeometries => Set<ReceiptPageGeometryRecord>();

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
        ReceiptIntakeModel.Configure(model);
        ReceiptPublicationModel.Configure(model);
        LedgerModel.Configure(model);
        ContributionModel.Configure(model);
        PriceObservationModel.Configure(model);
        AliasModel.Configure(model);
        ProposalModel.Configure(model);
        model.ConfigureAiModels();
        StorageModel.Configure(model);
        NutritionModel.Configure(model);
        NutritionJobModel.Configure(model);
        ProcessingModel.Configure(model);
        ReceiptExtractionModel.Configure(model);
        ExtractionDiagnosticsModel.Configure(model);
        ImagingModel.Configure(model);

        // Bind the filter to each DbContext instance so the cached EF model never captures a workspace.
        Expression<Func<IWorkspaceOwned, bool>> scope = row =>
            EF.Property<Guid>(row, nameof(IWorkspaceOwned.WorkspaceId)) == CurrentWorkspaceId;
        foreach (var entity in model.Model.GetEntityTypes().Where(entity =>
                     typeof(IWorkspaceOwned).IsAssignableFrom(entity.ClrType)))
        {
            var row = Expression.Parameter(entity.ClrType, "row");
            var condition = ReplacingExpressionVisitor.Replace(scope.Parameters[0], row, scope.Body);
            entity.SetQueryFilter(Expression.Lambda(condition, row));
            entity.FindProperty(nameof(IWorkspaceOwned.WorkspaceId))!.IsConcurrencyToken = true;
        }

        foreach (var property in model.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties()))
        {
            property.SetColumnName(ToSnakeCase(property.Name));
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateWorkspaceWrites();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ValidateWorkspaceWrites();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ValidateWorkspaceWrites()
    {
        // Every published revision gets its printed merchant key when it is inserted, whatever the publication path.
        foreach (var revision in ChangeTracker.Entries<ReceiptRevision>())
            if (revision.State == EntityState.Added && revision.Entity.PrintedMerchantKeyVersion is null)
                revision.Entity.StampPrintedMerchantKey();
        // The store search column follows every write of a store, whatever the path (curator, approval, backfill).
        foreach (var store in ChangeTracker.Entries<Store>())
            if (store.State is EntityState.Added or EntityState.Modified)
                store.Entity.RefreshSearchText();

        foreach (var row in ChangeTracker.Entries<IWorkspaceOwned>())
        {
            if (row.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (!IsWritable(row.Entity.WorkspaceId) ||
                (row.State != EntityState.Added &&
                 !IsWritable(row.OriginalValues.GetValue<Guid>(nameof(IWorkspaceOwned.WorkspaceId)))))
            {
                throw new InvalidOperationException("Workspace-owned writes require the matching persistence scope.");
            }
        }
    }

    private bool IsWritable(Guid workspaceId) => workspaceId == CurrentWorkspaceId || workspaceId == reviewWorkspaceId;

    private static string ToSnakeCase(string name)
        => Regex.Replace(name, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant();
}
