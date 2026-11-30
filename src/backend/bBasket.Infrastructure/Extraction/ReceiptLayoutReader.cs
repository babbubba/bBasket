using System.Globalization;
using System.Text.RegularExpressions;
using bBasket.Infrastructure.Ai;

namespace bBasket.Infrastructure.Extraction;

/// <summary>
/// Reads the native layout annotation of the transcriber: blocks of <c>image_index=0 label [x0, y0, x1, y1]</c>
/// followed by printed content, coordinates on a 0..1000 grid. Text is kept as printed; OTSL table markup is reduced to
/// one line per table row. Lines of a multi-line region get an even share of the region height, an estimate of position.
/// </summary>
internal static class ReceiptLayoutReader
{
    internal const string Labels = "text title list table table_caption table_footnote image image_block image_caption " +
        "image_footnote chart equation formula_number code code_caption code_footnote algorithm aside_text ref_text phonetic " +
        "page_header page_footer page_number page_footnote";
    private const int MaxLines = 400;
    private const int MaxLineLength = 512;
    private static readonly HashSet<string> KnownLabels = Labels.Split(' ').ToHashSet(StringComparer.Ordinal);
    // Descriptions of pictures are written by the model, not printed on the receipt.
    private static readonly HashSet<string> Described = ["image", "image_block", "chart"];
    private static readonly Regex Header = new(@"^image_index=0 ([a-z_]+) \[(\d{1,4}),\s*(\d{1,4}),\s*(\d{1,4}),\s*(\d{1,4})\]$",
        RegexOptions.CultureInvariant);
    private static readonly Regex Blocks = new(@"\r?\n[ \t]*\r?\n", RegexOptions.CultureInvariant);
    private static readonly Regex TableMarkup = new(@"</?(?:fcel|ecel|lcel|ucel|xcel|ched|rhed|srow|otsl)>", RegexOptions.CultureInvariant);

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
            var content = label == "table"
                ? string.Join('\n', rows.Skip(1)).Split(["<nl>", "\n"], StringSplitOptions.None).Select(row => TableMarkup.Replace(row, " "))
                : rows.Skip(1);
            var printed = content.Select(row => Regex.Replace(row, @"\s+", " ").Trim()).Where(row => row.Length > 0).ToArray();
            var valid = corner[2] <= 1000 && corner[3] <= 1000 && corner[0] < corner[2] && corner[1] < corner[3];
            if (printed.Length == 0 || !valid) incomplete = true;
            for (var index = 0; index < printed.Length; index++)
            {
                if (printed[index].Length > MaxLineLength || printed[index].Any(character => char.IsControl(character)) ||
                    lines.Count == MaxLines)
                {
                    return AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.ContextLimit));
                }
                lines.Add(new AiLayoutLine(printed[index], valid ? Share(corner, index, printed.Length) : null));
            }
        }
        return lines.Count == 0 ? AiResult<AiReceiptLayout>.Fail(new AiFailure(AiFailureCode.MalformedOutput))
            : AiResult<AiReceiptLayout>.Success(new AiReceiptLayout(lines, incomplete));
    }

    private static AiBoundingBox Share(int[] corner, int index, int count)
    {
        decimal height = corner[3] - corner[1];
        var top = corner[1] + height * index / count;
        return new AiBoundingBox(corner[0] / 1000m, top / 1000m, (corner[2] - corner[0]) / 1000m, height / count / 1000m);
    }
}
