using System.Text;

namespace CardLoyalty.Domain.Common;

/// <summary>
/// Normalizes phone numbers to E.164. Yemeni mobile numbers are accepted in all the
/// common local forms: 77xxxxxxx, 077xxxxxxx, 96777xxxxxxx, 0096777xxxxxxx, +96777xxxxxxx.
/// </summary>
public static class PhoneNumber
{
    public const string YemenCountryCode = "967";

    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var digits = new StringBuilder();
        foreach (var ch in input.Trim())
        {
            if (char.IsDigit(ch))
                digits.Append(ConvertArabicDigit(ch));
        }

        var d = digits.ToString();
        var hadPlus = input.TrimStart().StartsWith('+');

        if (d.StartsWith("00"))
        {
            d = d[2..];
            hadPlus = true;
        }

        // Local Yemeni mobile: 7XXXXXXXX (9 digits) or 07XXXXXXXX (10 digits)
        if (!hadPlus && d.Length == 10 && d.StartsWith("07"))
            d = YemenCountryCode + d[1..];
        else if (!hadPlus && d.Length == 9 && d.StartsWith('7'))
            d = YemenCountryCode + d;

        if (d.StartsWith(YemenCountryCode))
        {
            // Yemen mobile = 967 + 7 + 8 digits
            if (d.Length != 12 || d[3] != '7')
                return false;
        }
        else if (d.Length < 8 || d.Length > 15)
        {
            return false;
        }

        normalized = "+" + d;
        return true;
    }

    public static string Mask(string phone)
    {
        if (string.IsNullOrEmpty(phone) || phone.Length < 6)
            return phone;
        return phone[..^6] + "***" + phone[^3..];
    }

    private static char ConvertArabicDigit(char ch)
    {
        // Arabic-Indic (٠-٩) and Extended Arabic-Indic (۰-۹) digits
        if (ch >= '\u0660' && ch <= '\u0669') return (char)('0' + (ch - '\u0660'));
        if (ch >= '\u06F0' && ch <= '\u06F9') return (char)('0' + (ch - '\u06F0'));
        return ch;
    }
}
