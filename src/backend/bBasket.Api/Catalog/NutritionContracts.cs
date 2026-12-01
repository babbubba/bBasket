using System.Text.Json.Serialization;
using bBasket.Domain.Nutrition;
using bBasket.Infrastructure.NutritionExtraction;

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

/// <summary>Replaces the draft table and format, and can link an unassigned photo draft to a verified product.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record NutritionCaptureUpdateInput(long? ExpectedVersion, Guid? FormatId, NutritionDraftInput? Draft, Guid? ProductId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record NutritionCaptureSubmitInput(long? ExpectedVersion);

/// <summary>
/// Owner view of a capture. <c>BundleStatus</c> is the review progress of the private proposal bundle and <c>ProfileId</c>
/// the global profile once approved. Warnings are plausibility concerns on the same basis, not errors.
/// </summary>
internal sealed record NutritionCaptureView(Guid Id, Guid? ProductId, Guid? ProposalId, Guid? FormatId, string Status, string Origin,
    long Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? SubmittedAt, Guid? BundleId, string? BundleStatus,
    Guid? ProfileId, int ImageCount, NutritionProfileData Draft, NutritionWarning[] Warnings, NutritionExtractionView? Extraction,
    NutritionImageView[] Images);

/// <summary>Owner-only label photo of a capture (the EXIF-free JPEG that was sent to the model); download it with its own route.</summary>
internal sealed record NutritionImageView(Guid Id, int PageIndex, int Width, int Height);

/// <summary>
/// State of the extraction job of a photo capture: <c>Processing</c> while queued or running, <c>NeedsReview</c> when the draft
/// was filled for the owner to check, <c>Failed</c> (with a reason code) when the owner must enter the table by hand, and
/// <c>Cancelled</c> when the owner edited, submitted or discarded the capture first. The model never approves anything:
/// a filled draft still goes through the owner's submit and curator review. The report holds codes, coverage and evidence
/// only (values dropped, rows read partially, where each value was found), never model prose.
/// </summary>
internal sealed record NutritionExtractionView(string Status, string? Error, int CallsUsed, int CallBudget, DateTimeOffset UpdatedAt,
    NutritionExtractionReport? Report, long? DraftVersion);

/// <summary>One to three label photos of a photo capture (multipart <c>file</c> parts, same rules as receipt pages).</summary>
internal sealed record NutritionPhotoForm(IFormFile[] File, Guid? ProductId, Guid? ProposalId, Guid? FormatId);
