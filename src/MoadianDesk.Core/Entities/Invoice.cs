namespace MoadianDesk.Core.Entities;

public sealed class Invoice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TaxInvoiceNumber { get; set; } = string.Empty;
    public InvoiceDirection Direction { get; set; }
    public Guid PersonId { get; set; }
    public Person Person { get; set; } = null!;
    public string SettlementMethod { get; set; } = "نسیه";
    public string SystemStatus { get; set; } = string.Empty;
    public string? SubjectType { get; set; }
    public DateOnly? IssueDate { get; set; }
    public int? FiscalYearJalaliYear { get; set; }
    public FiscalYear? FiscalYear { get; set; }
    public int? FiscalQuarter { get; set; }
    public long TotalAmountRial { get; set; }
    public long BaseAmountRial { get; set; }
    public long VatAmountRial { get; set; }
    public long SystemSettlementBalanceRial { get; set; }
    public long InternalBalanceRial { get; set; }
    public bool IsVoided { get; set; }
    public bool IsRejected { get; set; }
    public bool IsAwaitingResponse { get; set; }
    public bool IsEligibleForDefinitiveBalance { get; set; }
    public string? RawRowJson { get; set; }
    public Guid? ImportBatchId { get; set; }
    public ImportBatch? ImportBatch { get; set; }
    public DateTimeOffset FirstImportedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastObservedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<InvoiceReference> References { get; set; } = new List<InvoiceReference>();
    public ICollection<InvoiceChangeHistory> ChangeHistory { get; set; } = new List<InvoiceChangeHistory>();
}

public sealed class InvoiceReference
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public Guid? ReferencedInvoiceId { get; set; }
    public Invoice? ReferencedInvoice { get; set; }
    public string ReferencedTaxInvoiceNumber { get; set; } = string.Empty;
    public InvoiceDirection ReferencedDirection { get; set; }
    public string? ReferenceType { get; set; }
    public DateOnly? ReferencedIssueDate { get; set; }
    public string? MinimalReferenceDataJson { get; set; }
}

public sealed class InvoiceChangeHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public Guid? ImportBatchId { get; set; }
    public ImportBatch? ImportBatch { get; set; }
    public DateTimeOffset ObservedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string ChangeType { get; set; } = string.Empty;
    public string? PreviousValuesJson { get; set; }
    public string? NewValuesJson { get; set; }
    public string? ChangedFieldsJson { get; set; }
}
