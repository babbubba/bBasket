using bBasket.Infrastructure.Extraction;

namespace bBasket.Api.Tests.Extraction.AmountMatrix;

/// <summary>
/// One experiment shape: how the (fake) transcriber answers for the synthetic receipt. <see cref="Answers"/> gives the raw text of
/// the transcriber call number n (one call per tile). Native = the receipt-layout-v1 plain-text contract, otherwise the
/// receipt-layout-json-v1 contract of the cloud transcriber.
/// </summary>
internal sealed record Scenario(string Name, string Description, bool Tall, bool Blank, bool Native, Func<int, string> Answers,
    OracleQuirk Quirks = OracleQuirk.None);

/// <summary>
/// The 16 scenarios of the offline diagnostic (each run with both oracle modes = 32 experiments) plus custom cases:
/// ROT (prices paired with the wrong row), DNOTE (discount read as a Note), NULLAMT (amount null with split cells), and the EVR1
/// interpreter mistakes SKIP, HDR, INFO, DUP/DUPS, NEIGH/NEIGHS.
/// </summary>
internal static class TranscriberAnswers
{
    private static IReadOnlyList<TranscriptionBand> Bands(bool tall)
        => ReceiptExtractionBudget.Default.Transcription.Plan(SyntheticReceipt.Width, SyntheticReceipt.Size(tall).Height);

    private static Func<int, string> Json(string style, bool boxes, bool tall,
        Func<IReadOnlyList<TranscriptionBand>, Func<int, int, Emitted, Emitted>>? adjust = null)
    {
        var bands = Bands(tall);
        var flat = SyntheticReceipt.Emit(style, boxes, tall);
        var change = adjust?.Invoke(bands);
        return call => SyntheticReceipt.TileJson(flat, bands[call], SyntheticReceipt.Width, tall, change, call);
    }

    private static Func<int, string> Native(bool tall)
    {
        var bands = Bands(tall);
        return call => SyntheticReceipt.NativeTile(bands[call], SyntheticReceipt.Width, tall);
    }

    /// <summary>
    /// H5D: the item row lying in the tile overlap (TONNO) is read by both tiles with a different VAT cell ("1O%" for "10%") and
    /// boxes on opposite sides of the cut middle, so each tile's own read is assigned to the other tile by the cut.
    /// </summary>
    private static Func<IReadOnlyList<TranscriptionBand>, Func<int, int, Emitted, Emitted>> Disagree => bands =>
    {
        var row = Array.FindIndex(SyntheticReceipt.Rows, item => item.Kind == RowKind.Row && item.Cells[0].StartsWith("TONNO", StringComparison.Ordinal));
        var (_, pitch) = SyntheticReceipt.Size(true);
        var (top, bottom) = SyntheticReceipt.RowBand(row, pitch);
        var middle = (bands[1].Top + bands[0].Top + bands[0].Height) / 2;
        var center = (top + bottom) / 2;
        var half = (bottom - top) / 2;
        if (top < bands[1].Top || bottom > bands[0].Top + bands[0].Height)
            throw new InvalidOperationException("The disagreement row must lie in the tile overlap.");
        return (tile, index, element) =>
        {
            if (index != row || element.Box is not { } box) return element;
            var shiftTile = center >= middle ? 1 : 0;
            if (tile != shiftTile) return element;
            var target = center >= middle ? middle - 6 : middle + 6;
            var cells = element.Cells?.Select(cell => cell == "10%" ? "1O%" : cell).ToArray();
            return element with { Text = element.Text.Replace("10%", "1O%"), Cells = cells, Box = (box.X0, target - half, box.X1, target + half) };
        };
    };

    /// <summary>H5R/H5S: in the split-cell layout the price boxes are shifted down by a fraction of the row box height.</summary>
    private static Func<IReadOnlyList<TranscriptionBand>, Func<int, int, Emitted, Emitted>> ShiftPrices(double fraction) => _ =>
        (_, index, element) =>
        {
            var row = SyntheticReceipt.Rows[index];
            if (row.Kind is not (RowKind.Row or RowKind.Header) || element.Box is not { } box || element.Text != row.Cells[^1]) return element;
            var shift = (int)Math.Round((box.Y1 - box.Y0) * fraction);
            return element with { Box = (box.X0, box.Y0 + shift, box.X1, box.Y1 + shift) };
        };

    public static readonly Scenario[] All =
    [
        new("H0", "control: TableRow text = full printed row, cells = columns, boxes (1 tile)", false, false, false, Json("H0", true, false)),
        new("NAT", "native receipt-layout-v1 (OTSL table): Text built by joining the cells (1 tile)", false, false, true, Native(false)),
        new("H1", "TableRow/TableHeader text = description cell only, cells = [desc, IVA, prezzo] (1 tile)", false, false, false, Json("H1", true, false)),
        new("H1T", "H1 on a tall page read in 2 tiles", true, false, false, Json("H1", true, true)),
        new("H2B", "each cell its own Text element, same y / different x, emitted row by row, boxes", false, false, false, Json("H2", true, false)),
        new("H2N", "as H2B but bbox null", false, false, false, Json("H2", false, false)),
        new("H3B", "table returned column by column (all desc, all IVA, all prezzi), boxes", false, false, false, Json("H3", true, false)),
        new("H3N", "as H3B but bbox null", false, false, false, Json("H3", false, false)),
        new("H4", "footer label and value as separate adjacent boxes (items as H0)", false, false, false, Json("H4", true, false)),
        new("H4C", "footer column by column: all labels, then all values, boxes (items as H0)", false, false, false, Json("H4C", true, false)),
        new("H4CN", "as H4C but bbox null", false, false, false, Json("H4C", false, false)),
        new("H5C", "2 tiles, consistent reads (H0 rows): merge baseline", true, false, false, Json("H0", true, true)),
        new("H5D", "2 tiles, overlap row read with different text and boxes on opposite sides of the cut; ink present", true, false, false, Json("H0", true, true, Disagree)),
        new("H5D0", "as H5D on a blank page (the refiner cannot snap: models a failed refinement)", true, true, false, Json("H0", true, true, Disagree)),
        new("H5R", "split cells (H2B), price boxes shifted down by 0.45 box height; ink present", false, false, false, Json("H2", true, false, ShiftPrices(0.45))),
        new("H5S", "split cells (H2B), price boxes shifted down by 0.60 box height; ink present", false, false, false, Json("H2", true, false, ShiftPrices(0.60))),
        // Custom cases.
        new("ROT", "split cells with boxes, every price transcribed one row lower than printed (price of row k read in row k+1)", false, false, false,
            Json("ROT", true, false)),
        new("DNOTE", "H1 layout; the interpreter cites the discount row as a Note", false, false, false, Json("H1", true, false), OracleQuirk.DiscountAsNote),
        new("NULLAMT", "split cells with boxes; the interpreter answers amount = null for every Item", false, false, false, Json("H2", true, false),
            OracleQuirk.NullItemAmounts),
        // EVR1: an interpreter that errs (the assembler must name or contain every mistake, never accept it silently).
        new("SKIP", "H0; the interpreter skips the first item row", false, false, false, Json("H0", true, false), OracleQuirk.SkipFirstItem),
        new("HDR", "split cells; the interpreter cites the table header as an Item with the first price", false, false, false, Json("H2", true, false),
            OracleQuirk.HeaderAsItem),
        new("INFO", "H0; the interpreter cites the first item row as Info", false, false, false, Json("H0", true, false), OracleQuirk.FirstItemAsInfo),
        new("DUP", "H0; the second item repeats the first item's citation", false, false, false, Json("H0", true, false), OracleQuirk.DoubleCitation),
        new("DUPS", "split cells; the second item repeats the first item's citation", false, false, false, Json("H2", true, false),
            OracleQuirk.DoubleCitation),
        new("NEIGH", "H0; the first item takes the amount printed on the next row", false, false, false, Json("H0", true, false),
            OracleQuirk.NeighbourAmount),
        new("NEIGHS", "split cells; the first item takes the amount printed on the next row", false, false, false, Json("H2", true, false),
            OracleQuirk.NeighbourAmount),
    ];

    /// <summary>Names of the custom cases (not part of the 16 scenarios of the offline diagnostic).</summary>
    public static readonly string[] Custom = ["ROT", "DNOTE", "NULLAMT", "SKIP", "HDR", "INFO", "DUP", "DUPS", "NEIGH", "NEIGHS"];

    public static Scenario Get(string name) => All.Single(scenario => scenario.Name == name);
}
