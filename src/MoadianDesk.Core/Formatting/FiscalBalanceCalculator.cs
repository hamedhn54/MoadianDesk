using MoadianDesk.Core.Entities;

namespace MoadianDesk.Core.Formatting;

/// <summary>
/// Calculates the balance through a selected Jalali year. Prior-year open invoices remain
/// in the balance automatically; they are not copied or re-created in the following year.
/// </summary>
public static class FiscalBalanceCalculator
{
    public static long CalculateOutstandingBalance(IEnumerable<Invoice> invoices, int? throughJalaliYear)
    {
        return EligibleInvoices(invoices)
            .Where(invoice => !throughJalaliYear.HasValue ||
                !invoice.FiscalYearJalaliYear.HasValue ||
                invoice.FiscalYearJalaliYear.Value <= throughJalaliYear.Value)
            .Sum(invoice => invoice.InternalBalanceRial);
    }

    public static long CalculateBalanceForYear(IEnumerable<Invoice> invoices, int jalaliYear)
    {
        return EligibleInvoices(invoices)
            .Where(invoice => invoice.FiscalYearJalaliYear == jalaliYear)
            .Sum(invoice => invoice.InternalBalanceRial);
    }

    private static IEnumerable<Invoice> EligibleInvoices(IEnumerable<Invoice> invoices) =>
        invoices.Where(invoice => invoice.IsEligibleForDefinitiveBalance &&
            !invoice.IsVoided && !invoice.IsRejected && !invoice.IsAwaitingResponse);
}
