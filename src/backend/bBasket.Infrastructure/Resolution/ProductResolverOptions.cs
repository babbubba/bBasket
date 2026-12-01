using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace bBasket.Infrastructure.Resolution;

/// <summary>
/// ProductResolver tuning. Configuration section <c>Resolution:Product</c>: <c>BatchSize</c> (default 10, 1..20) lines per
/// specialist call. Smaller batches keep the answer short enough for the output cap and make one bad item cost less.
/// The call budget of the job (<c>Extraction:Budget:ResolutionCalls</c>) pays for the calls: a smaller batch serves fewer lines per call.
/// </summary>
public sealed record ProductResolverOptions(int BatchSize = ProductResolverOptions.DefaultBatchSize)
{
    public const string SectionName = "Resolution:Product";
    public const int DefaultBatchSize = 10;
    /// <summary>Hard ceiling: the harness accepts at most 20 subjects per request.</summary>
    public const int MaxBatchSize = 20;

    public static ProductResolverOptions Default { get; } = new();

    public static ProductResolverOptions From(IConfiguration? configuration)
    {
        if (configuration is null) return Default;
        var text = configuration.GetSection(SectionName)[nameof(BatchSize)];
        if (string.IsNullOrEmpty(text)) return Default;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var size))
            throw new InvalidOperationException($"{SectionName}:{nameof(BatchSize)} must be an integer.");
        return new ProductResolverOptions(size).Validate();
    }

    public ProductResolverOptions Validate()
        => BatchSize is < 1 or > MaxBatchSize
            ? throw new InvalidOperationException($"{SectionName}:{nameof(BatchSize)} must be between 1 and {MaxBatchSize}.")
            : this;
}
