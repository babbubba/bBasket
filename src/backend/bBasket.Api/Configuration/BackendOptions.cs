using System.ComponentModel.DataAnnotations;

namespace bBasket.Api.Configuration;

public sealed class BackendOptions
{
    public const string SectionName = "Backend";

    [Required]
    [StringLength(40, MinimumLength = 1)]
    [RegularExpression("^[A-Za-z][A-Za-z0-9-]*$")]
    public string ServiceName { get; init; } = "bBasket";
}
