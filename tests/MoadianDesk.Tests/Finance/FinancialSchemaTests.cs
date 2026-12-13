using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;
using Xunit;

namespace MoadianDesk.Tests.Finance;

public sealed class FinancialSchemaTests
{
    [Fact]
    public async Task Initialize_is_idempotent_and_creates_financial_tables()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            await MoadianDatabase.InitializeAsync(db);

            Assert.True(await db.Database.CanConnectAsync());
            var versions = await db.Database.SqlQueryRaw<int>(
                """SELECT "Version" AS "Value" FROM "SchemaVersions" """).ToListAsync();
            Assert.Contains(2, versions);
            Assert.Contains(4, versions);
            Assert.Contains(6, versions);
            Assert.Contains(7, versions);
            Assert.Contains(8, versions);
            Assert.False(await db.PaymentAllocationStatusHistory.AnyAsync());
            Assert.Equal(0, await db.FiscalYears.CountAsync());
            Assert.Equal(0, await db.FinancialTransactions.CountAsync());
            Assert.Equal(0, await db.PaymentAllocations.CountAsync());
            Assert.Equal(0, await db.CheckInstruments.CountAsync());
        }
        finally { DeleteDatabase(path); }
    }

    [Fact]
    public async Task Migration_moves_legacy_allocations_to_pending_and_restores_invoice_balance()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            var person = NewPerson("شرکت نمونه");
            var invoice = NewInvoice(person, 1_000);
            var transaction = NewTransaction(person, 600);
            db.AddRange(person, invoice, transaction);
            await db.SaveChangesAsync();

            var allocation = new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id,
                InvoiceId = invoice.Id,
                AmountRial = 600,
                SystemStatus = AllocationSystemStatus.Confirmed
            };
            db.PaymentAllocations.Add(allocation);
            await db.SaveChangesAsync();

            // Recreate the legacy state: the old allocation had already reduced the invoice balance.
            invoice.InternalBalanceRial = 400;
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync(
                """DELETE FROM "PaymentAllocationStatusHistory"; DELETE FROM "SchemaVersions" WHERE "Version" IN (6, 7, 8);""");
            db.ChangeTracker.Clear();
            await MoadianDatabase.InitializeAsync(db);

            var migratedAllocation = await db.PaymentAllocations.SingleAsync();
            Assert.Equal(AllocationSystemStatus.Pending, migratedAllocation.SystemStatus);
            Assert.Equal(1_000, (await db.Invoices.SingleAsync()).InternalBalanceRial);
            var history = await db.PaymentAllocationStatusHistory.SingleAsync();
            Assert.Null(history.PreviousStatus);
            Assert.Equal(AllocationSystemStatus.Pending, history.NewStatus);
            Assert.Contains("وضعیت واکنش", history.Notes);
        }
        finally { DeleteDatabase(path); }
    }

    [Fact]
    public async Task Allocation_rejects_invoice_belonging_to_another_person()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            var payer = NewPerson("پرداخت‌کننده");
            var other = NewPerson("شخص دیگر");
            var invoice = NewInvoice(other, 500);
            var transaction = NewTransaction(payer, 500);
            db.AddRange(payer, other, invoice, transaction);
            await db.SaveChangesAsync();

            db.PaymentAllocations.Add(new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id, InvoiceId = invoice.Id, AmountRial = 100
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        finally { DeleteDatabase(path); }
    }

    [Fact]
    public async Task Allocation_cannot_exceed_transaction_or_invoice_balance()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            var person = NewPerson("شرکت نمونه");
            var invoice = NewInvoice(person, 100);
            var transaction = NewTransaction(person, 80);
            db.AddRange(person, invoice, transaction);
            await db.SaveChangesAsync();

            db.PaymentAllocations.Add(new PaymentAllocation
            {
                FinancialTransactionId = transaction.Id, InvoiceId = invoice.Id, AmountRial = 101
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        finally { DeleteDatabase(path); }
    }

    [Fact]
    public async Task Letter_of_credit_is_not_allowed_for_receipts()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            var person = NewPerson("شرکت نمونه");
            db.Persons.Add(person);
            await db.SaveChangesAsync();

            db.FinancialTransactions.Add(new FinancialTransaction
            {
                PersonId = person.Id, Direction = FinancialTransactionDirection.Receipt,
                Method = FinancialTransactionMethod.LetterOfCredit, AmountRial = 100,
                TransactionDate = new DateOnly(2026, 12, 6)
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
        finally { DeleteDatabase(path); }
    }

    private static Person NewPerson(string name) => new() { DisplayName = name };
    private static Invoice NewInvoice(Person person, long balance) => new()
    {
        Person = person, Direction = InvoiceDirection.Purchase,
        TaxInvoiceNumber = Guid.NewGuid().ToString("N"), TotalAmountRial = balance,
        InternalBalanceRial = balance, SystemStatus = "تأیید شده",
        IsEligibleForDefinitiveBalance = true, SystemSettlementBalanceRial = balance
    };
    private static FinancialTransaction NewTransaction(Person person, long amount) => new()
    {
        Person = person, Direction = FinancialTransactionDirection.Payment,
        Method = FinancialTransactionMethod.BankTransfer, AmountRial = amount,
        TransactionDate = new DateOnly(2026, 12, 6)
    };
    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"moadian-finance-{Guid.NewGuid():N}.db");
    private static void DeleteDatabase(string path)
    {
        // Microsoft.Data.Sqlite pools connections by default; clear pooled handles before deleting test files.
        SqliteConnection.ClearAllPools();
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + "-shm")) File.Delete(path + "-shm");
        if (File.Exists(path + "-wal")) File.Delete(path + "-wal");
    }
}