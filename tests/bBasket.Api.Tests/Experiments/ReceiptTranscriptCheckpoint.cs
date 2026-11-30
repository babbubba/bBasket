using System.Globalization;
using System.Text;
using bBasket.Infrastructure.Ai;
using bBasket.Infrastructure.Extraction;

namespace bBasket.Api.Tests.Experiments;

internal sealed record ReceiptTranscriptFragment(string Id, int Order, string RawText)
{
    public override string ToString() => nameof(ReceiptTranscriptFragment);
}

internal sealed record ReceiptTranscriptCheckpoint(string Version, ReceiptSegmentGeometry Geometry,
    IReadOnlyList<ReceiptTranscriptFragment> Fragments)
{
    internal const string PlainTextVersion = "receipt-transcribe-text-v1";
    private const int MaxUtf8Bytes = 32 * 1024;
    private const int MaxFragments = 400;
    private const int MaxLineLength = 512;

    internal static AiResult<ReceiptTranscriptCheckpoint> FromPlainText(ReceiptSegmentGeometry geometry, string? text)
    {
        if (geometry.PageIndex < 0 || geometry.SegmentIndex < 0)
            return AiResult<ReceiptTranscriptCheckpoint>.Fail(new AiFailure(AiFailureCode.InvalidInput));
        if (string.IsNullOrWhiteSpace(text) || text.Any(character => char.IsControl(character) && character is not ('\t' or '\r' or '\n')))
            return AiResult<ReceiptTranscriptCheckpoint>.Fail(new AiFailure(AiFailureCode.MalformedOutput));
        if (Encoding.UTF8.GetByteCount(text) > MaxUtf8Bytes)
            return AiResult<ReceiptTranscriptCheckpoint>.Fail(new AiFailure(AiFailureCode.ContextLimit));

        var fragments = new List<ReceiptTranscriptFragment>();
        using var reader = new StringReader(text);
        for (var order = 1; reader.ReadLine() is { } line; order++)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.Length > MaxLineLength || fragments.Count == MaxFragments)
                return AiResult<ReceiptTranscriptCheckpoint>.Fail(new AiFailure(AiFailureCode.ContextLimit));

            var id = string.Create(CultureInfo.InvariantCulture, $"p{geometry.PageIndex}s{geometry.SegmentIndex}l{order}");
            fragments.Add(new ReceiptTranscriptFragment(id, order, line));
        }

        return AiResult<ReceiptTranscriptCheckpoint>.Success(new ReceiptTranscriptCheckpoint(PlainTextVersion, geometry, fragments.ToArray()));
    }

    public override string ToString() => nameof(ReceiptTranscriptCheckpoint);
}
