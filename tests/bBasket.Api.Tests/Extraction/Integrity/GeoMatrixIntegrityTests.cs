using bBasket.Api.Tests.Extraction.AmountMatrix;
using Xunit;

namespace bBasket.Api.Tests.Extraction.Integrity;

/// <summary>
/// Permanent regression of the differential matrix of the GEO amount-integrity review 2026-12-08 (GeoProbeTests): a synthetic
/// receipt photographed tilted (±2,5-3°), with keystone, with box noise between calls (jitter), read as separate cells or whole rows,
/// with an interpreter that cites the neighbour row's amount (NEIGH), on the normalized page (G4) and on the derivative (normalization
/// off, or a close-up whose paper edges are outside the frame). Every case asserts the integrity invariants (no false Verified, no
/// double count, no silent loss, no unflagged duplicate, Reconciled only on the true total); clean readings also assert a complete,
/// reconciled draft with every article once. Open defects (R1, R2, W1) are skipped per variant with the reason in
/// <see cref="IntegrityDefects"/>.
/// </summary>
[Collection(nameof(IntegrityDatabase))]
public sealed class GeoMatrixIntegrityTests(IntegrityDatabase database)
{
    private const string Normalized = "normalized";
    private const string Derivative = "derivative";

    // Short receipt: 12 articles, paper 560x738 on an 800x1000 photo (edges visible: the analyzer may normalize).
    private static GeoShot Short(double angle, double keystone = 0) => new(800, 1000, angle, keystone);
    // Paper wider than the frame: side edges not visible, the analyzer skips and the stage reads the derivative.
    private static GeoShot Touch(double angle) => new(520, 1000, angle);
    // Long receipt: 40 articles, paper 560x1578 on a 760x2000 photo: 2 segments, the first in 2 tiles.
    private static GeoShot Long(double angle, double keystone = 0) => new(760, 2000, angle, keystone);
    // Long paper wider than the frame (close-up of a long receipt): not normalizable, 3 segments.
    private static GeoShot LongTouch(double angle) => new(520, 2000, angle);

    private static readonly Dictionary<string, GeoCase> Cases = new()
    {
        ["S-H2-a0"] = new(12, Short(0), "H2"),
        ["S-H2-a3"] = new(12, Short(3), "H2"),
        ["S-H2-a-3"] = new(12, Short(-3), "H2"),
        ["S-H2-key0.08-a1"] = new(12, Short(1, 0.08), "H2"),
        ["S-H2-key0.08-a0"] = new(12, Short(0, 0.08), "H2"),
        ["S-H0-a3"] = new(12, Short(3), "H0"),
        ["S-H2-NEIGH-a0"] = new(12, Short(0), "H2", OracleQuirk.NeighbourAmount),
        ["S-H2-NEIGH-a3"] = new(12, Short(3), "H2", OracleQuirk.NeighbourAmount),
        ["S-H2-NEIGH-a-3"] = new(12, Short(-3), "H2", OracleQuirk.NeighbourAmount),
        ["S-H2-NEIGH-key0.08-a1"] = new(12, Short(1, 0.08), "H2", OracleQuirk.NeighbourAmount),
        ["T-H2-a2.5"] = new(12, Touch(2.5), "H2"),
        ["T-H2-NEIGH-a-3"] = new(12, Touch(-3), "H2", OracleQuirk.NeighbourAmount),
        ["L-H2-a0"] = new(40, Long(0), "H2"),
        ["L-H0-a0"] = new(40, Long(0), "H0"),
        ["L-H2-NEIGH-a-3"] = new(40, Long(-3), "H2", OracleQuirk.NeighbourAmount),
        ["L-H2-jit3-a2.5"] = new(40, Long(2.5), "H2", Jitter: 3),
        ["L-H0-jit3-a2.5"] = new(40, Long(2.5), "H0", Jitter: 3),
        ["L-H0-jit3-a-3"] = new(40, Long(-3), "H0", Jitter: 3),
        ["L-H0-jit5-a2.5"] = new(40, Long(2.5), "H0", Jitter: 5),
        ["L-H0-jit5-a-3"] = new(40, Long(-3), "H0", Jitter: 5),
        ["TL-H0-jit3-a2.5"] = new(40, LongTouch(2.5), "H0", Jitter: 3),
        // Review 2026-12-10 (M1): 16 px between the calls, more than half of a cell box.
        ["L-H2-jit8-a2.5"] = new(40, Long(2.5), "H2", Jitter: 8),
        ["L-H0-jit8-a2.5"] = new(40, Long(2.5), "H0", Jitter: 8),
        ["TL-H0-jit8-a2.5"] = new(40, LongTouch(2.5), "H0", Jitter: 8),
        ["TL-H0-jit3-a-3"] = new(40, LongTouch(-3), "H0", Jitter: 3),
        ["TL-H2-NEIGH-a-3"] = new(40, LongTouch(-3), "H2", OracleQuirk.NeighbourAmount),
    };

    /// <summary>
    /// A clean reading (no interpreter quirk): every article once, a complete reconciled draft on the printed total, and the
    /// integrity invariants. <paramref name="read"/> is the page the stage must have read (normalized or derivative).
    /// </summary>
    [PostgresTheory]
    [InlineData("S-H2-a0", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-a3", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-a-3", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-key0.08-a1", GeoSpace.Auto, Normalized)]
    [InlineData("S-H0-a3", GeoSpace.Auto, Normalized)]
    [InlineData("L-H2-jit3-a2.5", GeoSpace.Auto, Normalized)]
    [InlineData("L-H0-jit3-a-3", GeoSpace.Auto, Normalized)]
    [InlineData("L-H0-jit5-a2.5", GeoSpace.Auto, Normalized)]
    [InlineData("T-H2-a2.5", GeoSpace.Auto, Derivative)]
    [InlineData("S-H2-a0", GeoSpace.Derivative, Derivative)]
    [InlineData("S-H2-key0.08-a0", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H2-a0", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H0-a0", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H2-a0", GeoSpace.Auto, Normalized, Skip = IntegrityDefects.W1)]
    [InlineData("L-H0-a0", GeoSpace.Auto, Normalized, Skip = IntegrityDefects.W1)]
    public async Task Clean_reading_is_complete_and_reconciled_with_every_article_once(string name, GeoSpace space, string read)
    {
        var outcome = await RunAsync(name, space, read);
        AssertIntegrity(outcome);
        Assert.True(outcome.Lines == outcome.Items && outcome.Lost.Count == 0 && outcome.Duplicated.Count == 0,
            "Every printed article once: " + outcome);
        Assert.True(outcome.Ledger == "Reconciled" && outcome.Due == outcome.Truth && outcome.CoverageComplete,
            "A clean reading reconciles on the printed total with complete coverage: " + outcome);
    }

    /// <summary>
    /// The interpreter cites the amount printed on the next row for the first article (NEIGH), with prices in separate cells (H2):
    /// the spatial rule must not attest it. R1: on a tilted page that is not normalized it does.
    /// </summary>
    [PostgresTheory]
    [InlineData("S-H2-NEIGH-a0", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-NEIGH-a3", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-NEIGH-a-3", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-NEIGH-key0.08-a1", GeoSpace.Auto, Normalized)]
    [InlineData("L-H2-NEIGH-a-3", GeoSpace.Auto, Normalized)]
    [InlineData("S-H2-NEIGH-a0", GeoSpace.Derivative, Derivative)]
    [InlineData("T-H2-NEIGH-a-3", GeoSpace.Auto, Derivative)]
    [InlineData("TL-H2-NEIGH-a-3", GeoSpace.Auto, Derivative)]
    [InlineData("S-H2-NEIGH-a-3", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H2-NEIGH-a-3", GeoSpace.Derivative, Derivative)]
    public async Task Neighbour_amount_cited_by_the_interpreter_is_never_a_false_Verified(string name, GeoSpace space, string read)
    {
        var outcome = await RunAsync(name, space, read);
        AssertIntegrity(outcome);
    }

    /// <summary>
    /// Rows of the overlap between segments read by both calls with a few pixels of box noise (jitter): each printed row is counted
    /// once. R2: on a tilted page that is not normalized the dedup fails and the amount is counted twice.
    /// </summary>
    [PostgresTheory]
    [InlineData("L-H0-jit3-a2.5", GeoSpace.Auto, Normalized)]
    [InlineData("L-H0-jit5-a-3", GeoSpace.Auto, Normalized)]
    [InlineData("TL-H0-jit3-a2.5", GeoSpace.Auto, Derivative)]
    [InlineData("TL-H0-jit3-a-3", GeoSpace.Auto, Derivative)]
    [InlineData("L-H0-jit3-a2.5", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H0-jit3-a-3", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H0-jit5-a2.5", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H0-jit5-a-3", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H2-jit8-a2.5", GeoSpace.Derivative, Derivative)]
    [InlineData("L-H0-jit8-a2.5", GeoSpace.Derivative, Derivative)]
    [InlineData("TL-H0-jit8-a2.5", GeoSpace.Auto, Derivative)]
    public async Task Overlap_row_read_by_two_segments_is_counted_once(string name, GeoSpace space, string read)
    {
        var outcome = await RunAsync(name, space, read);
        AssertIntegrity(outcome);
        Assert.True(outcome.Due is null || outcome.Due <= outcome.Truth, "The computed due never exceeds the printed total: " + outcome);
    }

    private async Task<GeoOutcome> RunAsync(string name, GeoSpace space, string read)
    {
        var connection = database.Connection ?? throw new InvalidOperationException("BBASKET_TEST_POSTGRES is required.");
        var outcome = await GeoPipeline.RunAsync(Cases[name], space, connection);
        Assert.True(outcome.Normalized == (read == Normalized), $"{name}: expected the {read} page to be read: " + outcome);
        return outcome;
    }

    /// <summary>The invariants that must hold on every reading, clean or not.</summary>
    private static void AssertIntegrity(GeoOutcome outcome)
    {
        Assert.True(outcome.FalseVerified.Count == 0, "No amount Verified that is not the printed price: " + outcome);
        Assert.True(outcome.DoubleCounted.Count == 0, "No printed article on two lines with an amount (double count): " + outcome);
        Assert.True(outcome.SilentlyLost.Count == 0, "No article lost without an anomaly naming it: " + outcome);
        Assert.True(outcome.Duplicated.Count == 0 || outcome.Anomalies.Count > 0 || !outcome.CoverageComplete,
            "A duplicated article is never left unflagged: " + outcome);
        Assert.True(outcome.Ledger != "Reconciled" || (outcome.Due == outcome.Truth && outcome.Lines == outcome.Items),
            "Reconciled only on the printed total with every article: " + outcome);
    }
}
