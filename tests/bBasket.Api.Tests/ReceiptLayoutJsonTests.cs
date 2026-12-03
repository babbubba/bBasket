using System.Text.Json;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace bBasket.Api.Tests;

/// <summary>Generalist JSON transcription contract (receipt-layout-json-v1): all fixtures are invented, synthetic text.</summary>
public sealed class ReceiptLayoutJsonTests
{
    private static AiReceiptLayout Read(string json) => ReceiptLayoutJsonReader.Parse(json).Value!;
    private static AiResult<AiReceiptLayout> Try(string json) => ReceiptLayoutJsonReader.Parse(json);

    private const string Sample = """
        {"lines":[
          {"text":"  SUPERMERCATO  DEMO ","role":"Text","cells":null,"bbox":[100,20,900,60]},
          {"text":"ARTICOLO IVA EURO","role":"TableHeader","cells":["ARTICOLO","IVA","EURO"],"bbox":[100,200,900,240]},
          {"text":"LATTE 1,49","role":"TableRow","cells":["LATTE","","1,49"],"bbox":[100,240,900,280]},
          {"text":"","role":"Text","cells":null,"bbox":null}
        ],"incomplete":false}
        """;

    [Fact]
    public void Maps_text_roles_cells_and_drops_empty_lines()
    {
        var layout = Read(Sample);
        Assert.False(layout.Incomplete);
        Assert.Equal(3, layout.Lines.Count);
        Assert.Equal(("SUPERMERCATO DEMO", AiLayoutRole.Text), (layout.Lines[0].Text, layout.Lines[0].Role));
        Assert.Null(layout.Lines[0].Cells);
        Assert.Equal(("ARTICOLO IVA EURO", AiLayoutRole.TableHeader), (layout.Lines[1].Text, layout.Lines[1].Role));
        Assert.Equal(("LATTE 1,49", AiLayoutRole.TableRow), (layout.Lines[2].Text, layout.Lines[2].Role));
        Assert.Equal(["LATTE", "", "1,49"], layout.Lines[2].Cells);
        Assert.All(layout.Lines, line => Assert.Equal(AiBoxQuality.Estimated, line.Quality));
    }

    [Fact]
    public void Text_that_disagrees_with_the_cells_is_kept_as_the_transcriber_reading_with_a_conflict()
    {
        // ADR-36: the canonical text is the cells joined; the model's text, which is not a part of the cells, is an alternative
        // reading recorded as a conflict (never chosen, never dropped). Its amounts are all in the cells: layout still complete.
        var layout = Read("""{"lines":[{"text":"LATTE  x2 1,49","role":"TableRow","cells":["LATTE","1,49"],"bbox":null}],"incomplete":false}""");
        var line = layout.Lines[0];
        Assert.Equal("LATTE 1,49", line.Text);
        Assert.Equal(["LATTE", "1,49"], line.Cells);
        Assert.Equal("LATTE x2 1,49", line.TranscriberText);
        Assert.Equal([new AiEvidenceConflict(AiEvidenceConflictCodes.TextCellsDisagree, "LATTE x2 1,49")], line.Conflicts!);
        Assert.False(layout.Incomplete);
    }

    [Fact]
    public void Box_matches_the_native_reader_conversion_for_the_same_coordinates()
    {
        var native = ReceiptLayoutReader.Parse("image_index=0 text [100, 20, 900, 60]\nSUPERMERCATO DEMO").Value!.Lines[0];
        var json = Read(Sample).Lines[0];
        Assert.Equal(native.Bbox, json.Bbox);
        Assert.Equal(AiBoxQuality.Detected, native.Quality);
        Assert.Equal(AiBoxQuality.Estimated, json.Quality);
    }

    [Theory]
    [InlineData("[500,20,500,60]")]
    [InlineData("[600,20,500,60]")]
    [InlineData("[100,80,900,60]")]
    public void Invalid_box_is_null_not_a_failure(string bbox)
    {
        var layout = Read($$"""{"lines":[{"text":"A 1,00","role":"Text","cells":null,"bbox":{{bbox}}}],"incomplete":false}""");
        Assert.Null(layout.Lines[0].Bbox);
    }

    [Fact]
    public void Slight_overshoot_is_clamped_like_the_native_reader()
    {
        var layout = Read("""{"lines":[{"text":"A","role":"Text","cells":null,"bbox":[0,0,1003,50]}],"incomplete":true}""");
        Assert.True(layout.Incomplete);
        Assert.Equal(new AiBoundingBox(0m, 0m, 1m, .05m), layout.Lines[0].Bbox);
    }

    [Theory]
    [InlineData("""{"lines":[],"incomplete":false}""", AiFailureCode.MalformedOutput)]
    [InlineData("""{"lines":[{"text":"","role":"Text","cells":null,"bbox":null}],"incomplete":false}""", AiFailureCode.MalformedOutput)]
    [InlineData("not json", AiFailureCode.MalformedOutput)]
    [InlineData("""{"lines":[{"text":"A","role":"Other","cells":null,"bbox":null}],"incomplete":false}""", AiFailureCode.InvalidSchema)]
    [InlineData("""{"lines":[{"text":"A","role":"Text","cells":null,"bbox":null,"extra":1}],"incomplete":false}""", AiFailureCode.InvalidSchema)]
    [InlineData("""{"lines":[{"text":"A","role":"Text","cells":null,"bbox":[1,2,3]}],"incomplete":false}""", AiFailureCode.InvalidSchema)]
    [InlineData("""{"lines":[{"text":"A","role":"Text","cells":null,"bbox":[1,2,3,2000]}],"incomplete":false}""", AiFailureCode.InvalidSchema)]
    [InlineData("""{"lines":[{"text":"A","role":"Text","cells":null,"bbox":null}]}""", AiFailureCode.InvalidSchema)]
    public void Rejects_invalid_answers(string json, AiFailureCode code) => Assert.Equal(code, Try(json).Failure?.Code);

    [Fact]
    public void Rejects_oversize_lines_cells_and_text()
    {
        var line = """{"text":"A","role":"Text","cells":null,"bbox":null}""";
        Assert.Equal(AiFailureCode.InvalidSchema, Try($$"""{"lines":[{{string.Join(',', Enumerable.Repeat(line, 401))}}],"incomplete":false}""").Failure?.Code);
        Assert.Null(Try($$"""{"lines":[{{string.Join(',', Enumerable.Repeat(line, 400))}}],"incomplete":false}""").Failure);
        var cells = string.Join(',', Enumerable.Repeat("\"c\"", 25));
        Assert.Equal(AiFailureCode.InvalidSchema, Try($$"""{"lines":[{"text":"A","role":"TableRow","cells":[{{cells}}],"bbox":null}],"incomplete":false}""").Failure?.Code);
        Assert.Equal(AiFailureCode.InvalidSchema, Try($$"""{"lines":[{"text":"{{new string('x', 513)}}","role":"Text","cells":null,"bbox":null}],"incomplete":false}""").Failure?.Code);
    }

    [Fact]
    public void Contract_is_versioned_by_provider_and_announces_a_schema()
    {
        Assert.Equal("receipt-layout-json-v1", AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter));
        Assert.Equal("receipt-layout-v1", AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, AiProviderKind.Sparky));
        Assert.Equal("receipt-layout-v1", AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber));
        Assert.Equal(AiContracts.VersionFor(AiSpecialist.ReceiptExtractor), AiContracts.VersionFor(AiSpecialist.ReceiptExtractor, AiProviderKind.OpenRouter));
        Assert.Equal(AiContracts.ReceiptLayout.MaxOutputTokens, AiContracts.ReceiptLayoutJson.MaxOutputTokens);
        Assert.Equal(JsonValueKind.Object, AiContracts.ReceiptLayoutJson.Schema.ValueKind);
        Assert.Equal(JsonValueKind.Undefined, AiContracts.ReceiptLayout.Schema.ValueKind);
        Assert.Same(AiContracts.ReceiptLayoutJson, ReceiptTranscriberContract.For(AiProviderKind.OpenRouter));
        Assert.Same(AiContracts.ReceiptLayout, ReceiptTranscriberContract.For(AiProviderKind.Sparky));
        Assert.Same(AiContracts.ReceiptLayout, ReceiptTranscriberContract.For(null));
    }

    [Fact]
    public async Task Harness_with_an_OpenRouter_style_pin_yields_the_same_lines_as_the_native_fixture()
    {
        const string native = "image_index=0 text [100, 20, 900, 60]\nSUPERMERCATO DEMO\n\nimage_index=0 text [100, 700, 900, 760]\nTOTALE 1,49";
        const string json = """
            {"lines":[{"text":"SUPERMERCATO DEMO","role":"Text","cells":null,"bbox":[100,20,900,60]},
                      {"text":"TOTALE 1,49","role":"Text","cells":null,"bbox":[100,700,900,760]}],"incomplete":false}
            """;
        var image = new AiInput("", [new AiImage(new byte[] { 7, 3, 2 }, "image/png")]);
        var provider = new FakeAiProvider();
        var harness = new AiHarness(provider, NullLogger<AiHarness>.Instance);

        provider.Script(AiSpecialist.ReceiptTranscriber, (_, _) => Task.FromResult(new AiProviderResult(native, null)));
        var nativePin = new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.Sparky, "m", "m", false, "receipt-layout-v1");
        var expected = await harness.RunAsync(AiContracts.ReceiptLayout, nativePin, Guid.NewGuid(), image, default);

        AiRequest? seen = null;
        provider.Script(AiSpecialist.ReceiptTranscriber, (request, _) =>
        {
            seen = request;
            return Task.FromResult(new AiProviderResult(json, null));
        });
        var cloudPin = new AiModelPin(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter, "vendor/vlm", "vendor/vlm", true,
            AiContracts.VersionFor(AiSpecialist.ReceiptTranscriber, AiProviderKind.OpenRouter));
        var contract = ReceiptTranscriberContract.For(cloudPin.Provider);
        var actual = await harness.RunAsync(contract, cloudPin, Guid.NewGuid(), image, default);

        Assert.Null(actual.Failure);
        Assert.Equal(JsonValueKind.Object, seen!.Schema.ValueKind);
        Assert.Equal(expected.Value!.Lines.Select(line => (line.Text, line.Bbox, line.Role)),
            actual.Value!.Lines.Select(line => (line.Text, line.Bbox, line.Role)));
        // A pin carrying the native version cannot be used with the JSON contract (no silent protocol mixing).
        Assert.Equal(AiFailureCode.InvalidInput,
            (await harness.RunAsync(contract, cloudPin with { Version = "receipt-layout-v1" }, Guid.NewGuid(), image, default)).Failure?.Code);
    }
}
