using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using bBasket.Infrastructure.Extraction;
using SkiaSharp;

namespace bBasket.Api.Tests.Extraction.AmountMatrix;

/// <summary>Kind of a printed row of the synthetic receipt. Pair = a label and a value printed on one row (footer).</summary>
internal enum RowKind { Text, Header, Row, Pair }

internal sealed record PrintedRow(RowKind Kind, string[] Cells)
{
    public string Joined => string.Join(' ', Cells.Where(cell => cell.Length > 0));
}

/// <summary>
/// Ground truth of the synthetic receipt. Used only by the oracle interpreter and by the outcome classification, never by the
/// production pipeline. Row is the index of the printed row (see <see cref="SyntheticReceipt.Rows"/>).
/// </summary>
internal sealed record TruthItem(string Desc, string? Vat, string Price, string Kind, int Row);
internal sealed record TruthAmount(string Label, string Amount, int Row);
internal sealed record Truth(string Merchant, string Address, string VatNumber, string Date, string Time, string Number,
    IReadOnlyList<TruthItem> Items, TruthAmount Total, IReadOnlyList<TruthAmount> Info, TruthAmount Payment, string PaymentMethod);

/// <summary>One transcriber element in segment pixels (box) before normalisation to the tile. Text/Role/Cells as in the JSON contract.</summary>
internal sealed record Emitted(string Text, string Role, string[]? Cells, (int X0, int Y0, int X1, int Y1)? Box);

/// <summary>
/// An invented receipt (fictional merchant, items, prices and total; nothing taken from a real document) shaped like the layouts
/// that exposed the amount-association defects: a DESCRIZIONE | IVA | Prezzo table with a discount row, a footer of label/value
/// pairs. Rendered at run time with SkiaSharp (black text on white, so the deterministic box refiner has ink to snap to); no binary
/// fixture exists.
/// </summary>
internal static class SyntheticReceipt
{
    public static readonly PrintedRow[] Rows =
    [
        new(RowKind.Text, ["BOTTEGA LUNARIA S.R.L."]),
        new(RowKind.Text, ["VIA DEI PLATANI 12 - 40100 BOLOGNA"]),
        new(RowKind.Text, ["P.IVA 09876543210"]),
        new(RowKind.Text, ["DOCUMENTO COMMERCIALE"]),
        new(RowKind.Text, ["di vendita o prestazione"]),
        new(RowKind.Header, ["DESCRIZIONE", "IVA", "Prezzo(€)"]),
        new(RowKind.Row, ["YOGURT GRECO 2X150G", "4%", "2,15"]),
        new(RowKind.Row, ["RISO CARNAROLI 1KG", "4%", "3,18"]),
        new(RowKind.Row, ["Sconto carta fedelta", "", "-0,40"]),
        new(RowKind.Row, ["OLIO EXTRAVERGINE 750ML", "4%", "7,90"]),
        new(RowKind.Row, ["SAPONE LIQUIDO MANI", "22%", "1,87"]),
        new(RowKind.Row, ["TONNO OLIO OLIVA 3X80G", "10%", "4,65"]),
        new(RowKind.Row, ["MELE GOLDEN 1,2KG", "4%", "2,34"]),
        new(RowKind.Row, ["SPAGHETTI N.5 500G", "4%", "1,05"]),
        new(RowKind.Row, ["CIOCCOLATO FONDENTE", "10%", "2,76"]),
        new(RowKind.Row, ["SPUGNE CUCINA 2PZ", "22%", "1,43"]),
        new(RowKind.Row, ["PASSATA POMODORO 700G", "4%", "1,12"]),
        new(RowKind.Pair, ["TOTALE COMPLESSIVO", "28,05"]),
        new(RowKind.Pair, ["DI CUI IVA", "2,27"]),
        new(RowKind.Pair, ["PAGAMENTO CARTA", "28,05"]),
        new(RowKind.Text, ["21-11-2026 09:37"]),
        new(RowKind.Text, ["DOCUMENTO N. 0178-0033"]),
    ];

    public static Truth Truth { get; } = BuildTruth();

    private static Truth BuildTruth()
    {
        var items = Rows.Select((row, index) => (row, index)).Where(item => item.row.Kind == RowKind.Row)
            .Select(item => new TruthItem(item.row.Cells[0], item.row.Cells[1].Length == 0 ? null : item.row.Cells[1], item.row.Cells[2],
                item.row.Cells[2].StartsWith('-') ? "Discount" : "Item", item.index)).ToArray();
        TruthAmount Pair(string label) => new(label, Rows[RowOf(label)].Cells[1], RowOf(label));
        return new Truth(Rows[0].Cells[0], Rows[1].Cells[0], "09876543210", "21-11-2026", "09:37", "0178-0033", items,
            Pair("TOTALE COMPLESSIVO"), [Pair("DI CUI IVA")], Pair("PAGAMENTO CARTA"), "Card");

        static int RowOf(string label) => Array.FindIndex(Rows, row => row.Kind == RowKind.Pair && row.Cells[0] == label);
    }

    public const int Width = 1080;
    private static readonly (int X0, int X1)[] TableColumns = [(40, 640), (690, 800), (850, 1040)];
    private static readonly (int X0, int X1)[] PairColumns = [(40, 760), (850, 1040)];
    private static readonly (int X0, int X1) FullWidth = (40, 1040);

    /// <summary>
    /// Image height and row pitch: short = one transcriber tile (1080x1400), tall = two tiles (1080x1920). The tall pitch puts a
    /// table row (TONNO) in the overlap of the two tiles, right at the cut.
    /// </summary>
    public static (int Height, int Pitch) Size(bool tall) => tall ? (1920, 80) : (1400, 60);

    public static (int Top, int Bottom) RowBand(int index, int pitch)
    {
        var top = 60 + index * pitch;
        return (top, top + (int)(pitch * 0.6));
    }

    public static (int X0, int X1)[] Columns(PrintedRow row) => row.Kind switch
    {
        RowKind.Header or RowKind.Row => TableColumns,
        RowKind.Pair => PairColumns,
        _ => [FullWidth]
    };

    /// <summary>Renders the receipt (black text on white) or a blank page of the same size (the refiner finds no ink).</summary>
    public static byte[] Render(bool tall, bool blank)
    {
        var (height, pitch) = Size(tall);
        using var bitmap = new SKBitmap(Width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        if (!blank)
        {
            // Default fonts only: the matrix must run on a Linux CI host without installed typefaces.
            using var typeface = SKFontManager.Default.MatchFamily("Consolas") ?? SKFontManager.Default.MatchFamily("Arial") ?? SKTypeface.Default;
            // The Linux native assets of SkiaSharp have no font manager (NoDependencies): the default typeface has no glyphs and
            // DrawText leaves the page blank, so the refiner would find no ink. Draw a solid block per character instead.
            var blocks = typeface.GlyphCount == 0;
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            for (var index = 0; index < Rows.Length; index++)
            {
                var row = Rows[index];
                var (top, bottom) = RowBand(index, pitch);
                var boxHeight = bottom - top;
                using var font = new SKFont(typeface, boxHeight * 0.75f);
                var baseline = top + boxHeight * 0.78f;
                var columns = Columns(row);
                for (var column = 0; column < row.Cells.Length; column++)
                {
                    var text = row.Cells[column];
                    if (text.Length == 0) continue;
                    var (x0, x1) = columns[column];
                    var rightAligned = row.Kind != RowKind.Text && column == row.Cells.Length - 1;
                    if (blocks) DrawBlocks(canvas, text, rightAligned ? x1 : x0, baseline, font.Size, rightAligned, paint);
                    else canvas.DrawText(text, rightAligned ? x1 : x0, baseline, rightAligned ? SKTextAlign.Right : SKTextAlign.Left, font, paint);
                }
            }
        }
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }

    /// <summary>
    /// Font-free ink with the footprint of a monospaced line: one block per visible character (advance 0.6 em, cap height 0.66 em
    /// above the baseline), spaces left blank. Used only where no typeface can draw glyphs.
    /// </summary>
    private static void DrawBlocks(SKCanvas canvas, string text, float x, float baseline, float size, bool rightAligned, SKPaint paint)
    {
        var advance = size * 0.6f;
        var start = rightAligned ? x - advance * text.Length : x;
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsWhiteSpace(text[index])) continue;
            var left = start + advance * index + advance * 0.1f;
            canvas.DrawRect(SKRect.Create(left, baseline - size * 0.66f, advance * 0.8f, size * 0.66f), paint);
        }
    }

    /// <summary>
    /// Printed prices of the table rows rotated by one row: the transcription of row k reads the price printed in row k-1 (the
    /// first row reads the last price). Used by the ROT scenario, a transcription that pairs every price with the wrong row.
    /// </summary>
    private static string RotatedPrice(int rowIndex)
    {
        var table = Enumerable.Range(0, Rows.Length).Where(index => Rows[index].Kind == RowKind.Row).ToArray();
        var position = Array.IndexOf(table, rowIndex);
        return Rows[table[(position + table.Length - 1) % table.Length]].Cells[^1];
    }

    /// <summary>Elements of one row in the requested style, in emission order (segment pixel boxes).</summary>
    private static IEnumerable<Emitted> Elements(PrintedRow row, int index, int pitch, string style, bool boxes)
    {
        var (top, bottom) = RowBand(index, pitch);
        var columns = Columns(row);
        (int, int, int, int)? Box(int x0, int x1) => boxes ? (x0, top, x1, bottom) : null;
        var whole = Box(columns[0].X0, columns[^1].X1);
        switch (row.Kind)
        {
            case RowKind.Text:
                yield return new(row.Joined, "Text", null, whole);
                yield break;
            case RowKind.Pair when style is "H4" or "H4C":
                for (var column = 0; column < row.Cells.Length; column++)
                    yield return new(row.Cells[column], "Text", null, Box(columns[column].X0, columns[column].X1));
                yield break;
            case RowKind.Pair:
                yield return new(row.Joined, "Text", null, whole);
                yield break;
        }
        var role = row.Kind == RowKind.Header ? "TableHeader" : "TableRow";
        switch (style)
        {
            case "H1":
                // Text = description cell only, cells = the full row: price and VAT live only in Cells.
                yield return new(row.Cells[0], role, row.Cells, whole);
                break;
            case "H2" or "H3" or "ROT":
                // Each printed cell is its own plain-text element at its own x, same y (H3 reorders them by column later).
                for (var column = 0; column < row.Cells.Length; column++)
                    if (row.Cells[column].Length > 0)
                    {
                        var text = style == "ROT" && row.Kind == RowKind.Row && column == row.Cells.Length - 1 ? RotatedPrice(index) : row.Cells[column];
                        yield return new(text, "Text", null, Box(columns[column].X0, columns[column].X1));
                    }
                break;
            default:
                yield return new(row.Joined, role, row.Cells, whole);
                break;
        }
    }

    /// <summary>
    /// The elements of the whole segment in emission order. H3: the table is read column by column (all descriptions, then all VAT
    /// cells, then all prices). H4C: the footer is read column by column (all labels, then all values).
    /// </summary>
    public static List<(int Row, Emitted Element, int Column)> Emit(string style, bool boxes, bool tall)
    {
        var (_, pitch) = Size(tall);
        var flat = new List<(int Row, Emitted Element, int Column)>();
        for (var index = 0; index < Rows.Length; index++)
        {
            var column = 0;
            foreach (var element in Elements(Rows[index], index, pitch, style, boxes)) flat.Add((index, element, column++));
        }
        if (style == "H3") flat = Reorder(flat, row => Rows[row].Kind is RowKind.Header or RowKind.Row);
        if (style == "H4C") flat = Reorder(flat, row => Rows[row].Kind == RowKind.Pair);
        return flat;
    }

    private static List<(int Row, Emitted Element, int Column)> Reorder(List<(int Row, Emitted Element, int Column)> flat, Func<int, bool> section)
    {
        var first = flat.FindIndex(item => section(item.Row));
        var block = flat.Where(item => section(item.Row)).ToList();
        var rest = flat.Where(item => !section(item.Row)).ToList();
        var columnMajor = block.GroupBy(ColumnSlot).OrderBy(group => group.Key).SelectMany(group => group.OrderBy(item => item.Row)).ToList();
        rest.InsertRange(first, columnMajor);
        return rest;

        // Slot = index of the printed cell this element is (empty cells are not emitted).
        static int ColumnSlot((int Row, Emitted Element, int Column) item) => Array.IndexOf(Rows[item.Row].Cells, item.Element.Text);
    }

    /// <summary>
    /// Canned receipt-layout-json-v1 answer of one tile: elements whose row lies fully inside the band, boxes normalised to the tile
    /// (0..1000). <paramref name="adjust"/> may rewrite an element of a given tile (tile disagreement at the cut, shifted boxes).
    /// </summary>
    public static string TileJson(List<(int Row, Emitted Element, int Column)> flat, TranscriptionBand band, int width, bool tall,
        Func<int, int, Emitted, Emitted>? adjust = null, int tileIndex = 0)
    {
        var (_, pitch) = Size(tall);
        var lines = new JsonArray();
        foreach (var (row, original, _) in flat)
        {
            var (top, bottom) = RowBand(row, pitch);
            if (top < band.Top || bottom > band.Top + band.Height) continue;
            var element = adjust?.Invoke(tileIndex, row, original) ?? original;
            JsonNode? bbox = null;
            if (element.Box is { } box)
            {
                int Normal(int value, int origin, int extent) => Math.Clamp((int)Math.Round((value - origin) * 1000m / extent, MidpointRounding.AwayFromZero), 0, 1000);
                bbox = new JsonArray(Normal(box.X0, 0, width), Normal(box.Y0, band.Top, band.Height), Normal(box.X1, 0, width), Normal(box.Y1, band.Top, band.Height));
            }
            lines.Add(new JsonObject
            {
                ["text"] = element.Text,
                ["role"] = element.Role,
                ["cells"] = element.Cells is null ? null : new JsonArray(element.Cells.Select(cell => (JsonNode)JsonValue.Create(cell)!).ToArray()),
                ["bbox"] = bbox
            });
        }
        return new JsonObject { ["lines"] = lines, ["incomplete"] = false }.ToJsonString(new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    /// <summary>
    /// Canned native receipt-layout-v1 answer for one tile: one text region per plain row and one OTSL table region for the item
    /// table, coordinates normalised to the tile. The native reader builds Text by joining the cells.
    /// </summary>
    public static string NativeTile(TranscriptionBand band, int width, bool tall)
    {
        var (_, pitch) = Size(tall);
        int Ny(int y) => Math.Clamp((int)Math.Round((y - band.Top) * 1000m / band.Height), 0, 1000);
        int Nx(int x) => Math.Clamp((int)Math.Round(x * 1000m / width), 0, 1000);
        var blocks = new List<string>();
        var tableRows = new List<string>();
        int? tableTop = null, tableBottom = null;
        void Flush()
        {
            if (tableRows.Count == 0) return;
            blocks.Add($"image_index=0 table [{Nx(40)}, {Ny(tableTop!.Value)}, {Nx(1040)}, {Ny(tableBottom!.Value)}]\n<otsl>{string.Join("", tableRows)}</otsl>");
            tableRows.Clear();
            tableTop = tableBottom = null;
        }
        for (var index = 0; index < Rows.Length; index++)
        {
            var row = Rows[index];
            var (top, bottom) = RowBand(index, pitch);
            if (top < band.Top || bottom > band.Top + band.Height) continue;
            if (row.Kind is RowKind.Header or RowKind.Row)
            {
                tableTop ??= top;
                tableBottom = bottom;
                var tag = row.Kind == RowKind.Header ? "<ched>" : "<fcel>";
                tableRows.Add(string.Join("", row.Cells.Select(cell => cell.Length == 0 ? "<ecel>" : tag + cell)) + "<nl>");
                continue;
            }
            Flush();
            blocks.Add($"image_index=0 text [{Nx(40)}, {Ny(top)}, {Nx(1040)}, {Ny(bottom)}]\n{row.Joined}");
        }
        Flush();
        return string.Join("\n\n", blocks);
    }
}
