using System.Globalization;
using System.Text;

namespace MoadianDesk.Core.Formatting;

public static class PersianDateFormatter
{
    private static readonly PersianCalendar Calendar = new();

    public static string Format(DateOnly? date)
    {
        if (date is null) return "—";
        return Format(date.Value.ToDateTime(TimeOnly.MinValue));
    }

    public static string Format(DateTime dateTime)
    {
        var year = Calendar.GetYear(dateTime);
        var month = Calendar.GetMonth(dateTime);
        var day = Calendar.GetDayOfMonth(dateTime);
        return ToPersianDigits($"{year:0000}/{month:00}/{day:00}");
    }

    public static string Format(DateTimeOffset dateTime, bool includeTime = true)
    {
        var local = dateTime.ToLocalTime();
        var date = Format(local.DateTime);
        return includeTime
            ? $"{date} {ToPersianDigits(local.ToString("HH:mm", CultureInfo.InvariantCulture))}"
            : date;
    }

    private static string ToPersianDigits(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
            builder.Append(character is >= '0' and <= '9' ? (char)('۰' + character - '0') : character);
        return builder.ToString();
    }
}
