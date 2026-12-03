using System.Text.Json;
using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// Global retailer records: chains, legal entities and stores. Direct writes are curator-only; ordinary users propose (T24/X4).
/// Reads show Verified records only (a suspended record leaves every list, lookup and resolution until a curator reinstates it).
/// Store resolution is deterministic and returns candidates; it never assigns a store to a receipt.
/// </summary>
internal sealed class RetailerCatalog(BasketDbContext db, CatalogWriter writer)
{
    private const int CandidateLimit = 20;

    public async Task<RetailChainView[]> ListChainsAsync(string? query, string? country, int? limit, CancellationToken ct)
    {
        var rows = VerifiedChains();
        if (country is not null) { var code = RetailerText.Country(country); rows = rows.Where(row => row.Country == code); }
        if (RetailerText.Optional(query, 200) is { } text)
        {
            var pattern = RetailerText.LikePattern(text);
            var alias = RetailerText.Key(text, 200);
            rows = rows.Where(row => EF.Functions.ILike(row.CanonicalName, pattern, "\\") ||
                (alias != null && (row.Aliases.Contains(alias) || row.NormalizedName == alias)));
        }
        return await rows.OrderBy(row => row.CanonicalName).ThenBy(row => row.Id).Take(Limit(limit))
            .Select(row => new RetailChainView(row.Id, row.CanonicalName, row.Country, row.Aliases, null)).ToArrayAsync(ct);
    }

    public async Task<RetailChainView?> GetChainAsync(Guid id, CancellationToken ct)
    {
        var chain = await VerifiedChains().Where(row => row.Id == id)
            .Select(row => new RetailChainView(row.Id, row.CanonicalName, row.Country, row.Aliases, null)).SingleOrDefaultAsync(ct);
        return chain is null ? null : chain with { Version = await CatalogRecordSql.VersionAsync(db, ProposalTargetType.RetailChain, id, ct) };
    }

    /// <summary>Adds a normalized banner alias (curator only, If-Match on the chain version, audited). Adding an existing alias is a no-op.</summary>
    public Task<RetailChainView> AddChainAliasAsync(Guid id, ChainAliasInput input, long expectedVersion, CancellationToken ct)
    {
        var key = RetailerText.Key(input.Alias, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text");
        return ChangeAliasesAsync(id, expectedVersion, chain =>
        {
            if (chain.Aliases.Contains(key, StringComparer.Ordinal) || chain.NormalizedName == key) return false;
            if (chain.Aliases.Length >= 20) throw new CatalogApiException(422, "invalid_catalog_text");
            chain.Aliases = [.. chain.Aliases, key];
            return true;
        }, key, ct);
    }

    /// <summary>Removes a banner alias (curator only, If-Match, audited). Removing an absent alias is a no-op.</summary>
    public Task<RetailChainView> RemoveChainAliasAsync(Guid id, string? alias, long expectedVersion, CancellationToken ct)
    {
        var key = RetailerText.Key(alias, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text");
        return ChangeAliasesAsync(id, expectedVersion, chain =>
        {
            if (!chain.Aliases.Contains(key, StringComparer.Ordinal)) return false;
            chain.Aliases = chain.Aliases.Where(existing => existing != key).ToArray();
            return true;
        }, null, ct);
    }

    private Task<RetailChainView> ChangeAliasesAsync(Guid id, long expectedVersion, Func<RetailChain, bool> change, string? addedKey, CancellationToken ct)
        => writer.WriteAsync(async () =>
        {
            await writer.LockAsync(RetailerApproval.LockKey, ct);
            if (await CatalogRecordSql.LockAsync(db, ProposalTargetType.RetailChain, id, exclusive: true, ct) != CatalogStatus.Verified)
                throw new CatalogApiException(404, "not_found");
            var chain = await db.RetailChains.SingleAsync(row => row.Id == id, ct);
            var version = await CatalogRecordSql.VersionAsync(db, ProposalTargetType.RetailChain, id, ct);
            if (version != expectedVersion) throw new CatalogApiException(412, "stale_version");
            if (addedKey is not null && (await RetailerApproval.MatchingChainsAsync(db, chain.Country, [addedKey], chain.Id, ct)).Length > 0)
                throw new CatalogApiException(409, "retail_chain_alias_in_use");
            if (!change(chain)) return new RetailChainView(chain.Id, chain.CanonicalName, chain.Country, chain.Aliases, version);
            await writer.SaveAsync(ct);
            await CatalogRecordSql.BumpVersionAsync(db, ProposalTargetType.RetailChain, id, null, ct);
            return new RetailChainView(chain.Id, chain.CanonicalName, chain.Country, chain.Aliases, version + 1);
        }, ct);

    public async Task<RetailChainView> CreateChainAsync(RetailChainInput input, CancellationToken ct)
    {
        var name = RetailerText.Required(input.CanonicalName, 200);
        var chain = new RetailChain
        {
            Id = Guid.NewGuid(), CanonicalName = name,
            NormalizedName = RetailerText.Key(name, 200) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            Country = RetailerText.Country(input.Country),
            Aliases = (input.Aliases ?? []).Select(alias => RetailerText.Key(alias, 200)
                ?? throw new CatalogApiException(422, "invalid_catalog_text")).Distinct(StringComparer.Ordinal).ToArray()
        };
        if (chain.Aliases.Length > 20) throw new CatalogApiException(422, "invalid_catalog_text");
        await writer.WriteAsync(async () =>
        {
            await writer.LockAsync(RetailerApproval.LockKey, ct);
            // The same normalized name or alias in the same country is the same chain: never a second record.
            if ((await RetailerApproval.MatchingChainsAsync(db, chain.Country, [chain.NormalizedName, .. chain.Aliases], null, ct)).Length > 0)
                throw new CatalogApiException(409, "retail_chain_exists");
            db.RetailChains.Add(chain);
        }, ct);
        return new RetailChainView(chain.Id, chain.CanonicalName, chain.Country, chain.Aliases, 1);
    }

    public async Task<RetailerLegalEntityView[]> ListLegalEntitiesAsync(string? query, string? country, string? vatNumber,
        int? limit, CancellationToken ct)
    {
        var rows = VerifiedLegalEntities();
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
        => VerifiedLegalEntities().Where(row => row.Id == id)
            .Select(row => new RetailerLegalEntityView(row.Id, row.LegalName, row.Country, row.VatNumber)).SingleOrDefaultAsync(ct);

    public async Task<RetailerLegalEntityView> CreateLegalEntityAsync(RetailerLegalEntityInput input, CancellationToken ct)
    {
        var country = RetailerText.Country(input.Country);
        var name = RetailerText.Required(input.LegalName, 240);
        var legal = new RetailerLegalEntity
        {
            Id = Guid.NewGuid(), LegalName = name, NormalizedName = RetailerText.Key(name, 240) ?? throw new CatalogApiException(422, "invalid_catalog_text"),
            Country = country, VatNumber = RetailerText.VatNumber(input.VatNumber, country)
        };
        await writer.WriteAsync(async () =>
        {
            await writer.LockAsync(RetailerApproval.LockKey, ct);
            // The unique VAT index answers 409 itself; without a VAT the exact normalized name is the identity.
            if (legal.VatNumber is null && await RetailerApproval.FindLegalEntityAsync(db, null, country, null, legal.NormalizedName, ct) is not null)
                throw new CatalogApiException(409, "legal_entity_exists");
            db.RetailerLegalEntities.Add(legal);
        }, ct);
        return new RetailerLegalEntityView(legal.Id, legal.LegalName, legal.Country, legal.VatNumber);
    }

    public async Task<StoreView[]> ListStoresAsync(Guid chainId, int? limit, CancellationToken ct)
        => await Verified().Where(row => row.ChainId == chainId).OrderBy(row => row.NormalizedAddress).ThenBy(row => row.Id)
            .Take(Limit(limit)).Select(Project()).ToArrayAsync(ct);

    /// <summary>
    /// Server-side store search (verified stores only, optionally inside one chain). Every word of <paramref name="query"/>, normalized
    /// with the address normalizer (street types expanded, accents and punctuation folded), must appear in the address key, the city,
    /// the postal code or the store code (substring; the address part uses the trigram index). Keyset paging on (address key, id).
    /// </summary>
    public async Task<StoreSearchView> SearchStoresAsync(string? query, Guid? chainId, int? limit, string? cursor, CancellationToken ct)
    {
        var take = Limit(limit);
        var text = RetailerText.Optional(query, 200);
        var words = text is null ? [] : (AddressNormalizer.Normalize(text) ?? RetailerNormalizer.NameKey(text) ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Take(8).ToArray();
        if (text is not null && words.Length == 0) throw new CatalogApiException(422, "invalid_catalog_text");
        var rows = Verified();
        if (chainId is { } chain) rows = rows.Where(row => row.ChainId == chain);
        foreach (var word in words)
        {
            var pattern = RetailerText.LikePattern(word);
            rows = rows.Where(row => EF.Functions.ILike(row.NormalizedAddress ?? "", pattern, "\\") || EF.Functions.ILike(row.City ?? "", pattern, "\\") ||
                EF.Functions.ILike(row.PostalCode ?? "", pattern, "\\") || EF.Functions.ILike(row.VerifiedStoreCode ?? "", pattern, "\\"));
        }
        if (cursor is not null)
        {
            var after = ReadCursor(cursor) ?? throw new CatalogApiException(422, "invalid_cursor");
            rows = rows.Where(row => string.Compare(row.NormalizedAddress ?? "", after.Address) > 0 ||
                ((row.NormalizedAddress ?? "") == after.Address && row.Id.CompareTo(after.Id) > 0));
        }
        var page = await rows.OrderBy(row => row.NormalizedAddress ?? "").ThenBy(row => row.Id).Take(take + 1)
            .Select(row => new { View = new StoreView(row.Id, row.ChainId, row.LegalEntityId, row.VerifiedStoreCode, row.Address, row.City,
                row.PostalCode, row.Country, row.TimeZone, null), Key = row.NormalizedAddress ?? "" }).ToArrayAsync(ct);
        var next = page.Length > take
            ? WebEncoders.Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(new StoreCursor(page[take - 1].Key, page[take - 1].View.Id)))
            : null;
        return new StoreSearchView(page.Take(take).Select(row => row.View).ToArray(), next);
    }

    private sealed record StoreCursor(string Address, Guid Id);

    private static StoreCursor? ReadCursor(string value)
    {
        try
        {
            return value.Length <= 1024 && JsonSerializer.Deserialize<StoreCursor>(WebEncoders.Base64UrlDecode(value)) is { Address: not null } cursor &&
                cursor.Id != Guid.Empty ? cursor : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException) { return null; }
    }

    public async Task<StoreView?> GetStoreAsync(Guid id, CancellationToken ct)
    {
        var store = await Verified().Where(row => row.Id == id).Select(Project()).SingleOrDefaultAsync(ct);
        return store is null ? null : store with { Version = await CatalogRecordSql.VersionAsync(db, ProposalTargetType.Store, id, ct) };
    }

    /// <summary>
    /// Curator edit of a verified store (If-Match on the global version, audited with the changed field names, version bumped).
    /// The legal entity may change (it must be a verified legal entity of the store's country); chain and country never change. The
    /// address key is recomputed with the current normalizer. Another store with the same code, or the same address key in the chain,
    /// is a 409.
    /// </summary>
    public Task<StoreView> UpdateStoreAsync(Guid id, StoreEditInput input, long expectedVersion, CancellationToken ct)
    {
        var code = RetailerText.StoreCode(input.StoreCode);
        var address = RetailerText.Optional(input.Address, 400);
        var timeZone = RetailerText.Optional(input.TimeZone, 64);
        if (code is null && address is null) throw new CatalogApiException(422, "store_requires_code_or_address");
        if (timeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _)) throw new CatalogApiException(422, "invalid_time_zone");
        var key = AddressNormalizer.Normalize(address);
        var city = RetailerText.Optional(input.City, 120);
        var postal = RetailerText.PostalCode(input.PostalCode);
        return writer.WriteAsync(async () =>
        {
            await writer.LockAsync(RetailerApproval.LockKey, ct);
            if (await CatalogRecordSql.LockAsync(db, ProposalTargetType.Store, id, exclusive: true, ct) != CatalogStatus.Verified)
                throw new CatalogApiException(404, "not_found");
            var store = await db.Stores.SingleAsync(row => row.Id == id, ct);
            var version = await CatalogRecordSql.VersionAsync(db, ProposalTargetType.Store, id, ct);
            if (version != expectedVersion) throw new CatalogApiException(412, "stale_version");
            if (input.LegalEntityId is { } legal) await RequireLegalEntityAsync(legal, store.Country, ct);
            if (await RetailerApproval.FindStoreAsync(db, null, store.ChainId, code, key, postal, id, ct) is not null)
                throw new CatalogApiException(409, "store_already_exists");
            store.LegalEntityId = input.LegalEntityId;
            store.VerifiedStoreCode = code;
            store.SetAddress(address);
            store.City = city;
            store.PostalCode = postal;
            store.TimeZone = timeZone;
            await writer.SaveAsync(ct);
            await CatalogRecordSql.BumpVersionAsync(db, ProposalTargetType.Store, id, null, ct);
            return ToView(store) with { Version = version + 1 };
        }, ct);
    }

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
            City = RetailerText.Optional(input.City, 120), PostalCode = RetailerText.PostalCode(input.PostalCode), Country = "",
            TimeZone = timeZone, Status = CatalogStatus.Verified
        };
        store.SetAddress(address);
        await writer.WriteAsync(async () =>
        {
            await writer.LockAsync(RetailerApproval.LockKey, ct);
            var chainCountry = await VerifiedChains().Where(row => row.Id == input.ChainId).Select(row => row.Country)
                .SingleOrDefaultAsync(ct) ?? throw new CatalogApiException(422, "unknown_retail_chain");
            store.Country = input.Country is null ? chainCountry : RetailerText.Country(input.Country);
            if (input.LegalEntityId is { } legal) await RequireLegalEntityAsync(legal, store.Country, ct);
            // One store per verified code (DB constraint) and per address key and postal code: the same keys are the same store.
            if (await RetailerApproval.FindStoreAsync(db, null, input.ChainId, code, store.NormalizedAddress, store.PostalCode, null, ct) is not null)
                throw new CatalogApiException(409, "store_already_exists");
            db.Stores.Add(store);
        }, ct);
        return ToView(store);
    }

    /// <summary>A store's legal entity must be a verified legal entity of the same country (422 unknown_legal_entity / legal_entity_country_mismatch).</summary>
    private async Task RequireLegalEntityAsync(Guid legalEntityId, string country, CancellationToken ct)
    {
        var legalCountry = await VerifiedLegalEntities().Where(row => row.Id == legalEntityId).Select(row => row.Country).SingleOrDefaultAsync(ct)
            ?? throw new CatalogApiException(422, "unknown_legal_entity");
        if (legalCountry != country) throw new CatalogApiException(422, "legal_entity_country_mismatch");
    }

    public async Task<StoreCandidatesView> FindStoreCandidatesAsync(StoreCandidateInput input, CancellationToken ct)
    {
        var code = RetailerText.StoreCode(input.StoreCode);
        var address = AddressNormalizer.Normalize(input.Address);
        var postalCode = RetailerText.PostalCode(input.PostalCode);
        string? country = input.Country is null ? null : RetailerText.Country(input.Country);
        if (input.ChainId is { } chainId)
        {
            country ??= await VerifiedChains().Where(row => row.Id == chainId).Select(row => row.Country).SingleOrDefaultAsync(ct);
        }

        RetailerLegalEntityView? legalEntity = null;
        if (country is not null && RetailerText.VatNumber(input.VatNumber, country) is { } vat)
        {
            // The legal entity is informative only: one VAT number can operate many stores and chains.
            legalEntity = await VerifiedLegalEntities().Where(row => row.Country == country && row.VatNumber == vat)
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

    private IQueryable<RetailChain> VerifiedChains() => db.RetailChains.AsNoTracking().Where(row => row.Status == CatalogStatus.Verified);

    private IQueryable<RetailerLegalEntity> VerifiedLegalEntities()
        => db.RetailerLegalEntities.AsNoTracking().Where(row => row.Status == CatalogStatus.Verified);

    private static System.Linq.Expressions.Expression<Func<Store, StoreView>> Project()
        => row => new StoreView(row.Id, row.ChainId, row.LegalEntityId, row.VerifiedStoreCode, row.Address, row.City,
            row.PostalCode, row.Country, row.TimeZone, null);

    private static StoreView ToView(Store row) => new(row.Id, row.ChainId, row.LegalEntityId, row.VerifiedStoreCode,
        row.Address, row.City, row.PostalCode, row.Country, row.TimeZone, 1);

    private static int Limit(int? limit) => limit switch
    {
        null => 50,
        >= 1 and <= 100 => limit.Value,
        _ => throw new CatalogApiException(422, "invalid_limit")
    };
}
