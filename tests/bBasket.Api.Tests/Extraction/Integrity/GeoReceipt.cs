using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using bBasket.Api.Tests.Extraction.AmountMatrix;
using SkiaSharp;

namespace bBasket.Api.Tests.Extraction.Integrity;

// Promoted from the GEO amount-integrity review 2026-12-08 (docs/reviews/20261208-GEO-integrity-probes/GeoGeoReceipt.cs.txt):
// an invented receipt photographed with a known projection. No real receipt, no font, no AI call; deterministic (fixed seeds).

/// <summary>3x3 projective transform (row-major), solved from four point pairs. Independent of the product Homography.</summary>
internal sealed class GeoHomography(double[] m)
{
    public double[] M { get; } = m;

    public (double X, double Y) Map(double x, double y)
    {
        var w = M[6] * x + M[7] * y + M[8];
        return ((M[0] * x + M[1] * y + M[2]) / w, (M[3] * x + M[4] * y + M[5]) / w);
    }

    public static GeoHomography FromArray(double[] values) => new([.. values]);

    /// <summary>First this, then <paramref name="next"/>.</summary>
    public GeoHomography Then(GeoHomography next)
    {
        var (a, b) = (next.M, M);
        var r = new double[9];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
                r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        return new GeoHomography(r);
    }

    public static GeoHomography FromQuad((double X, double Y)[] src, (double X, double Y)[] dst)
    {
        var a = new double[8, 9];
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = src[i];
            var (u, v) = dst[i];
            double[] r1 = [x, y, 1, 0, 0, 0, -u * x, -u * y, u];
            double[] r2 = [0, 0, 0, x, y, 1, -v * x, -v * y, v];
            for (var k = 0; k < 9; k++) { a[2 * i, k] = r1[k]; a[2 * i + 1, k] = r2[k]; }
        }
        for (var col = 0; col < 8; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 8; row++) if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col])) pivot = row;
            for (var k = 0; k < 9; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
            for (var row = 0; row < 8; row++)
            {
                if (row == col) continue;
                var f = a[row, col] / a[col, col];
                for (var k = col; k < 9; k++) a[row, k] -= f * a[col, k];
            }
        }
        var h = new double[9];
        for (var i = 0; i < 8; i++) h[i] = a[i, 8] / a[i, i];
        h[8] = 1;
        return new GeoHomography(h);
    }
}

/// <summary>One transcriber element: printed row, text, JSON role/cells and its rectangle on the paper (pixels).</summary>
internal sealed record GeoElement(int Row, string Text, string Role, string[]? Cells, double X0, double Y0, double X1, double Y1, bool IsPrice);

/// <summary>An invented receipt with <c>items</c> article rows (unique prices), a discount row, total, VAT, card payment.</summary>
internal sealed class GeoReceipt
{
    public const int PaperWidth = 560, Pitch = 30, Band = 18, Margin = 24;
    private static readonly (int X0, int X1)[] Table = [(16, 330), (350, 410), (440, 544)];
    private static readonly (int X0, int X1)[] Pair = [(16, 400), (440, 544)];
    private const float FontSize = Band * 0.75f;
    private const double Advance = FontSize * 0.6;

    private static readonly string[] Words =
    [
        "PASTA SEMOLA 500G", "LATTE INTERO 1L", "BISCOTTI FROLLINI", "CAFFE MACINATO 250G", "RISO CARNAROLI 1KG",
        "YOGURT GRECO 2X150G", "OLIO EXTRAVERGINE", "SAPONE LIQUIDO MANI", "TONNO OLIO OLIVA", "MELE GOLDEN 1,2KG",
        "SPAGHETTI N.5 500G", "CIOCCOLATO FONDENTE", "SPUGNE CUCINA 2PZ", "PASSATA POMODORO", "ACQUA NATURALE 6X",
        "PANE COMUNE KG", "UOVA FRESCHE X6", "FARINA 00 1KG", "ZUCCHERO 1KG", "SALE GROSSO 1KG"
    ];

    public PrintedRow[] Rows { get; }
    public Truth Truth { get; }
    public int PaperHeight => Margin * 2 + Rows.Length * Pitch;

    public GeoReceipt(int items)
    {
        var rows = new List<PrintedRow>
        {
            new(RowKind.Text, ["BOTTEGA LUNARIA S.R.L."]), new(RowKind.Text, ["VIA DEI PLATANI 12 - BOLOGNA"]),
            new(RowKind.Text, ["P.IVA 09876543210"]), new(RowKind.Text, ["DOCUMENTO COMMERCIALE"]),
            new(RowKind.Header, ["DESCRIZIONE", "IVA", "Prezzo(€)"])
        };
        string[] vats = ["4%", "10%", "22%"];
        var sum = 0m;
        for (var k = 0; k < items; k++)
        {
            var price = 0.95m + 0.37m * k;
            sum += price;
            rows.Add(new(RowKind.Row, [$"A{k + 1:00} {Words[k % Words.Length]}", vats[k % 3], Money(price)]));
            if (k == 1) rows.Add(new(RowKind.Row, ["SCONTO CARTA FEDELTA", "", "-0,40"]));
        }
        var total = sum - 0.40m;
        rows.Add(new(RowKind.Pair, ["TOTALE COMPLESSIVO", Money(total)]));
        rows.Add(new(RowKind.Pair, ["DI CUI IVA", "3,33"]));
        rows.Add(new(RowKind.Pair, ["PAGAMENTO CARTA", Money(total)]));
        rows.Add(new(RowKind.Text, ["21-11-2026 09:37"]));
        rows.Add(new(RowKind.Text, ["DOCUMENTO N. 0178-0033"]));
        Rows = [.. rows];
        var truthItems = Rows.Select((row, index) => (row, index)).Where(item => item.row.Kind == RowKind.Row)
            .Select(item => new TruthItem(item.row.Cells[0], item.row.Cells[1].Length == 0 ? null : item.row.Cells[1], item.row.Cells[2],
                item.row.Cells[2].StartsWith('-') ? "Discount" : "Item", item.index)).ToArray();
        TruthAmount PairOf(string label) { var at = Array.FindIndex(Rows, row => row.Kind == RowKind.Pair && row.Cells[0] == label); return new(label, Rows[at].Cells[1], at); }
        Truth = new Truth(Rows[0].Cells[0], Rows[1].Cells[0], "09876543210", "21-11-2026", "09:37", "0178-0033", truthItems,
            PairOf("TOTALE COMPLESSIVO"), [PairOf("DI CUI IVA")], PairOf("PAGAMENTO CARTA"), "Card");
    }

    public static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    public static (double Top, double Bottom) RowBand(int index) => (Margin + index * Pitch, Margin + index * Pitch + Band);

    private static (int X0, int X1)[] Columns(PrintedRow row) => row.Kind switch
    {
        RowKind.Header or RowKind.Row => Table,
        RowKind.Pair => Pair,
        _ => [(16, 544)]
    };

    /// <summary>Ink extent of one printed cell (left-aligned, or right-aligned for the last column of tables and pairs).</summary>
    private static (double X0, double X1) Ink(PrintedRow row, int column)
    {
        var (x0, x1) = Columns(row)[column];
        var width = Advance * row.Cells[column].Length;
        var right = row.Kind != RowKind.Text && column == row.Cells.Length - 1;
        return right ? (x1 - width, x1) : (x0, x0 + width);
    }

    /// <summary>Elements in emission order. H0: one element per printed row (table rows with cells). H2: every cell its own element.</summary>
    public List<GeoElement> Elements(string style)
    {
        var list = new List<GeoElement>();
        for (var index = 0; index < Rows.Length; index++)
        {
            var row = Rows[index];
            var (top, bottom) = RowBand(index);
            var filled = Enumerable.Range(0, row.Cells.Length).Where(column => row.Cells[column].Length > 0).ToArray();
            if (style == "H2" && row.Kind is RowKind.Row or RowKind.Header or RowKind.Pair)
            {
                foreach (var column in filled)
                {
                    var (x0, x1) = Ink(row, column);
                    list.Add(new(index, row.Cells[column], "Text", null, x0, top, x1, bottom, column == row.Cells.Length - 1 && row.Kind != RowKind.Header));
                }
                continue;
            }
            var (left, _) = Ink(row, filled[0]);
            var (_, right) = Ink(row, filled[^1]);
            var role = row.Kind switch { RowKind.Header => "TableHeader", RowKind.Row => "TableRow", _ => "Text" };
            list.Add(new(index, row.Joined, role, row.Kind is RowKind.Row or RowKind.Header ? row.Cells : null, left, top, right, bottom, false));
        }
        return list;
    }

    /// <summary>The paper (ink blocks, one per character, as the AmountMatrix renderer: no typeface is needed).</summary>
    public SKBitmap RenderPaper()
    {
        var bitmap = new SKBitmap(PaperWidth, PaperHeight);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(246, 244, 238));
        using var ink = new SKPaint { Color = new SKColor(28, 28, 32), IsAntialias = true };
        for (var index = 0; index < Rows.Length; index++)
        {
            var row = Rows[index];
            var (top, _) = RowBand(index);
            var baseline = (float)(top + Band * 0.78);
            for (var column = 0; column < row.Cells.Length; column++)
            {
                var text = row.Cells[column];
                if (text.Length == 0) continue;
                var (x0, _) = Ink(row, column);
                for (var c = 0; c < text.Length; c++)
                {
                    if (char.IsWhiteSpace(text[c])) continue;
                    var left = (float)(x0 + Advance * c + Advance * 0.1);
                    canvas.DrawRect(SKRect.Create(left, baseline - FontSize * 0.66f, (float)(Advance * 0.8), FontSize * 0.66f), ink);
                }
            }
        }
        return bitmap;
    }
}

/// <summary>How the paper is photographed: frame size, paper scale, rotation (degrees, + = rows descend to the right), keystone.</summary>
internal sealed record GeoShot(int FrameWidth, int FrameHeight, double Angle, double Keystone = 0, double Scale = 1, double OffsetX = 0)
{
    public GeoHomography PaperToFrame(int paperWidth, int paperHeight)
    {
        var (w, h) = (paperWidth * Scale, paperHeight * Scale);
        var r = Angle * Math.PI / 180;
        (double X, double Y) Place(double x, double y)
        {
            var (rx, ry) = (x * Math.Cos(r) - y * Math.Sin(r), x * Math.Sin(r) + y * Math.Cos(r));
            return (FrameWidth / 2.0 + OffsetX + rx, FrameHeight / 2.0 + ry);
        }
        var topHalf = w / 2 * (1 - Keystone);
        return GeoHomography.FromQuad([(0, 0), (paperWidth, 0), (paperWidth, paperHeight), (0, paperHeight)],
            [Place(-topHalf, -h / 2), Place(topHalf, -h / 2), Place(w / 2, h / 2), Place(-w / 2, h / 2)]);
    }

    /// <summary>JPEG of the photograph: textured wood background and the projected paper.</summary>
    public byte[] Render(SKBitmap paper, GeoHomography paperToFrame)
    {
        var random = new Random(11);
        using var bitmap = new SKBitmap(FrameWidth, FrameHeight);
        using (var canvas = new SKCanvas(bitmap))
        {
            var wood = new SKColor(142, 96, 58);
            canvas.Clear(wood);
            using var grain = new SKPaint { IsAntialias = true, StrokeWidth = 2 };
            for (var line = 0; line < 400; line++)
            {
                var shade = random.Next(-18, 18);
                grain.Color = new SKColor((byte)Math.Clamp(wood.Red + shade, 0, 255), (byte)Math.Clamp(wood.Green + shade, 0, 255),
                    (byte)Math.Clamp(wood.Blue + shade, 0, 255));
                var y = random.Next(0, FrameHeight);
                canvas.DrawLine(0, y, FrameWidth, y + random.Next(-30, 30), grain);
            }
            var m = paperToFrame.M;
            var matrix = new SKMatrix((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5], (float)m[6], (float)m[7], (float)m[8]);
            canvas.SetMatrix(in matrix);
            using var image = SKImage.FromBitmap(paper);
            canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            canvas.Flush();
        }
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 92);
        return encoded.ToArray();
    }
}

/// <summary>
/// The fake transcriber (receipt-layout-json-v1, cloud): for each tile it reports every element whose projected rectangle lies fully
/// inside the tile, with the axis-aligned rectangle enclosing the projected element (what a vision model draws around a slanted
/// line), normalised to the tile on the 0..1000 grid. PriceShift moves price boxes down by a share of their height (model noise).
/// </summary>
internal sealed class GeoTranscriber(IReadOnlyList<GeoElement> elements, Func<double, double, (double X, double Y)> paperToPage,
    int pageWidth, double priceShift, double jitter = 0)
{
    public List<(int Top, int Height)> Tiles { get; } = [];
    public int Calls { get; private set; }

    public (double X0, double Y0, double X1, double Y1) PageRect(GeoElement element)
    {
        var corners = new[] { paperToPage(element.X0, element.Y0), paperToPage(element.X1, element.Y0), paperToPage(element.X1, element.Y1),
            paperToPage(element.X0, element.Y1) };
        return (corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
    }

    public (double X, double Y) PageCentre(GeoElement element)
        => paperToPage((element.X0 + element.X1) / 2, (element.Y0 + element.Y1) / 2);

    public string Answer()
    {
        var call = Calls;
        var (top, height) = Tiles[Calls++];
        // Model noise between calls: every box of an even call drawn `jitter` px lower, of an odd call `jitter` px higher.
        var noise = jitter == 0 ? 0 : call % 2 == 0 ? jitter : -jitter;
        var lines = new JsonArray();
        foreach (var element in elements)
        {
            var (x0, y0, x1, y1) = PageRect(element);
            if (y0 < top || y1 > top + height) continue;
            if (element.IsPrice && priceShift != 0)
            {
                var shift = (y1 - y0) * priceShift;
                (y0, y1) = (y0 + shift, y1 + shift);
            }
            (y0, y1) = (y0 + noise, y1 + noise);
            int N(double value, double origin, double extent) => Math.Clamp((int)Math.Round((value - origin) * 1000 / extent, MidpointRounding.AwayFromZero), 0, 1000);
            lines.Add(new JsonObject
            {
                ["text"] = element.Text, ["role"] = element.Role,
                ["cells"] = element.Cells is null ? null : new JsonArray(element.Cells.Select(cell => (JsonNode)JsonValue.Create(cell)!).ToArray()),
                ["bbox"] = new JsonArray(N(x0, 0, pageWidth), N(y0, top, height), N(x1, 0, pageWidth), N(y1, top, height))
            });
        }
        return new JsonObject { ["lines"] = lines, ["incomplete"] = false }
            .ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
