using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// Deterministic store resolution from the printed merchant facts of a draft (T19 rules, no AI): the chain comes from an exact
/// chain alias or canonical name; a store is assigned only through a verified store code inside that chain, or through the
/// unique exact normalized address of that chain. Anything else is returned as candidates and never assigned. A VAT number
/// belongs to a legal entity that can operate many stores and chains, so it never identifies a store.
/// </summary>
internal sealed partial class StoreResolver(BasketDbContext db)
{
    private const int CandidateLimit = 10;

    public async Task<ReceiptStoreResolution> ResolveAsync(ReceiptDraft draft, string? printedStoreCode, CancellationToken ct)
    {
        if (draft.StoreId is { } existing)
        {
            // A store the owner already chose is never replaced; its chain still scopes the alias lookup.
            var chain = await db.Stores.AsNoTracking().Where(row => row.Id == existing).Select(row => (Guid?)row.ChainId)
                .SingleOrDefaultAsync(ct);
            return new ReceiptStoreResolution("Preserved", chain, existing, [], []);
        }

        var name = Key(draft.MerchantName);
        if (name is null) return Unresolved(null, ResolutionReasons.NoMerchantName);
        var chains = await FindChainsAsync(name, ct);
        if (chains.Length == 0) return Unresolved(null, ResolutionReasons.UnknownChain);
        if (chains.Length > 1) return Unresolved(null, ResolutionReasons.AmbiguousChain);
        var chainId = chains[0];

        var code = printedStoreCode?.Trim().ToUpperInvariant();
        var address = Key(draft.MerchantAddress);
        var verified = db.Stores.AsNoTracking().Where(row => row.IsVerified && row.ChainId == chainId);
        var byCode = code is { Length: > 0 }
            ? await verified.Where(row => row.VerifiedStoreCode == code).OrderBy(row => row.Id).Take(CandidateLimit).ToArrayAsync(ct) : [];
        var byAddress = address is not null
            ? await verified.Where(row => row.NormalizedAddress == address).OrderBy(row => row.Id).Take(CandidateLimit).ToArrayAsync(ct) : [];

        // The printed code is unique inside a chain; a different store at the same address is a conflict, not a tie-break.
        if (byCode.Length == 1 && (byAddress.Length == 0 || byAddress.All(row => row.Id == byCode[0].Id)))
            return Matched(chainId, byCode[0]);
        if (byCode.Length == 0 && byAddress.Length == 1) return Matched(chainId, byAddress[0]);

        var candidates = new Dictionary<Guid, (Store Store, List<string> Matches)>();
        foreach (var store in byCode) Add(store, "StoreCode");
        foreach (var store in byAddress) Add(store, "Address");
        if (candidates.Count == 0) return Unresolved(chainId, ResolutionReasons.NoStoreMatch);
        return new ReceiptStoreResolution("Candidates", chainId, null,
            candidates.Values.Select(row => new ReceiptStoreCandidate(row.Store.Id, row.Store.VerifiedStoreCode, row.Store.Address,
                row.Store.City, row.Matches.ToArray())).Take(CandidateLimit).ToArray(), [ResolutionReasons.StoreConflict]);

        void Add(Store store, string match)
        {
            if (!candidates.TryGetValue(store.Id, out var entry)) candidates[store.Id] = entry = (store, []);
            entry.Matches.Add(match);
        }
    }

    private async Task<Guid[]> FindChainsAsync(string key, CancellationToken ct)
    {
        // Banner aliases are stored normalized (equality only); the canonical name has no normalized column, so the database
        // narrows by the first printed word and the exact comparison runs on the few rows returned.
        var byAlias = await db.RetailChains.AsNoTracking().Where(row => row.Aliases.Contains(key))
            .OrderBy(row => row.Id).Select(row => row.Id).Take(5).ToArrayAsync(ct);
        if (byAlias.Length > 0) return byAlias;
        var first = key.Split(' ')[0];
        var rows = await db.RetailChains.AsNoTracking()
            .Where(row => EF.Functions.ILike(row.CanonicalName, "%" + EscapeLike(first) + "%", "\\"))
            .OrderBy(row => row.Id).Select(row => new { row.Id, row.CanonicalName }).Take(200).ToArrayAsync(ct);
        return rows.Where(row => Key(row.CanonicalName) == key).Select(row => row.Id).ToArray();
    }

    private static ReceiptStoreResolution Matched(Guid chainId, Store store) => new("Matched", chainId, store.Id, [], []);

    private static ReceiptStoreResolution Unresolved(Guid? chainId, string reason) => new("Unresolved", chainId, null, [], [reason]);

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>
    /// Uppercase, accents removed, punctuation folded to single spaces; equality only. Mirrors the retailer catalog key
    /// (Api <c>RetailerText.Key</c>) that normalizes chain aliases and store addresses at write time: keep both in sync.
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
