using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;
using Xunit;

namespace bBasket.Api.Tests.Experiments;

public sealed class ReceiptTranscriptCheckpointTests
{
    private static readonly ReceiptSegmentGeometry Geometry = new(0, 1, 2000, 896, 1024, 1);

    [Fact]
    public void Plain_text_preserves_order_spacing_signs_and_repeated_rows_without_position_guesses()
    {
        const string text = "  SYNTH.   -1,20\r\n\r\n  SYNTH.   -1,20\nART.\t0,50 ";
        var result = ReceiptTranscriptCheckpoint.FromPlainText(Geometry, text);
        var checkpoint = Assert.IsType<ReceiptTranscriptCheckpoint>(result.Value);
        Assert.Equal(ReceiptTranscriptCheckpoint.PlainTextVersion, checkpoint.Version);
        Assert.Equal(Geometry, checkpoint.Geometry);
        Assert.Collection(checkpoint.Fragments,
            row => Assert.Equal(new ReceiptTranscriptFragment("p0s1l1", 1, "  SYNTH.   -1,20"), row),
            row => Assert.Equal(new ReceiptTranscriptFragment("p0s1l3", 3, "  SYNTH.   -1,20"), row),
            row => Assert.Equal(new ReceiptTranscriptFragment("p0s1l4", 4, "ART.\t0,50 "), row));
        Assert.DoesNotContain("SYNTH.", checkpoint.Fragments[0].ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" \r\n\t ")]
    [InlineData("SYNTHETIC\0TEXT")]
    public void Unusable_transcript_fails_closed(string? text)
    {
        var result = ReceiptTranscriptCheckpoint.FromPlainText(Geometry, text);
        Assert.Null(result.Value);
        Assert.Equal(AiFailureCode.MalformedOutput, result.Failure?.Code);
    }

    [Fact]
    public void Transcript_limits_fail_without_truncating_the_printed_text()
    {
        var tooLongLine = new string('x', 513);
        var tooManyLines = string.Join('\n', Enumerable.Repeat("x", 401));
        var tooManyBytes = string.Join('\n', Enumerable.Repeat(new string('è', 512), 33));
        foreach (var text in new[] { tooLongLine, tooManyLines, tooManyBytes })
        {
            var result = ReceiptTranscriptCheckpoint.FromPlainText(Geometry, text);
            Assert.Null(result.Value);
            Assert.Equal(AiFailureCode.ContextLimit, result.Failure?.Code);
        }
    }

    [Fact]
    public void Semantic_references_must_exist_and_cannot_repeat_the_same_id()
    {
        var checkpoint = ReceiptTranscriptCheckpoint.FromPlainText(Geometry, "SYNTH. 1,20\nSYNTH. 1,20").Value!;
        var fragments = checkpoint.Fragments.ToDictionary(row => row.Id);
        Assert.Null(ReceiptTranscriptEvidence.Resolve(fragments, []));
        Assert.Null(ReceiptTranscriptEvidence.Resolve(fragments, ["p0s0l1"]));
        Assert.Null(ReceiptTranscriptEvidence.Resolve(fragments, ["p0s1l1", "p0s1l1"]));
        Assert.Equal(checkpoint.Fragments, ReceiptTranscriptEvidence.Resolve(fragments, ["p0s1l1", "p0s1l2"]));
    }

    [Theory]
    [InlineData("-1,20", "SC. -1,20", 2, false, "-1.20")]
    [InlineData("1,20−", "SC. 1,20−", 2, false, "-1.20")]
    [InlineData("6", "6 X 0,24", 3, false, "6")]
    [InlineData("4%", "IVA 4%", 4, true, "4")]
    [InlineData("1,20", "SC. -1,20", 2, false, null)]
    [InlineData("1,20", "UNIT. 11,20", 2, false, null)]
    [InlineData("1.20", "ART. 1,20", 2, false, null)]
    [InlineData("1,234", "ART. 1,234", 2, false, null)]
    [InlineData("1234567890123456789012345678,123", "ART. 1234567890123456789012345678,123", 3, false, null)]
    [InlineData("4%", "IVA 4%", 2, false, null)]
    public void Normalize_decimal_only_after_finding_its_verbatim_token(string raw, string printed, int scale, bool allowPercent, string? expected)
    {
        var source = new ReceiptTranscriptFragment("p0s1l1", 1, printed);
        var result = ReceiptTranscriptEvidence.ReadDecimal(raw, [source], scale, allowPercent);
        if (expected is null) Assert.Null(result);
        else
        {
            Assert.NotNull(result);
            Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), result.Value);
            Assert.Equal(source.Id, result.SourceId);
        }
    }

    [Fact]
    public void Identical_printed_amounts_in_multiple_sources_require_specific_evidence()
    {
        ReceiptTranscriptFragment[] sources = [new("p0s1l1", 1, "ART. 1,20"), new("p0s1l2", 2, "SYNTH. 1,20")];
        Assert.Null(ReceiptTranscriptEvidence.ReadDecimal("1,20", sources, 2));
    }
}
