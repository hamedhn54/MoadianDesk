namespace MoadianDesk.Core.Entities;

/// <summary>
/// Iranian fiscal year (Farvardin through Esfand). The year is identified by its Jalali year number.
/// Invoices remain attached to their issue year; balances are carried forward by cumulative
/// outstanding invoices rather than duplicating invoices into later fiscal years.
/// </summary>
public sealed class FiscalYear
{
    public int JalaliYear { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
    public ICollection<ImportBatch> ImportBatches { get; set; } = new List<ImportBatch>();
}
