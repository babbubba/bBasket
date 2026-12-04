using System.Globalization;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace bBasket.Api.Catalog;

/// <summary>
/// What a curator approval does for a Nutrition proposal: a new Verified version in the (product, format) series. The
/// previous open version keeps its values and only gets its validity closed; the product row lock serializes version
/// numbering and the closing of the predecessor. Verified content is immutable (also enforced by a database trigger).
/// </summary>
internal static class NutritionApproval
{
    public static async Task CreateAsync(BasketDbContext db, Guid id, NutritionPayload payload, DateOnly today,
        Func<CancellationToken, Task> save, CancellationToken ct)
    {
        var productId = payload.Product.Id ?? throw new CatalogApiException(422, "unknown_catalog_reference");
        var formatId = payload.Format?.Id;
        await CatalogRecordSql.LockAsync(db, ProposalTargetType.CommercialProduct, productId, exclusive: true, ct);

        var validFrom = payload.Profile.ValidFrom ?? today;
        var series = db.NutritionProfiles.Where(row => row.ProductId == productId && row.FormatId == formatId);
        var version = (await series.MaxAsync(row => (int?)row.Version, ct) ?? 0) + 1;
        var open = await series.SingleOrDefaultAsync(row => row.Status == CatalogStatus.Verified && row.ValidTo == null, ct);
        if (open is not null)
        {
            if (open.ValidFrom > validFrom) throw new CatalogApiException(422, "validity_before_current");
            open.ValidTo = validFrom;
            // Closed before the successor exists: at most one open Verified version per series at any statement.
            await save(ct);
        }

        var profile = new NutritionProfile
        {
            Id = id, ProductId = productId, FormatId = formatId, Version = version, Status = CatalogStatus.Proposed,
            ValidFrom = validFrom, SourceKind = Enum.Parse<NutritionOrigin>(payload.SourceKind)
        };
        db.NutritionProfiles.Add(profile);
        var position = 0;
        foreach (var basis in payload.Profile.Bases)
        {
            var basisId = Guid.NewGuid();
            db.NutritionBases.Add(new NutritionBasis
            {
                Id = basisId, ProfileId = id, Position = position++, Kind = basis.Kind, BaseQuantity = basis.BaseQuantity,
                BaseUnit = basis.BaseUnit, Label = basis.Label
            });
            db.NutritionValues.AddRange(basis.Values.Select(value => new NutritionValue
            {
                Id = Guid.NewGuid(), BasisId = basisId, Nutrient = value.Nutrient, Value = value.Value, Bound = value.Bound,
                Unit = value.Unit, Qualifier = value.Qualifier, OriginalText = value.OriginalText
            }));
        }
        await save(ct);
        profile.Status = CatalogStatus.Verified;
    }

    /// <summary>Curator-facing one-liner in Italian: columns and value counts only (the client shows the type label before it).</summary>
    public static string Describe(NutritionPayload payload)
        => string.Join(", ", payload.Profile.Bases.Select(basis =>
            basis.Kind switch
            {
                NutritionBasisKind.Per100g => "per 100 g",
                NutritionBasisKind.Per100ml => "per 100 ml",
                NutritionBasisKind.Per100gDrained => "per 100 g sgocciolati",
                _ => "porzione" + (basis.BaseQuantity is { } quantity ? $" {ProposalReview.Quantity(quantity)} {basis.BaseUnit}" : basis.Label is null ? "" : $" {basis.Label}")
            } +
            (basis.Values.Length == 1 ? " (1 valore)" : $" ({basis.Values.Length.ToString(CultureInfo.InvariantCulture)} valori)")));
}
