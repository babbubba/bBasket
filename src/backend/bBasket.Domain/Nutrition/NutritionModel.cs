using System.Text.Json.Serialization;

namespace bBasket.Domain.Nutrition;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NutritionBasisKind { Per100g, Per100ml, Portion, Per100gDrained }

/// <summary>
/// How a printed number must be read: Exact (a value, zero included), LessThan (only a bound, "&lt; 0.5 g"), Trace and
/// Unknown (no number at all). Trace and Unknown are never zero and a missing value is never zero.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NutritionQualifier { Exact, LessThan, Trace, Unknown }

// ---- Input as typed by the owner (or, later, produced by the extractor) ----------------------------------------

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NutritionValueInput(string? Nutrient, decimal? Value, decimal? Bound, string? Unit, string? Qualifier,
    string? OriginalText);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NutritionBasisInput(string? Kind, decimal? BaseQuantity, string? BaseUnit, string? Label,
    NutritionValueInput[]? Values);

/// <summary>One nutrition table: several columns (bases), each with its own values. Validity is the label/revision date.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NutritionDraftInput(DateOnly? ValidFrom, NutritionBasisInput[]? Bases);

// ---- Validated, normalized data (what is stored in a draft and in a proposal payload) ----------------------------

public sealed record NutritionValueData(string Nutrient, decimal? Value, decimal? Bound, string Unit, NutritionQualifier Qualifier,
    string? OriginalText);

/// <summary>A column of the table. A Portion may have no declared denominator (both base fields null): it is never guessed.</summary>
public sealed record NutritionBasisData(NutritionBasisKind Kind, decimal? BaseQuantity, string? BaseUnit, string? Label,
    NutritionValueData[] Values);

public sealed record NutritionProfileData(DateOnly? ValidFrom, NutritionBasisData[] Bases);

/// <summary>A plausibility concern on one basis. Never an error: the printed label wins over our expectation.</summary>
public sealed record NutritionWarning(string Code, string Basis, string Nutrient);

public sealed record NutritionValidationResult(NutritionProfileData Profile, NutritionWarning[] Warnings);

/// <summary>A rule broken by the input; <see cref="Code"/> is a stable machine-readable problem code.</summary>
public sealed class NutritionValidationException(string code) : Exception(code)
{
    public string Code { get; } = code;
}
