using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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

/// <summary>The merchant facts printed on a receipt (or typed by its owner). Every field is optional; nothing is ever invented.</summary>
public sealed record PrintedMerchant(string? Name, string? Address, string? VatNumber = null, string? StoreCode = null,
    string? PostalCode = null);

/// <summary>
/// Deterministic store resolution from the printed merchant facts of a draft (no AI): the chain comes from an exact chain alias or
/// canonical name; a store is assigned only through a verified store code inside that chain, or through the unique exact
/// <see cref="AddressNormalizer"/> key of that chain. Anything else (address variants, ambiguity, conflicts) is returned as
/// candidates with evidence flags and never assigned: pg_trgm proposes, it never decides. A VAT number belongs to a legal entity
/// that can operate many stores and chains, so it only qualifies a candidate and never identifies a store.
/// </summary>
public sealed partial class StoreResolver(BasketDbContext db, IOptions<StoreResolverOptions>? options = null)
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
        var name = Key(printed.Name);
        if (name is null) return Unresolved(null, ResolutionReasons.NoMerchantName);
        var chains = await ChainLookup.FindAsync(db, name, null, ct);
        if (chains.Length == 0) return Unresolved(null, ResolutionReasons.UnknownChain);
        if (chains.Length > 1) return Unresolved(null, ResolutionReasons.AmbiguousChain);
        var chainId = chains[0];

        var code = printed.StoreCode?.Trim().ToUpperInvariant();
        if (code is { Length: 0 }) code = null;
        var address = AddressNormalizer.Normalize(printed.Address);
        var postalCode = RetailerKeys.PostalCode(printed.PostalCode);
        var limit = Limit;
        var verified = db.Stores.AsNoTracking().Where(row => row.IsVerified && row.ChainId == chainId);
        var byCode = code is not null
            ? await verified.Where(row => row.VerifiedStoreCode == code).OrderBy(row => row.Id).Take(limit).ToArrayAsync(ct) : [];
        var exactAddress = address is not null
            ? await verified.Where(row => row.NormalizedAddress == address).OrderBy(row => row.Id).Take(limit).ToArrayAsync(ct) : [];
        // A different printed postal code on a store that has one is a different place, even when the street text is equal.
        var byAddress = exactAddress.Where(row => postalCode is null || row.PostalCode is null || row.PostalCode == postalCode).ToArray();

        var reasons = new List<string>();
        // The printed code is unique inside a chain; a different store at the same address is a conflict, not a tie-break.
        if (byCode.Length == 1 && (byAddress.Length == 0 || byAddress.All(row => row.Id == byCode[0].Id)))
            return Matched(chainId, byCode[0]);
        if (byCode.Length == 0 && byAddress.Length == 1) return Matched(chainId, byAddress[0]);
        if (byCode.Length >= 1 && byAddress.Any(row => byCode.All(coded => coded.Id != row.Id))) reasons.Add(ResolutionReasons.StoreConflict);
        else if (byCode.Length == 0 && byAddress.Length > 1) reasons.Add(ResolutionReasons.StoreAddressAmbiguous);
        if (code is not null && byCode.Length == 0) reasons.Add(ResolutionReasons.StoreCodeUnknown);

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
        var printedVat = RetailerKeys.Vat(printed.VatNumber, country);
        return new ReceiptStoreResolution("Candidates", chainId, null,
            chosen.Select(row => new ReceiptStoreCandidate(row.Store.Id, row.Store.VerifiedStoreCode, row.Store.Address, row.Store.City,
                row.Matches.ToArray(), row.Store.PostalCode, row.Store.ChainId, row.Similarity,
                Evidence(row.Store, chainId, address, postalCode, code, printedVat,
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
    /// one side is missing). The city is only ever positive evidence: it is found inside the printed address text.
    /// </summary>
    public static StoreEvidence Evidence(Store store, Guid chainId, string? printedAddressKey, string? printedPostalCode,
        string? printedCode, string? printedVat, string? storeVat)
    {
        bool? Same(string? left, string? right) => left is null || right is null ? null : string.Equals(left, right, StringComparison.Ordinal);
        var storeAddress = store.NormalizedAddress;
        var printedCivic = AddressNormalizer.Civic(printedAddressKey);
        var storeCivic = AddressNormalizer.Civic(storeAddress);
        var cityKey = AddressNormalizer.Normalize(store.City);
        bool? city = cityKey is not null && printedAddressKey is not null && $" {printedAddressKey} ".Contains($" {cityKey} ", StringComparison.Ordinal)
            ? true : null;
        return new StoreEvidence(store.ChainId == chainId, Same(printedPostalCode, RetailerKeys.PostalCode(store.PostalCode)), city,
            Same(printedCivic, storeCivic), Same(printedCode, store.VerifiedStoreCode?.Trim().ToUpperInvariant()), Same(printedVat, storeVat));
    }

    private async Task<Dictionary<Guid, string>> VatsAsync(Guid[] legalEntityIds, CancellationToken ct)
        => legalEntityIds.Length == 0 ? []
            : await db.RetailerLegalEntities.AsNoTracking().Where(row => legalEntityIds.Contains(row.Id) && row.VatNumber != null)
                .ToDictionaryAsync(row => row.Id, row => row.VatNumber!, ct);

    private static ReceiptStoreResolution Matched(Guid chainId, Store store) => new("Matched", chainId, store.Id, [], []);

    private static ReceiptStoreResolution Unresolved(Guid? chainId, string reason, IReadOnlyList<string>? more = null)
        => new("Unresolved", chainId, null, [], [reason, .. more ?? []]);

    /// <summary>
    /// Uppercase, accents removed, punctuation folded to single spaces; equality only. Mirrors the retailer catalog key
    /// (Api <c>RetailerText.Key</c>) that normalizes chain names and aliases at write time: keep both in sync. Store addresses use
    /// <see cref="AddressNormalizer"/> instead.
    /// </summary>
    internal static string? Key(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value) || value.Any(char.IsControl)) return null;
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(char.IsLetterOrDigit(character) ? char.ToUpperInvariant(character) : ' ');
        }
        var key = Spaces().Replace(builder.ToString(), " ").Trim();
        return key.Length == 0 ? null : key;
    }

    [GeneratedRegex(" {2,}")]
    private static partial Regex Spaces();
}

/// <summary>Normalizers of the small retailer facts compared as text (the VAT number and the postal code).</summary>
public static class RetailerKeys
{
    public static string? PostalCode(string? value)
    {
        value = value?.Replace(" ", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>Normalizes a printed VAT number: separators dropped and a matching country prefix removed. Null when not plausible.</summary>
    public static string? Vat(string? value, string country)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var vat = new string(value.ToUpperInvariant().Where(character => character is not (' ' or '.' or '-' or '/')).ToArray());
        if (vat.Length > 2 && vat.StartsWith(country, StringComparison.Ordinal)) vat = vat[2..];
        return vat.Length is >= 2 and <= 20 && vat.All(char.IsAsciiLetterOrDigit) ? vat : null;
    }
}

/// <summary>Exact chain lookup by normalized name or alias; shared by the resolver and the retailer approval (one definition of "same chain").</summary>
public static class ChainLookup
{
    /// <summary>Chains whose normalized alias or canonical name equals <paramref name="key"/> (optionally in one country).</summary>
    public static async Task<Guid[]> FindAsync(BasketDbContext db, string key, string? country, CancellationToken ct)
    {
        // Banner aliases are stored normalized (equality only); the canonical name has no normalized column, so the database
        // narrows by the first printed word and the exact comparison runs on the few rows returned.
        var scoped = db.RetailChains.AsNoTracking().Where(row => country == null || row.Country == country);
        var byAlias = await scoped.Where(row => row.Aliases.Contains(key)).OrderBy(row => row.Id).Select(row => row.Id).Take(5).ToArrayAsync(ct);
        var first = key.Split(' ')[0];
        var rows = await scoped.Where(row => EF.Functions.ILike(row.CanonicalName, "%" + EscapeLike(first) + "%", "\\"))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.CanonicalName }).Take(200).ToArrayAsync(ct);
        return byAlias.Concat(rows.Where(row => StoreResolver.Key(row.CanonicalName) == key).Select(row => row.Id)).Distinct().Order().ToArray();
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
