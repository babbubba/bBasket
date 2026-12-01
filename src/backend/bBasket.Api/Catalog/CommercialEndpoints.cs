using bBasket.Api.Security;

namespace bBasket.Api.Catalog;

internal static class CommercialEndpoints
{
    public static void MapCommercialCatalog(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Catalog").AddEndpointFilter(RetailerEndpoints.HandleErrorsAsync);
        var read = catalog.MapGroup("").RequireAuthorization(BasketPolicies.CatalogRead);
        // Global records are published by curators only; ordinary proposals and idempotent writes arrive with T24.
        var curate = catalog.MapGroup("").RequireAuthorization(BasketPolicies.CatalogCurator)
            .AddEndpointFilter<CatalogIdempotencyFilter>();

        read.MapGet("/brands", (string? q, bool? includeProposed, int? limit, CommercialCatalog service, CancellationToken ct)
                => service.ListBrandsAsync(q, includeProposed == true, limit, ct))
            .WithName("ListBrands").WithSummary("Search global brands (curators may include proposed ones).")
            .ProducesProblem(403).ProducesProblem(422);
        curate.MapPost("/brands", async (BrandInput input, CommercialCatalog service, CancellationToken ct) =>
            {
                var brand = await service.CreateBrandAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/brands/{brand.Id}", brand);
            })
            .WithName("CreateBrand").WithSummary("Create a brand (curator only). A brand is never inferred from the chain.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        read.MapGet("/merchandise-categories", (bool? includeProposed, CommercialCatalog service, CancellationToken ct)
                => service.CategoryTreeAsync(includeProposed == true, ct))
            .WithName("ListMerchandiseCategories").WithSummary("The merchandise taxonomy as a tree.")
            .ProducesProblem(403);
        curate.MapPost("/merchandise-categories", async (CategoryInput input, CommercialCatalog service, CancellationToken ct) =>
            {
                var category = await service.CreateCategoryAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/merchandise-categories/{category.Id}", category);
            })
            .WithName("CreateMerchandiseCategory").WithSummary("Create a category (curator only); sibling names are unique.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
        curate.MapPost("/merchandise-categories/{id:guid}/move", (Guid id, CategoryMoveInput input, CommercialCatalog service,
                CancellationToken ct) => service.MoveCategoryAsync(id, input, ct))
            .WithName("MoveMerchandiseCategory").WithSummary("Re-parent a category; cycles are rejected (curator only).")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422);

        read.MapGet("/merchandise-products", (string? q, Guid? categoryId, bool? includeProposed, int? limit,
                CommercialCatalog service, CancellationToken ct)
                => service.ListMerchandiseProductsAsync(q, categoryId, includeProposed == true, limit, ct))
            .WithName("ListMerchandiseProducts").WithSummary("Comparable merchandise such as 'Pomodori pelati'.")
            .ProducesProblem(403).ProducesProblem(422);
        curate.MapPost("/merchandise-products", async (MerchandiseProductInput input, CommercialCatalog service, CancellationToken ct) =>
            {
                var product = await service.CreateMerchandiseProductAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/merchandise-products/{product.Id}", product);
            })
            .WithName("CreateMerchandiseProduct").WithSummary("Create merchandise in a category (curator only).")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        read.MapGet("/products", (string? q, Guid? brandId, Guid? merchandiseProductId, string? gtin, bool? includeProposed,
                int? limit, CommercialCatalog service, CancellationToken ct)
                => service.SearchProductsAsync(q, brandId, merchandiseProductId, gtin, includeProposed == true, limit, ct))
            .WithName("SearchCommercialProducts").WithSummary("Search commercial products by normalized name, brand, merchandise or GTIN.")
            .ProducesProblem(403).ProducesProblem(422);
        read.MapGet("/products/{id:guid}", async (Guid id, bool? includeProposed, CommercialCatalog service, CancellationToken ct)
                => await service.GetProductAsync(id, includeProposed == true, ct) is { } product
                    ? Results.Ok(product) : Results.NotFound())
            .WithName("GetCommercialProduct").Produces<CommercialProductDetailView>().ProducesProblem(403).ProducesProblem(404);
        curate.MapPost("/products", async (CommercialProductInput input, CommercialCatalog service, CancellationToken ct) =>
            {
                var product = await service.CreateProductAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/products/{product.Id}", product);
            })
            .WithName("CreateCommercialProduct").WithSummary("Create a commercial product (curator only).")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
        curate.MapPost("/products/{id:guid}/formats", async (Guid id, ProductFormatInput input, CommercialCatalog service,
                CancellationToken ct) =>
            {
                var format = await service.CreateFormatAsync(id, input, ct);
                return TypedResults.Created($"/api/v1/catalog/products/{id}", format);
            })
            .WithName("CreateProductFormat")
            .WithSummary("Add an immutable format version; supersedesFormatId closes the previous one (curator only).")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(422);
        curate.MapPost("/products/{id:guid}/identifiers", async (Guid id, ProductIdentifierInput input, CommercialCatalog service,
                CancellationToken ct) =>
            {
                var identifier = await service.CreateIdentifierAsync(id, input, ct);
                return TypedResults.Created($"/api/v1/catalog/products/{id}", identifier);
            })
            .WithName("CreateProductIdentifier").WithSummary("Attach a GTIN (check digit validated) to a product or one of its formats (curator only).")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        read.MapGet("/identifiers", (string? gtin, bool? includeProposed, CommercialCatalog service, CancellationToken ct)
                => service.FindIdentifiersAsync(gtin, includeProposed == true, ct))
            .WithName("FindProductIdentifiers").WithSummary("Exact GTIN lookup.").ProducesProblem(403).ProducesProblem(422);

        read.MapGet("/retailer-product-codes", (Guid? chainId, Guid? storeId, string? code, bool? includeProposed, int? limit,
                CommercialCatalog service, CancellationToken ct)
                => service.ListRetailerCodesAsync(chainId, storeId, code, includeProposed == true, limit, ct))
            .WithName("ListRetailerProductCodes")
            .WithSummary("Codes printed by a retailer, scoped to a chain (and optionally a store); never GTINs.")
            .ProducesProblem(403).ProducesProblem(422);
        curate.MapPost("/retailer-product-codes", async (RetailerProductCodeInput input, CommercialCatalog service,
                CancellationToken ct) =>
            {
                var code = await service.CreateRetailerCodeAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/retailer-product-codes?chainId={code.ChainId}&code={Uri.EscapeDataString(code.PrintedCode)}", code);
            })
            .WithName("CreateRetailerProductCode")
            .WithSummary("Map a retailer code to a product and format (curator only); verified mappings cannot overlap.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        api.MapAliasCatalog();
    }
}
