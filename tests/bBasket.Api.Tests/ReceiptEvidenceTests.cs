using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>
/// EV01 (ADR-36, RECEIPT-EVIDENCE-PLAN §3): canonical evidence built from the JSON and native layouts. Every fixture is
/// invented, synthetic content (fictional shop, items and prices); no receipt, photo or model output is reproduced.
/// </summary>
public sealed class ReceiptEvidenceTests
{
    private static readonly ReceiptSegmentGeometry Whole = new(0, 0, 1000, 0, 1000, 1);

    private static AiReceiptLayout Json(string lines, bool incomplete = false)
        => ReceiptLayoutJsonReader.Parse($$"""{"lines":[{{lines}}],"incomplete":{{(incomplete ? "true" : "false")}}}""").Value!;

    private static ReceiptEvidence Build(AiReceiptLayout layout, AiEvidenceProvenance? provenance = null)
        => ReceiptEvidence.Build(layout, provenance)!;

    private static EvidenceToken[] TokensOf(ReceiptEvidence evidence, string fragmentId)
        => evidence.Tokens.Values.Where(token => token.FragmentId == fragmentId).ToArray();

    private static string Printed(EvidenceLine line, EvidenceSpan span) => line.Text.Substring(span.Start, span.Length);

    // A cloud transcriber answer of the shape that lost prices (D1/D2): table rows whose text is the description only while the
    // cells hold description, VAT rate and price; the header row's text is its first heading only.
    private const string DescriptionOnlyRows = """
        {"text":"BOTTEGA DI ESEMPIO","role":"Text","cells":null,"bbox":[100,20,900,60]},
        {"text":"DESCRIZIONE","role":"TableHeader","cells":["DESCRIZIONE","IVA","PREZZO"],"bbox":[100,100,900,130]},
        {"text":"ARTICOLO ALFA","role":"TableRow","cells":["ARTICOLO ALFA","10%","1,20"],"bbox":[100,130,900,160]},
        {"text":"ARTICOLO BETA","role":"TableRow","cells":["ARTICOLO BETA","22%","3,45"],"bbox":[100,160,900,190]},
        {"text":"TOTALE 4,65","role":"Text","cells":null,"bbox":[100,300,900,330]}
        """;

    [Fact]
    public void Description_only_text_keeps_price_and_vat_tokens_from_the_cells_with_their_cell_of_origin()
    {
        var layout = Json(DescriptionOnlyRows);
        var evidence = Build(layout);

        Assert.False(evidence.LayoutIncomplete);
        var header = evidence.Fragments["L2"];
        Assert.Equal("DESCRIZIONE IVA PREZZO", header.Text);
        Assert.Equal("DESCRIZIONE", header.TranscriberText);
        Assert.Null(header.Conflicts);
        Assert.Empty(TokensOf(evidence, "L2"));

        foreach (var (id, description, rate, price) in new[] { ("L3", "ARTICOLO ALFA", "10%", "1,20"), ("L4", "ARTICOLO BETA", "22%", "3,45") })
        {
            var line = evidence.Fragments[id];
            Assert.Equal($"{description} {rate} {price}", line.Text);
            Assert.Equal(AiLayoutRole.TableRow, line.Role);
            Assert.Equal(description, line.TranscriberText);
            // The description is an ordered part of the cells: an alternative reading, not a disagreement.
            Assert.Null(line.Conflicts);
            var tokens = TokensOf(evidence, id);
            Assert.Equal([("rate", rate, 1), ("money", price, 2)], tokens.Select(token => (token.Form, token.Printed, token.CellIndex!.Value)));
            Assert.All(tokens, token => Assert.Equal(token.Printed, Printed(line, token.Span!.Value)));
            Assert.All(tokens, token => Assert.Equal(line.Cells![token.CellIndex!.Value], token.Printed));
        }
    }

    [Fact]
    public void Description_only_rows_now_assemble_with_their_printed_amounts_and_rates()
    {
        var evidence = Build(Json(DescriptionOnlyRows));
        string Token(string printed) => evidence.Tokens.Values.Single(token => token.Printed == printed).Id;
        var answer = new AiReceiptReferences(
            [new AiReceiptFactRef("Merchant", ["L1"], null), new AiReceiptFactRef("Total", ["L5"], Token("4,65"))],
            [new AiReceiptEventRef("Item", ["L3"], Token("1,20"), null, null, Token("10%"), null),
             new AiReceiptEventRef("Item", ["L4"], Token("3,45"), null, null, Token("22%"), null)]);

        var prompt = ReceiptReferenceAssembler.Prompt(evidence);
        Assert.Contains("\"ARTICOLO ALFA | 10% | 1,20\"", prompt, StringComparison.Ordinal);
        Assert.Contains($"\"id\":\"{Token("1,20")}\",\"printed\":\"1,20\",\"form\":\"money\"", prompt, StringComparison.Ordinal);

        var wire = ReceiptReferenceAssembler.Assemble(evidence, answer, Whole);
        Assert.Equal([("1.20", 10m), ("3.45", 22m)], wire.Lines.Select(line => (line.LineAmount, line.VatRate!.Value)));
        Assert.Equal("4.65", wire.Document.Total);
        Assert.Empty(wire.Anomalies ?? []);
        Assert.False(wire.Coverage.Incomplete);
    }

    [Fact]
    public void An_amount_only_in_the_transcriber_text_is_a_conflict_and_the_layout_is_incomplete()
    {
        var layout = Json("""
            {"text":"ARTICOLO GAMMA 9,99","role":"TableRow","cells":["ARTICOLO GAMMA","1,50"],"bbox":null},
            {"text":"ARTICOLO DELTA 2,00 2,00","role":"TableRow","cells":["ARTICOLO DELTA","2,00"],"bbox":null}
            """);
        Assert.True(layout.Incomplete);
        var evidence = Build(layout);
        Assert.True(evidence.LayoutIncomplete);
        // Canonical text and tokens come from the cells; the other reading is recorded, never chosen and never dropped.
        Assert.Equal("ARTICOLO GAMMA 1,50", evidence.Fragments["L1"].Text);
        Assert.Equal(["1,50"], TokensOf(evidence, "L1").Where(token => token.Form == "money").Select(token => token.Printed));
        Assert.Equal([new AiEvidenceConflict(AiEvidenceConflictCodes.AmountOnlyInText, "ARTICOLO GAMMA 9,99")], evidence.Fragments["L1"].Conflicts!);
        // A repeated amount the cells print only once is an amount only in the text too.
        Assert.Equal(AiEvidenceConflictCodes.AmountOnlyInText, evidence.Fragments["L2"].Conflicts!.Single().Code);
    }

    [Fact]
    public void Text_with_more_words_than_the_cells_but_no_other_amount_disagrees_without_making_the_layout_incomplete()
    {
        var layout = Json("""
            {"text":"ARTICOLO EPSILON OFFERTA 2,10","role":"TableRow","cells":["ARTICOLO EPSILON","2,10"],"bbox":null},
            {"text":"articolo zeta 0,80","role":"TableRow","cells":["ARTICOLO ZETA","0,80"],"bbox":null}
            """);
        Assert.False(layout.Incomplete);
        var evidence = Build(layout);
        Assert.Equal("ARTICOLO EPSILON 2,10", evidence.Fragments["L1"].Text);
        Assert.Equal([new AiEvidenceConflict(AiEvidenceConflictCodes.TextCellsDisagree, "ARTICOLO EPSILON OFFERTA 2,10")],
            evidence.Fragments["L1"].Conflicts!);
        // Same words, other case: an alternative reading kept as such, no conflict.
        Assert.Equal("articolo zeta 0,80", evidence.Fragments["L2"].TranscriberText);
        Assert.Null(evidence.Fragments["L2"].Conflicts);
    }

    [Fact]
    public void Rows_without_non_empty_cells_are_their_printed_text_and_empty_rows_are_dropped()
    {
        var layout = Json("""
            {"text":"NOTA  DI PROVA","role":"TableRow","cells":["",""],"bbox":null},
            {"text":"RIGA SENZA CELLE 1,00","role":"TableRow","cells":[],"bbox":null},
            {"text":"","role":"TableRow","cells":["",""],"bbox":null}
            """);
        Assert.Equal(2, layout.Lines.Count);
        Assert.All(layout.Lines, line => Assert.Equal(AiLayoutRole.Text, line.Role));
        Assert.All(layout.Lines, line => Assert.Null(line.Cells));
        Assert.All(layout.Lines, line => Assert.Null(line.TranscriberText));
        Assert.Equal(["NOTA DI PROVA", "RIGA SENZA CELLE 1,00"], layout.Lines.Select(line => line.Text));
        var evidence = Build(layout);
        Assert.Null(TokensOf(evidence, "L2").Single().CellIndex);
        Assert.Null(evidence.Fragments["L2"].CellSpans);
    }

    [Fact]
    public void A_text_row_with_cells_keeps_its_role_and_reads_the_amount_from_its_cells()
    {
        var evidence = Build(Json("""{"text":"TOTALE","role":"Text","cells":["TOTALE","7,75"],"bbox":null}"""));
        var line = evidence.Fragments["L1"];
        Assert.Equal((AiLayoutRole.Text, "TOTALE 7,75", "TOTALE"), (line.Role, line.Text, line.TranscriberText));
        Assert.Equal(["TOTALE", "7,75"], line.Cells);
        Assert.Equal(1, evidence.Tokens.Values.Single(token => token.Form == "money").CellIndex);
        // A plain-text row is shown to the interpreter by its canonical text, never by its cells.
        Assert.Contains("\"text\":\"TOTALE 7,75\"", ReceiptReferenceAssembler.Prompt(evidence), StringComparison.Ordinal);
    }

    [Fact]
    public void A_cell_with_several_tokens_gives_each_of_them_that_cell_and_empty_cells_have_no_span()
    {
        var evidence = Build(Json("""{"text":"","role":"TableRow","cells":["ARTICOLO ETA","","2 x 1,20","2,40"],"bbox":null}"""));
        var line = evidence.Fragments["L1"];
        Assert.Equal("ARTICOLO ETA 2 x 1,20 2,40", line.Text);
        Assert.Null(line.TranscriberText);
        Assert.Equal([new EvidenceSpan(0, 12), null, new EvidenceSpan(13, 8), new EvidenceSpan(22, 4)], line.CellSpans!);
        Assert.Equal([("2", 2), ("1,20", 2), ("2,40", 3)],
            evidence.Tokens.Values.Select(token => (token.Printed, token.CellIndex!.Value)));
    }

    [Fact]
    public void Native_rows_get_cell_origins_while_the_serialized_evidence_keeps_its_pre_EV_shape()
    {
        var layout = ReceiptLayoutReader.Parse("""
            image_index=0 table [100, 100, 900, 200]
            <fcel>ARTICOLO THETA<fcel>4%<fcel>0,90<nl>
            <fcel>ARTICOLO IOTA<ecel><fcel>1,10<nl>
            """).Value!;
        var evidence = Build(layout);
        Assert.Equal([1, 2, 2], evidence.Tokens.Values.Select(token => token.CellIndex!.Value));
        Assert.Equal([new EvidenceSpan(0, 14), new EvidenceSpan(15, 2), new EvidenceSpan(18, 4)], evidence.Fragments["L1"].CellSpans!);
        Assert.Equal([new EvidenceSpan(0, 13), null, new EvidenceSpan(14, 4)], evidence.Fragments["L2"].CellSpans!);
        // Derived fields (cell spans, token cell and span) are recomputed, never serialized: the golden of the native path holds.
        var json = JsonSerializer.Serialize(new { Fragments = evidence.Fragments.Values, Tokens = evidence.Tokens.Values });
        Assert.DoesNotContain("CellIndex", json, StringComparison.Ordinal);
        Assert.DoesNotContain("CellSpans", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Span\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Lines_carry_raw_box_quality_and_provenance_completed_with_their_tile()
    {
        var raw = new AiBoundingBox(.1m, .2m, .8m, .05m);
        var refined = new AiBoundingBox(.1m, .21m, .7m, .03m);
        var layout = new AiReceiptLayout(
        [
            new AiLayoutLine("ARTICOLO KAPPA 1,00", refined, AiBoxQuality.Refined, RawBbox: raw, TileIndex: 1, MergeOutcome: AiMergeOutcome.CutKept),
            new AiLayoutLine("ARTICOLO LAMBDA 2,00", null, AiBoxQuality.Estimated),
        ], false, TileCount: 2);
        var segment = new AiEvidenceProvenance(AiContracts.ReceiptLayoutJson.Version, nameof(AiProviderKind.OpenRouter), TileCount: 2);

        var evidence = Build(layout, segment);

        var first = evidence.Fragments["L1"];
        Assert.Equal((refined, raw, nameof(AiBoxQuality.Refined)), (first.Bbox, first.RawBbox, first.BoxQuality));
        Assert.Equal(segment with { TileIndex = 1, MergeOutcome = nameof(AiMergeOutcome.CutKept) }, first.Provenance);
        Assert.Equal(segment, evidence.Fragments["L2"].Provenance);
        Assert.Null(evidence.Fragments["L2"].RawBbox);
        // Without segment provenance the contract is unknown: no line provenance is invented.
        Assert.All(Build(layout).Fragments.Values, line => Assert.Null(line.Provenance));
    }

    [Fact]
    public void A_segment_above_the_token_limit_is_not_built()
    {
        var many = string.Join(' ', Enumerable.Repeat("7", ReceiptEvidence.MaxTokens));
        Assert.NotNull(ReceiptEvidence.Build(new AiReceiptLayout([new AiLayoutLine(many, null)], false)));
        Assert.Null(ReceiptEvidence.Build(new AiReceiptLayout([new AiLayoutLine(many + " 7", null)], false)));
    }

    [Fact]
    public void Canonical_fields_reach_the_checkpoint_and_round_trip_through_its_json()
    {
        var conflict = new AiEvidenceConflict(AiEvidenceConflictCodes.TextCellsDisagree, "ARTICOLO MU EXTRA 1,30");
        var layout = new AiReceiptLayout(
        [
            new AiLayoutLine("ARTICOLO MU 1,30", new AiBoundingBox(.1m, .3m, .8m, .02m), AiBoxQuality.Refined, AiLayoutRole.TableRow,
                ["ARTICOLO MU", "", "1,30"], "ARTICOLO MU EXTRA 1,30", new AiBoundingBox(.1m, .29m, .8m, .04m), [conflict], 0,
                AiMergeOutcome.Single),
            new AiLayoutLine("BOTTEGA DI ESEMPIO", new AiBoundingBox(.1m, .1m, .8m, .02m)),
        ], false);
        var provenance = new AiEvidenceProvenance(AiContracts.ReceiptLayoutJson.Version, nameof(AiProviderKind.OpenRouter));
        var evidence = Build(layout, provenance);
        var fragments = evidence.Fragments.Values.Select(line => line.ToWireFragment(Whole.PageIndex, Whole.Id)).ToArray();
        var wire = new AiReceiptWireExtraction(new AiReceiptWireMerchant("BOTTEGA DI ESEMPIO", null, null, null, null, ["L2"]),
            new AiReceiptWireDocument(null, null, null, null, null, null, null, new AiReceiptWireDocumentEvidence(null, null)),
            new AiReceiptCoverage([0], false), fragments,
            [new AiReceiptWireLine(1, "ARTICOLO MU 1,30", "Product", null, "Unknown", null, null, "Unknown", "1.30", null, null, 0, ["L1"],
                null, nameof(AiAmountAssociation.Verified))], [], [], []);

        var checkpoint = ReceiptExtractionWireMapper.ToCheckpoint(wire);
        var row = checkpoint.Fragments[0];
        Assert.Equal(("ARTICOLO MU 1,30", nameof(AiLayoutRole.TableRow), "ARTICOLO MU EXTRA 1,30"), (row.RawText, row.Role, row.TranscriberText));
        Assert.Equal(["ARTICOLO MU", "", "1,30"], row.Cells);
        Assert.Equal(new AiBoundingBox(.1m, .29m, .8m, .04m), row.RawBbox);
        Assert.Equal(provenance with { TileIndex = 0, MergeOutcome = nameof(AiMergeOutcome.Single) }, row.Provenance);
        Assert.Equal([conflict], row.Conflicts!);
        Assert.Equal(nameof(AiAmountAssociation.Verified), checkpoint.Lines[0].AmountAssociation);
        // A plain text row keeps no role: only table rows record theirs.
        Assert.Null(checkpoint.Fragments[1].Role);

        var json = JsonSerializer.Serialize(checkpoint, JsonSerializerOptions.Web);
        var read = JsonSerializer.Deserialize<AiReceiptExtraction>(json, JsonSerializerOptions.Web)!;
        Assert.Equal(json, JsonSerializer.Serialize(read, JsonSerializerOptions.Web));
        Assert.Equal(row.Cells, read.Fragments[0].Cells);
        Assert.Equal(row.Conflicts, read.Fragments[0].Conflicts);
        Assert.Equal(row.Provenance, read.Fragments[0].Provenance);
        Assert.Equal(nameof(AiAmountAssociation.Verified), read.Lines[0].AmountAssociation);
    }

    [Fact]
    public void Wire_without_canonical_fields_maps_to_the_checkpoint_shape_written_before_and_legacy_json_still_reads()
    {
        var wire = new AiReceiptWireExtraction(new AiReceiptWireMerchant(null, null, null, null, null, []),
            new AiReceiptWireDocument(null, null, null, null, null, null, null, new AiReceiptWireDocumentEvidence(null, null)),
            new AiReceiptCoverage([0], false), [new AiReceiptWireFragment("L1", 0, "p0-s0", 1, "ARTICOLO NU 1,00", null, "Detected")],
            [new AiReceiptWireLine(1, "ARTICOLO NU 1,00", "Product", null, "Unknown", null, null, "Unknown", "1.00", null, null, 0, ["L1"])],
            [], [], []);
        var json = JsonSerializer.Serialize(ReceiptExtractionWireMapper.ToCheckpoint(wire), JsonSerializerOptions.Web);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(["fragmentId", "pageIndex", "segmentId", "order", "rawText", "kind", "bbox", "boxQuality"],
            document.RootElement.GetProperty("fragments")[0].EnumerateObject().Select(property => property.Name));
        Assert.DoesNotContain("amountAssociation", document.RootElement.GetProperty("lines")[0].GetRawText(), StringComparison.Ordinal);

        const string legacy = """
            {"merchant":{"chainName":null,"legalName":null,"vatNumber":null,"storeAddress":null,"storeCode":null,"evidence":[]},
             "document":{"localDate":null,"localTime":null,"timezone":null,"number":null,"currency":null,"total":null,"taxTotal":null,"evidence":[]},
             "coverage":{"pages":[0],"incomplete":false},
             "fragments":[{"fragmentId":"L1","pageIndex":0,"segmentId":"p0-s0","order":1,"rawText":"ARTICOLO NU","kind":"Product","bbox":null}],
             "lines":[{"sequence":1,"rawText":"ARTICOLO NU","kind":"Product","quantity":null,"quantitySource":"Unknown","saleUnit":null,
                       "unitPrice":null,"unitPriceSource":"Unknown","lineAmount":null,"vatRate":null,"printedProductCode":null,"pageIndex":0,
                       "fragmentIds":["L1"],"evidence":[]}],
             "adjustments":[],"payments":[],"warnings":[]}
            """;
        var read = JsonSerializer.Deserialize<AiReceiptExtraction>(legacy, JsonSerializerOptions.Web)!;
        Assert.Equal("ARTICOLO NU", read.Fragments[0].RawText);
        Assert.True(read.Fragments[0] is { Role: null, Cells: null, TranscriberText: null, RawBbox: null, Provenance: null, Conflicts: null });
        Assert.Null(read.Lines[0].AmountAssociation);
    }
}
