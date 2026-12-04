using bBasket.Domain.Catalog;

namespace bBasket.Infrastructure.Persistence;

public sealed class RetailChain
{
    public Guid Id { get; set; }
    public required string CanonicalName { get; set; }
    /// <summary><see cref="RetailerNormalizer.NameKey"/> of the canonical name: unique per country, exact lookups only (null: not computed yet).</summary>
    public string? NormalizedName { get; set; }
    public required string Country { get; set; }
    /// <summary>Normalized banner aliases used only for exact lookup.</summary>
    public string[] Aliases { get; set; } = [];
    /// <summary>Verified, or Conflicting while suspended (revoked source, curator review) and Deprecated after it.</summary>
    public CatalogStatus Status { get; set; } = CatalogStatus.Verified;
}

/// <summary>Legal operator printed on receipts. Its VAT number identifies the company, never a store.</summary>
public sealed class RetailerLegalEntity
{
    public Guid Id { get; set; }
    public required string LegalName { get; set; }
    /// <summary><see cref="RetailerNormalizer.NameKey"/> of the legal name (null: not computed yet).</summary>
    public string? NormalizedName { get; set; }
    public required string Country { get; set; }
    public string? VatNumber { get; set; }
    public CatalogStatus Status { get; set; } = CatalogStatus.Verified;
}

public sealed class Store
{
    public Guid Id { get; set; }
    public Guid ChainId { get; set; }
    public Guid? LegalEntityId { get; set; }
    public string? VerifiedStoreCode { get; set; }
    /// <summary>The address as printed or typed (never rewritten); the lookup key is <see cref="NormalizedAddress"/>.</summary>
    public string? Address { get; set; }
    public string? NormalizedAddress { get; set; }
    /// <summary>Version of the address normalizer that last evaluated <see cref="Address"/> (null: not evaluated yet).</summary>
    public string? AddressNormalizerVersion { get; set; }
    public string? City { get; set; }
    public string? PostalCode { get; set; }
    public required string Country { get; set; }
    public string? TimeZone { get; set; }
    /// <summary>
    /// <see cref="bBasket.Domain.Catalog.StoreSearchText"/> of address key, city, postal code and store code: the one trigram-indexed
    /// column of the store search. Recomputed on every insert and update (<see cref="RefreshSearchText"/>, called by SaveChanges);
    /// null only on rows written before it existed (filled by the --migrate backfill).
    /// </summary>
    public string? SearchText { get; set; }

    /// <summary>
    /// <see cref="bBasket.Domain.Catalog.StoreSearchText.Version"/> of the rule that computed <see cref="SearchText"/> (null: never
    /// computed). The --migrate backfill recomputes rows whose version differs from the current one.
    /// </summary>
    public string? SearchTextVersion { get; set; }

    /// <summary>Recomputes <see cref="SearchText"/> from the current fields, with the version of the rule used.</summary>
    public void RefreshSearchText()
    {
        SearchText = bBasket.Domain.Catalog.StoreSearchText.Of(NormalizedAddress, City, PostalCode, VerifiedStoreCode);
        SearchTextVersion = bBasket.Domain.Catalog.StoreSearchText.Version;
    }

    /// <summary>
    /// Record status: Proposed (never verified), Verified, Conflicting (suspended for curator review) or Deprecated. The released
    /// <see cref="IsVerified"/> column is kept equal to <c>Status == Verified</c> (database check constraint).
    /// </summary>
    public CatalogStatus Status { get; set; }

    /// <summary>Same as <c>Status == Verified</c>; setting it moves the status between Proposed and Verified.</summary>
    public bool IsVerified
    {
        get => Status == CatalogStatus.Verified;
        set => Status = value ? CatalogStatus.Verified : Status == CatalogStatus.Verified ? CatalogStatus.Proposed : Status;
    }

    /// <summary>The one way to write an address: printed text kept as given, key and normalizer version recomputed together.</summary>
    public void SetAddress(string? address)
    {
        Address = address;
        NormalizedAddress = AddressNormalizer.Normalize(address);
        AddressNormalizerVersion = AddressNormalizer.Version;
    }
}
