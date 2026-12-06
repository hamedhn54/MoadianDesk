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
        return invoices
            .Where(invoice => invoice.IsEligibleForDefinitiveBalance &&
                !invoice.IsVoided && !invoice.IsRejected && !invoice.IsAwaitingResponse)
            .Where(invoice => !throughJalaliYear.HasValue ||
                !invoice.FiscalYearJalaliYear.HasValue ||
                invoice.FiscalYearJalaliYear.Value <= throughJalaliYear.Value)
            .Sum(invoice => invoice.InternalBalanceRial);
    }
}
