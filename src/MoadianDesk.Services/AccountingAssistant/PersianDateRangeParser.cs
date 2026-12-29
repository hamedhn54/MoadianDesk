using System.Globalization;
using System.Text.RegularExpressions;

namespace MoadianDesk.Services.AccountingAssistant;

public sealed record AccountingAssistantDateRange(DateOnly FromDate, DateOnly ToDate);

public sealed record AccountingAssistantDateComparison(
    AccountingAssistantDateRange CurrentPeriod,
    AccountingAssistantDateRange ComparisonPeriod,
    string PeriodLabel);

/// <summary>
/// Deterministic Jalali date-range extraction for accounting questions.
/// Returned dates are Gregorian DateOnly values because invoice IssueDate is stored that way.
/// </summary>
public static class PersianDateRangeParser
{
    private static readonly PersianCalendar Calendar = new();
    private static readonly string[] MonthNames =
    [
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    ];

    public static bool ContainsDateFilter(string? question)
    {
        var text = Normalize(question);
        return text.Length > 0 &&
            (text.Contains("امسال", StringComparison.Ordinal) ||
             text.Contains("سال جاری", StringComparison.Ordinal) ||
             text.Contains("سال گذشته", StringComparison.Ordinal) ||
             text.Contains("سال قبل", StringComparison.Ordinal) ||
             text.Contains("ماه جاری", StringComparison.Ordinal) ||
             text.Contains("این ماه", StringComparison.Ordinal) ||
             text.Contains("این فصل", StringComparison.Ordinal) ||
             text.Contains("پارسال", StringComparison.Ordinal) ||
             text.Contains("ماه قبل", StringComparison.Ordinal) ||
             text.Contains("ماه گذشته", StringComparison.Ordinal) ||
             text.Contains("ماه آینده", StringComparison.Ordinal) ||
             text.Contains("ماه بعد", StringComparison.Ordinal) ||
             text.Contains("فصل", StringComparison.Ordinal) ||
             text.Contains("نیمه اول", StringComparison.Ordinal) ||
             text.Contains("نیمه دوم", StringComparison.Ordinal) ||
             (text.Contains("ماه ", StringComparison.Ordinal) && MonthNames.Any(m => text.Contains(m, StringComparison.Ordinal))) ||
             Regex.IsMatch(text, @"(?<!\d)(?:13|14)\d{2}(?!\d)") ||
             Regex.IsMatch(text, @"(?<!\d)\d{4}/\d{1,2}/\d{1,2}(?!\d)"));
    }

    public static bool ContainsComparisonIntent(string? question)
    {
        var text = Normalize(question);
        return ContainsAny(text, "مقایسه", "نسبت به", "تغییر", "رشد");
    }

    public static AccountingAssistantDateComparison? ParseComparison(
        string? question, DateTime? referenceDate = null)
    {
        var text = Normalize(question);
        if (!ContainsComparisonIntent(text))
            return null;

        var comparesCurrentAndPreviousMonth =
            ContainsAny(text, "ماه جاری", "این ماه") &&
            ContainsAny(text, "ماه قبل", "ماه گذشته");
        if (comparesCurrentAndPreviousMonth)
        {
            var current = Parse("ماه جاری", referenceDate);
            var previous = Parse("ماه قبل", referenceDate);
            return current is null || previous is null
                ? null
                : new(current, previous, "ماه جاری در مقایسه با ماه قبل");
        }

        var comparesCurrentAndPreviousQuarter =
            ContainsAny(text, "فصل جاری", "این فصل") &&
            ContainsAny(text, "فصل قبل", "فصل گذشته");
        if (comparesCurrentAndPreviousQuarter)
        {
            var current = Parse("فصل جاری", referenceDate);
            var previous = Parse("فصل قبل", referenceDate);
            return current is null || previous is null
                ? null
                : new(current, previous, "فصل جاری در مقایسه با فصل قبل");
        }

        var comparesCurrentAndPreviousYear =
            ContainsAny(text, "امسال", "سال جاری") &&
            ContainsAny(text, "سال گذشته", "سال قبل", "پارسال");
        if (comparesCurrentAndPreviousYear)
        {
            var current = Parse("سال جاری", referenceDate);
            var previous = Parse("سال گذشته", referenceDate);
            return current is null || previous is null
                ? null
                : new(current, previous, "سال جاری در مقایسه با سال گذشته");
        }

        return null;
    }

    public static AccountingAssistantDateRange? Parse(string? question, DateTime? referenceDate = null)
    {
        var text = Normalize(question);
        if (text.Length == 0) return null;

        var explicitDates = Regex.Matches(text, @"(?<!\d)(?<y>(?:13|14)\d{2})/(?<m>\d{1,2})/(?<d>\d{1,2})(?!\d)");
        if (explicitDates.Count >= 2)
        {
            var first = ParseDate(explicitDates[0]);
            var second = ParseDate(explicitDates[1]);
            if (first is null || second is null || first > second) return null;
            return new(first.Value, second.Value);
        }
        if (explicitDates.Count == 1)
        {
            var date = ParseDate(explicitDates[0]);
            return date is null ? null : new(date.Value, date.Value);
        }

        var now = referenceDate ?? DateTime.Now;
        var currentYear = Calendar.GetYear(now);
        var yearMatch = Regex.Match(text, @"(?<!\d)(?<year>(?:13|14)\d{2})(?!\d)");
        var year = yearMatch.Success ? int.Parse(yearMatch.Groups["year"].Value, CultureInfo.InvariantCulture) : currentYear;

        if (text.Contains("سال گذشته", StringComparison.Ordinal) || text.Contains("سال قبل", StringComparison.Ordinal))
            year = yearMatch.Success ? year - 1 : currentYear - 1;

        var hasExplicitMonthWord = text.Contains("ماه ", StringComparison.Ordinal) || yearMatch.Success ||
            text.Contains("امسال", StringComparison.Ordinal) || text.Contains("سال جاری", StringComparison.Ordinal) ||
            text.Contains("سال گذشته", StringComparison.Ordinal) || text.Contains("سال قبل", StringComparison.Ordinal);
        var monthIndex = hasExplicitMonthWord
            ? Array.FindIndex(MonthNames, m => text.Contains(m, StringComparison.Ordinal))
            : -1;
        if (monthIndex >= 0)
        {
            var month = monthIndex + 1;
            return JalaliMonth(year, month);
        }

        if (text.Contains("ماه جاری", StringComparison.Ordinal) || text.Contains("ماه قبل", StringComparison.Ordinal) ||
            text.Contains("ماه گذشته", StringComparison.Ordinal) || text.Contains("ماه آینده", StringComparison.Ordinal) ||
            text.Contains("ماه بعد", StringComparison.Ordinal))
        {
            var month = Calendar.GetMonth(now);
            var monthYear = yearMatch.Success ? year : Calendar.GetYear(now);
            if (text.Contains("ماه قبل", StringComparison.Ordinal) || text.Contains("ماه گذشته", StringComparison.Ordinal))
            {
                month--;
                if (month == 0) { month = 12; monthYear--; }
            }
            else if (text.Contains("ماه آینده", StringComparison.Ordinal) || text.Contains("ماه بعد", StringComparison.Ordinal))
            {
                month++;
                if (month == 13) { month = 1; monthYear++; }
            }
            return JalaliMonth(monthYear, month);
        }

        var halfMatch = Regex.Match(text, @"نیمه\s*(?<half>اول|دوم|1|2)");
        if (halfMatch.Success)
        {
            var firstMonth = halfMatch.Groups["half"].Value is "اول" or "1" ? 1 : 7;
            var endMonth = firstMonth + 5;
            var from = ToDate(year, firstMonth, 1);
            var to = ToDate(year, endMonth, Calendar.GetDaysInMonth(year, endMonth));
            return from is null || to is null ? null : new(from.Value, to.Value);
        }

        var seasonMatch = Regex.Match(text, @"فصل\s*(?<season>اول|دوم|سوم|چهارم|1|2|3|4|یک|دو|سه|چهار|جاری|قبل|گذشته|بعد|آینده)");
        if (seasonMatch.Success)
        {
            var seasonName = seasonMatch.Groups["season"].Value;
            var seasonYear = yearMatch.Success ? year : currentYear;
            var season = seasonName switch
            {
                "اول" or "1" or "یک" => 1,
                "دوم" or "2" or "دو" => 2,
                "سوم" or "3" or "سه" => 3,
                "چهارم" or "4" or "چهار" => 4,
                "جاری" => (Calendar.GetMonth(now) - 1) / 3 + 1,
                "قبل" or "گذشته" => (Calendar.GetMonth(now) - 1) / 3,
                "بعد" or "آینده" => (Calendar.GetMonth(now) - 1) / 3 + 2,
                _ => 0
            };
            if (season == 0 && seasonName is "قبل" or "گذشته")
            {
                season = 4;
                seasonYear--;
            }
            if (season > 4 && seasonName is "بعد" or "آینده")
            {
                season = 1;
                seasonYear++;
            }
            if (season == 0) return null;
            var firstMonth = (season - 1) * 3 + 1;
            var from = ToDate(seasonYear, firstMonth, 1);
            var endMonth = firstMonth + 2;
            var to = ToDate(seasonYear, endMonth, Calendar.GetDaysInMonth(seasonYear, endMonth));
            return from is null || to is null ? null : new(from.Value, to.Value);
        }

        if (text.Contains("امسال", StringComparison.Ordinal) || text.Contains("سال جاری", StringComparison.Ordinal) ||
            text.Contains("سال گذشته", StringComparison.Ordinal) || text.Contains("سال قبل", StringComparison.Ordinal) ||
            yearMatch.Success)
            return JalaliYear(year);

        return null;
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(term => text.Contains(term, StringComparison.Ordinal));

    private static AccountingAssistantDateRange? JalaliYear(int year)
    {
        var from = ToDate(year, 1, 1);
        var to = ToDate(year, 12, Calendar.GetDaysInMonth(year, 12));
        return from is null || to is null ? null : new(from.Value, to.Value);
    }

    private static AccountingAssistantDateRange? JalaliMonth(int year, int month)
    {
        var from = ToDate(year, month, 1);
        var to = ToDate(year, month, Calendar.GetDaysInMonth(year, month));
        return from is null || to is null ? null : new(from.Value, to.Value);
    }

    private static DateOnly? ParseDate(Match match)
    {
        if (!int.TryParse(match.Groups["y"].Value, out var year) ||
            !int.TryParse(match.Groups["m"].Value, out var month) ||
            !int.TryParse(match.Groups["d"].Value, out var day))
            return null;
        return ToDate(year, month, day);
    }

    private static DateOnly? ToDate(int year, int month, int day)
    {
        if (year is < 1402 or > 1410) return null;
        try
        {
            return DateOnly.FromDateTime(Calendar.ToDateTime(year, month, day, 0, 0, 0, 0));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var chars = value.Trim().Replace('ي', 'ی').Replace('ك', 'ک')
            .Replace("این ماه", "ماه جاری", StringComparison.Ordinal)
            .Replace("این فصل", "فصل جاری", StringComparison.Ordinal)
            .Replace("پارسال", "سال گذشته", StringComparison.Ordinal)
            .Replace('‌', ' ').Replace('\u200c', ' ')
            .Replace('٠', '0').Replace('١', '1').Replace('٢', '2').Replace('٣', '3')
            .Replace('٤', '4').Replace('٥', '5').Replace('٦', '6').Replace('٧', '7')
            .Replace('٨', '8').Replace('٩', '9')
            .Replace('۰', '0').Replace('۱', '1').Replace('۲', '2').Replace('۳', '3')
            .Replace('۴', '4').Replace('۵', '5').Replace('۶', '6').Replace('۷', '7')
            .Replace('۸', '8').Replace('۹', '9');
        return Regex.Replace(chars, @"\s+", " ").Trim();
    }
}
