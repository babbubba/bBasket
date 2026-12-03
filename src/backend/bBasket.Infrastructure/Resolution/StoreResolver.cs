using bBasket.Domain.Catalog;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// Store candidate tuning. Configuration section <c>StoreResolver</c>: <c>MaxCandidates</c> (1..20, default 10) and
/// <c>SimilarityFloor</c> (trigram similarity of the normalized address; values under the pg_trgm default of 0.3 are raised to it).
/// </summary>
public sealed class StoreResolverOptions
{
    public const string SectionName = "StoreResolver";
    public int MaxCandidates { get; set; } = 10;
    public double SimilarityFloor { get; set; } = 0.35;
}

/// <summary>
/// Deterministic store resolution from the printed merchant facts of a draft (no AI): the chain comes from an exact verified chain
/// alias or normalized name; a store is assigned only through a verified store code inside that chain, or, when no code is printed,
/// through the unique exact <see cref="AddressNormalizer"/> key (street and civic) of that chain. Anything else (address variants,
/// ambiguity, a printed code the catalog does not know, a code and an address that disagree) is returned as candidates with evidence
/// flags and never assigned: pg_trgm proposes, it never decides. A VAT number belongs to a legal entity that can operate many stores
/// and chains, so it only qualifies a candidate and never identifies a store. Only Verified chains and stores are read.
/// </summary>
public sealed class StoreResolver(BasketDbContext db, IOptions<StoreResolverOptions>? options = null)
{
    private readonly StoreResolverOptions settings = options?.Value ?? new StoreResolverOptions();

    private int Limit => Math.Clamp(settings.MaxCandidates, 1, 20);

    public async Task<ReceiptStoreResolution> ResolveAsync(ReceiptDraft draft, string? printedStoreCode, CancellationToken ct)
    {
        if (draft.StoreId is { } existing)
        {
            // A store the owner already chose is never replaced; its chain still scopes the alias lookup.
            var chain = await db.Stores.AsNoTracking().Where(row => row.Id == existing).Select(row => (Guid?)row.ChainId)
                .SingleOrDefaultAsync(ct);
            return new ReceiptStoreResolution("Preserved", chain, existing, [], []);
        }

        return await ResolveAsync(new PrintedMerchant(draft.MerchantName, draft.MerchantAddress, draft.MerchantVatNumber,
            printedStoreCode, AddressNormalizer.PostalCode(draft.MerchantAddress)), ct);
    }

    /// <summary>Resolution of printed facts, ignoring any store already chosen on the draft (a fresh look at the evidence).</summary>
    public async Task<ReceiptStoreResolution> ResolveAsync(PrintedMerchant printed, CancellationToken ct)
    {
        var name = RetailerNormalizer.NameKey(printed.Name);
        if (name is null) return Unresolved(null, ResolutionReasons.NoMerchantName);
        var chains = await ChainLookup.FindAsync(db, name, null, verifiedOnly: true, ct);
        if (chains.Length == 0) return Unresolved(null, ResolutionReasons.UnknownChain);
        if (chains.Length > 1) return Unresolved(null, ResolutionReasons.AmbiguousChain);
        var chainId = chains[0];

        var code = RetailerNormalizer.StoreCode(printed.StoreCode);
        var address = AddressNormalizer.Normalize(printed.Address);
        var postalCode = RetailerNormalizer.PostalCode(printed.PostalCode);
        var limit = Limit;
        var verified = db.Stores.AsNoTracking().Where(row => row.IsVerified && row.ChainId == chainId);
        var byCode = code is not null
            ? await verified.Where(row => row.VerifiedStoreCode == code).OrderBy(row => row.Id).Take(limit).ToArrayAsync(ct) : [];
        var exactAddress = address is not null
            ? await verified.Where(row => row.NormalizedAddress == address).OrderBy(row => row.Id).Take(limit).ToArrayAsync(ct) : [];
        // A different printed postal code on a store that has one is a different place, even when the street text is equal.
        var byAddress = exactAddress.Where(row => postalCode is null || row.PostalCode is null || row.PostalCode == postalCode).ToArray();

        var reasons = new List<string>();
        if (code is not null)
        {
            // The printed code is unique inside a chain; a different store at the same address is a conflict, never a tie-break.
            if (byCode.Length == 1)
            {
                if (byAddress.All(row => row.Id == byCode[0].Id)) return Matched(chainId, byCode[0]);
                reasons.Add(ResolutionReasons.StoreConflict);
            }
            // A printed code the catalog does not know never resolves through the address: a store at that address with another
            // verified code is a conflict; one without a code may be the same store, which only the owner can confirm.
            else if (byAddress.Any(row => row.VerifiedStoreCode is not null)) reasons.AddRange([ResolutionReasons.StoreConflict, ResolutionReasons.StoreCodeUnknown]);
            else reasons.Add(ResolutionReasons.StoreCodeUnknown);
        }
        else if (byAddress.Length == 1) return Matched(chainId, byAddress[0]);
        else if (byAddress.Length > 1) reasons.Add(ResolutionReasons.StoreAddressAmbiguous);

        var candidates = new Dictionary<Guid, (Store Store, List<string> Matches, double? Similarity)>();
        foreach (var store in byCode) Add(store, "StoreCode", null);
        foreach (var store in exactAddress) Add(store, "Address", 1.0);
        if (address is not null && candidates.Count < limit)
        {
            // Address variants only suggest (pg_trgm over the normalized address, GIN-indexed); the choice stays with the owner.
            var floor = Math.Max(settings.SimilarityFloor, 0.3);
            var similar = await verified
                .Where(row => row.NormalizedAddress != null && EF.Functions.TrigramsAreSimilar(row.NormalizedAddress, address) &&
                              EF.Functions.TrigramsSimilarity(row.NormalizedAddress, address) >= floor)
                .OrderByDescending(row => EF.Functions.TrigramsSimilarity(row.NormalizedAddress!, address)).ThenBy(row => row.Id)
                .Take(limit).Select(row => new { Store = row, Score = (double)EF.Functions.TrigramsSimilarity(row.NormalizedAddress!, address) })
                .ToArrayAsync(ct);
            foreach (var row in similar) if (!candidates.ContainsKey(row.Store.Id)) Add(row.Store, "AddressSimilar", Math.Round(row.Score, 3));
        }
        if (candidates.Count == 0) return Unresolved(chainId, ResolutionReasons.NoStoreMatch, reasons);
        if (!reasons.Contains(ResolutionReasons.StoreConflict) && !reasons.Contains(ResolutionReasons.StoreAddressAmbiguous))
            reasons.Add(ResolutionReasons.StoreCandidatesOnly);

        var chosen = candidates.Values.OrderBy(row => row.Matches.Contains("StoreCode") ? 0 : row.Matches.Contains("Address") ? 1 : 2)
            .ThenByDescending(row => row.Similarity ?? 0).ThenBy(row => row.Store.Id).Take(limit).ToArray();
        var vats = await VatsAsync(chosen.Select(row => row.Store.LegalEntityId).OfType<Guid>().Distinct().ToArray(), ct);
        var country = await db.RetailChains.AsNoTracking().Where(row => row.Id == chainId).Select(row => row.Country).SingleAsync(ct);
        var printedVat = RetailerNormalizer.Vat(printed.VatNumber, country);
        return new ReceiptStoreResolution("Candidates", chainId, null,
            chosen.Select(row => new ReceiptStoreCandidate(row.Store.Id, row.Store.VerifiedStoreCode, row.Store.Address, row.Store.City,
                row.Matches.ToArray(), row.Store.PostalCode, row.Store.ChainId, row.Similarity,
                Evidence(row.Store, address, RetailerNormalizer.NameKey(printed.Address), postalCode, code, printedVat,
                    row.Store.LegalEntityId is { } legal && vats.TryGetValue(legal, out var vat) ? vat : null))).ToArray(),
            reasons);

        void Add(Store store, string match, double? similarity)
        {
            if (!candidates.TryGetValue(store.Id, out var entry)) candidates[store.Id] = entry = (store, [], similarity);
            entry.Matches.Add(match);
        }
    }

    /// <summary>
    /// What a store has in common with the printed facts. Each flag is true (same), false (different) or null (not comparable:
    /// one side is missing). The city is only ever positive evidence: it is found inside the whole printed address line (<paramref name="printedText"/>, name-key form). Candidates always
    /// belong to the recognized chain, so there is no chain flag.
    /// </summary>
    public static StoreEvidence Evidence(Store store, string? printedAddressKey, string? printedText, string? printedPostalCode, string? printedCode,
        string? printedVat, string? storeVat)
    {
        bool? Same(string? left, string? right) => left is null || right is null ? null : string.Equals(left, right, StringComparison.Ordinal);
        var printedCivic = AddressNormalizer.Civic(printedAddressKey);
        var storeCivic = AddressNormalizer.Civic(store.NormalizedAddress);
        var cityKey = RetailerNormalizer.NameKey(store.City);
        bool? city = cityKey is not null && printedText is not null && $" {printedText} ".Contains($" {cityKey} ", StringComparison.Ordinal)
            ? true : null;
        return new StoreEvidence(Same(printedPostalCode, RetailerNormalizer.PostalCode(store.PostalCode)), city,
            Same(printedCivic, storeCivic), Same(printedCode, RetailerNormalizer.StoreCode(store.VerifiedStoreCode)), Same(printedVat, storeVat));
    }

    private async Task<Dictionary<Guid, string>> VatsAsync(Guid[] legalEntityIds, CancellationToken ct)
        => legalEntityIds.Length == 0 ? []
            : await db.RetailerLegalEntities.AsNoTracking().Where(row => legalEntityIds.Contains(row.Id) && row.VatNumber != null)
                .ToDictionaryAsync(row => row.Id, row => row.VatNumber!, ct);

    private static ReceiptStoreResolution Matched(Guid chainId, Store store) => new("Matched", chainId, store.Id, [], []);

    private static ReceiptStoreResolution Unresolved(Guid? chainId, string reason, IReadOnlyList<string>? more = null)
        => new("Unresolved", chainId, null, [], [reason, .. more ?? []]);
}
