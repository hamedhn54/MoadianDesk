using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;
using Xunit;

namespace MoadianDesk.Tests.Finance;

public sealed class FinancialTransactionServiceTests
{
    [Fact]
    public async Task CreatePayment_AllocationStartsPendingWithoutReducingProgramOutstandingBalance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);

        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), "پرداخت آزمایشی",
            [new FinancialAllocationInput(invoice.Id, 400)]));

        Assert.Equal(700, transaction.AmountRial);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(400, (await database.Context.PaymentAllocations.SingleAsync()).AmountRial);
        Assert.Equal(AllocationSystemStatus.Pending, (await database.Context.PaymentAllocations.SingleAsync()).SystemStatus);
        Assert.Equal(2, await database.Context.FinancialTransactionEvents.CountAsync());
    }

    [Fact]
    public async Task CreateUnallocatedPayment_DoesNotChangeInvoiceBalance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);

        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), "پرداخت بدون تخصیص", []));

        Assert.Equal(700, transaction.AmountRial);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
    }

    [Fact]
    public async Task AllocateAsync_AllowsLaterPartialAllocationToSameInvoice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), null, []));

        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 400)]);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 200)]);

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(2, await database.Context.PaymentAllocations.CountAsync());
        Assert.Equal(600, await database.Context.PaymentAllocations.SumAsync(x => x.AmountRial));
        Assert.Equal(2, await database.Context.FinancialTransactionEvents.CountAsync(x =>
            x.EventType == FinancialEventType.AllocationCreated));
    }

    [Fact]
    public async Task AllocateAsync_RejectsAmountAboveUnallocatedTransactionBalance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.Setoff,
            500, new DateOnly(2026, 10, 10), null, []));

        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 300)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 201)]));

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(300, (await database.Context.PaymentAllocations.SingleAsync()).AmountRial);
    }

    [Fact]
    public async Task CreateReceipt_RejectsLetterOfCredit()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            new CreateFinancialTransactionInput(person.Id, FinancialTransactionDirection.Receipt,
                FinancialTransactionMethod.LetterOfCredit, 100, new DateOnly(2026, 10, 10), null, [])));
    }

    [Fact]
    public async Task CreatePayment_RejectsAllocationAboveInvoiceBalance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            new CreateFinancialTransactionInput(person.Id, FinancialTransactionDirection.Payment,
                FinancialTransactionMethod.Setoff, 1_200, new DateOnly(2026, 10, 10), null,
                [new FinancialAllocationInput(invoice.Id, 1_001)])));

        Assert.Empty(await database.Context.FinancialTransactions.ToListAsync());
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
    }

    [Fact]
    public async Task CreatePayment_RejectsAllocationsAboveTransactionAmount()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            new CreateFinancialTransactionInput(person.Id, FinancialTransactionDirection.Payment,
                FinancialTransactionMethod.BankTransfer, 300, new DateOnly(2026, 10, 10), null,
                [new FinancialAllocationInput(invoice.Id, 301)])));
        Assert.Empty(await database.Context.FinancialTransactions.ToListAsync());
    }

    [Fact]
    public async Task CreatePayment_RejectsInvoiceBelongingToAnotherPerson()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var otherPerson = new Person { DisplayName = "شخص دیگر", Kind = PersonKind.LegalEntity };
        database.Context.Persons.Add(otherPerson);
        await database.Context.SaveChangesAsync();

        var service = new FinancialTransactionService(database.Context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            new CreateFinancialTransactionInput(otherPerson.Id, FinancialTransactionDirection.Payment,
                FinancialTransactionMethod.BankTransfer, 100, new DateOnly(2026, 10, 10), null,
                [new FinancialAllocationInput(invoice.Id, 100)])));
    }

    [Fact]
    public async Task CreateTransaction_RejectsCheckBeforeItIsCleared()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            new CreateFinancialTransactionInput(person.Id, FinancialTransactionDirection.Payment,
                FinancialTransactionMethod.Check, 100, new DateOnly(2026, 10, 10), null, [])));
    }


    [Fact]
    public async Task CreateCheck_StoresRequiredDetailsWithoutCreatingFinancialTransaction()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);

        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Payment,
            "123456", 250, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1),
            "123456789012", "بانک نمونه", "شعبه مرکزی", "شرکت نمونه");

        Assert.Equal(CheckDirection.Issued, check.Direction);
        Assert.Equal(CheckStatus.Pending, check.Status);
        Assert.Equal(0, await database.Context.FinancialTransactions.CountAsync());
        Assert.Equal(1, await database.Context.CheckInstruments.CountAsync());
    }

    [Fact]
    public async Task ClearCheck_CreatesFinancialTransaction_AndBounceKeepsAuditTrail()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Receipt,
            "987654", 300, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 10));

        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cleared, new DateOnly(2026, 10, 10));
        Assert.Equal(1, await database.Context.FinancialTransactions.CountAsync());
        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Bounced, new DateOnly(2026, 10, 12));
        Assert.Equal(CheckStatus.Bounced, (await database.Context.CheckInstruments.SingleAsync()).Status);
        Assert.Contains(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.Reversed);
    }

    [Fact]
    public async Task BounceClearedCheck_ReversesAllocationsAndRestoresInvoiceBalance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Receipt,
            "CHK-BOUNCE-01", 700, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 10));

        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cleared, new DateOnly(2026, 10, 10));
        var transaction = await database.Context.FinancialTransactions.SingleAsync();
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 400)]);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(1, await database.Context.PaymentAllocations.CountAsync());
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed);
        Assert.Equal(600, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Bounced, new DateOnly(2026, 10, 12));

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(1, await database.Context.PaymentAllocations.CountAsync());
        Assert.True((await database.Context.PaymentAllocations.SingleAsync()).IsFinanciallyReversed);
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Rejected, "اصلاح وضعیت سامانه پس از برگشت چک");
        Assert.Equal(AllocationSystemStatus.Rejected, (await database.Context.PaymentAllocations.SingleAsync()).SystemStatus);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(CheckStatus.Bounced, (await database.Context.CheckInstruments.SingleAsync()).Status);
        Assert.Contains(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.AllocationCreated);
        Assert.Contains(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.AllocationReversed);
        Assert.Contains(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.Reversed);
        var reversal = await database.Context.FinancialTransactionEvents
            .SingleAsync(x => x.EventType == FinancialEventType.AllocationReversed);
        Assert.Equal(400, reversal.AmountRial);
        Assert.Contains(invoice.TaxInvoiceNumber, reversal.Notes);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 100)]));
    }

    [Fact]
    public async Task BouncePendingCheck_DoesNotCreateOrReverseFinancialTransaction()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Payment,
            "CHK-BOUNCE-02", 250, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1));

        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Bounced, new DateOnly(2026, 10, 5));

        Assert.Equal(CheckStatus.Bounced, (await database.Context.CheckInstruments.SingleAsync()).Status);
        Assert.Empty(await database.Context.FinancialTransactions.ToListAsync());
        Assert.Contains(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.Bounced);
        Assert.DoesNotContain(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.Reversed);
    }

    [Fact]
    public async Task CancelPendingCheck_DoesNotCreateFinancialTransaction()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Payment,
            "CHK-CANCEL-01", 250, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1));

        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cancelled, new DateOnly(2026, 10, 5));

        Assert.Equal(CheckStatus.Cancelled, (await database.Context.CheckInstruments.SingleAsync()).Status);
        Assert.Empty(await database.Context.FinancialTransactions.ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ChangeCheckStatusAsync(check.Id, CheckStatus.Pending, new DateOnly(2026, 10, 6)));
    }

    [Fact]
    public async Task AllocateAsync_RejectsCancelledCheckTransaction()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Payment,
            "CHK-CANCEL-ALLOC-01", 500, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1));
        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cancelled, new DateOnly(2026, 10, 5));

        var transaction = new FinancialTransaction
        {
            PersonId = person.Id, Direction = FinancialTransactionDirection.Payment,
            Method = FinancialTransactionMethod.Check, AmountRial = 500,
            TransactionDate = new DateOnly(2026, 10, 5)
        };
        database.Context.FinancialTransactions.Add(transaction);
        check.FinancialTransactionId = transaction.Id;
        await database.Context.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 300)]));
        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
    }

    [Fact]
    public async Task InitializeAsync_RepairsExistingAllocationsForPreviouslyBouncedChecks()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var transaction = new FinancialTransaction
        {
            PersonId = person.Id, Direction = FinancialTransactionDirection.Receipt,
            Method = FinancialTransactionMethod.Check, AmountRial = 700,
            TransactionDate = new DateOnly(2026, 10, 10)
        };
        var check = new CheckInstrument
        {
            PersonId = person.Id, Direction = CheckDirection.Received, CheckNumber = "LEGACY-BOUNCED",
            AmountRial = 700, InstrumentDate = new DateOnly(2026, 10, 1),
            DueDate = new DateOnly(2026, 10, 10), ClearedDate = new DateOnly(2026, 10, 10),
            Status = CheckStatus.Bounced, FinancialTransaction = transaction
        };
        database.Context.FinancialTransactions.Add(transaction);
        database.Context.CheckInstruments.Add(check);
        database.Context.PaymentAllocations.Add(new PaymentAllocation
        {
            FinancialTransaction = transaction, Invoice = invoice, AmountRial = 400
        });
        invoice.InternalBalanceRial = 600;
        database.Context.FinancialTransactionEvents.AddRange(
            new FinancialTransactionEvent
            {
                FinancialTransaction = transaction, CheckInstrument = check,
                EventType = FinancialEventType.Cleared, AmountRial = 700,
                EffectiveDate = new DateOnly(2026, 10, 10)
            },
            new FinancialTransactionEvent
            {
                FinancialTransaction = transaction, CheckInstrument = check,
                EventType = FinancialEventType.Bounced, AmountRial = 700,
                EffectiveDate = new DateOnly(2026, 10, 12)
            },
            new FinancialTransactionEvent
            {
                FinancialTransaction = transaction, CheckInstrument = check,
                EventType = FinancialEventType.Reversed, AmountRial = 700,
                EffectiveDate = new DateOnly(2026, 10, 12)
            },
            new FinancialTransactionEvent
            {
                FinancialTransaction = transaction, EventType = FinancialEventType.AllocationCreated,
                AmountRial = 400, EffectiveDate = new DateOnly(2026, 10, 10),
                Notes = invoice.TaxInvoiceNumber
            });
        await database.Context.SaveChangesAsync();

        await MoadianDatabase.InitializeAsync(database.Context);

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
        Assert.Equal(1, await database.Context.FinancialTransactionEvents.CountAsync(
            x => x.EventType == FinancialEventType.AllocationReversed));
        Assert.Equal(1, await database.Context.FinancialTransactionEvents.CountAsync(
            x => x.EventType == FinancialEventType.Reversed));
    }

    [Fact]
    public async Task UpdateTransaction_ChangesDetailsWithoutChangingExistingInvoiceAllocation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), "شرح اولیه",
            [new FinancialAllocationInput(invoice.Id, 400)]));

        await service.UpdateAsync(transaction.Id, new UpdateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.Setoff,
            600, new DateOnly(2026, 10, 12), "شرح اصلاح‌شده"));

        var updated = await database.Context.FinancialTransactions.SingleAsync();
        Assert.Equal(600, updated.AmountRial);
        Assert.Equal(FinancialTransactionMethod.Setoff, updated.Method);
        Assert.Equal(new DateOnly(2026, 10, 12), updated.TransactionDate);
        Assert.Equal("شرح اصلاح‌شده", updated.Description);
        Assert.Equal(400, (await database.Context.PaymentAllocations.SingleAsync()).AmountRial);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Contains(await database.Context.FinancialTransactionEvents.Select(x => x.EventType).ToListAsync(),
            x => x == FinancialEventType.Updated);
    }

    [Fact]
    public async Task UpdateTransaction_RejectsAmountBelowExistingAllocations()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), null,
            [new FinancialAllocationInput(invoice.Id, 400)]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(transaction.Id,
            new UpdateFinancialTransactionInput(person.Id, FinancialTransactionDirection.Payment,
                FinancialTransactionMethod.Setoff, 399, new DateOnly(2026, 10, 12), null)));

        Assert.Equal(700, (await database.Context.FinancialTransactions.SingleAsync()).AmountRial);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
    }

    [Fact]
    public async Task UpdateTransaction_RejectsChangingPartyOrDirectionWhenAllocationsExist()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var otherPerson = new Person { DisplayName = "شخص دوم", Kind = PersonKind.LegalEntity };
        database.Context.Persons.Add(otherPerson);
        await database.Context.SaveChangesAsync();
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), null,
            [new FinancialAllocationInput(invoice.Id, 400)]));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(transaction.Id,
            new UpdateFinancialTransactionInput(otherPerson.Id, FinancialTransactionDirection.Payment,
                FinancialTransactionMethod.BankTransfer, 700, new DateOnly(2026, 10, 10), null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateAsync(transaction.Id,
            new UpdateFinancialTransactionInput(person.Id, FinancialTransactionDirection.Receipt,
                FinancialTransactionMethod.BankTransfer, 700, new DateOnly(2026, 10, 10), null)));
    }

    [Fact]
    public async Task AllocationStatusChangesApplyAndReverseBalanceEffectsAndKeepHistory()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 10), null, []));

        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 600)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        Assert.Equal(AllocationSystemStatus.Pending, allocation.SystemStatus);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed, "تأیید در سامانه");
        Assert.Equal(400, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Rejected, "رد توسط طرف مقابل");
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.NoResponse, "مهلت واکنش پایان یافت");
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(AllocationSystemStatus.NoResponse, (await database.Context.PaymentAllocations.SingleAsync()).SystemStatus);
        Assert.Equal(4, await database.Context.PaymentAllocationStatusHistory.CountAsync());
    }

    [Fact]
    public async Task AllocateAsync_ReservesNoResponseCapacityOnInvoice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var first = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 10), null, []));
        var second = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 11), null, []));

        await service.AllocateAsync(first.Id, [new FinancialAllocationInput(invoice.Id, 700)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.NoResponse, "عدم دریافت پاسخ");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateAsync(second.Id, [new FinancialAllocationInput(invoice.Id, 400)]));

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(1, await database.Context.PaymentAllocations.CountAsync());
    }

    [Fact]
    public async Task AllocateTransactionsToInvoice_CreatesAtomicManyToOneAllocations()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var first = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Receipt, FinancialTransactionMethod.BankTransfer,
            400, new DateOnly(2026, 10, 10), null, []));
        var second = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Receipt, FinancialTransactionMethod.Setoff,
            600, new DateOnly(2026, 10, 11), null, []));

        await service.AllocateTransactionsToInvoiceAsync(invoice.Id,
        [
            new FinancialTransactionAllocationInput(first.Id, 300),
            new FinancialTransactionAllocationInput(second.Id, 500)
        ]);

        var allocations = await database.Context.PaymentAllocations.OrderBy(x => x.AmountRial).ToListAsync();
        Assert.Equal(2, allocations.Count);
        Assert.Equal(800, allocations.Sum(x => x.AmountRial));
        Assert.All(allocations, x => Assert.Equal(AllocationSystemStatus.Pending, x.SystemStatus));
        Assert.All(allocations, x => Assert.Equal(invoice.Id, x.InvoiceId));
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(2, await database.Context.PaymentAllocationStatusHistory.CountAsync());
    }

    [Fact]
    public async Task AllocateTransactionsToInvoice_RejectsAmountsBeyondInvoiceCapacity()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var first = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Receipt, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), null, []));
        var second = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Receipt, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 11), null, []));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AllocateTransactionsToInvoiceAsync(invoice.Id,
        [
            new FinancialTransactionAllocationInput(first.Id, 600),
            new FinancialTransactionAllocationInput(second.Id, 500)
        ]));

        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
    }

    [Fact]
    public async Task UpdateAllocation_ChangesPendingReservationAndAuditTrail()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            900, new DateOnly(2026, 10, 10), null, []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 400)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();

        await service.UpdateAllocationAsync(allocation.Id, new UpdateAllocationInput(700, "اصلاح مبلغ تخصیص"));

        Assert.Equal(700, (await database.Context.PaymentAllocations.SingleAsync()).AmountRial);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        var audit = await database.Context.FinancialTransactionEvents.SingleAsync(x => x.EventType == FinancialEventType.Updated);
        Assert.Contains("400", audit.Notes);
        Assert.Contains("700", audit.Notes);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateAllocationAsync(allocation.Id, new UpdateAllocationInput(1_001)));
    }

    [Fact]
    public async Task UpdateNoResponseAllocation_CannotConsumeCapacityReservedByOtherAllocations()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var first = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 10), null, []));
        var second = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 11), null, []));
        await service.AllocateAsync(first.Id, [new FinancialAllocationInput(invoice.Id, 400)]);
        await service.AllocateAsync(second.Id, [new FinancialAllocationInput(invoice.Id, 300)]);
        var firstAllocation = await database.Context.PaymentAllocations.SingleAsync(x => x.FinancialTransactionId == first.Id);
        await service.ChangeAllocationStatusAsync(firstAllocation.Id, AllocationSystemStatus.NoResponse, "بدون پاسخ");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateAllocationAsync(firstAllocation.Id, new UpdateAllocationInput(800)));

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Equal(400, (await database.Context.PaymentAllocations.SingleAsync(x => x.Id == firstAllocation.Id)).AmountRial);
    }

    [Fact]
    public async Task UpdatePendingAllocation_CannotExceedInvoiceBalanceAfterOtherPendingReservations()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            1_500, new DateOnly(2026, 10, 10), null, []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 300)]);
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 400)]);
        var allocations = await database.Context.PaymentAllocations.OrderBy(x => x.AmountRial).ToListAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateAllocationAsync(allocations[0].Id, new UpdateAllocationInput(700)));

        Assert.Equal(new long[] { 300, 400 },
            await database.Context.PaymentAllocations.OrderBy(x => x.AmountRial).Select(x => x.AmountRial).ToArrayAsync());
    }

    [Fact]
    public async Task UpdateConfirmedAllocation_RecalculatesInvoiceBalanceByAmountDifference()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 10), null, []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 300)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed);
        Assert.Equal(700, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.UpdateAllocationAsync(allocation.Id, new UpdateAllocationInput(500));
        Assert.Equal(500, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.UpdateAllocationAsync(allocation.Id, new UpdateAllocationInput(200));
        Assert.Equal(800, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
    }

    [Fact]
    public async Task UpdateCheck_ChangesOnlyPendingCheckAndKeepsAuditHistory()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Payment,
            "CHK-EDIT-01", 250, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1),
            "SAYAD-OLD", "بانک قدیم", "شعبه قدیم", "صاحب قبلی");

        await service.UpdateCheckAsync(check.Id, new UpdateCheckInput(
            person.Id, FinancialTransactionDirection.Payment, "CHK-EDIT-02", 400,
            new DateOnly(2026, 10, 2), new DateOnly(2026, 11, 2),
            "SAYAD-NEW", "بانک جدید", "شعبه جدید", "صاحب جدید", "اصلاح اطلاعات چک"));

        var updated = await database.Context.CheckInstruments.SingleAsync();
        Assert.Equal("CHK-EDIT-02", updated.CheckNumber);
        Assert.Equal(400, updated.AmountRial);
        Assert.Equal(new DateOnly(2026, 10, 2), updated.InstrumentDate);
        Assert.Equal(new DateOnly(2026, 11, 2), updated.DueDate);
        Assert.Equal("SAYAD-NEW", updated.SayadIdentifier);
        Assert.Equal(2, await database.Context.FinancialTransactionEvents.CountAsync(x =>
            x.CheckInstrumentId == check.Id));
        Assert.Contains(await database.Context.FinancialTransactionEvents
            .Where(x => x.CheckInstrumentId == check.Id).Select(x => x.Notes).ToListAsync(),
            note => note != null && note.Contains("CHK-EDIT-01") && note.Contains("CHK-EDIT-02"));
    }

    [Fact]
    public async Task UpdateCheck_RejectsChangesAfterCheckLifecycleStarted()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Payment,
            "CHK-EDIT-03", 250, new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1));
        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cleared, new DateOnly(2026, 11, 1));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateCheckAsync(check.Id,
            new UpdateCheckInput(person.Id, FinancialTransactionDirection.Payment, "CHK-EDIT-04", 300,
                new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1), null, null, null, null, null)));
        Assert.Equal("CHK-EDIT-03", (await database.Context.CheckInstruments.SingleAsync()).CheckNumber);
        Assert.Equal(1, await database.Context.FinancialTransactions.CountAsync());
    }

    [Fact]
    public async Task DeleteOperation_RejectsTransactionsWithAllocations()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), "پرداخت دارای تخصیص",
            [new FinancialAllocationInput(invoice.Id, 400)]));
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteAsync(transaction.Id));

        Assert.Equal(600, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Single(await database.Context.FinancialTransactions.ToListAsync());
        Assert.Single(await database.Context.PaymentAllocations.ToListAsync());
        Assert.Empty(await database.Context.FinancialTransactionEvents.Where(x => x.EventType == FinancialEventType.Reversed).ToListAsync());
    }

    [Fact]
    public async Task DeleteOperation_RemovesUnallocatedTransactionAndItsHistory()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            700, new DateOnly(2026, 10, 10), "پرداخت بدون تخصیص", []));
        Assert.Single(await database.Context.FinancialTransactionEvents.ToListAsync());

        await service.DeleteAsync(transaction.Id, "حذف آزمایشی");

        Assert.Empty(await database.Context.FinancialTransactions.ToListAsync());
        Assert.Empty(await database.Context.FinancialTransactionEvents.ToListAsync());
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
    }

    [Fact]
    public async Task DeleteAllocation_RestoresConfirmedBalanceAndRemovesAllocationHistory()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 10), "پرداخت", []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 350)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed);
        Assert.Equal(650, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.DeleteAllocationAsync(allocation.Id, "حذف آزمایشی");

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
        Assert.Empty(await database.Context.PaymentAllocationStatusHistory.ToListAsync());
        Assert.Contains(await database.Context.FinancialTransactionEvents
            .Where(x => x.FinancialTransactionId == transaction.Id)
            .Select(x => x.Notes).ToListAsync(),
            note => note != null && note.Contains("حذف تخصیص"));
    }

    [Fact]
    public async Task DeleteAllocation_DoesNotRestoreBalanceAgainWhenAlreadyReversed()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Receipt, FinancialTransactionMethod.BankTransfer,
            800, new DateOnly(2026, 10, 10), "دریافت", []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(invoice.Id, 300)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed);
        invoice.InternalBalanceRial += allocation.AmountRial;
        allocation.IsFinanciallyReversed = true;
        await database.Context.SaveChangesAsync();
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);

        await service.DeleteAllocationAsync(allocation.Id, "حذف تخصیص معکوس‌شده");

        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        Assert.Empty(await database.Context.PaymentAllocations.ToListAsync());
    }

    [Fact]
    public async Task CreateBatch_CreatesIndependentTransactionsAndChecksAtomically()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, _) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var service = new FinancialTransactionService(database.Context);

        var count = await service.CreateBatchAsync(person.Id, FinancialTransactionDirection.Payment,
        [
            new CreateFinancialTransactionBatchRowInput(FinancialTransactionMethod.BankTransfer, 100,
                new DateOnly(2026, 10, 10), "ردیف حواله"),
            new CreateFinancialTransactionBatchRowInput(FinancialTransactionMethod.Setoff, 200,
                new DateOnly(2026, 10, 10), "ردیف تهاتر"),
            new CreateFinancialTransactionBatchRowInput(FinancialTransactionMethod.Check, 300,
                new DateOnly(2026, 10, 10), "ردیف چک", "BATCH-CHECK-01",
                new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 1), "SAYAD-01", "بانک نمونه", "شعبه", "صاحب حساب")
        ]);

        Assert.Equal(3, count);
        var transactions = await database.Context.FinancialTransactions.OrderBy(x => x.AmountRial).ToListAsync();
        Assert.Equal(2, transactions.Count);
        Assert.Equal(new long[] { 100, 200 }, transactions.Select(x => x.AmountRial).ToArray());
        Assert.Equal(2, transactions.Select(x => x.Id).Distinct().Count());
        var check = await database.Context.CheckInstruments.SingleAsync();
        Assert.Equal("BATCH-CHECK-01", check.CheckNumber);
        Assert.Equal(3, await database.Context.FinancialTransactionEvents.CountAsync(x => x.EventType == FinancialEventType.Created));
    }

    [Fact]
    public async Task ReopenBouncedCheck_DoesNotReactivateOldFinancialTransaction()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, invoice) = await database.AddInvoiceAsync(InvoiceDirection.Sales, 1_000);
        var service = new FinancialTransactionService(database.Context);
        var check = await service.CreateCheckAsync(person.Id, FinancialTransactionDirection.Receipt,
            "CHK-REOPEN-01", 500, new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 10));
        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cleared, new DateOnly(2026, 10, 10));
        var firstTransaction = await database.Context.FinancialTransactions.SingleAsync();
        await service.AllocateAsync(firstTransaction.Id, [new FinancialAllocationInput(invoice.Id, 300)]);
        var allocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(allocation.Id, AllocationSystemStatus.Confirmed);
        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Bounced, new DateOnly(2026, 10, 12));

        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Pending, new DateOnly(2026, 10, 13));

        var reopened = await database.Context.CheckInstruments.SingleAsync();
        Assert.Equal(CheckStatus.Pending, reopened.Status);
        Assert.Null(reopened.FinancialTransactionId);
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync()).InternalBalanceRial);
        await service.ChangeCheckStatusAsync(check.Id, CheckStatus.Cleared, new DateOnly(2026, 10, 14));

        Assert.Equal(2, await database.Context.FinancialTransactions.CountAsync());
        Assert.Contains(await database.Context.FinancialTransactionEvents
            .Where(x => x.EventType == FinancialEventType.Reversed)
            .Select(x => x.FinancialTransactionId).ToListAsync(), id => id == firstTransaction.Id);
    }

    [Fact]
    public async Task RejectedAllocation_ReleasesOperationCapacityForAnotherInvoice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, firstInvoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var secondInvoice = new Invoice
        {
            PersonId = person.Id,
            Direction = InvoiceDirection.Purchase,
            TaxInvoiceNumber = Guid.NewGuid().ToString("N"),
            IssueDate = new DateOnly(2026, 10, 7),
            TotalAmountRial = 1_000,
            SystemSettlementBalanceRial = 1_000,
            InternalBalanceRial = 1_000,
            SystemStatus = "تأیید سیستمی",
            IsEligibleForDefinitiveBalance = true
        };
        database.Context.Invoices.Add(secondInvoice);
        await database.Context.SaveChangesAsync();

        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            500, new DateOnly(2026, 10, 10), null, []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(firstInvoice.Id, 500)]);
        var firstAllocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(firstAllocation.Id, AllocationSystemStatus.Rejected);
        
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(secondInvoice.Id, 500)]);

        Assert.Equal(2, await database.Context.PaymentAllocations.CountAsync());
        Assert.Equal(500, await database.Context.PaymentAllocations
            .Where(x => x.SystemStatus != AllocationSystemStatus.Rejected && !x.IsFinanciallyReversed)
            .SumAsync(x => x.AmountRial));
    }

    [Fact]
    public async Task ChangeAllocationStatus_RejectsReactivationWhenOperationCapacityIsAlreadyUsed()
    {
        await using var database = await TestDatabase.CreateAsync();
        var (person, firstInvoice) = await database.AddInvoiceAsync(InvoiceDirection.Purchase, 1_000);
        var secondInvoice = new Invoice
        {
            PersonId = person.Id,
            Direction = InvoiceDirection.Purchase,
            TaxInvoiceNumber = Guid.NewGuid().ToString("N"),
            IssueDate = new DateOnly(2026, 10, 7),
            TotalAmountRial = 1_000,
            SystemSettlementBalanceRial = 1_000,
            InternalBalanceRial = 1_000,
            SystemStatus = "تأیید سیستمی",
            IsEligibleForDefinitiveBalance = true
        };
        database.Context.Invoices.Add(secondInvoice);
        await database.Context.SaveChangesAsync();

        var service = new FinancialTransactionService(database.Context);
        var transaction = await service.CreateUnallocatedAsync(new CreateFinancialTransactionInput(
            person.Id, FinancialTransactionDirection.Payment, FinancialTransactionMethod.BankTransfer,
            500, new DateOnly(2026, 10, 10), null, []));
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(firstInvoice.Id, 500)]);
        var rejectedAllocation = await database.Context.PaymentAllocations.SingleAsync();
        await service.ChangeAllocationStatusAsync(rejectedAllocation.Id, AllocationSystemStatus.Rejected);
        await service.AllocateAsync(transaction.Id, [new FinancialAllocationInput(secondInvoice.Id, 500)]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ChangeAllocationStatusAsync(rejectedAllocation.Id, AllocationSystemStatus.Confirmed));
        Assert.Equal(1_000, (await database.Context.Invoices.SingleAsync(x => x.Id == firstInvoice.Id)).InternalBalanceRial);
        Assert.Equal(AllocationSystemStatus.Rejected,
            (await database.Context.PaymentAllocations.SingleAsync(x => x.Id == rejectedAllocation.Id)).SystemStatus);
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        public MoadianDbContext Context { get; }

        private TestDatabase(SqliteConnection connection, MoadianDbContext context)
        {
            _connection = connection;
            Context = context;
        }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<MoadianDbContext>().UseSqlite(connection).Options;
            var context = new MoadianDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async Task<(Person Person, Invoice Invoice)> AddInvoiceAsync(InvoiceDirection direction, long balance)
        {
            var person = new Person { DisplayName = "شرکت آزمایشی", Kind = PersonKind.LegalEntity };
            var invoice = new Invoice
            {
                Person = person,
                Direction = direction,
                TaxInvoiceNumber = Guid.NewGuid().ToString("N"),
                IssueDate = new DateOnly(2026, 10, 6),
                FiscalYearJalaliYear = null,
                FiscalQuarter = null,
                TotalAmountRial = balance,
                SystemSettlementBalanceRial = balance,
                InternalBalanceRial = balance,
                SystemStatus = "تأیید سیستمی",
                IsEligibleForDefinitiveBalance = true
            };
            Context.Invoices.Add(invoice);
            await Context.SaveChangesAsync();
            return (person, invoice);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
