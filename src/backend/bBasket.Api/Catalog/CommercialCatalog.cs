using bBasket.Api.Security;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Global commercial catalog: brands, taxonomy, products, immutable formats, GTIN identifiers and retailer codes.
/// Ordinary reads return Verified records only; a curator may include Proposed ones. Writes are curator-only until
/// the proposal flow (T24), run in one transaction and validate cross-row invariants under a lock.
/// </summary>
internal sealed class CommercialCatalog(BasketDbContext db, CatalogWriter writer, RequestActor actor)
{
    private const string CategoryTreeLock = "catalog.merchandise-category-tree";
    private const int MaxCategoryDepth = 8;

    // ---- Brands ----------------------------------------------------------------------------------------------

    public async Task<BrandView[]> ListBrandsAsync(string? query, bool includeProposed, int? limit, CancellationToken ct)
    {
        var rows = db.Brands.AsNoTracking().Where(Visible<Brand>(includeProposed));
        if (RetailerText.Key(query, 200) is { } key)
        {
            var pattern = RetailerText.LikePattern(key);
            rows = rows.Where(row => EF.Functions.ILike(row.NormalizedName, pattern, "\\") || row.Aliases.Contains(key));
        }
        return await rows.OrderBy(row => row.Name).ThenBy(row => row.Id).Take(Limit(limit)).Select(row =>
            new BrandView(row.Id, row.Name, row.Country, row.Aliases, row.Status.ToString())).ToArrayAsync(ct);
    }

    public async Task<BrandView> CreateBrandAsync(BrandInput input, CancellationToken ct)
    {
        var name = RetailerText.Required(input.Name, 200);
        var brand = new Brand
        {
            Id = Guid.NewGuid(), Name = name, NormalizedName = RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            Country = input.Country is null ? null : RetailerText.Country(input.Country),
            Aliases = CatalogText.Keys(input.Aliases), Status = CatalogText.CreateStatus(input.Status)
        };
        await writer.WriteAsync(() => db.Brands.Add(brand), ct);
        return new BrandView(brand.Id, brand.Name, brand.Country, brand.Aliases, brand.Status.ToString());
    }

    // ---- Taxonomy --------------------------------------------------------------------------------------------

    public async Task<CategoryNodeView[]> CategoryTreeAsync(bool includeProposed, CancellationToken ct)
    {
        var rows = await db.MerchandiseCategories.AsNoTracking().Where(Visible<MerchandiseCategory>(includeProposed))
            .OrderBy(row => row.Name).ThenBy(row => row.Id).ToArrayAsync(ct);
        var byParent = rows.Where(row => row.ParentId.HasValue).ToLookup(row => row.ParentId!.Value);
        CategoryNodeView Node(MerchandiseCategory row, int depth) => new(row.Id, row.ParentId, row.Name, row.Slug, row.Synonyms,
            row.Status.ToString(), depth >= 32 ? [] : byParent[row.Id].Select(child => Node(child, depth + 1)).ToArray());
        return rows.Where(row => row.ParentId is null).Select(row => Node(row, 0)).ToArray();
    }

    public async Task<CategoryNodeView> CreateCategoryAsync(CategoryInput input, CancellationToken ct)
    {
        var name = RetailerText.Required(input.Name, 200);
        var category = new MerchandiseCategory
        {
            Id = Guid.NewGuid(), ParentId = input.ParentId, Name = name,
            NormalizedName = RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            Slug = input.Slug is null ? CatalogText.Slug(name) : CatalogText.Slug(input.Slug),
            Synonyms = CatalogText.Keys(input.Synonyms), Status = CatalogText.CreateStatus(input.Status)
        };
        await writer.WriteAsync(async () =>
        {
            await writer.LockAsync(CategoryTreeLock, ct);
            if (input.ParentId is { } parentId)
            {
                var parent = await db.MerchandiseCategories.AsNoTracking().Where(row => row.Id == parentId)
                    .Select(row => new { row.Status }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_category");
                if (category.Status == CatalogStatus.Verified && parent.Status != CatalogStatus.Verified)
                    throw new CatalogApiException(422, "reference_not_verified");
                if (await DepthAsync(parentId, ct) >= MaxCategoryDepth) throw new CatalogApiException(422, "category_too_deep");
            }
            db.MerchandiseCategories.Add(category);
        }, ct);
        return new CategoryNodeView(category.Id, category.ParentId, category.Name, category.Slug, category.Synonyms,
            category.Status.ToString(), []);
    }

    /// <summary>Re-parents a category. The tree stays acyclic: validated against the live ancestors under a lock.</summary>
    public async Task<CategoryNodeView> MoveCategoryAsync(Guid id, CategoryMoveInput input, CancellationToken ct)
    {
        MerchandiseCategory? moved = null;
        await writer.WriteAsync(async () =>
        {
            await writer.LockAsync(CategoryTreeLock, ct);
            moved = await db.MerchandiseCategories.SingleOrDefaultAsync(row => row.Id == id, ct)
                ?? throw new CatalogApiException(404, "not_found");
            if (input.ParentId is { } parentId)
            {
                if (parentId == id) throw new CatalogApiException(422, "category_cycle");
                if (!await db.MerchandiseCategories.AnyAsync(row => row.Id == parentId, ct))
                    throw new CatalogApiException(422, "unknown_category");
                // Walk up from the new parent: reaching the moved node would close a loop.
                Guid? cursor = parentId;
                for (var step = 0; cursor is not null; step++)
                {
                    if (step > 1000 || cursor == id) throw new CatalogApiException(422, "category_cycle");
                    var current = cursor.Value;
                    cursor = await db.MerchandiseCategories.AsNoTracking().Where(row => row.Id == current)
                        .Select(row => row.ParentId).SingleAsync(ct);
                }
            }
            moved.ParentId = input.ParentId;
        }, ct);
        return new CategoryNodeView(moved!.Id, moved.ParentId, moved.Name, moved.Slug, moved.Synonyms, moved.Status.ToString(), []);
    }

    public async Task<MerchandiseProductView[]> ListMerchandiseProductsAsync(string? query, Guid? categoryId,
        bool includeProposed, int? limit, CancellationToken ct)
    {
        var rows = db.MerchandiseProducts.AsNoTracking().Where(Visible<MerchandiseProduct>(includeProposed));
        if (categoryId is { } category) rows = rows.Where(row => row.CategoryId == category);
        if (RetailerText.Key(query, 200) is { } key)
        {
            var pattern = RetailerText.LikePattern(key);
            rows = rows.Where(row => EF.Functions.ILike(row.NormalizedName, pattern, "\\") || row.Synonyms.Contains(key));
        }
        return await rows.OrderBy(row => row.CanonicalName).ThenBy(row => row.Id).Take(Limit(limit)).Select(row =>
            new MerchandiseProductView(row.Id, row.CategoryId, row.CanonicalName, row.Synonyms,
                row.PreferredComparisonBasis.ToString(), row.Status.ToString())).ToArrayAsync(ct);
    }

    public async Task<MerchandiseProductView> CreateMerchandiseProductAsync(MerchandiseProductInput input, CancellationToken ct)
    {
        var name = RetailerText.Required(input.CanonicalName, 200);
        var basis = input.PreferredComparisonBasis is null ? ComparisonBasis.Unknown
            : Enum.TryParse<ComparisonBasis>(input.PreferredComparisonBasis, false, out var parsed) && Enum.IsDefined(parsed)
                ? parsed : throw new CatalogApiException(422, "invalid_comparison_basis");
        var product = new MerchandiseProduct
        {
            Id = Guid.NewGuid(), CategoryId = input.CategoryId, CanonicalName = name,
            NormalizedName = RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            Synonyms = CatalogText.Keys(input.Synonyms), PreferredComparisonBasis = basis,
            Status = CatalogText.CreateStatus(input.Status)
        };
        await writer.WriteAsync(async () =>
        {
            var category = await db.MerchandiseCategories.AsNoTracking().Where(row => row.Id == input.CategoryId)
                .Select(row => new { row.Status }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_category");
            if (product.Status == CatalogStatus.Verified && category.Status != CatalogStatus.Verified)
                throw new CatalogApiException(422, "reference_not_verified");
            db.MerchandiseProducts.Add(product);
        }, ct);
        return ToView(product);
    }

    // ---- Commercial products ---------------------------------------------------------------------------------

    public async Task<CommercialProductView[]> SearchProductsAsync(string? query, Guid? brandId, Guid? merchandiseProductId,
        string? gtin, bool includeProposed, int? limit, CancellationToken ct)
    {
        var rows = db.CommercialProducts.AsNoTracking().Where(Visible<CommercialProduct>(includeProposed));
        if (brandId is { } brand) rows = rows.Where(row => row.BrandId == brand);
        if (merchandiseProductId is { } merchandise) rows = rows.Where(row => row.MerchandiseProductId == merchandise);
        if (gtin is not null)
        {
            var normalized = CatalogText.Gtin(gtin);
            var identifiers = db.ProductIdentifiers.Where(Visible<ProductIdentifier>(includeProposed));
            rows = rows.Where(row => identifiers.Any(identifier => identifier.ProductId == row.Id && identifier.Gtin == normalized));
        }
        if (RetailerText.Key(query, 240) is { } key)
        {
            var pattern = RetailerText.LikePattern(key);
            rows = rows.Where(row => EF.Functions.ILike(row.NormalizedName, pattern, "\\"));
        }
        return await rows.OrderBy(row => row.CanonicalName).ThenBy(row => row.Id).Take(Limit(limit)).Select(row =>
            new CommercialProductView(row.Id, row.CanonicalName, row.MerchandiseProductId, row.BrandId, row.Variant,
                row.Status.ToString())).ToArrayAsync(ct);
    }

    public async Task<CommercialProductDetailView?> GetProductAsync(Guid id, bool includeProposed, CancellationToken ct)
    {
        // A merged product answers with its survivor (the terminal record of the redirect chain).
        var requested = id;
        id = (await CatalogRedirects.LoadAsync(db, ct)).Terminal(id);
        var product = await db.CommercialProducts.AsNoTracking().Where(Visible<CommercialProduct>(includeProposed))
            .Where(row => row.Id == id).SingleOrDefaultAsync(ct);
        if (product is null) return null;
        var formats = await db.ProductFormats.AsNoTracking().Where(Visible<ProductFormat>(includeProposed))
            .Where(row => row.ProductId == id).OrderBy(row => row.Version).ToArrayAsync(ct);
        var identifiers = await db.ProductIdentifiers.AsNoTracking().Where(Visible<ProductIdentifier>(includeProposed))
            .Where(row => row.ProductId == id).OrderBy(row => row.Gtin).ThenBy(row => row.Id).ToArrayAsync(ct);
        return new CommercialProductDetailView(product.Id, product.CanonicalName, product.MerchandiseProductId, product.BrandId,
            product.Variant, product.Status.ToString(), formats.Select(ToView).ToArray(), identifiers.Select(ToView).ToArray(),
            requested == id ? null : requested, await CatalogRecordSql.VersionAsync(db, ProposalTargetType.CommercialProduct, id, ct));
    }

    public async Task<CommercialProductView> CreateProductAsync(CommercialProductInput input, CancellationToken ct)
    {
        var name = RetailerText.Required(input.CanonicalName, 240);
        var product = new CommercialProduct
        {
            Id = Guid.NewGuid(), CanonicalName = name,
            NormalizedName = RetailerText.Key(name, 240) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            MerchandiseProductId = input.MerchandiseProductId, BrandId = input.BrandId,
            Variant = RetailerText.Optional(input.Variant, 120), Status = CatalogText.CreateStatus(input.Status)
        };
        await writer.WriteAsync(async () =>
        {
            if (input.BrandId is { } brandId)
            {
                var brand = await db.Brands.AsNoTracking().Where(row => row.Id == brandId).Select(row => new { row.Status })
                    .SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_brand");
                RequireVerifiedWhenVerified(product.Status, brand.Status);
            }
            if (input.MerchandiseProductId is { } merchandiseId)
            {
                var merchandise = await db.MerchandiseProducts.AsNoTracking().Where(row => row.Id == merchandiseId)
                    .Select(row => new { row.Status }).SingleOrDefaultAsync(ct)
                    ?? throw new CatalogApiException(422, "unknown_merchandise_product");
                RequireVerifiedWhenVerified(product.Status, merchandise.Status);
            }
            db.CommercialProducts.Add(product);
        }, ct);
        return new CommercialProductView(product.Id, product.CanonicalName, product.MerchandiseProductId, product.BrandId,
            product.Variant, product.Status.ToString());
    }

    /// <summary>
    /// Adds a new immutable format version. A pack change supersedes the previous format, which is only closed
    /// (ValidTo); its quantities are never rewritten (a database trigger enforces this).
    /// </summary>
    public async Task<ProductFormatView> CreateFormatAsync(Guid productId, ProductFormatInput input, CancellationToken ct)
    {
        var net = CatalogText.Quantity(input.NetQuantity);
        var drained = CatalogText.Quantity(input.DrainedQuantity);
        var perPiece = CatalogText.Quantity(input.QuantityPerPiece);
        var netUnit = CatalogText.Unit(input.NetUnit, net is not null);
        var drainedUnit = CatalogText.Unit(input.DrainedUnit, drained is not null);
        if (net is null && netUnit != "" || drained is null && drainedUnit != "") throw new CatalogApiException(422, "invalid_unit");
        if (input.PackCount is <= 0 or > 10_000) throw new CatalogApiException(422, "invalid_quantity");
        var format = new ProductFormat
        {
            Id = Guid.NewGuid(), ProductId = productId, NetQuantity = net, NetUnit = net is null ? null : netUnit,
            DrainedQuantity = drained, DrainedUnit = drained is null ? null : drainedUnit, PackCount = input.PackCount,
            QuantityPerPiece = perPiece, SaleUnit = CatalogText.Unit(input.SaleUnit, true),
            ValidFrom = input.ValidFrom ?? DateOnly.FromDateTime(DateTime.UtcNow), Status = CatalogText.CreateStatus(input.Status)
        };
        await writer.WriteAsync(async () =>
        {
            // The product row lock serializes version numbering and the closing of a superseded format.
            var productStatus = await db.Database.SqlQuery<string>($"""
                SELECT status AS "Value" FROM catalog.commercial_products WHERE id = {productId} FOR UPDATE
                """).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(404, "not_found");
            RequireVerifiedWhenVerified(format.Status, Enum.Parse<CatalogStatus>(productStatus));
            format.Version = (await db.ProductFormats.Where(row => row.ProductId == productId)
                .MaxAsync(row => (int?)row.Version, ct) ?? 0) + 1;
            if (input.SupersedesFormatId is { } supersedes)
            {
                var previous = await db.ProductFormats.SingleOrDefaultAsync(row => row.Id == supersedes && row.ProductId == productId, ct)
                    ?? throw new CatalogApiException(422, "format_product_mismatch");
                if (previous.ValidTo is not null || previous.ValidFrom >= format.ValidFrom)
                    throw new CatalogApiException(422, "format_not_supersedable");
                previous.ValidTo = format.ValidFrom;
            }
            db.ProductFormats.Add(format);
            if (input.SupersedesFormatId is { } superseded && format.Status == CatalogStatus.Verified)
                await FormatSupersession.ApplyAsync(db, productId, superseded, format.ValidFrom, null, writer.SaveAsync, ct);
        }, ct);
        return ToView(format);
    }

    public async Task<ProductIdentifierView> CreateIdentifierAsync(Guid productId, ProductIdentifierInput input, CancellationToken ct)
    {
        var from = input.ValidFrom ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (input.ValidTo is { } to && to <= from) throw new CatalogApiException(422, "invalid_validity");
        var identifier = new ProductIdentifier
        {
            Id = Guid.NewGuid(), ProductId = productId, FormatId = input.FormatId, Gtin = CatalogText.Gtin(input.Gtin),
            Status = CatalogText.CreateStatus(input.Status), ValidFrom = from, ValidTo = input.ValidTo
        };
        await writer.WriteAsync(async () =>
        {
            await RequireProductAsync(productId, identifier.Status, input.FormatId, ct);
            db.ProductIdentifiers.Add(identifier);
        }, ct);
        return ToView(identifier);
    }

    public async Task<ProductIdentifierView[]> FindIdentifiersAsync(string? gtin, bool includeProposed, CancellationToken ct)
    {
        if (gtin is null) throw new CatalogApiException(422, "invalid_gtin");
        var normalized = CatalogText.Gtin(gtin);
        var rows = await db.ProductIdentifiers.AsNoTracking().Where(Visible<ProductIdentifier>(includeProposed))
            .Where(row => row.Gtin == normalized).OrderBy(row => row.ValidFrom).ThenBy(row => row.Id).Take(20).ToArrayAsync(ct);
        var redirects = await CatalogRedirects.LoadAsync(db, ct);
        return rows.Select(row => new ProductIdentifierView(row.Id, redirects.Terminal(row.ProductId),
            redirects.MapFormat(row.ProductId, row.FormatId), row.Gtin, row.Status.ToString(), row.ValidFrom, row.ValidTo)).ToArray();
    }

    // ---- Retailer product codes ------------------------------------------------------------------------------

    /// <summary>With a store, returns that store's codes plus the chain-wide ones; without, every code of the chain.</summary>
    public async Task<RetailerProductCodeView[]> ListRetailerCodesAsync(Guid? chainId, Guid? storeId, string? code,
        bool includeProposed, int? limit, CancellationToken ct)
    {
        if (chainId is null) throw new CatalogApiException(422, "chain_required");
        var rows = db.RetailerProductCodes.AsNoTracking().Where(Visible<RetailerProductCode>(includeProposed))
            .Where(row => row.ChainId == chainId);
        if (storeId is { } store) rows = rows.Where(row => row.StoreId == null || row.StoreId == store);
        if (code is not null)
        {
            var printed = PrintedCode(code);
            rows = rows.Where(row => row.PrintedCode == printed);
        }
        var found = await rows.OrderBy(row => row.PrintedCode).ThenBy(row => row.ValidFrom).ThenBy(row => row.Id).Take(Limit(limit)).ToArrayAsync(ct);
        var redirects = await CatalogRedirects.LoadAsync(db, ct);
        return found.Select(row => new RetailerProductCodeView(row.Id, row.ChainId, row.StoreId, row.PrintedCode,
            redirects.Terminal(row.ProductId), redirects.MapFormat(row.ProductId, row.FormatId), row.Status.ToString(), row.ValidFrom,
            row.ValidTo)).ToArray();
    }

    public async Task<RetailerProductCodeView> CreateRetailerCodeAsync(RetailerProductCodeInput input, CancellationToken ct)
    {
        var from = input.ValidFrom ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (input.ValidTo is { } to && to <= from) throw new CatalogApiException(422, "invalid_validity");
        var row = new RetailerProductCode
        {
            Id = Guid.NewGuid(), ChainId = input.ChainId, StoreId = input.StoreId, PrintedCode = PrintedCode(input.PrintedCode),
            ProductId = input.ProductId, FormatId = input.FormatId, Status = CatalogText.CreateStatus(input.Status),
            ValidFrom = from, ValidTo = input.ValidTo
        };
        await writer.WriteAsync(async () =>
        {
            if (!await db.RetailChains.AnyAsync(chain => chain.Id == input.ChainId && chain.Status == CatalogStatus.Verified, ct))
                throw new CatalogApiException(422, "unknown_retail_chain");
            if (input.StoreId is { } storeId && !await db.VerifiedStores().AnyAsync(store => store.Id == storeId && store.ChainId == input.ChainId, ct))
                throw new CatalogApiException(422, "store_chain_mismatch");
            await RequireProductAsync(input.ProductId, row.Status, input.FormatId, ct);
            db.RetailerProductCodes.Add(row);
        }, ct);
        return ToView(row);
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------

    private async Task RequireProductAsync(Guid productId, CatalogStatus status, Guid? formatId, CancellationToken ct)
    {
        var product = await db.CommercialProducts.AsNoTracking().Where(row => row.Id == productId)
            .Select(row => new { row.Status }).SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_product");
        RequireVerifiedWhenVerified(status, product.Status);
        if (formatId is { } format && !await db.ProductFormats.AnyAsync(row => row.Id == format && row.ProductId == productId, ct))
            throw new CatalogApiException(422, "format_product_mismatch");
    }

    private static void RequireVerifiedWhenVerified(CatalogStatus status, CatalogStatus reference)
    {
        if (status == CatalogStatus.Verified && reference != CatalogStatus.Verified)
            throw new CatalogApiException(422, "reference_not_verified");
    }

    private async Task<int> DepthAsync(Guid categoryId, CancellationToken ct)
    {
        var depth = 1;
        Guid? cursor = categoryId;
        while (cursor is { } current && depth <= MaxCategoryDepth + 1)
        {
            cursor = await db.MerchandiseCategories.AsNoTracking().Where(row => row.Id == current).Select(row => row.ParentId)
                .SingleOrDefaultAsync(ct);
            if (cursor is not null) depth++;
        }
        return depth;
    }

    private static string PrintedCode(string? value)
    {
        var code = RetailerText.Optional(value, 96)?.ToUpperInvariant();
        return code ?? throw new CatalogApiException(422, "invalid_catalog_text");
    }

    /// <summary>Ordinary callers see Verified only; a curator may opt in to Proposed (never Rejected or Deprecated).</summary>
    private System.Linq.Expressions.Expression<Func<T, bool>> Visible<T>(bool includeProposed) where T : class
    {
        if (includeProposed && !actor.HasCapability(AccountCapability.CatalogCurator)) throw new CatalogApiException(403, "forbidden");
        return row => EF.Property<CatalogStatus>(row, nameof(Brand.Status)) == CatalogStatus.Verified ||
            (includeProposed && EF.Property<CatalogStatus>(row, nameof(Brand.Status)) == CatalogStatus.Proposed);
    }

    private static int Limit(int? limit) => limit switch
    {
        null => 50,
        >= 1 and <= 100 => limit.Value,
        _ => throw new CatalogApiException(422, "invalid_limit")
    };

    private static MerchandiseProductView ToView(MerchandiseProduct row) => new(row.Id, row.CategoryId, row.CanonicalName,
        row.Synonyms, row.PreferredComparisonBasis.ToString(), row.Status.ToString());

    private static ProductFormatView ToView(ProductFormat row) => new(row.Id, row.ProductId, row.Version, row.NetQuantity,
        row.NetUnit, row.DrainedQuantity, row.DrainedUnit, row.PackCount, row.QuantityPerPiece, row.SaleUnit, row.ValidFrom,
        row.ValidTo, row.Status.ToString());

    private static ProductIdentifierView ToView(ProductIdentifier row) => new(row.Id, row.ProductId, row.FormatId, row.Gtin,
        row.Status.ToString(), row.ValidFrom, row.ValidTo);

    private static RetailerProductCodeView ToView(RetailerProductCode row) => new(row.Id, row.ChainId, row.StoreId,
        row.PrintedCode, row.ProductId, row.FormatId, row.Status.ToString(), row.ValidFrom, row.ValidTo);
}
