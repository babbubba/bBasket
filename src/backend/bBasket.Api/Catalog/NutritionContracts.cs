using System.Text.Json.Serialization;
using bBasket.Domain.Nutrition;

namespace bBasket.Api.Catalog;

// ---- Global read (approved profiles only: no private source, capture, image or workspace reference) ----------------

internal sealed record NutritionValueView(string Nutrient, decimal? Value, decimal? Bound, string Unit, string Qualifier,
    string? OriginalText);

internal sealed record NutritionBasisView(string Kind, decimal? BaseQuantity, string? BaseUnit, string? Label, NutritionValueView[] Values);

/// <summary>
/// One approved version of the nutrition table of a product (or of one of its formats). The previous version of the
/// same series keeps its own values and a closed validity; nothing is ever extended to another format or recipe.
/// </summary>
internal sealed record NutritionProfileView(Guid Id, Guid ProductId, Guid? FormatId, int Version, string Status, DateOnly ValidFrom,
    DateOnly? ValidTo, string SourceKind, NutritionBasisView[] Bases);

// ---- Private captures of the caller's workspace --------------------------------------------------------------------

/// <summary>
/// Starts a manual capture for a validated global product (<c>ProductId</c>, optionally one of its formats) or for a
/// product that is still only a private proposal (<c>ProposalId</c>). The draft table may be empty or incomplete.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record NutritionCaptureInput(Guid? ProductId, Guid? ProposalId, Guid? FormatId, NutritionDraftInput? Draft);

/// <summary>Replaces the draft table and the format of a capture that is not under review (the product cannot change).</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record NutritionCaptureUpdateInput(long? ExpectedVersion, Guid? FormatId, NutritionDraftInput? Draft);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record NutritionCaptureSubmitInput(long? ExpectedVersion);

/// <summary>
/// Owner view of a capture. <c>BundleStatus</c> is the review progress of the private proposal bundle and <c>ProfileId</c>
/// the global profile once approved. Warnings are plausibility concerns on the same basis, not errors.
/// </summary>
internal sealed record NutritionCaptureView(Guid Id, Guid? ProductId, Guid? ProposalId, Guid? FormatId, string Status, string Origin,
    long Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? SubmittedAt, Guid? BundleId, string? BundleStatus,
    Guid? ProfileId, int ImageCount, NutritionProfileData Draft, NutritionWarning[] Warnings);
