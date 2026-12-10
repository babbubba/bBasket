using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using bBasket.Infrastructure.Persistence;

namespace bBasket.Api.Receipts;

internal sealed record ReceiptDraftInput(ReceiptHeaderInput? Header, ReceiptLineInput[]? Lines);
internal sealed record ReceiptHeaderInput(Guid? StoreId, string? MerchantName, string? MerchantAddress,
    string? MerchantVatNumber, string? ReceiptNumber, DateOnly? PurchaseDate, TimeOnly? PurchaseTime,
    string? TimeZone, string? Currency, string? DeclaredTotal);
internal sealed record ReceiptLineInput(Guid? LineIdentityId, string? Description, string? Kind,
    string? Quantity, string? SaleUnit, string? UnitPrice, string? LineAmount,
    bool? ResolutionChange = null, Guid? ProductId = null, Guid? FormatId = null);
/// <summary>Body of the resolution recompute: the line identities to recompute, or none (every line of the draft).</summary>
internal sealed record ReceiptRecomputeInput(Guid[]? LineIdentityIds = null);
internal sealed record CompleteReceiptUploadInput(string? Mode, string[]? PageHashes, ReceiptDraftInput? Receipt);
internal sealed record DuplicateDecisionInput(string? Decision, Guid CandidateReceiptId, string? Reason, long? ExpectedCandidateDraftVersion);

internal sealed record ReceiptDraftView(Guid ReceiptId, Guid DraftId, long DraftVersion, string Status,
    ReceiptHeaderInput Header, ReceiptLineView[] Lines, ReceiptImageView[] Images, ReceiptDuplicateView? Duplicate,
    Guid? BasePublishedRevisionId, Guid? PreviousWorkingDraftId, ReceiptPaymentView[]? Payments = null,
    Guid? ExtractionJobId = null, string? ExtractionOutcome = null, string? ExtractionErrorCode = null,
    ReceiptExtractionFailureView? ExtractionFailure = null);
/// <summary>
/// One line of a draft or revision. AmountAttestationAvailable (computed by the server, ADR-36 and its 2026-12-09 addendum): the line
/// amount waits for the owner's word (the per-line attestation, or an amount when it has none) before it can become a shared price,
/// under the deploy's current publication mode; whether the draft can be edited now is a separate fact. SharedPriceHeldForAdjustment:
/// while the automatic publication is suspended, the line net does not rest on its own amount alone (a line discount or another
/// component such as a rounding, extracted and not attestable), so its price stays private and no attestation is offered. SharedPrice: present with AmountAttestationAvailable, the values the shared price would
/// be computed from (amount, quantity when known, sale unit).
/// </summary>
internal sealed record ReceiptLineView(Guid LineIdentityId, Guid LineVersionId, int Sequence, string Kind,
    string? Description, string? RawText, string? Quantity, string? SaleUnit, string? UnitPrice, string? LineAmount,
    string QuantitySource, string UnitPriceSource, Guid? ManualSourceFragmentId,
    Guid? ProductId = null, Guid? FormatId = null, string? ResolutionSource = null,
    string? PrintedDescription = null, string? DisplayName = null, string? NameSource = null, bool DescriptionEdited = false,
    string? OccurrenceKey = null, Guid? ProposalId = null, Guid? ProposalBundleId = null, string? ProposalStatus = null,
    string AmountAssociation = "NotAssessed", bool AmountAttestationAvailable = false, bool SharedPriceHeldForAdjustment = false,
    ReceiptLineSharedPriceView? SharedPrice = null);
/// <summary>Line values a shared price would be computed from (ADR-36 addendum): Quantity is null when its source is unknown.</summary>
internal sealed record ReceiptLineSharedPriceView(string Amount, string? Quantity, string? SaleUnit);
/// <summary>Outcome of the owner's attestation of a line amount (ADR-36): Changed is false when the line was already eligible.</summary>
internal sealed record ReceiptAmountAttestationResponse(Guid ReceiptId, Guid DraftId, long DraftVersion, Guid LineIdentityId,
    string AmountAssociation, bool Changed);
/// <summary>Normalized is present only when the page geometry is Applied (contract C, see ReceiptNormalizedImageView).</summary>
internal sealed record ReceiptImageView(Guid Id, int PageIndex, string MimeType, long Bytes, string Href,
    ReceiptNormalizedImageView? Normalized = null);
internal sealed record ReceiptDuplicateView(bool Pending, Guid[] CandidateReceiptIds, string? Decision = null,
    Guid? CandidateReceiptId = null);
internal sealed record ReceiptMutationResponse(Guid ReceiptId, Guid DraftId, long DraftVersion,
    Guid? JobId, ReceiptDuplicateView? Duplicate);
internal sealed record ReceiptOperationResult<T>(int StatusCode, string Location, long Version, T Body);
internal sealed record ReceiptJobView(Guid Id, Guid ReceiptId, Guid DraftId, string Status, int Attempt,
    DateTimeOffset? NextAttemptAt, string? ErrorCode, string? ExtractionOutcome = null,
    ReceiptExtractionFailureView? Failure = null);

internal static class ReceiptInput
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static ReceiptDraftInput Normalize(ReceiptDraftInput input)
    {
        var header = input.Header is { } supplied ? NormalizeHeader(supplied) : null;
        if (input.Lines is null) return new ReceiptDraftInput(header, null);
        if (input.Lines.Length > 500) throw new ReceiptApiException(422, "receipt_line_limit");
        var identities = new HashSet<Guid>();
        var lines = input.Lines.Select(line =>
        {
            if (line is null || line.LineIdentityId == Guid.Empty ||
                (line.LineIdentityId is { } id && !identities.Add(id)))
            {
                throw new ReceiptApiException(422, "invalid_receipt_line");
            }
            if (line.ProductId == Guid.Empty || line.FormatId == Guid.Empty ||
                line.ResolutionChange != true && (line.ProductId.HasValue || line.FormatId.HasValue) ||
                line.ProductId is null && line.FormatId.HasValue)
            {
                throw new ReceiptApiException(422, "invalid_receipt_line");
            }
            return line with
            {
                Description = Text(line.Description, 400), Kind = ParseEnum<ReceiptLineKind>(line.Kind).ToString(),
                Quantity = Decimal(line.Quantity, 6, false), SaleUnit = Text(line.SaleUnit, 16),
                UnitPrice = Decimal(line.UnitPrice, 4), LineAmount = Decimal(line.LineAmount, 2)
            };
        }).ToArray();
        return new ReceiptDraftInput(header, lines);
    }

    public static string[] NormalizeHashes(string[]? hashes)
    {
        if (hashes is not { Length: > 0 and <= 10 } ||
            hashes.Any(hash => hash is not { Length: 64 } || hash.Any(character => !char.IsAsciiHexDigit(character))))
        {
            throw new ReceiptApiException(422, "invalid_page_manifest");
        }
        return hashes.Select(hash => hash.ToLowerInvariant()).ToArray();
    }

    public static string? Text(string? value, int max)
    {
        value = value?.Trim();
        if (value is { Length: > 0 } && (value.Length > max || value.Any(char.IsControl)))
        {
            throw new ReceiptApiException(422, "invalid_receipt_text");
        }
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static T ParseEnum<T>(string? value) where T : struct, Enum
        => Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == value
            ? parsed : throw new ReceiptApiException(422, "invalid_receipt_choice");

    public static decimal? ReadDecimal(string? value) => value is null ? null : decimal.Parse(value, Invariant);
    public static string? Format(decimal? value, int scale) => value?.ToString("F" + scale, Invariant);
    public static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));

    private static ReceiptHeaderInput NormalizeHeader(ReceiptHeaderInput header)
    {
        var currency = Text(header.Currency, 3)?.ToUpperInvariant();
        var timeZone = Text(header.TimeZone, 64);
        if (header.StoreId == Guid.Empty || currency is not null &&
            (currency.Length != 3 || currency.Any(character => character is < 'A' or > 'Z')) ||
            timeZone is not null && !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out _))
        {
            throw new ReceiptApiException(422, "invalid_receipt_header");
        }
        return header with
        {
            MerchantName = Text(header.MerchantName, 240), MerchantAddress = Text(header.MerchantAddress, 400),
            MerchantVatNumber = Text(header.MerchantVatNumber, 64), ReceiptNumber = Text(header.ReceiptNumber, 96),
            TimeZone = timeZone, Currency = currency, DeclaredTotal = Decimal(header.DeclaredTotal, 2)
        };
    }

    private static string? Decimal(string? input, int scale, bool allowNegative = true)
    {
        if (input is null) return null;
        var negative = input.StartsWith('-');
        var value = negative ? input.AsSpan(1) : input.AsSpan();
        var point = value.IndexOf('.');
        var integral = point < 0 ? value : value[..point];
        var fractional = point < 0 ? ReadOnlySpan<char>.Empty : value[(point + 1)..];
        if (negative && !allowNegative || integral.Length == 0 || integral.Length > 18 - scale ||
            point >= 0 && (fractional.IsEmpty || fractional.Length > scale) ||
            !AllDigits(integral) || !AllDigits(fractional) ||
            !decimal.TryParse(input, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, Invariant, out var parsed))
        {
            throw new ReceiptApiException(422, "invalid_receipt_decimal");
        }
        return Format(parsed == 0m ? 0m : parsed, scale);
    }

    private static bool AllDigits(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (!char.IsAsciiDigit(character)) return false;
        }
        return true;
    }
}

internal sealed class ReceiptApiException(int statusCode, string code) : Exception(code)
{
    public int StatusCode { get; } = statusCode;
    public string Code { get; } = code;
}
