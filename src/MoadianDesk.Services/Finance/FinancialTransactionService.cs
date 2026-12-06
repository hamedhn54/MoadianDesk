using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;

namespace MoadianDesk.Services.Finance;

public sealed record FinancialAllocationInput(Guid InvoiceId, long AmountRial);

public sealed record CreateFinancialTransactionInput(
    Guid PersonId,
    FinancialTransactionDirection Direction,
    FinancialTransactionMethod Method,
    long AmountRial,
    DateOnly TransactionDate,
    string? Description,
    IReadOnlyCollection<FinancialAllocationInput> Allocations);

/// <summary>Records actual receipts/payments and allocates them to eligible credit invoices.</summary>
public sealed class FinancialTransactionService(MoadianDbContext db)
{
    private readonly MoadianDbContext _db = db;

    public async Task<FinancialTransaction> CreateAsync(
        CreateFinancialTransactionInput input,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(input.Direction) || !Enum.IsDefined(input.Method))
            throw new InvalidOperationException("نوع عملیات یا روش پرداخت معتبر نیست.");
        if (input.AmountRial <= 0)
            throw new InvalidOperationException("مبلغ پرداخت یا دریافت باید بیشتر از صفر باشد.");
        if (input.Method == FinancialTransactionMethod.Check)
            throw new InvalidOperationException("چک تا زمان نقدشدن، پرداخت یا دریافت واقعی محسوب نمی‌شود؛ ابتدا باید در دفتر چک ثبت و نقدشدن آن تأیید شود.");
        if (input.Direction == FinancialTransactionDirection.Receipt &&
            input.Method == FinancialTransactionMethod.LetterOfCredit)
            throw new InvalidOperationException("اعتبار اسنادی فقط برای پرداخت مجاز است و در دریافت قابل انتخاب نیست.");

        var requestedAllocations = input.Allocations.ToList();
        if (requestedAllocations.Any(x => x.AmountRial < 0))
            throw new InvalidOperationException("مبلغ تخصیص نمی‌تواند منفی باشد.");
        var allocations = requestedAllocations.Where(x => x.AmountRial > 0).ToList();
        if (allocations.Select(x => x.InvoiceId).Distinct().Count() != allocations.Count)
            throw new InvalidOperationException("هر صورتحساب در یک پرداخت فقط یک بار باید در فهرست تخصیص بیاید.");
        if (allocations.Sum(x => x.AmountRial) > input.AmountRial)
            throw new InvalidOperationException("مجموع تخصیص‌ها نمی‌تواند از مبلغ کل پرداخت یا دریافت بیشتر باشد.");

        await MoadianDatabase.InitializeAsync(_db, cancellationToken);
        await using var dbTransaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var personExists = await _db.Persons.AnyAsync(x => x.Id == input.PersonId, cancellationToken);
        if (!personExists)
            throw new InvalidOperationException("شخص انتخاب‌شده در پرونده اشخاص پیدا نشد.");

        var invoiceIds = allocations.Select(x => x.InvoiceId).ToList();
        var invoices = await _db.Invoices
            .Where(x => invoiceIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        if (invoices.Count != invoiceIds.Count)
            throw new InvalidOperationException("یک یا چند صورتحساب انتخاب‌شده دیگر در پایگاه داده وجود ندارد.");

        var requiredDirection = input.Direction == FinancialTransactionDirection.Payment
            ? InvoiceDirection.Purchase
            : InvoiceDirection.Sales;

        foreach (var allocation in allocations)
        {
            var invoice = invoices[allocation.InvoiceId];
            if (invoice.PersonId != input.PersonId)
                throw new InvalidOperationException("تخصیص به صورتحساب شخص دیگری مجاز نیست.");
            if (invoice.Direction != requiredDirection)
                throw new InvalidOperationException("نوع صورتحساب با مسیر پرداخت یا دریافت همخوانی ندارد.");
            if (!invoice.IsEligibleForDefinitiveBalance || invoice.IsRejected ||
                invoice.IsVoided || invoice.IsAwaitingResponse || invoice.SystemSettlementBalanceRial <= 0)
                throw new InvalidOperationException("فقط صورتحساب نسیه تأییدشده و دارای مانده قابل تخصیص است.");
            if (allocation.AmountRial > invoice.InternalBalanceRial)
                throw new InvalidOperationException($"مبلغ تخصیص به صورتحساب {invoice.TaxInvoiceNumber} از مانده باز برنامه بیشتر است.");
        }

        var transaction = new FinancialTransaction
        {
            PersonId = input.PersonId,
            Direction = input.Direction,
            Method = input.Method,
            AmountRial = input.AmountRial,
            TransactionDate = input.TransactionDate,
            Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim()
        };
        _db.FinancialTransactions.Add(transaction);
        _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
        {
            FinancialTransaction = transaction,
            EventType = FinancialEventType.Created,
            AmountRial = input.AmountRial,
            EffectiveDate = input.TransactionDate,
            Notes = transaction.Description
        });
        await _db.SaveChangesAsync(cancellationToken);

        foreach (var allocation in allocations)
        {
            var invoice = invoices[allocation.InvoiceId];
            _db.PaymentAllocations.Add(new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id,
                InvoiceId = invoice.Id,
                AmountRial = allocation.AmountRial
            });
            _db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
            {
                FinancialTransactionId = transaction.Id,
                EventType = FinancialEventType.AllocationCreated,
                AmountRial = allocation.AmountRial,
                EffectiveDate = input.TransactionDate,
                Notes = invoice.TaxInvoiceNumber
            });
        }
        await _db.SaveChangesAsync(cancellationToken);

        foreach (var allocation in allocations)
            invoices[allocation.InvoiceId].InternalBalanceRial -= allocation.AmountRial;

        await _db.SaveChangesAsync(cancellationToken);
        await dbTransaction.CommitAsync(cancellationToken);
        return transaction;
    }
}
