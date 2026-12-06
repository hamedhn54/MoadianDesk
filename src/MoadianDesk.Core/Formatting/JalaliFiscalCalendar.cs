using System.Globalization;

namespace MoadianDesk.Core.Formatting;

public static class JalaliFiscalCalendar
{
    public static (int Year, int Quarter) GetPeriod(DateOnly date)
    {
        var calendar = new PersianCalendar();
        var value = date.ToDateTime(TimeOnly.MinValue);
        var month = calendar.GetMonth(value);
        return (calendar.GetYear(value), ((month - 1) / 3) + 1);
    }

    public static (DateOnly Start, DateOnly End) GetRange(int jalaliYear)
    {
        var calendar = new PersianCalendar();
        var start = DateOnly.FromDateTime(calendar.ToDateTime(jalaliYear, 1, 1, 0, 0, 0, 0));
        var end = DateOnly.FromDateTime(calendar.ToDateTime(jalaliYear, 12, 29, 0, 0, 0, 0));
        if (calendar.IsLeapYear(jalaliYear))
            end = DateOnly.FromDateTime(calendar.ToDateTime(jalaliYear, 12, 30, 0, 0, 0, 0));
        return (start, end);
    }

    public static string GetTitle(int jalaliYear) => $"سال مالی {jalaliYear}";
}
