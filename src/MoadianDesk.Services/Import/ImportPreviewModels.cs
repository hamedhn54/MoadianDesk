using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;

namespace MoadianDesk.Services.Import;

public sealed class ImportPreviewResult
{
    public ImportDirection Direction { get; init; }
    public int JalaliYear { get; set; }
    public int FiscalQuarter { get; set; }
    public string SourceFileName { get; init; } = string.Empty;
    public string? FileSha256 { get; set; }
    public int TotalRowsReviewed { get; set; }
    public int CreditRows { get; set; }
    public int CashRowsIgnored { get; set; }
    public int ZeroBalanceRowsIgnored { get; set; }
    public int RejectedRowsIgnored { get; set; }
    public int RowsWithoutSettlementMethod { get; set; }
    public int InvalidRows { get; set; }
    public int NewInvoices { get; set; }
    public int UpdatedInvoices { get; set; }
    public int UnchangedInvoices { get; set; }
    public int NewPersons { get; set; }
    public int ExistingPersons { get; set; }
    public int UpdatedPersons { get; set; }
    public int InvalidPersonIdentifiers { get; set; }
    public bool RequiresDecision { get; set; }
    public List<string> Warnings { get; } = [];
    public List<InvoiceImportPreviewRow> Rows { get; } = [];
}

public sealed class InvoiceImportPreviewRow
{
    public int ExcelRowNumber { get; init; }
    public ImportRowOutcome Outcome { get; set; }
    public string Message { get; set; } = string.Empty;
    public string OutcomeLabel => Outcome switch
    {
        ImportRowOutcome.New => "جدید",
        ImportRowOutcome.Updated => "تغییرکرده",
        ImportRowOutcome.Unchanged => "بدون تغییر",
        ImportRowOutcome.Ignored => "نادیده‌گرفته‌شده",
        ImportRowOutcome.Invalid => "نامعتبر",
        _ => "نامشخص"
    };
    public string TaxInvoiceNumber { get; init; } = string.Empty;
    public string PersonName { get; init; } = string.Empty;
    public string PersonIdentifier { get; init; } = string.Empty;
    public string SettlementMethod { get; init; } = string.Empty;
    public string SystemStatus { get; init; } = string.Empty;
    public long TotalAmountRial { get; init; }
    public long BaseAmountRial { get; init; }
    public long VatAmountRial { get; init; }
    public long SystemSettlementBalanceRial { get; init; }
    public long SystemSettlementBalanceWithVatRial => TaxAmountCalculator.AddProportionalVat(SystemSettlementBalanceRial, BaseAmountRial, VatAmountRial);
    public string IssueDateLabel => PersianDateFormatter.Format(IssueDate);
    public DateOnly? IssueDate { get; init; }
    public int? FiscalYearJalaliYear { get; set; }
    public int? FiscalQuarter { get; set; }
    public string? SubjectType { get; init; }
    public string? ReferencedTaxInvoiceNumber { get; init; }
    public PersonIdentifierType? IdentifierType { get; init; }
    public PersonKind PersonKind { get; init; }
    public List<PersonIdentifierPreview> Identifiers { get; init; } = [];
    public Dictionary<string, string?> RawValues { get; init; } = [];
    public string? ExistingInvoiceId { get; set; }
    public string? ExistingPersonId { get; set; }
    public bool PersonIsNew { get; set; }
    public bool PersonNeedsUpdate { get; set; }
    public bool RequiresDecision { get; set; }
    public bool IsAwaitingResponse { get; init; }
    public bool IsRejected { get; init; }
    public bool IsVoided { get; init; }
    public bool IsEligibleForDefinitiveBalance { get; init; }
}

public sealed record PersonIdentifierPreview(PersonIdentifierType Type, string Value, string NormalizedValue);
