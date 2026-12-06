using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using Xunit;

namespace MoadianDesk.Tests.Finance;

public sealed class FiscalYearTests
{
    [Theory]
    [InlineData(2026, 10, 6, 1405, 3)]
    [InlineData(2026, 3, 21, 1405, 1)]
    [InlineData(2027, 3, 20, 1405, 4)]
    public void Jalali_period_is_derived_from_gregorian_issue_date(
        int year, int month, int day, int expectedYear, int expectedQuarter)
    {
        var period = JalaliFiscalCalendar.GetPeriod(new DateOnly(year, month, day));
        Assert.Equal(expectedYear, period.Year);
        Assert.Equal(expectedQuarter, period.Quarter);
    }

    [Fact]
    public void Balance_for_new_year_includes_open_invoices_from_previous_year_without_copying_them()
    {
        var priorYearInvoice = Invoice(1404, 800);
        var currentYearInvoice = Invoice(1405, 300);
        var futureInvoice = Invoice(1406, 100);

        var openingAndCurrentBalance = FiscalBalanceCalculator.CalculateOutstandingBalance(
            [priorYearInvoice, currentYearInvoice, futureInvoice], 1405);

        Assert.Equal(1_100, openingAndCurrentBalance);
        Assert.Equal(800, FiscalBalanceCalculator.CalculateOutstandingBalance(
            [priorYearInvoice, currentYearInvoice, futureInvoice], 1404));
        Assert.Equal(800, FiscalBalanceCalculator.CalculateOutstandingBalance(
            [priorYearInvoice, currentYearInvoice, futureInvoice], 1404));
        Assert.Equal(300, FiscalBalanceCalculator.CalculateBalanceForYear(
            [priorYearInvoice, currentYearInvoice, futureInvoice], 1405));
        Assert.Equal(3, new[] { priorYearInvoice, currentYearInvoice, futureInvoice }.Length);
    }

    private static Invoice Invoice(int jalaliYear, long balance) => new()
    {
        FiscalYearJalaliYear = jalaliYear,
        FiscalQuarter = 1,
        InternalBalanceRial = balance,
        IsEligibleForDefinitiveBalance = true,
        SystemStatus = "تأیید شده"
    };
}
