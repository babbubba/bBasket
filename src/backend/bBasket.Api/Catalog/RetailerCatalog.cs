using bBasket.Api.Security;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace bBasket.Api.Catalog;

/// <summary>
/// Global retailer records: chains, legal entities and stores. Writes are curator-only until the proposal flow (T24).
/// Store resolution is deterministic and returns candidates; it never assigns a store to a receipt.
/// </summary>
internal sealed class RetailerCatalog(BasketDbContext db, RequestActor actor)
{
    private const int CandidateLimit = 20;

    public async Task<RetailChainView[]> ListChainsAsync(string? query, string? country, int? limit, CancellationToken ct)
    {
        var rows = db.RetailChains.AsNoTracking();
        if (country is not null) { var code = RetailerText.Country(country); rows = rows.Where(row => row.Country == code); }
        if (RetailerText.Optional(query, 200) is { } text)
        {
            var pattern = RetailerText.LikePattern(text);
            var alias = RetailerText.Key(text, 200);
            rows = rows.Where(row => EF.Functions.ILike(row.CanonicalName, pattern, "\\") ||
                (alias != null && row.Aliases.Contains(alias)));
        }
        return await rows.OrderBy(row => row.CanonicalName).ThenBy(row => row.Id).Take(Limit(limit))
            .Select(row => new RetailChainView(row.Id, row.CanonicalName, row.Country, row.Aliases)).ToArrayAsync(ct);
    }

    public Task<RetailChainView?> GetChainAsync(Guid id, CancellationToken ct)
        => db.RetailChains.AsNoTracking().Where(row => row.Id == id)
            .Select(row => new RetailChainView(row.Id, row.CanonicalName, row.Country, row.Aliases)).SingleOrDefaultAsync(ct);

    public async Task<RetailChainView> CreateChainAsync(RetailChainInput input, CancellationToken ct)
    {
        var chain = new RetailChain
        {
            Id = Guid.NewGuid(), CanonicalName = RetailerText.Required(input.CanonicalName, 200),
            Country = RetailerText.Country(input.Country),
            Aliases = (input.Aliases ?? []).Select(alias => RetailerText.Key(alias, 200)
                ?? throw new CatalogApiException(422, "invalid_catalog_text")).Distinct(StringComparer.Ordinal).ToArray()
        };
        if (chain.Aliases.Length > 20) throw new CatalogApiException(422, "invalid_catalog_text");
        await WriteAsync(() => db.RetailChains.Add(chain), ct);
        return new RetailChainView(chain.Id, chain.CanonicalName, chain.Country, chain.Aliases);
    }

    public async Task<RetailerLegalEntityView[]> ListLegalEntitiesAsync(string? query, string? country, string? vatNumber,
        int? limit, CancellationToken ct)
    {
        var rows = db.RetailerLegalEntities.AsNoTracking();
        if (country is not null || vatNumber is not null)
        {
            var code = RetailerText.Country(country);
            rows = rows.Where(row => row.Country == code);
            if (RetailerText.VatNumber(vatNumber, code) is { } vat) rows = rows.Where(row => row.VatNumber == vat);
        }
        if (RetailerText.Optional(query, 240) is { } text)
        {
            var pattern = RetailerText.LikePattern(text);
            rows = rows.Where(row => EF.Functions.ILike(row.LegalName, pattern, "\\"));
        }
        return await rows.OrderBy(row => row.LegalName).ThenBy(row => row.Id).Take(Limit(limit))
            .Select(row => new RetailerLegalEntityView(row.Id, row.LegalName, row.Country, row.VatNumber)).ToArrayAsync(ct);
    }

    public Task<RetailerLegalEntityView?> GetLegalEntityAsync(Guid id, CancellationToken ct)
        => db.RetailerLegalEntities.AsNoTracking().Where(row => row.Id == id)
            .Select(row => new RetailerLegalEntityView(row.Id, row.LegalName, row.Country, row.VatNumber)).SingleOrDefaultAsync(ct);

    public async Task<RetailerLegalEntityView> CreateLegalEntityAsync(RetailerLegalEntityInput input, CancellationToken ct)
    {
        var country = RetailerText.Country(input.Country);
        var legal = new RetailerLegalEntity
        {
            Id = Guid.NewGuid(), LegalName = RetailerText.Required(input.LegalName, 240), Country = country,
            VatNumber = RetailerText.VatNumber(input.VatNumber, country)
        };
        await WriteAsync(() => db.RetailerLegalEntities.Add(legal), ct);
        return new RetailerLegalEntityView(legal.Id, legal.LegalName, legal.Country, legal.VatNumber);
    }

    public async Task<StoreView[]> ListStoresAsync(Guid chainId, int? limit, CancellationToken ct)
        => await Verified().Where(row => row.ChainId == chainId).OrderBy(row => row.NormalizedAddress).ThenBy(row => row.Id)
            .Take(Limit(limit)).Select(Project()).ToArrayAsync(ct);

    public Task<StoreView?> GetStoreAsync(Guid id, CancellationToken ct)
        => Verified().Where(row => row.Id == id).Select(Project()).SingleOrDefaultAsync(ct);

    public async Task<StoreView> CreateStoreAsync(StoreInput input, CancellationToken ct)
    {
        var code = RetailerText.StoreCode(input.StoreCode);
        var address = RetailerText.Optional(input.Address, 400);
        var timeZone = RetailerText.Optional(input.TimeZone, 64);
        if (code is null && address is null) throw new CatalogApiException(422, "store_requires_code_or_address");
        if (timeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
            throw new CatalogApiException(422, "invalid_time_zone");
        var store = new Store
        {
            Id = Guid.NewGuid(), ChainId = input.ChainId, LegalEntityId = input.LegalEntityId, VerifiedStoreCode = code,
            Address = address, NormalizedAddress = RetailerText.Key(address), City = RetailerText.Optional(input.City, 120),
            PostalCode = RetailerText.PostalCode(input.PostalCode), Country = "", TimeZone = timeZone, IsVerified = true
        };
        await WriteAsync(async () =>
        {
            var chainCountry = await db.RetailChains.Where(row => row.Id == input.ChainId).Select(row => row.Country)
                .SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_retail_chain");
            if (input.LegalEntityId is { } legal && !await db.RetailerLegalEntities.AnyAsync(row => row.Id == legal, ct))
                throw new CatalogApiException(422, "unknown_legal_entity");
            store.Country = input.Country is null ? chainCountry : RetailerText.Country(input.Country);
            db.Stores.Add(store);
        }, ct);
        return ToView(store);
    }

    public async Task<StoreCandidatesView> FindStoreCandidatesAsync(StoreCandidateInput input, CancellationToken ct)
    {
        var code = RetailerText.StoreCode(input.StoreCode);
        var address = RetailerText.Key(input.Address);
        var postalCode = RetailerText.PostalCode(input.PostalCode);
        string? country = input.Country is null ? null : RetailerText.Country(input.Country);
        if (input.ChainId is { } chainId)
        {
            country ??= await db.RetailChains.Where(row => row.Id == chainId).Select(row => row.Country).SingleOrDefaultAsync(ct);
        }

        RetailerLegalEntityView? legalEntity = null;
        if (country is not null && RetailerText.VatNumber(input.VatNumber, country) is { } vat)
        {
            // The legal entity is informative only: one VAT number can operate many stores and chains.
            legalEntity = await db.RetailerLegalEntities.AsNoTracking().Where(row => row.Country == country && row.VatNumber == vat)
                .Select(row => new RetailerLegalEntityView(row.Id, row.LegalName, row.Country, row.VatNumber)).SingleOrDefaultAsync(ct);
        }

        var matches = new Dictionary<Guid, (StoreView Store, List<string> Matches)>();
        if (input.ChainId is { } chain && code is not null)
        {
            Add(await Verified().Where(row => row.ChainId == chain && row.VerifiedStoreCode == code)
                .Select(Project()).ToArrayAsync(ct), "StoreCode");
        }
        if (address is not null && (input.ChainId is not null || country is not null))
        {
            var rows = Verified().Where(row => row.NormalizedAddress == address);
            rows = input.ChainId is { } scope ? rows.Where(row => row.ChainId == scope) : rows.Where(row => row.Country == country);
            if (postalCode is not null) rows = rows.Where(row => row.PostalCode == null || row.PostalCode == postalCode);
            Add(await rows.OrderBy(row => row.Id).Take(CandidateLimit).Select(Project()).ToArrayAsync(ct), "Address");
        }

        return new StoreCandidatesView(matches.Values.Select(row => new StoreCandidateView(row.Store, row.Matches.ToArray()))
            .Take(CandidateLimit).ToArray(), legalEntity);

        void Add(StoreView[] stores, string match)
        {
            foreach (var store in stores)
            {
                if (!matches.TryGetValue(store.Id, out var entry)) matches[store.Id] = entry = (store, []);
                entry.Matches.Add(match);
            }
        }
    }

    private IQueryable<Store> Verified() => db.Stores.AsNoTracking().Where(row => row.IsVerified);

    private static System.Linq.Expressions.Expression<Func<Store, StoreView>> Project()
        => row => new StoreView(row.Id, row.ChainId, row.LegalEntityId, row.VerifiedStoreCode, row.Address, row.City,
            row.PostalCode, row.Country, row.TimeZone);

    private static StoreView ToView(Store row) => new(row.Id, row.ChainId, row.LegalEntityId, row.VerifiedStoreCode,
        row.Address, row.City, row.PostalCode, row.Country, row.TimeZone);

    private static int Limit(int? limit) => limit switch
    {
        null => 50,
        >= 1 and <= 100 => limit.Value,
        _ => throw new CatalogApiException(422, "invalid_limit")
    };

    private Task WriteAsync(Action add, CancellationToken ct) => WriteAsync(() => { add(); return Task.CompletedTask; }, ct);

    private async Task WriteAsync(Func<Task> add, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Recheck the live curator grant and hold it until commit so a revocation cannot race the publish.
        var authorized = await db.Database.SqlQuery<bool>($"""
            SELECT true AS "Value" FROM personal.account_grants AS g
            JOIN personal.asp_net_users AS u ON u.id = g.user_id
            WHERE g.user_id = {actor.UserId} AND u.security_stamp = {actor.SecurityStamp}
            AND g.capability = 'CatalogCurator' AND u.is_active AND g.is_active
            FOR SHARE OF g, u
            """).SingleOrDefaultAsync(ct);
        if (!authorized) throw new CatalogApiException(403, "forbidden");
        await add();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
                                                   { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new CatalogApiException(409, "catalog_conflict");
        }
        await transaction.CommitAsync(ct);
    }
}
