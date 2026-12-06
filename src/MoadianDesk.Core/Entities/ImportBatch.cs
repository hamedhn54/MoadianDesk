namespace MoadianDesk.Core.Entities;

public sealed class ImportBatch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ImportDirection Direction { get; set; }
    public ImportBatchStatus Status { get; set; } = ImportBatchStatus.Processing;
    public int? FiscalYearJalaliYear { get; set; }
    public FiscalYear? FiscalYear { get; set; }
    public int? FiscalQuarter { get; set; }
    public string SourceFileName { get; set; } = string.Empty;
    public string? FileSha256 { get; set; }
    public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public int TotalRowsReviewed { get; set; }
    public int CreditRowsImported { get; set; }
    public int CashRowsIgnored { get; set; }
    public int RowsWithoutSettlementMethod { get; set; }
    public int InvalidRows { get; set; }
    public int NewInvoices { get; set; }
    public int UpdatedInvoices { get; set; }
    public int UnchangedInvoices { get; set; }
    public int NewPersons { get; set; }
    public int UpdatedPersons { get; set; }
    public int InvalidPersonIdentifiers { get; set; }
    public string? Notes { get; set; }
    public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
    public ICollection<InvoiceChangeHistory> InvoiceChanges { get; set; } = new List<InvoiceChangeHistory>();
}
