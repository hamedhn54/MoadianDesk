namespace MoadianDesk.Core.Entities;

/// <summary>A real-world settled payment or receipt. System-reported payments are stored separately.</summary>
public sealed class FinancialTransaction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PersonId { get; set; }
    public Person Person { get; set; } = null!;
    public FinancialTransactionDirection Direction { get; set; }
    public FinancialTransactionMethod Method { get; set; }
    public long AmountRial { get; set; }
    public DateOnly TransactionDate { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<PaymentAllocation> Allocations { get; set; } = new List<PaymentAllocation>();
    public ICollection<FinancialTransactionEvent> Events { get; set; } = new List<FinancialTransactionEvent>();
}

/// <summary>Allocates part of a real transaction to one invoice. Partial allocation is supported.</summary>
public sealed class PaymentAllocation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FinancialTransactionId { get; set; }
    public FinancialTransaction FinancialTransaction { get; set; } = null!;
    public Guid InvoiceId { get; set; }
    public Invoice Invoice { get; set; } = null!;
    public long AmountRial { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Check register. A check has no invoice-balance effect until it is cleared.</summary>
public sealed class CheckInstrument
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PersonId { get; set; }
    public Person Person { get; set; } = null!;
    public CheckDirection Direction { get; set; }
    public string CheckNumber { get; set; } = string.Empty;
    public string? BankName { get; set; }
    public string? SayadIdentifier { get; set; }
    public string? BranchName { get; set; }
    public string? AccountHolder { get; set; }
    public long AmountRial { get; set; }
    public DateOnly InstrumentDate { get; set; }
    public DateOnly DueDate { get; set; }
    public DateOnly? ClearedDate { get; set; }
    public CheckStatus Status { get; set; } = CheckStatus.Pending;
    public Guid? FinancialTransactionId { get; set; }
    public FinancialTransaction? FinancialTransaction { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<FinancialTransactionEvent> Events { get; set; } = new List<FinancialTransactionEvent>();
}

/// <summary>Append-only audit events; corrections are represented by reversal events, not deletion.</summary>
public sealed class FinancialTransactionEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? FinancialTransactionId { get; set; }
    public FinancialTransaction? FinancialTransaction { get; set; }
    public Guid? CheckInstrumentId { get; set; }
    public CheckInstrument? CheckInstrument { get; set; }
    public Guid? RelatedEventId { get; set; }
    public FinancialEventType EventType { get; set; }
    public long AmountRial { get; set; }
    public DateOnly? EffectiveDate { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
