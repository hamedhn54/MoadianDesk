using System.Globalization;
using System.Text;
using MoadianDesk.Core.Entities;

namespace MoadianDesk.Services.Import;

internal static class ExcelValueNormalizer
{
    private static readonly PersianCalendar PersianCalendar = new();

    public static string NormalizeHeader(string value)
    {
        var normalized = NormalizeDigits(value).Trim().ToLowerInvariant();
        return string.Concat(normalized.Where(char.IsLetterOrDigit));
    }

    public static string NormalizeDigits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Trim())
        {
            builder.Append(character switch
            {
                '۰' or '٠' => '0',
                '۱' or '١' => '1',
                '۲' or '٢' => '2',
                '۳' or '٣' => '3',
                '۴' or '٤' => '4',
                '۵' or '٥' => '5',
                '۶' or '٦' => '6',
                '۷' or '٧' => '7',
                '۸' or '٨' => '8',
                '۹' or '٩' => '9',
                'ي' => 'ی',
                'ك' => 'ک',
                '\u200c' => ' ',
                _ => character
            });
        }
        return builder.ToString();
    }

    public static string NormalizeIdentifier(string? value)
    {
        var normalized = NormalizeDigits(value);
        return new string(normalized.Where(char.IsLetterOrDigit).ToArray());
    }

    public static bool TryParseRial(string? value, out long amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = NormalizeDigits(value)
            .Replace(",", string.Empty, StringComparison.Ordinal)
            .Replace("٬", string.Empty, StringComparison.Ordinal)
            .Replace("٫", ".", StringComparison.Ordinal)
            .Replace("ریال", string.Empty, StringComparison.Ordinal)
            .Replace("تومان", string.Empty, StringComparison.Ordinal)
            .Trim();
        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
            return false;
        if (parsed > long.MaxValue || parsed < long.MinValue) return false;
        amount = decimal.ToInt64(decimal.Round(parsed, 0, MidpointRounding.AwayFromZero));
        return true;
    }

    public static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = NormalizeDigits(value).Trim();
        var datePart = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(datePart)) return null;
        var parts = datePart.Split('/', '-', '.');
        if (parts.Length == 3 &&
            int.TryParse(parts[0], out var year) &&
            int.TryParse(parts[1], out var month) &&
            int.TryParse(parts[2], out var day))
        {
            try
            {
                if (year >= 1200 && year <= 1600)
                    return DateOnly.FromDateTime(PersianCalendar.ToDateTime(year, month, day, 0, 0, 0, 0));
                if (year >= 1900 && year <= 2200)
                    return new DateOnly(year, month, day);
            }
            catch (ArgumentOutOfRangeException) { return null; }
        }

        return DateTime.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.None, out var gregorian)
            ? DateOnly.FromDateTime(gregorian)
            : null;
    }

    public static bool IsValidIdentifier(PersonIdentifierType type, string value)
    {
        var digits = NormalizeIdentifier(value);
        if (digits.Length == 0 || digits.Any(c => !char.IsDigit(c))) return false;
        return type switch
        {
            PersonIdentifierType.NationalId => digits.Length == 10 && IsValidIranianNationalCode(digits),
            PersonIdentifierType.LegalNationalId => digits.Length == 11,
            PersonIdentifierType.EconomicCode => digits.Length is 11 or 12 or 14,
            _ => digits.Length >= 5
        };
    }

    private static bool IsValidIranianNationalCode(string code)
    {
        if (code.Length != 10 || code.Distinct().Count() == 1) return false;
        var sum = 0;
        for (var index = 0; index < 9; index++)
            sum += (code[index] - '0') * (10 - index);
        var remainder = sum % 11;
        var check = code[9] - '0';
        return remainder < 2 ? check == remainder : check == 11 - remainder;
    }
}
