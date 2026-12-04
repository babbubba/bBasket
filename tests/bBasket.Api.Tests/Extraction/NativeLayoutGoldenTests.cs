using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using SkiaSharp;
using Xunit;

namespace bBasket.Api.Tests.Extraction;

/// <summary>
/// EV06a: golden regression of the native LFM path (contract receipt-layout-v1). For each invented, synthetic OTSL answer it freezes
/// the parsed layout, the evidence of <see cref="ReceiptReferenceAssembler.Prepare"/>, the v5 prompt and the wire extraction of
/// <see cref="ReceiptReferenceAssembler.Assemble"/> for a deterministic canned interpreter answer. Golden files live in Golden/ and
/// are compared exactly (line endings are normalised to LF on both sides). To regenerate them from the current code set
/// BBASKET_REGEN_GOLDEN=1 for one run (off by default), then review the diff.
/// </summary>
public sealed class NativeLayoutGoldenTests
{
    private const string RegenVariable = "BBASKET_REGEN_GOLDEN";

    // Null-valued properties are omitted: additive optional fields (ADR-36) must not change the golden of the native path.
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static TheoryData<string> Fixtures => new(NativeLayoutGoldenFixtures.All.Select(fixture => fixture.Name));

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task Native_pipeline_matches_the_golden(string name)
    {
        var fixture = NativeLayoutGoldenFixtures.All.Single(item => item.Name == name);
        var layout = await fixture.ReadLayoutAsync();
        var evidence = ReceiptReferenceAssembler.Prepare(layout);
        Assert.NotNull(evidence);
        var answer = fixture.Answer(evidence);
        var wire = ReceiptReferenceAssembler.Assemble(evidence, answer, fixture.Geometry);

        Check(name, "layout.json", Serialize(layout));
        Check(name, "evidence.json", Serialize(new
        {
            evidence.LayoutIncomplete,
            Fragments = evidence.Fragments.Values.ToArray(),
            Tokens = evidence.Tokens.Values.ToArray(),
        }));
        Check(name, "prompt.txt", ReceiptReferenceAssembler.Prompt(evidence));
        Check(name, "answer.json", Serialize(answer));
        Check(name, "assemble.json", Serialize(wire));
    }

    [Fact]
    public void Every_golden_file_belongs_to_a_fixture()
    {
        if (Regenerating) return;
        var known = NativeLayoutGoldenFixtures.All.Select(fixture => fixture.Name).ToHashSet(StringComparer.Ordinal);
        var directory = Path.Combine(AppContext.BaseDirectory, "Extraction", "Golden");
        var stray = Directory.GetFiles(directory).Select(Path.GetFileName)
            .Where(file => file!.Contains('.') && !file.StartsWith('.') && !known.Contains(file[..file.IndexOf('.')])).ToArray();
        Assert.Empty(stray);
    }

    private static string Serialize<T>(T value) => Normalize(JsonSerializer.Serialize(value, Json));

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";

    private static bool Regenerating => Environment.GetEnvironmentVariable(RegenVariable) == "1";

    private static string SourceGoldenDirectory([CallerFilePath] string path = "")
        => Path.Combine(Path.GetDirectoryName(path)!, "Golden");

    private static void Check(string name, string suffix, string actual)
    {
        actual = Normalize(actual);
        var file = $"{name}.{suffix}";
        if (Regenerating)
        {
            Directory.CreateDirectory(SourceGoldenDirectory());
            File.WriteAllBytes(Path.Combine(SourceGoldenDirectory(), file), new UTF8Encoding(false).GetBytes(actual));
            return;
        }
        var path = Path.Combine(AppContext.BaseDirectory, "Extraction", "Golden", file);
        Assert.True(File.Exists(path), $"Golden file missing: {file}. Run once with {RegenVariable}=1 to create it.");
        var expected = Normalize(new UTF8Encoding(false).GetString(File.ReadAllBytes(path)));
        Assert.True(string.Equals(expected, actual, StringComparison.Ordinal),
            $"Golden mismatch for {file}. Review the change; regenerate with {RegenVariable}=1 only if it is intended.\n--- expected\n{expected}\n--- actual\n{actual}");
    }
}

/// <summary>Synthetic fixtures: fictional merchant, fictional items, invented prices. No real receipt content.</summary>
internal sealed record NativeLayoutGoldenFixture(string Name, Func<Task<AiReceiptLayout>> ReadLayoutAsync,
    Func<ReceiptEvidence, AiReceiptReferences> Answer, ReceiptSegmentGeometry Geometry);

internal static class NativeLayoutGoldenFixtures
{
    private static readonly ReceiptSegmentGeometry Whole = new(0, 0, 1000, 0, 1000, 1);

    // ---- helpers: resolve fragments and tokens of the prepared evidence by printed text -------------------------------------------

    /// <summary>Fragment id by text prefix, optionally the nth match ("PREFIX" or "PREFIX|1").</summary>
    private static string Frag(ReceiptEvidence evidence, string spec)
    {
        var (prefix, nth) = Split(spec);
        return evidence.Fragments.Values.Where(fragment => fragment.Text.StartsWith(prefix, StringComparison.Ordinal)).ElementAt(nth).Id;
    }

    /// <summary>Token id by "FRAGMENT-PREFIX|printed" or "FRAGMENT-PREFIX|printed|nth" (nth among the matching tokens).</summary>
    private static string Tok(ReceiptEvidence evidence, string spec)
    {
        var parts = spec.Split('|');
        var nth = parts.Length > 2 ? int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture) : 0;
        return evidence.Tokens.Values.Where(token => token.Printed == parts[1]
            && evidence.Fragments[token.FragmentId].Text.StartsWith(parts[0], StringComparison.Ordinal)).ElementAt(nth).Id;
    }

    private static (string Prefix, int Nth) Split(string spec)
    {
        var at = spec.LastIndexOf('|');
        return at < 0 ? (spec, 0) : (spec[..at], int.Parse(spec[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static AiReceiptFactRef Fact(string kind, string[] refs, string? token = null) => new(kind, refs, token);

    private static AiReceiptEventRef Ev(string kind, string[] refs, string? amount, string? quantity = null, string? unit = null,
        string? rate = null, string? method = null, string? parent = null) => new(kind, refs, amount, quantity, unit, rate, method, parent);

    private static AiReceiptLayout Parse(string otsl) => ReceiptLayoutReader.Parse(otsl).Value!;

    private static NativeLayoutGoldenFixture Single(string name, string otsl,
        Func<ReceiptEvidence, AiReceiptReferences> answer)
        => new(name, () => Task.FromResult(Parse(otsl)), answer, Whole);

    // ---- fixtures -----------------------------------------------------------------------------------------------------------------

    public static IReadOnlyList<NativeLayoutGoldenFixture> All { get; } =
    [
        TableDescVatPrice(), TableWithQuantity(), FooterLabelValueSeparate(), MultiLineItem(), DiscountNegative(), TwoTileTall(),
    ];

    /// <summary>A table with description, VAT rate and price columns under a header row; a one-line total.</summary>
    private static NativeLayoutGoldenFixture TableDescVatPrice() => Single("table_desc_vat_price", """
        image_index=0 text [300, 20, 700, 60]
        EMPORIO DELLE PROVE
        VIA DEGLI ESEMPI 7

        image_index=0 table [100, 100, 900, 260]
        <ched>DESCRIZIONE<ched>IVA<ched>PREZZO<nl>
        <fcel>PANE DI PROVA<fcel>4,0%<fcel>2,30<nl>
        <fcel>LATTE FINTO<fcel>10,0%<fcel>1,10<nl>
        <fcel>BIBITA TEST<fcel>22,0%<fcel>3,40<nl>
        <fcel>PASTA DEMO<fcel>10,0%<fcel>0,95<nl>

        image_index=0 text [100, 300, 900, 320]
        TOTALE EURO 7,75

        image_index=0 text [100, 340, 500, 360]
        05/03/2026 10:15 DOC. 0001-0042
        """,
        e => new AiReceiptReferences(
            [Fact("Merchant", [Frag(e, "EMPORIO")]), Fact("Address", [Frag(e, "VIA")]),
             Fact("Number", [Frag(e, "05/03")], Tok(e, "05/03|0001-0042")), Fact("Date", [Frag(e, "05/03")], Tok(e, "05/03|05/03/2026")),
             Fact("Time", [Frag(e, "05/03")], Tok(e, "05/03|10:15")), Fact("Currency", [Frag(e, "TOTALE")], Tok(e, "TOTALE|EURO")),
             Fact("Total", [Frag(e, "TOTALE")], Tok(e, "TOTALE|7,75"))],
            [Ev("Item", [Frag(e, "PANE")], Tok(e, "PANE|2,30"), rate: Tok(e, "PANE|4,0%")),
             Ev("Item", [Frag(e, "LATTE")], Tok(e, "LATTE|1,10"), rate: Tok(e, "LATTE|10,0%")),
             Ev("Item", [Frag(e, "BIBITA")], Tok(e, "BIBITA|3,40"), rate: Tok(e, "BIBITA|22,0%")),
             Ev("Item", [Frag(e, "PASTA")], Tok(e, "PASTA|0,95"), rate: Tok(e, "PASTA|10,0%"))]));

    /// <summary>A table with a quantity column, a unit price and an amount; a row with empty cells; a card payment.</summary>
    private static NativeLayoutGoldenFixture TableWithQuantity() => Single("table_with_quantity", """
        image_index=0 text [250, 20, 750, 60]
        BOTTEGA CAMPIONE
        PIAZZA DEI CAMPIONI 3

        image_index=0 table [80, 100, 920, 260]
        <ched>DESCRIZIONE<ched>QTA<ched>PREZZO<ched>IMPORTO<nl>
        <fcel>UOVA FINTE<fcel>3<fcel>1,20<fcel>3,60<nl>
        <fcel>MELE SINTETICHE<fcel>2,5<fcel>1,80<fcel>4,50<nl>
        <fcel>SACCHETTO<ecel><fcel>0,10<fcel>0,10<nl>

        image_index=0 text [80, 300, 920, 320]
        TOTALE COMPLESSIVO EUR 8,20

        image_index=0 text [80, 330, 920, 350]
        CARTA DI CREDITO 8,20

        image_index=0 text [80, 360, 500, 380]
        12-04-2026 17:40
        """,
        e => new AiReceiptReferences(
            [Fact("Merchant", [Frag(e, "BOTTEGA")]), Fact("Address", [Frag(e, "PIAZZA")]),
             Fact("Date", [Frag(e, "12-04")], Tok(e, "12-04|12-04-2026")), Fact("Time", [Frag(e, "12-04")], Tok(e, "12-04|17:40")),
             Fact("Currency", [Frag(e, "TOTALE")], Tok(e, "TOTALE|EUR")), Fact("Total", [Frag(e, "TOTALE")], Tok(e, "TOTALE|8,20"))],
            [Ev("Item", [Frag(e, "UOVA")], Tok(e, "UOVA|3,60"), quantity: Tok(e, "UOVA|3"), unit: Tok(e, "UOVA|1,20")),
             Ev("Item", [Frag(e, "MELE")], Tok(e, "MELE|4,50"), quantity: Tok(e, "MELE|2,5"), unit: Tok(e, "MELE|1,80")),
             Ev("Item", [Frag(e, "SACCHETTO")], Tok(e, "SACCHETTO|0,10|1")),
             Ev("AppliedPayment", [Frag(e, "CARTA")], Tok(e, "CARTA|8,20"), method: "Card")]));

    /// <summary>Plain text: labels and values of the footer are separate text regions (total, cash, change).</summary>
    private static NativeLayoutGoldenFixture FooterLabelValueSeparate() => Single("footer_label_value_separate", """
        image_index=0 text [300, 20, 700, 60]
        CAFFETTERIA IMMAGINARIA
        CORSO DELLE IDEE 21

        image_index=0 text [100, 100, 900, 220]
        CAFFE DEMO 1,20
        BRIOCHE FITTIZIA 1,70
        SUCCO PROVA 3,50
        THE FINTO 3,50

        image_index=0 text [100, 400, 300, 420]
        TOTALE

        image_index=0 text [700, 400, 900, 420]
        9,90

        image_index=0 text [100, 430, 300, 450]
        CONTANTI

        image_index=0 text [700, 430, 900, 450]
        10,00

        image_index=0 text [100, 460, 300, 480]
        RESTO

        image_index=0 text [700, 460, 900, 480]
        0,10

        image_index=0 text [100, 500, 600, 520]
        21.06.2026 08:05
        """,
        e => new AiReceiptReferences(
            [Fact("Merchant", [Frag(e, "CAFFETTERIA")]), Fact("Address", [Frag(e, "CORSO")]),
             Fact("Date", [Frag(e, "21.06")], Tok(e, "21.06|21.06.2026")), Fact("Time", [Frag(e, "21.06")], Tok(e, "21.06|08:05")),
             Fact("Total", [Frag(e, "TOTALE"), Frag(e, "9,90")], Tok(e, "9,90|9,90"))],
            [Ev("Item", [Frag(e, "CAFFE DEMO")], Tok(e, "CAFFE|1,20")), Ev("Item", [Frag(e, "BRIOCHE")], Tok(e, "BRIOCHE|1,70")),
             Ev("Item", [Frag(e, "SUCCO")], Tok(e, "SUCCO|3,50")), Ev("Item", [Frag(e, "THE")], Tok(e, "THE|3,50")),
             Ev("Tendered", [Frag(e, "CONTANTI"), Frag(e, "10,00")], Tok(e, "10,00|10,00")),
             Ev("Change", [Frag(e, "RESTO"), Frag(e, "0,10")], Tok(e, "0,10|0,10"))]));

    /// <summary>An item printed on two lines: name first, then quantity x unit price and the amount on the next line.</summary>
    private static NativeLayoutGoldenFixture MultiLineItem() => Single("multi_line_item", """
        image_index=0 text [300, 20, 700, 60]
        DELIZIE DI ESEMPIO
        VIA DELLE PROVE 99

        image_index=0 text [100, 100, 900, 220]
        FORMAGGIO DI PROVA
        0,350 kg x 12,00 EUR/kg 4,20
        SALUME DEMO STAGIONATO
        2 x 2,10 4,20
        CRACKER IMMAGINARI 1,35

        image_index=0 text [100, 300, 900, 320]
        TOTALE EURO 9,75
        """,
        e => new AiReceiptReferences(
            [Fact("Merchant", [Frag(e, "DELIZIE")]), Fact("Address", [Frag(e, "VIA")]),
             Fact("Currency", [Frag(e, "TOTALE")], Tok(e, "TOTALE|EURO")), Fact("Total", [Frag(e, "TOTALE")], Tok(e, "TOTALE|9,75"))],
            [Ev("Item", [Frag(e, "FORMAGGIO"), Frag(e, "0,350")], Tok(e, "0,350|4,20"), quantity: Tok(e, "0,350|0,350"), unit: Tok(e, "0,350|12,00")),
             Ev("Item", [Frag(e, "SALUME"), Frag(e, "2 x")], Tok(e, "2 x|4,20"), quantity: Tok(e, "2 x|2"), unit: Tok(e, "2 x|2,10")),
             Ev("Item", [Frag(e, "CRACKER")], Tok(e, "CRACKER|1,35"))]));

    /// <summary>
    /// Discounts: a leading minus, a trailing minus and a voucher; also a Discount whose reference does not exist and a payment
    /// reusing the grand-total token, so that anomalies and warnings of the assembler are frozen too.
    /// </summary>
    private static NativeLayoutGoldenFixture DiscountNegative() => Single("discount_negative", """
        image_index=0 text [300, 20, 700, 60]
        MERCATINO DEL TEST
        VICOLO DEI CAMPIONI 5

        image_index=0 table [100, 100, 900, 260]
        <fcel>SHAMPOO FINTO<fcel>22,0%<fcel>4,00<nl>
        <fcel>SCONTO 25%<lcel><fcel>-1,00<nl>
        <fcel>BISCOTTI DEMO<fcel>10,0%<fcel>2,50<nl>
        <fcel>SCONTO FEDELTA'<lcel><fcel>0,50-<nl>
        <fcel>BUONO SPESA<lcel><fcel>1,00-<nl>

        image_index=0 text [100, 300, 900, 320]
        TOTALE EURO 4,00

        image_index=0 text [100, 330, 900, 350]
        CARTA DI DEBITO 4,00
        """,
        e => new AiReceiptReferences(
            [Fact("Merchant", [Frag(e, "MERCATINO")]), Fact("Address", [Frag(e, "VICOLO")]),
             Fact("Currency", [Frag(e, "TOTALE")], Tok(e, "TOTALE|EURO")), Fact("Total", [Frag(e, "TOTALE")], Tok(e, "TOTALE|4,00"))],
            [Ev("Item", [Frag(e, "SHAMPOO")], Tok(e, "SHAMPOO|4,00"), rate: Tok(e, "SHAMPOO|22,0%")),
             Ev("Discount", [Frag(e, "SCONTO 25%")], Tok(e, "SCONTO 25%|-1,00")),
             Ev("Item", [Frag(e, "BISCOTTI")], Tok(e, "BISCOTTI|2,50"), rate: Tok(e, "BISCOTTI|10,0%")),
             Ev("Discount", [Frag(e, "SCONTO FEDELTA")], Tok(e, "SCONTO FEDELTA|0,50-")),
             Ev("Discount", [Frag(e, "BUONO")], Tok(e, "BUONO|1,00-")),
             Ev("Discount", ["L99"], Tok(e, "BUONO|1,00-")),
             Ev("AppliedPayment", [Frag(e, "CARTA")], Tok(e, "TOTALE|4,00"), method: "Card")]));

    // ---- two-tile tall receipt ----------------------------------------------------------------------------------------------------

    // A 1080x1920 segment: tiles of 1008 px overlapping by 96 px (rows 912..1008), the cut at y = 960 (as ReceiptTranscriptionTests).
    private static readonly TranscriptionBand Upper = new(0, 1008);
    private static readonly TranscriptionBand Lower = new(912, 1008);

    /// <summary>OTSL box coordinates (0..1000, tile-relative) of a printed row of the given segment pixels.</summary>
    private static string Box(string kind, int x0, int x1, int top, int bottom, TranscriptionBand tile)
        => $"image_index=0 {kind} [{x0}, {(int)Math.Round((top - tile.Top) * 1000m / tile.Height)}, {x1}, {(int)Math.Round((bottom - tile.Top) * 1000m / tile.Height)}]";

    private static readonly string UpperTile = $"""
        {Box("text", 300, 700, 40, 100, Upper)}
        OFFICINA DEL GUSTO FITTIZIA
        VIALE DEI MODELLI 15

        {Box("table", 100, 900, 150, 390, Upper)}
        <ched>ARTICOLO<ched>PREZZO<nl>
        <fcel>ZUCCHERO DI PROVA<fcel>1,05<nl>
        <fcel>FARINA FINTA<fcel>0,89<nl>
        <fcel>OLIVE DEMO<fcel>2,35<nl>
        <fcel>TONNO IMMAGINARIO<fcel>3,20<nl>
        <fcel>RISO SINTETICO<fcel>1,90<nl>

        {Box("text", 100, 900, 928, 952, Upper)}
        SUBTOTALE 20,00

        {Box("text", 100, 900, 968, 992, Upper)}
        SCONTO CARTA -1,00
        """;

    private static readonly string LowerTile = $"""
        {Box("text", 100, 900, 928, 952, Lower)}
        SUBTOTALE 20,00

        {Box("text", 100, 900, 968, 992, Lower)}
        SCONTO CARTA -1,00

        {Box("table", 100, 900, 1100, 1220, Lower)}
        <fcel>SALE FINO FITTIZIO<fcel>0,60<nl>
        <fcel>PEPE DEMO<fcel>2,40<nl>
        <fcel>ACETO DI PROVA<fcel>1,50<nl>
        <fcel>SPEZIE FINTE<fcel>2,20<nl>

        {Box("text", 100, 300, 1488, 1512, Lower)}
        TOTALE

        {Box("text", 700, 900, 1488, 1512, Lower)}
        19,00

        {Box("text", 100, 600, 1560, 1584, Lower)}
        02/09/2026 11:30
        """;

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return encoded.ToArray();
    }

    /// <summary>Drives the real tiling and merge of <see cref="ReceiptTranscription"/> with a fake provider answering native OTSL per tile.</summary>
    private static async Task<AiReceiptLayout> ReadTiles()
    {
        var calls = 0;
        var result = await ReceiptTranscription.ReadAsync(new AiImage(Jpeg(1080, 1920), "image/jpeg"), new ReceiptTranscriptionOptions(),
            (_, _) => Task.FromResult(ReceiptLayoutReader.Parse(calls++ == 0 ? UpperTile : LowerTile)), default);
        return result.Value!;
    }

    private static NativeLayoutGoldenFixture TwoTileTall() => new("two_tile_tall", ReadTiles,
        e => new AiReceiptReferences(
            [Fact("Merchant", [Frag(e, "OFFICINA")]), Fact("Address", [Frag(e, "VIALE")]),
             Fact("Date", [Frag(e, "02/09")], Tok(e, "02/09|02/09/2026")), Fact("Time", [Frag(e, "02/09")], Tok(e, "02/09|11:30")),
             Fact("Total", [Frag(e, "TOTALE"), Frag(e, "19,00")], Tok(e, "19,00|19,00"))],
            [Ev("Item", [Frag(e, "ZUCCHERO")], Tok(e, "ZUCCHERO|1,05")), Ev("Item", [Frag(e, "FARINA")], Tok(e, "FARINA|0,89")),
             Ev("Item", [Frag(e, "OLIVE")], Tok(e, "OLIVE|2,35")), Ev("Item", [Frag(e, "TONNO")], Tok(e, "TONNO|3,20")),
             Ev("Item", [Frag(e, "RISO")], Tok(e, "RISO|1,90")), Ev("Discount", [Frag(e, "SCONTO CARTA")], Tok(e, "SCONTO CARTA|-1,00")),
             Ev("Item", [Frag(e, "SALE")], Tok(e, "SALE|0,60")), Ev("Item", [Frag(e, "PEPE")], Tok(e, "PEPE|2,40")),
             Ev("Item", [Frag(e, "ACETO")], Tok(e, "ACETO|1,50")), Ev("Item", [Frag(e, "SPEZIE")], Tok(e, "SPEZIE|2,20"))]),
        new ReceiptSegmentGeometry(0, 0, 1920, 0, 1920, 1));
}
