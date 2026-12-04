using bBasket.Api.Security;
using System.Globalization;
using bBasket.Infrastructure.Aliases;
using bBasket.Infrastructure.Resolution;
using Microsoft.OpenApi;

namespace bBasket.Api.Catalog;

internal static class RetailerEndpoints
{
    public static void AddRetailerCatalog(this IServiceCollection services)
    {
        services.AddScoped<CatalogWriter>();
        services.AddScoped<RetailerCatalog>();
        services.AddOptions<StoreResolverOptions>().BindConfiguration(StoreResolverOptions.SectionName);
        services.AddScoped<RetailerPrefill>();
        services.AddScoped<StoreRelink>();
        services.AddScoped<CommercialCatalog>();
        services.AddOptions<AliasResolverOptions>().BindConfiguration("AliasResolver");
        services.AddScoped<AliasResolver>();
        services.AddScoped<AliasCatalog>();
        services.AddCatalogProposals();
    }

    public static void MapRetailerCatalog(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Retailers").AddEndpointFilter(HandleErrorsAsync);
        var read = catalog.MapGroup("").RequireAuthorization(BasketPolicies.CatalogRead);
        // Global records are published by curators only; ordinary proposals arrive with the curator flow (T24).
        var curate = catalog.MapGroup("").RequireAuthorization(BasketPolicies.CatalogCurator)
            .AddEndpointFilter<CatalogIdempotencyFilter>();

        read.MapGet("/retail-chains", (string? q, string? country, int? limit, RetailerCatalog service, CancellationToken ct)
                => service.ListChainsAsync(q, country, limit, ct))
            .WithName("ListRetailChains").WithSummary("Search global retail chains by name, alias or country (first page only, at most 100; use POST /catalog/retail-chains/search to page).");
        read.MapPost("/retail-chains/search", (SearchBody<RetailChainSearchInput> request, RetailerCatalog service, CancellationToken ct)
                => service.SearchChainsAsync(request.Body(), ct))
            .Accepts<RetailChainSearchInput>("application/json")
            .WithName("SearchRetailChains")
            .WithSummary("Verified retail chains by name or alias text and optional country, keyset paged like the store search. Body {q?, country?, cursor?, limit?}: limit 1..100 (default 50), cursor = nextCursor. Body at most 4 KiB.")
            .Produces<RetailChainSearchView>().ProducesProblem(400).ProducesProblem(413).ProducesProblem(415).ProducesProblem(422);
        read.MapGet("/retail-chains/{id:guid}", async (Guid id, HttpContext http, RetailerCatalog service, CancellationToken ct) =>
            {
                if (await service.GetChainAsync(id, ct) is not { } chain) return Results.NotFound();
                WriteEtag(http, chain.Version);
                return Results.Ok(chain);
            })
            .WithName("GetRetailChain").WithSummary("A chain with its banner aliases; the ETag is the global record version.")
            .Produces<RetailChainView>().ProducesProblem(404);
        curate.MapPost("/retail-chains/{id:guid}/aliases", async (Guid id, ChainAliasInput input, HttpContext http, RetailerCatalog service, CancellationToken ct) =>
            {
                var chain = await service.AddChainAliasAsync(id, input, ReadIfMatch(http), ct);
                WriteEtag(http, chain.Version);
                return chain;
            })
            .WithName("AddRetailChainAlias")
            .WithSummary("Curator only: add a banner alias to a chain (If-Match with the chain version, audited). The same alias on another chain of the country is a 409.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428)
            .IfMatchRequired();
        curate.MapDelete("/retail-chains/{id:guid}/aliases", async (Guid id, string? alias, HttpContext http, RetailerCatalog service, CancellationToken ct) =>
            {
                var chain = await service.RemoveChainAliasAsync(id, alias, ReadIfMatch(http), ct);
                WriteEtag(http, chain.Version);
                return chain;
            })
            .WithName("RemoveRetailChainAlias")
            .WithSummary("Curator only: remove a banner alias (query alias; If-Match with the chain version, audited). Removing an absent alias changes nothing.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428)
            .IfMatchRequired();
        curate.MapPost("/retail-chains", async (RetailChainInput input, RetailerCatalog service, CancellationToken ct) =>
            {
                var chain = await service.CreateChainAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/retail-chains/{chain.Id}", chain);
            })
            .WithName("CreateRetailChain").WithSummary("Publish a verified global retail chain (curator only).")
            .ProducesProblem(403).ProducesProblem(422);

        read.MapGet("/legal-entities", (string? q, string? country, string? vatNumber, int? limit, RetailerCatalog service,
                CancellationToken ct) => service.ListLegalEntitiesAsync(q, country, vatNumber, limit, ct))
            .WithName("ListRetailerLegalEntities").WithSummary("Search legal entities; VAT is unique per country and never identifies a store.");
        read.MapGet("/legal-entities/{id:guid}", async (Guid id, RetailerCatalog service, CancellationToken ct)
                => await service.GetLegalEntityAsync(id, ct) is { } legal ? Results.Ok(legal) : Results.NotFound())
            .WithName("GetRetailerLegalEntity").Produces<RetailerLegalEntityView>().ProducesProblem(404);
        curate.MapPost("/legal-entities", async (RetailerLegalEntityInput input, RetailerCatalog service, CancellationToken ct) =>
            {
                var legal = await service.CreateLegalEntityAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/legal-entities/{legal.Id}", legal);
            })
            .WithName("CreateRetailerLegalEntity").WithSummary("Publish a verified legal entity (curator only).")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);

        read.MapGet("/stores", (Guid chainId, int? limit, RetailerCatalog service, CancellationToken ct)
                => service.ListStoresAsync(chainId, limit, ct))
            .WithName("ListStores").WithSummary("List verified stores of a chain.");
        // POST keeps the query (it may be a printed address) out of URLs and logs; it reads only. Body at most 4 KiB.
        read.MapPost("/stores/search", (SearchBody<StoreSearchInput> request, RetailerCatalog service, CancellationToken ct)
                => service.SearchStoresAsync(request.Body(), ct))
            .Accepts<StoreSearchInput>("application/json")
            .WithName("SearchStores")
            .WithSummary("Server-side search of usable stores (store and chain Verified; optional chainId). Body {q, chainId?, cursor?, limit?}: every word of q of at least 2 characters, folded like a printed address, must appear in the store's search text (address key, city, postal code, store code). Keyset paging: limit 1..100 (default 50), cursor = nextCursor. Body at most 4 KiB.")
            .Produces<StoreSearchView>().ProducesProblem(400).ProducesProblem(413).ProducesProblem(415).ProducesProblem(422);
        read.MapGet("/stores/{id:guid}", async (Guid id, HttpContext http, RetailerCatalog service, CancellationToken ct) =>
            {
                if (await service.GetStoreAsync(id, ct) is not { } store) return Results.NotFound();
                WriteEtag(http, store.Version);
                return Results.Ok(store);
            })
            .WithName("GetStore").WithSummary("A verified store; the ETag is the global record version.")
            .Produces<StoreView>().ProducesProblem(404);
        curate.MapPut("/stores/{id:guid}", async (Guid id, StoreEditInput input, HttpContext http, RetailerCatalog service, CancellationToken ct) =>
            {
                var store = await service.UpdateStoreAsync(id, input, ReadIfMatch(http), ct);
                WriteEtag(http, store.Version);
                return store;
            })
            .WithName("UpdateStore")
            .WithSummary("Curator only: replace the editable fields of a verified store, legal entity included (a verified legal entity of the store's country; chain and country are fixed). If-Match with the store version, audited, address key recomputed. Another store with the same code or address key is a 409.")
            .ProducesProblem(403).ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(422).ProducesProblem(428)
            .IfMatchRequired();
        curate.MapPost("/stores", async (StoreInput input, RetailerCatalog service, CancellationToken ct) =>
            {
                var store = await service.CreateStoreAsync(input, ct);
                return TypedResults.Created($"/api/v1/catalog/stores/{store.Id}", store);
            })
            .WithName("CreateStore").WithSummary("Publish a verified store; the store code is unique within its chain only.")
            .ProducesProblem(403).ProducesProblem(409).ProducesProblem(422);
        // POST keeps printed merchant facts out of URLs and logs; it reads only and never assigns a store.
        read.MapPost("/stores/candidates", (StoreCandidateInput input, RetailerCatalog service, CancellationToken ct)
                => service.FindStoreCandidatesAsync(input, ct))
            .WithName("FindStoreCandidates")
            .WithSummary("Deterministic store candidates by chain and verified code or normalized address; VAT alone never resolves a store.")
            .ProducesProblem(422);
    }

    /// <summary>Documents the required strong <c>If-Match</c> header (the version of the record, as read in its ETag).</summary>
    internal static RouteHandlerBuilder IfMatchRequired(this RouteHandlerBuilder route)
        => route.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter { Name = "If-Match", In = ParameterLocation.Header, Required = true, Schema = new OpenApiSchema { Type = JsonSchemaType.String } });
            return Task.CompletedTask;
        });

    internal static void WriteEtag(HttpContext http, long? version)
    {
        if (version is { } value) http.Response.Headers.ETag = IfMatchHeader.Format(value);
    }

    /// <summary>The strong ETag the client read: 428 when absent, 400 when malformed.</summary>
    internal static long ReadIfMatch(HttpContext http) => IfMatchHeader.Read(http.Request, out var version) switch
    {
        IfMatchState.Missing => throw new CatalogApiException(428, "if_match_required"),
        IfMatchState.Invalid => throw new CatalogApiException(400, "invalid_if_match"),
        _ => version
    };

    internal static async ValueTask<object?> HandleErrorsAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (CatalogApiException exception)
        {
            var extensions = new Dictionary<string, object?> { ["code"] = exception.Code };
            foreach (var (name, value) in exception.Details ?? new Dictionary<string, object?>()) extensions[name] = value;
            return TypedResults.Problem(statusCode: exception.StatusCode, extensions: extensions);
        }
    }
}
