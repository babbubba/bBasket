using System.Collections.Concurrent;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace bBasket.Api.Tests.Extraction.AmountMatrix;

/// <summary>
/// EV06b: amount matrix. Every scenario x oracle mode (16 scenarios + the custom cases, 2 modes each) runs the real extraction code
/// offline on a synthetic receipt (see <see cref="AmountMatrixPipeline"/>). The active tests assert the TARGET behaviour of
/// <see cref="Expectations"/> where the current code already meets it; the gaps still open are skipped theories naming the work
/// package that closes them. Run with <c>dotnet test --filter AmountMatrix</c>; the human-readable matrix goes to the test output
/// and to <c>amount-matrix.txt</c> in the test output directory.
/// </summary>
public sealed class AmountMatrixTests(ITestOutputHelper output)
{
    private static readonly ConcurrentDictionary<string, Lazy<Task<RunResult>>> Cache = new();

    private static Task<RunResult> Run(string scenario, string mode)
        => Cache.GetOrAdd($"{scenario}/{mode}", _ => new Lazy<Task<RunResult>>(
            () => AmountMatrixPipeline.RunAsync(TranscriberAnswers.Get(scenario), mode))).Value;

    public static TheoryData<string, string> Active => Data(item => !item.IsPending);
    public static TheoryData<string, string> Every => Data(_ => true);

    public static TheoryData<string, string, string> Pending
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var item in Expectations.All.Where(item => item.IsPending)) data.Add(item.Scenario, item.Mode, item.Pending!);
            return data;
        }
    }

    private static TheoryData<string, string> Data(Func<Expectation, bool> filter)
    {
        var data = new TheoryData<string, string>();
        foreach (var item in Expectations.All.Where(filter)) data.Add(item.Scenario, item.Mode);
        return data;
    }

    private static string[] Violations(RunResult run, Expectation expectation)
        => [.. run.Rows.Where(row => !(row.Group == "Items" ? expectation.Items : expectation.Footer).Contains(row.Outcome))
            .Select(row => $"{row.Subject} ({row.Printed}): {row.Outcome} [{row.Association}] {row.Detail}")];

    private static void AssertTarget(RunResult run, Expectation expectation)
    {
        Assert.Null(run.Failure);
        var violations = Violations(run, expectation);
        Assert.True(violations.Length == 0, $"{run.Id} ({expectation.Why}):\n  {string.Join("\n  ", violations)}");
    }

    /// <summary>The target holds today: no silent loss, mis-association or double counting, only the allowed explicit outcomes.</summary>
    [Theory]
    [MemberData(nameof(Active))]
    public async Task Target_amount_behaviour_holds(string scenario, string mode)
        => AssertTarget(await Run(scenario, mode), Expectations.Get(scenario, mode));

    /// <summary>
    /// Known gaps, expected to fail until the named work package is merged. EV06c removes the Pending entry in Expectations.cs, which
    /// moves the case to the active theory above. The matrix output shows which of them already pass (PENDING-NOW-PASSES).
    /// </summary>
    [Theory(Skip = "Known gap: fails until the work package named in the theory data (WP-A, WP-B or WP-C) is merged; see Expectations.cs. EV06c flips it.")]
    [MemberData(nameof(Pending))]
    public async Task Pending_target_amount_behaviour(string scenario, string mode, string fixedBy)
    {
        _ = fixedBy;
        AssertTarget(await Run(scenario, mode), Expectations.Get(scenario, mode));
    }

    /// <summary>After WP-B (EV02, spatial-v1) every assembled purchase line carries an assessed association (Verified, or Unverified without boxes).</summary>
    [Theory]
    [MemberData(nameof(Every))]
    public async Task Pending_association_status_is_assessed(string scenario, string mode)
    {
        var run = await Run(scenario, mode);
        var allowed = Expectations.AllowedAssociations(scenario);
        var wrong = run.Rows.Where(row => row.Group == "Items" && row.Outcome == RowOutcome.Assembled && row.Association != "n/a" &&
            !allowed.Contains(row.Association)).Select(row => $"{row.Subject}: {row.Association}").ToArray();
        Assert.True(wrong.Length == 0, $"{run.Id}: expected {string.Join("/", allowed)}\n  {string.Join("\n  ", wrong)}");
    }

    [Fact]
    public void Expectations_cover_every_scenario_and_mode_once()
    {
        Assert.Equal(TranscriberAnswers.All.Length * OracleModes.All.Length, Expectations.All.Count);
        Assert.Equal(Expectations.All.Count, Expectations.All.Select(item => item.Id).Distinct().Count());
        Assert.Equal(16, TranscriberAnswers.All.Count(scenario => !TranscriberAnswers.Custom.Contains(scenario.Name)));
        Assert.All(TranscriberAnswers.Custom, name => Assert.Single(TranscriberAnswers.All, scenario => scenario.Name == name));
    }

    /// <summary>EVR1 invariant: every Verified amount is printed on its own printed row, in every scenario and oracle mode.</summary>
    [Theory]
    [MemberData(nameof(Every))]
    public async Task Every_verified_amount_is_on_its_own_printed_row(string scenario, string mode)
    {
        var run = await Run(scenario, mode);
        Assert.True((run.ForeignVerified ?? []).Count == 0, $"{run.Id}:\n  {string.Join("\n  ", run.ForeignVerified ?? [])}");
    }

    /// <summary>EVR1 (economic review H5D): the overlap row read differently by the two tiles is never Verified.</summary>
    [Theory]
    [InlineData("H5D", "both")]
    [InlineData("H5D", "desc")]
    [InlineData("H5D0", "both")]
    [InlineData("H5D0", "desc")]
    public async Task The_row_the_tiles_disagree_on_is_never_verified(string scenario, string mode)
    {
        var run = await Run(scenario, mode);
        var tonno = Assert.Single(run.Rows, row => row.Subject.StartsWith("TONNO", StringComparison.Ordinal));
        Assert.NotEqual("Verified", tonno.Association);
        Assert.Contains(tonno.Outcome, new[] { RowOutcome.Assembled, RowOutcome.Flagged });
    }

    [Fact]
    public async Task Matrix_runs_every_experiment_and_is_emitted()
    {
        var runs = new List<RunResult>();
        foreach (var expectation in Expectations.All) runs.Add(await Run(expectation.Scenario, expectation.Mode));
        var rowCount = SyntheticReceipt.Truth.Items.Count + 2;
        Assert.All(runs, run =>
        {
            Assert.Null(run.Failure);
            Assert.Equal(1, run.Segments);
            Assert.True(run.TranscriberCalls >= 1);
            Assert.Equal(rowCount, run.Rows.Count);
        });
        var text = Format(runs);
        output.WriteLine(text);
        try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "amount-matrix.txt"), text); } catch (IOException) { }
    }

    [Theory]
    [InlineData("H0")]
    [InlineData("H5D0")]
    [InlineData("ROT")]
    public async Task The_same_input_gives_the_same_outcome(string scenario)
    {
        foreach (var mode in OracleModes.All)
        {
            var again = await AmountMatrixPipeline.RunAsync(TranscriberAnswers.Get(scenario), mode);
            Assert.Equal(Signature(await Run(scenario, mode)), Signature(again));
        }
    }

    private static string Signature(RunResult run) => string.Join(";", run.Rows.Select(row => $"{row.Subject}|{row.Outcome}|{row.Association}|{row.Anomaly}"))
        + "#" + string.Join(",", run.Anomalies) + "#" + string.Join(",", run.Warnings) + "#" + run.LedgerStatus;

    // ---- human-readable matrix ----------------------------------------------------------------------------------------------

    private static string Format(IReadOnlyList<RunResult> runs)
    {
        var text = new StringBuilder();
        text.AppendLine("AMOUNT MATRIX: rows assembled / flagged / LOST / MIS-associated / DUPLICATED / foreign-unverified, ledger, anomalies, verdict");
        text.AppendLine($"{"case",-14} {"asm",3} {"flg",3} {"lost",4} {"mis",3} {"dup",3} {"for",3}  {"ledger",-12} {"due",7}/{"declared",-7} {"anom",4}  verdict / warnings");
        foreach (var run in runs)
        {
            var expectation = Expectations.Get(run.Scenario, run.Mode);
            var meets = Violations(run, expectation).Length == 0;
            var verdict = expectation.IsPending ? meets ? "PENDING-NOW-PASSES" : "PENDING " + expectation.Pending!.Split(' ')[0] : meets ? "PASS" : "FAIL";
            text.AppendLine($"{run.Id,-14} {run.Count(RowOutcome.Assembled),3} {run.Count(RowOutcome.Flagged),3} {run.Count(RowOutcome.Lost),4} " +
                $"{run.Count(RowOutcome.Mis),3} {run.Count(RowOutcome.Duplicated),3} {run.Count(RowOutcome.ForeignUnverified),3}  {run.LedgerStatus,-12} " +
                $"{run.ComputedDue?.ToString() ?? "-",7}/{run.DeclaredTotal?.ToString() ?? "-",-7} {run.Anomalies.Count,4}  {verdict} / {string.Join(",", run.Warnings)}");
        }
        text.AppendLine();
        text.AppendLine("Silent problems (lost / mis-associated / duplicated rows):");
        foreach (var run in runs)
            foreach (var row in run.Rows.Where(row => row.Outcome is RowOutcome.Lost or RowOutcome.Mis or RowOutcome.Duplicated))
                text.AppendLine($"  {run.Id,-14} {row.Subject,-26} {row.Printed,6} {row.Outcome,-10} {row.Association,-12} {row.Anomaly} | {row.Detail}");
        return text.ToString();
    }
}
