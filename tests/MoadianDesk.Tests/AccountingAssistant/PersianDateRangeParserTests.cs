using System.Globalization;
using MoadianDesk.Services.AccountingAssistant;
using Xunit;

namespace MoadianDesk.Tests.AccountingAssistant;

public sealed class PersianDateRangeParserTests
{
    private static readonly PersianCalendar Calendar = new();

    [Fact]
    public void Parses_explicit_Jalali_date_range_to_stored_Gregorian_dates()
    {
        var result = PersianDateRangeParser.Parse("از ۱۴۰۵/۰۱/۰۱ تا ۱۴۰۵/۰۱/۳۱");

        Assert.NotNull(result);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 1, 1, 0, 0, 0, 0)), result!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 1, 31, 0, 0, 0, 0)), result.ToDate);
    }

    [Fact]
    public void Parses_named_month_with_explicit_year()
    {
        var result = PersianDateRangeParser.Parse("صورتحساب‌های فروردین ۱۴۰۵");

        Assert.NotNull(result);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 1, 1, 0, 0, 0, 0)), result!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 1, 31, 0, 0, 0, 0)), result.ToDate);
    }

    [Fact]
    public void Parses_named_month_with_current_relative_year()
    {
        var reference = Calendar.ToDateTime(1405, 7, 10, 12, 0, 0, 0);
        var result = PersianDateRangeParser.Parse("صورتحساب‌های مهر امسال", reference);

        Assert.NotNull(result);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 7, 1, 0, 0, 0, 0)), result!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 7, 30, 0, 0, 0, 0)), result.ToDate);
    }

    [Fact]
    public void Parses_quarter_with_explicit_year()
    {
        var result = PersianDateRangeParser.Parse("فصل دوم سال ۱۴۰۵");

        Assert.NotNull(result);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 4, 1, 0, 0, 0, 0)), result!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 6, 31, 0, 0, 0, 0)), result.ToDate);
    }

    [Fact]
    public void Parses_current_and_previous_quarters_using_reference_date()
    {
        var reference = Calendar.ToDateTime(1405, 7, 10, 12, 0, 0, 0);
        var current = PersianDateRangeParser.Parse("فصل جاری", reference);
        var previous = PersianDateRangeParser.Parse("فصل قبل", reference);

        Assert.NotNull(current);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 7, 1, 0, 0, 0, 0)), current!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 9, 30, 0, 0, 0, 0)), current.ToDate);
        Assert.NotNull(previous);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 4, 1, 0, 0, 0, 0)), previous!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 6, 31, 0, 0, 0, 0)), previous.ToDate);
    }

    [Theory]
    [InlineData("مقایسه این ماه با ماه قبل")]
    [InlineData("مقایسه ماه جاری نسبت به ماه گذشته")]
    public void Parses_current_versus_previous_month_comparison(string question)
    {
        var reference = Calendar.ToDateTime(1405, 5, 12, 12, 0, 0, 0);
        var comparison = PersianDateRangeParser.ParseComparison(question, reference);

        Assert.NotNull(comparison);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 5, 1, 0, 0, 0, 0)), comparison!.CurrentPeriod.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 4, 1, 0, 0, 0, 0)), comparison.ComparisonPeriod.FromDate);
        Assert.Equal("ماه جاری در مقایسه با ماه قبل", comparison.PeriodLabel);
    }

    [Fact]
    public void Parses_current_versus_previous_quarter_and_year_comparisons()
    {
        var reference = Calendar.ToDateTime(1405, 7, 12, 12, 0, 0, 0);
        var quarter = PersianDateRangeParser.ParseComparison("مقایسه این فصل با فصل قبل", reference);
        var year = PersianDateRangeParser.ParseComparison("مقایسه امسال با پارسال", reference);

        Assert.NotNull(quarter);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 7, 1, 0, 0, 0, 0)), quarter!.CurrentPeriod.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 4, 1, 0, 0, 0, 0)), quarter.ComparisonPeriod.FromDate);
        Assert.NotNull(year);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 1, 1, 0, 0, 0, 0)), year!.CurrentPeriod.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1404, 1, 1, 0, 0, 0, 0)), year.ComparisonPeriod.FromDate);
    }

    [Fact]
    public void Does_not_infer_a_comparison_without_comparison_language()
    {
        Assert.Null(PersianDateRangeParser.ParseComparison("صورتحساب‌های ماه قبل"));
    }

    [Fact]
    public void Parses_next_month_and_quarter_using_reference_date()
    {
        var reference = Calendar.ToDateTime(1405, 12, 10, 12, 0, 0, 0);
        var nextMonth = PersianDateRangeParser.Parse("ماه آینده", reference);
        var nextQuarter = PersianDateRangeParser.Parse("فصل بعد", reference);

        Assert.NotNull(nextMonth);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1406, 1, 1, 0, 0, 0, 0)), nextMonth!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1406, 1, 31, 0, 0, 0, 0)), nextMonth.ToDate);
        Assert.NotNull(nextQuarter);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1406, 1, 1, 0, 0, 0, 0)), nextQuarter!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1406, 3, 31, 0, 0, 0, 0)), nextQuarter.ToDate);
    }

    [Fact]
    public void Parses_second_half_of_explicit_Jalali_year()
    {
        var result = PersianDateRangeParser.Parse("نیمه دوم سال ۱۴۰۵");

        Assert.NotNull(result);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 7, 1, 0, 0, 0, 0)), result!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1405, 12, Calendar.GetDaysInMonth(1405, 12), 0, 0, 0, 0)), result.ToDate);
    }

    [Fact]
    public void Parses_previous_month_using_supplied_reference_date()
    {
        var reference = Calendar.ToDateTime(1405, 1, 10, 12, 0, 0, 0);
        var result = PersianDateRangeParser.Parse("ماه قبل", reference);

        Assert.NotNull(result);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1404, 12, 1, 0, 0, 0, 0)), result!.FromDate);
        Assert.Equal(DateOnly.FromDateTime(Calendar.ToDateTime(1404, 12, Calendar.GetDaysInMonth(1404, 12), 0, 0, 0, 0)), result.ToDate);
    }

    [Theory]
    [InlineData("سال ۱۴۰۱")]
    [InlineData("سال ۱۴۱۱")]
    public void Rejects_years_outside_supported_fiscal_range(string question)
    {
        Assert.True(PersianDateRangeParser.ContainsDateFilter(question));
        Assert.Null(PersianDateRangeParser.Parse(question));
    }

    [Fact]
    public void Invalid_or_reversed_explicit_range_is_not_silently_accepted()
    {
        Assert.Null(PersianDateRangeParser.Parse("از ۱۴۰۵/۰۲/۰۱ تا ۱۴۰۵/۰۱/۰۱"));
        Assert.Null(PersianDateRangeParser.Parse("از ۱۴۰۵/۱۳/۰۱ تا ۱۴۰۵/۱۳/۰۲"));
    }

    [Fact]
    public void Detects_date_filter_intent_without_guessing_an_unparseable_range()
    {
        Assert.True(PersianDateRangeParser.ContainsDateFilter("گزارش در ماه قبل"));
        Assert.Null(PersianDateRangeParser.Parse("گزارش در ماه نامشخص"));
        Assert.False(PersianDateRangeParser.ContainsDateFilter("گزارش صورتحساب‌های فروش"));
    }
}
