namespace bBasket.Domain.Catalog;

/// <summary>GTIN-8/12/13/14 validation shared by the catalog write path and the resolver.</summary>
public static class GtinNumber
{
    private static readonly int[] Lengths = [8, 12, 13, 14];

    /// <summary>Digits only with a valid check digit; returned left-padded to the canonical 14 digits.</summary>
    public static string? TryNormalize(string? value)
    {
        var digits = new string((value ?? "").Where(character => character is not (' ' or '-')).ToArray());
        if (!Lengths.Contains(digits.Length) || !digits.All(char.IsAsciiDigit)) return null;
        var sum = 0;
        for (var index = 0; index < digits.Length - 1; index++)
        {
            // Weights alternate 3,1 starting from the digit next to the check digit.
            var weight = (digits.Length - 1 - index) % 2 == 1 ? 3 : 1;
            sum += (digits[index] - '0') * weight;
        }

        return (10 - sum % 10) % 10 == digits[^1] - '0' ? digits.PadLeft(14, '0') : null;
    }
}
