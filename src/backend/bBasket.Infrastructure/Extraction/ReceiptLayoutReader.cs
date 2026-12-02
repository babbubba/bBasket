using System.Globalization;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Reads the native layout annotation of the transcriber: blocks of <c>image_index=0 label [x0, y0, x1, y1]</c>
/// followed by printed content, coordinates on a 0..1000 grid (up to 1005 is tolerated and clamped). Text is kept as printed.
/// OTSL table markup becomes one line per table row, keeping the cells: <c>&lt;ecel&gt;</c> is an explicit empty cell,
/// <c>&lt;lcel&gt;</c>, <c>&lt;ucel&gt;</c> and <c>&lt;xcel&gt;</c> continue a neighbouring cell and keep their column slot empty, and a
/// column header (<c>&lt;ched&gt;</c>, or a header printed inside the first data row) is its own <see cref="AiLayoutRole.TableHeader"/> line.
/// Lines of a multi-line region get an even share of the region height: an estimate of position, flagged as such.
/// </summary>
internal static class ReceiptLayoutReader
{
    internal const string Labels = "text title list table table_caption table_footnote image image_block image_caption " +
        "image_footnote chart equation formula_number code code_caption code_footnote algorithm aside_text ref_text phonetic " +
        "page_header page_footer page_number page_footnote";
    private const int MaxLines = 400;
    private const int MaxLineLength = 512;
    /// <summary>The model sometimes overshoots the grid by a few units; larger values are not a position.</summary>
    private const int CoordinateTolerance = 1005;
    private static readonly HashSet<string> KnownLabels = Labels.Split(' ').ToHashSet(StringComparer.Ordinal);
    // Descriptions of pictures are written by the model, not printed on the receipt.
    private static readonly HashSet<string> Described = ["image", "image_block", "chart"];
    private static readonly Regex Header = new(@"^image_index=0 ([a-z_]+) \[(\d{1,4}),\s*(\d{1,4}),\s*(\d{1,4}),\s*(\d{1,4})\]$",
        RegexOptions.CultureInvariant);
    private static readonly Regex Blocks = new(@"\r?\n[ \t]*\r?\n", RegexOptions.CultureInvariant);
    private static readonly Regex CellTag = new(@"<(fcel|ecel|lcel|ucel|xcel|ched|rhed|srow)>", RegexOptions.CultureInvariant);
    private static readonly Regex TableWrapper = new(@"</?otsl>", RegexOptions.CultureInvariant);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);

    /// <summary>One printed row: plain text (no cells) or a table row with its cells in column order.</summary>
    private sealed record Row(AiLayoutRole Role, IReadOnlyList<string>? Cells, string PlainText)
    {
        public string Text => Cells is null ? PlainText : string.Join(' ', Cells.Where(cell => cell.Length > 0));
    }

    public static AiResult<AiReceiptLayout> Parse(string text)
    {
        var lines = new List<AiLayoutLine>();
        var incomplete = false;
        foreach (var block in Blocks.Split(text.Trim()))
        {
            var rows = block.Split('\n').Select(row => row.TrimEnd('\r')).ToArray();
            var header = Header.Match(rows[0].Trim());
            if (!header.Success || !KnownLabels.Contains(header.Groups[1].Value))
            {
                incomplete = true;
                continue;
            }
            var label = header.Groups[1].Value;
            if (Described.Contains(label)) continue;
            var corner = Enumerable.Range(2, 4).Select(index => int.Parse(header.Groups[index].ValueSpan, CultureInfo.InvariantCulture)).ToArray();
            var valid = corner.All(value => value <= CoordinateTolerance);
            if (valid)
            {
                for (var index = 0; index < corner.Length; index++) corner[index] = Math.Min(corner[index], 1000);
                valid = corner[0] < corner[2] && corner[1] < corner[3];
            }
            var printed = label == "table" ? TableRows(rows.Skip(1)) : PlainRows(rows.Skip(1));
            if (printed.Count == 0 || !valid) incomplete = true;
            var slots = Slots(printed);
            var slotCount = printed.Count == 0 ? 0 : slots[^1] + 1;
            for (var index = 0; index < printed.Count; index++)
            {
                var row = printed[index];
                var rowText = row.Text;
                if (rowText.Length > MaxLineLength || rowText.Any(character => char.IsControl(character)) || lines.Count == MaxLines)
                    return AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.ContextLimit));
                // A single printed row of its own region is a detected box; a share of a taller region is an estimate.
                lines.Add(new AiLayoutLine(rowText, valid ? Share(corner, slots[index], slotCount) : null,
                    printed.Count > 1 ? AiBoxQuality.Estimated : AiBoxQuality.Detected, row.Role, row.Cells));
            }
        }
        return lines.Count == 0 ? AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.MalformedOutput))
            : AiResult<AiReceiptLayout>.Success(new AiReceiptLayout(lines, incomplete));
    }

    private static List<Row> PlainRows(IEnumerable<string> content)
        => content.Select(row => Whitespace.Replace(row, " ").Trim()).Where(row => row.Length > 0)
            .Select(row => new Row(AiLayoutRole.Text, null, row)).ToList();

    private static List<Row> TableRows(IEnumerable<string> content)
    {
        var rows = new List<Row>();
        var tagged = new List<TableRowCells>();
        foreach (var raw in string.Join('\n', content).Split(["<nl>", "\n"], StringSplitOptions.None))
        {
            var row = ReadTableRow(raw);
            if (row is not null) tagged.Add(row);
        }
        SplitMergedHeader(tagged);
        foreach (var row in tagged) rows.Add(new Row(row.Role, row.Cells, ""));
        return rows;
    }

    private sealed record TableRowCells(AiLayoutRole Role, string[] Cells, string[] Kinds)
    {
        public bool IsSection => Kinds.Any(kind => kind == "srow");
    }

    /// <summary>
    /// One OTSL row. Every tag opens a cell and the text up to the next tag is its content; merged-cell tags and empty cells
    /// keep their column slot with an empty string. Untagged text is one cell. A row without any text is not a printed row.
    /// </summary>
    private static TableRowCells? ReadTableRow(string raw)
    {
        var parts = CellTag.Split(TableWrapper.Replace(raw, " "));
        var cells = new List<string>();
        var kinds = new List<string>();
        var lead = Whitespace.Replace(parts[0], " ").Trim();
        if (lead.Length > 0)
        {
            cells.Add(lead);
            kinds.Add("fcel");
        }
        for (var index = 1; index + 1 < parts.Length; index += 2)
        {
            kinds.Add(parts[index]);
            cells.Add(Whitespace.Replace(parts[index + 1], " ").Trim());
        }
        if (cells.All(cell => cell.Length == 0)) return null;
        var filled = Enumerable.Range(0, cells.Count).Where(index => cells[index].Length > 0).Select(index => kinds[index]).ToArray();
        var header = filled.Any(kind => kind == "ched") || filled.All(kind => kind == "rhed");
        return new TableRowCells(header ? AiLayoutRole.TableHeader : AiLayoutRole.TableRow, [.. cells], [.. kinds]);
    }

    /// <summary>
    /// The transcriber sometimes prints the column headings inside the first data row. A column whose other data rows are
    /// mostly numeric is a numeric column; words without digits in it, on that first row, are the heading of that column.
    /// They become a header row placed before the data row, which keeps its remaining cells and is empty where the cells moved.
    /// A first row without any digit is the header row itself. No text is dropped or invented.
    /// </summary>
    private static void SplitMergedHeader(List<TableRowCells> rows)
    {
        var first = rows.FindIndex(row => row.Role == AiLayoutRole.TableRow && !row.IsSection);
        if (first < 0) return;
        var others = rows.Where((row, index) => index != first && row.Role == AiLayoutRole.TableRow && !row.IsSection).ToArray();
        if (others.Length == 0) return;
        var candidate = rows[first];
        var moved = new List<int>();
        for (var column = 0; column < candidate.Cells.Length; column++)
        {
            var cell = candidate.Cells[column];
            if (cell.Length == 0 || cell.Any(char.IsDigit)) continue;
            var values = others.Where(row => column < row.Cells.Length && row.Cells[column].Length > 0)
                .Select(row => row.Cells[column]).ToArray();
            if (values.Length > 0 && values.Count(value => value.Any(char.IsDigit)) * 2 > values.Length) moved.Add(column);
        }
        if (moved.Count == 0) return;
        // A first row with not a single digit, in a table whose amounts are digits, is the heading row itself.
        if (candidate.Cells.All(cell => !cell.Any(char.IsDigit)))
        {
            rows[first] = candidate with { Role = AiLayoutRole.TableHeader };
            return;
        }
        var remaining = candidate.Cells.Select((cell, column) => moved.Contains(column) ? "" : cell).ToArray();
        if (remaining.All(cell => cell.Length == 0))
        {
            rows[first] = candidate with { Role = AiLayoutRole.TableHeader };
            return;
        }
        var heading = candidate.Cells.Select((cell, column) => moved.Contains(column) ? cell : "").ToArray();
        rows[first] = candidate with { Cells = remaining };
        rows.Insert(first, new TableRowCells(AiLayoutRole.TableHeader, heading, heading.Select(_ => "ched").ToArray()));
    }

    /// <summary>
    /// Vertical slot of each row in its region. A row that is only a multiplication sign («x», «×», «*») is a piece of the
    /// next printed row split by the transcriber (for example «6 x 0,24» read as «x» and «6 0,24»): it shares that row's slot,
    /// so it does not push every following row down by one. The row itself is kept as transcribed.
    /// </summary>
    private static int[] Slots(List<Row> printed)
    {
        var slots = new int[printed.Count];
        var slot = 0;
        for (var index = 0; index < printed.Count; index++)
        {
            slots[index] = slot;
            if (!(index + 1 < printed.Count && IsMultiplicationSign(printed[index].Text))) slot++;
        }
        return slots;
    }

    internal static bool IsMultiplicationSign(string text) => text.Trim() is "x" or "X" or "×" or "*";

    /// <summary>Box of one printed row that owns its whole region (the native single-row convention); shared with the JSON reader.</summary>
    internal static AiBoundingBox BoxOf(int[] corner) => Share(corner, 0, 1);

    private static AiBoundingBox Share(int[] corner, int index, int count)
    {
        decimal height = corner[3] - corner[1];
        var top = corner[1] + height * index / count;
        return new AiBoundingBox(corner[0] / 1000m, top / 1000m, (corner[2] - corner[0]) / 1000m, height / count / 1000m);
    }
}
