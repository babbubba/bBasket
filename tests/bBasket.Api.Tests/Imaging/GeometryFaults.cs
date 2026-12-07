using System.Collections.Concurrent;
using bBasket.Infrastructure.Imaging;
using SkiaSharp;

namespace bBasket.Api.Tests.Imaging;

/// <summary>
/// Test seam of the shared host (G4c): scripted analyzer failures, keyed by the size of the analysed derivative so that a test
/// only affects its own pages. Everything else goes to the real analyzer.
/// </summary>
internal sealed class GeometryFaults
{
    private readonly ConcurrentDictionary<(int Width, int Height), int> failures = new();
    private readonly ConcurrentDictionary<(int Width, int Height), int> calls = new();

    /// <summary>The next <paramref name="count"/> analyses of a derivative of this size throw (a transient analyzer failure).</summary>
    public void FailNext(int width, int height, int count = 1) => failures[(width, height)] = count;

    public int Calls(int width, int height) => calls.GetValueOrDefault((width, height));

    public void Reset(int width, int height)
    {
        failures.TryRemove((width, height), out _);
        calls.TryRemove((width, height), out _);
    }

    internal void Before(SKBitmap derivative)
    {
        var key = (derivative.Width, derivative.Height);
        calls.AddOrUpdate(key, 1, (_, previous) => previous + 1);
        var thrown = false;
        failures.AddOrUpdate(key, 0, (_, left) =>
        {
            thrown = left > 0;
            return Math.Max(0, left - 1);
        });
        if (thrown) throw new InvalidOperationException("Scripted analyzer failure.");
    }
}

internal sealed class FaultyGeometryAnalyzer(GeometryFaults faults, IReceiptGeometryAnalyzer inner) : IReceiptGeometryAnalyzer
{
    public ReceiptGeometryAnalysis Analyze(SKBitmap derivative)
    {
        faults.Before(derivative);
        return inner.Analyze(derivative);
    }
}
