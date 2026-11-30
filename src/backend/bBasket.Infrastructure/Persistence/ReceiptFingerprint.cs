using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace bBasket.Infrastructure.Persistence;

public static class ReceiptFingerprint
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? For(ReceiptDraft draft)
    {
        if (draft.PurchaseDate is null || string.IsNullOrWhiteSpace(draft.ReceiptNumber) ||
            draft.DeclaredTotal is null || string.IsNullOrWhiteSpace(draft.Currency))
        {
            return null;
        }

        var storeId = draft.StoreId;
        if (!storeId.HasValue && (string.IsNullOrWhiteSpace(draft.MerchantName) || string.IsNullOrWhiteSpace(draft.MerchantAddress)))
        {
            return null;
        }

        var scopedIdentity = new
        {
            storeId,
            name = storeId.HasValue ? null : Normalize(draft.MerchantName!),
            address = storeId.HasValue ? null : Normalize(draft.MerchantAddress!),
            draft.PurchaseDate,
            number = Normalize(draft.ReceiptNumber),
            total = draft.DeclaredTotal.Value.ToString("F2", CultureInfo.InvariantCulture),
            currency = Normalize(draft.Currency)
        };
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scopedIdentity, Json)));
    }

    private static string Normalize(string value) => string.Join(' ',
        value.Normalize(NormalizationForm.FormKC).ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
