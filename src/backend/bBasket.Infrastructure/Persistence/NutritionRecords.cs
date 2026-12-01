using bBasket.Domain.Nutrition;

namespace bBasket.Infrastructure.Persistence;

public enum NutritionOrigin { Manual, Photo }

/// <summary>Stored status of a private capture. Review progress is read from the proposal bundle, not copied here.</summary>
public enum NutritionCaptureStatus { Draft, Submitted, Discarded }

/// <summary>
/// Global (no workspace) nutrition of one product, optionally of one format, as a versioned series. Verified versions are
/// immutable (a database trigger refuses changes to their content); a newer version closes the previous one's validity.
/// A profile is never extended to another format or recipe.
/// </summary>
public sealed class NutritionProfile
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public Guid? FormatId { get; set; }
    public int Version { get; set; } = 1;
    public CatalogStatus Status { get; set; }
    public DateOnly ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    /// <summary>How the table was captured (Manual or Photo): provenance kind only, never a reference to the private source.</summary>
    public NutritionOrigin SourceKind { get; set; }
}

/// <summary>A column of the table: per 100 g, per 100 ml or a portion with a declared (or absent) denominator.</summary>
public sealed class NutritionBasis
{
    public Guid Id { get; set; }
    public Guid ProfileId { get; set; }
    public int Position { get; set; }
    public NutritionBasisKind Kind { get; set; }
    public decimal? BaseQuantity { get; set; }
    public string? BaseUnit { get; set; }
    public string? Label { get; set; }
}

public sealed class NutritionValue
{
    public Guid Id { get; set; }
    public Guid BasisId { get; set; }
    public required string Nutrient { get; set; }
    public decimal? Value { get; set; }
    public decimal? Bound { get; set; }
    public required string Unit { get; set; }
    public NutritionQualifier Qualifier { get; set; }
    public string? OriginalText { get; set; }
}

/// <summary>
/// Private nutrition capture of one workspace: manual or from photos (T31). The draft table lives in <see cref="DraftJson"/>
/// (a validated <see cref="NutritionProfileData"/>, replaced as a whole on every save). It is readable only by its
/// workspace; submitting it creates a private Nutrition proposal bundle for curator review.
/// </summary>
public sealed class NutritionCapture : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    /// <summary>The validated global product, or null while the product is still only a private proposal.</summary>
    public Guid? ProductId { get; set; }
    public Guid? ProposalId { get; set; }
    public Guid? FormatId { get; set; }
    public NutritionCaptureStatus Status { get; set; }
    public NutritionOrigin Origin { get; set; }
    /// <summary>Extraction job of a photo capture (T31); null for the manual path.</summary>
    public Guid? JobId { get; set; }
    public required string DraftJson { get; set; }
    public long Version { get; set; } = 1;
    public Guid? BundleId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
}

/// <summary>Private label photo of a capture (same object storage and metadata as receipt pages); never part of a global DTO.</summary>
public sealed class NutritionImage : IWorkspaceOwned
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid CaptureId { get; set; }
    public int PageIndex { get; set; }
    public required ReceiptImageData Data { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}
