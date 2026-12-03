using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace bBasket.Infrastructure.Persistence;

public static class ReceiptFingerprint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? For(ReceiptDraft draft)
        => For(draft.StoreId, draft.MerchantName, draft.MerchantAddress, draft.PurchaseDate, draft.ReceiptNumber, draft.DeclaredTotal, draft.Currency);

    /// <summary>The same duplicate fingerprint from header fields (a draft header, or a revision whose header changed).</summary>
    public static string? For(Guid? storeId, string? merchantName, string? merchantAddress, DateOnly? purchaseDate, string? receiptNumber,
        decimal? declaredTotal, string? currency)
    {
        if (purchaseDate is null || string.IsNullOrWhiteSpace(receiptNumber) || declaredTotal is null || string.IsNullOrWhiteSpace(currency))
        {
            return null;
        }

        if (!storeId.HasValue && (string.IsNullOrWhiteSpace(merchantName) || string.IsNullOrWhiteSpace(merchantAddress)))
        {
            return null;
        }

        var scopedIdentity = new
        {
            storeId,
            name = storeId.HasValue ? null : Normalize(merchantName!),
            address = storeId.HasValue ? null : Normalize(merchantAddress!),
            PurchaseDate = purchaseDate,
            number = Normalize(receiptNumber),
            total = declaredTotal.Value.ToString("F2", CultureInfo.InvariantCulture),
            currency = Normalize(currency)
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scopedIdentity, Json)));
    }

    private static string Normalize(string value) => string.Join(' ',
        value.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
