using ClosedXML.Excel;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Import;
using Xunit;

namespace MoadianDesk.Tests.Import;

public sealed class ExcelImportServiceTests
{
    [Fact]
    public async Task Preview_ImportsOnlyCreditRows_AndIgnoresCashAndIndividualException()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXCREDIT001", "تأمین‌کننده نمونه", "12345678901"),
            SyntheticRow.Cash("TAXCASH001", "خریدار نقدی", "12345678902"),
            SyntheticRow.IndividualSale("TAXINDIVIDUAL001"));

        var preview = await new ExcelImportService(database.Context)
            .PreviewAsync(file, ImportDirection.Sales);
        preview.FiscalQuarter = 3;

        Assert.Equal(3, preview.TotalRowsReviewed);
        Assert.Equal(1, preview.CreditRows);
        Assert.Equal(2, preview.CashRowsIgnored);
        Assert.Equal(0, preview.InvalidRows);
        Assert.Equal(1, preview.NewInvoices);
        Assert.Contains(preview.Rows, row => row.TaxInvoiceNumber == "TAXCASH001" && row.Outcome == ImportRowOutcome.Ignored);
        Assert.Contains(preview.Rows, row => row.TaxInvoiceNumber == "TAXINDIVIDUAL001" && row.Outcome == ImportRowOutcome.Ignored);
        var batch = await new ExcelImportService(database.Context).ConfirmAsync(preview);
        Assert.Equal(ImportBatchStatus.Confirmed, batch.Status);
        Assert.Single(await database.Context.Invoices.ToListAsync());
        Assert.Single(await database.Context.Persons.ToListAsync());
        Assert.Single(await database.Context.PersonIdentifiers.ToListAsync());
    }

    [Fact]
    public async Task Confirm_PrefersElevenDigitIdentifierAndStoresOnlyOneIdentifier()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXPREFERRED001", "شرکت آزمایشی", "12345678901",
                secondaryIdentifier: "1234567891"));

        var service = new ExcelImportService(database.Context);
        var preview = await service.PreviewAsync(file, ImportDirection.Sales);
        preview.FiscalQuarter = 3;
        await service.ConfirmAsync(preview);

        var identifier = await database.Context.PersonIdentifiers.SingleAsync();
        Assert.Equal(PersonIdentifierType.LegalNationalId, identifier.Type);
        Assert.Equal("12345678901", identifier.NormalizedValue);
    }

    [Fact]
    public async Task Confirm_CreatesInvoicePersonRoleAndCreationHistory()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXCREDIT002", "مشتری آزمایشی", "12345678901"));

        var service = new ExcelImportService(database.Context);
        var preview = await service.PreviewAsync(file, ImportDirection.Sales, 1405, 3);
        var batch = await service.ConfirmAsync(preview);

        var invoice = await database.Context.Invoices
            .Include(x => x.Person)
            .SingleAsync();

        Assert.Equal(ImportBatchStatus.Confirmed, batch.Status);
        Assert.Equal("FiscalYear=1405;FiscalQuarter=3;ZeroBalanceIgnored=0;RejectedIgnored=0", batch.Notes);
        Assert.Equal(1405, batch.FiscalYearJalaliYear);
        Assert.Equal(3, batch.FiscalQuarter);
        Assert.Equal(1405, invoice.FiscalYearJalaliYear);
        Assert.Equal(3, invoice.FiscalQuarter);
        Assert.Equal("TAXCREDIT002", invoice.TaxInvoiceNumber);
        Assert.Equal(1, await database.Context.FiscalYears.CountAsync());

        Assert.Equal(1_250_000, invoice.TotalAmountRial);
        Assert.Equal(1_000_000, invoice.SystemSettlementBalanceRial);
        Assert.Equal(1_000_000, invoice.BaseAmountRial);
        Assert.Equal(250_000, invoice.VatAmountRial);
        Assert.Equal(1_250_000, TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial));
        Assert.Equal("۱۴۰۵/۰۷/۱۴", PersianDateFormatter.Format(invoice.IssueDate));
        Assert.Equal(1_250_000, invoice.InternalBalanceRial);
        Assert.Equal("مشتری آزمایشی", invoice.Person.DisplayName);
        Assert.Single(await database.Context.PersonIdentifiers.ToListAsync());
        Assert.Contains(await database.Context.PersonRoles.ToListAsync(),
            role => role.Role == PersonRoleType.Customer);
        Assert.Contains(await database.Context.InvoiceChangeHistory.ToListAsync(),
            history => history.ChangeType == "Created");
    }

    [Fact]
    public async Task Reimport_UpdatesExistingInvoiceWithoutDuplicatingPersonOrInvoice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new ExcelImportService(database.Context);
        var firstFile = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXCREDIT003", "نام اولیه", "12345678901", total: "1,250,000", balance: "1,000,000"));
        var firstPreview = await service.PreviewAsync(firstFile, ImportDirection.Sales);
        firstPreview.FiscalQuarter = 3;
        await service.ConfirmAsync(firstPreview);

        var updatedFile = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXCREDIT003", "نام به‌روزشده", "12345678901", total: "1,500,000", balance: "900,000"));
        var updatedPreview = await service.PreviewAsync(updatedFile, ImportDirection.Sales);
        updatedPreview.FiscalQuarter = 3;

        Assert.Equal(1, updatedPreview.UpdatedInvoices);
        Assert.Equal(1, updatedPreview.ExistingPersons);
        await service.ConfirmAsync(updatedPreview);

        var invoice = await database.Context.Invoices.Include(x => x.Person).SingleAsync();
        Assert.Equal(1, await database.Context.Invoices.CountAsync());
        Assert.Equal(1, await database.Context.Persons.CountAsync());
        Assert.Equal(1_500_000, invoice.TotalAmountRial);
        Assert.Equal(900_000, invoice.SystemSettlementBalanceRial);
        Assert.Equal("نام به‌روزشده", invoice.Person.DisplayName);
        Assert.Equal(2, await database.Context.InvoiceChangeHistory.CountAsync());
    }

    [Fact]
    public async Task Confirm_IgnoresZeroBalanceAndRejectedRows_ButAcceptsSystemConfirmedRows()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXZERO001", "شرکت بدون مانده", "12345678901", balance: "0"),
            SyntheticRow.Credit("TAXREJECT001", "شرکت ردشده", "12345678902", status: "رد شده"),
            SyntheticRow.Credit("TAXSYSTEM001", "شرکت تأیید سیستمی", "12345678903", status: "تأیید سیستمی"));

        var service = new ExcelImportService(database.Context);
        var preview = await service.PreviewAsync(file, ImportDirection.Sales, 1405, 3);

        Assert.Equal(1, preview.ZeroBalanceRowsIgnored);
        Assert.Equal(1, preview.RejectedRowsIgnored);
        Assert.Equal(1, preview.NewInvoices);
        Assert.Contains(preview.Rows, row => row.TaxInvoiceNumber == "TAXZERO001" && row.Outcome == ImportRowOutcome.Ignored);
        Assert.Contains(preview.Rows, row => row.TaxInvoiceNumber == "TAXREJECT001" && row.Outcome == ImportRowOutcome.Ignored);
        await service.ConfirmAsync(preview);

        var stored = await database.Context.Invoices.ToListAsync();
        var invoice = Assert.Single(stored);
        Assert.Equal("TAXSYSTEM001", invoice.TaxInvoiceNumber);
        Assert.True(invoice.IsEligibleForDefinitiveBalance);
    }

    [Fact]
    public async Task ReimportingZeroBalance_ExcludesPreviouslyImportedInvoiceFromOperationalBalance()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new ExcelImportService(database.Context);
        var initial = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXZEROUPDATE001", "شرکت آزمایشی", "12345678901"));
        await service.ConfirmAsync(await service.PreviewAsync(initial, ImportDirection.Sales, 1405, 3));

        var zeroBalance = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXZEROUPDATE001", "شرکت آزمایشی", "12345678901", balance: "0"));
        var preview = await service.PreviewAsync(zeroBalance, ImportDirection.Sales, 1405, 3);
        Assert.Equal(1, preview.ZeroBalanceRowsIgnored);
        await service.ConfirmAsync(preview);

        var invoice = await database.Context.Invoices.SingleAsync();
        Assert.Equal(0, invoice.SystemSettlementBalanceRial);
        Assert.False(invoice.IsEligibleForDefinitiveBalance);
        Assert.Equal(1_250_000, invoice.InternalBalanceRial);
    }

    [Fact]
    public async Task ReimportingRejectedStatus_ExcludesPreviouslyImportedInvoice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new ExcelImportService(database.Context);
        var initial = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXREJECTUPDATE001", "شرکت آزمایشی", "12345678901"));
        await service.ConfirmAsync(await service.PreviewAsync(initial, ImportDirection.Sales, 1405, 3));

        var rejected = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXREJECTUPDATE001", "شرکت آزمایشی", "12345678901", status: "رد شده"));
        var preview = await service.PreviewAsync(rejected, ImportDirection.Sales, 1405, 3);
        Assert.Equal(1, preview.RejectedRowsIgnored);
        await service.ConfirmAsync(preview);

        var invoice = await database.Context.Invoices.SingleAsync();
        Assert.True(invoice.IsRejected);
        Assert.False(invoice.IsEligibleForDefinitiveBalance);
    }

    [Fact]
    public async Task Preview_BlocksInvoicesOutsideSelectedFiscalYearAndQuarter()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXWRONGPERIOD001", "شرکت آزمایشی", "12345678901"));

        var service = new ExcelImportService(database.Context);
        var preview = await service.PreviewAsync(file, ImportDirection.Sales, 1404, 4);

        Assert.True(preview.RequiresDecision);
        Assert.Equal(1, preview.InvalidRows);
        Assert.Contains(preview.Rows, row =>
            row.Outcome == ImportRowOutcome.Invalid &&
            row.Message.Contains("1405") &&
            row.Message.Contains("3"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(preview));
        Assert.Empty(await database.Context.Invoices.ToListAsync());
    }

    [Fact]
    public async Task Preview_RejectsPurchaseWorkbookWhenSalesImportWasSelected()
    {
        await using var database = await TestDatabase.CreateAsync();
        var file = SyntheticWorkbook.CreatePurchase(
            SyntheticRow.Credit("TAXWRONGDIRECTION001", "فروشنده آزمایشی", "12345678901"));

        var service = new ExcelImportService(database.Context);
        var preview = await service.PreviewAsync(file, ImportDirection.Sales, 1405, 3);

        Assert.True(preview.RequiresDecision);
        Assert.Equal(0, preview.TotalRowsReviewed);
        Assert.Contains(preview.Warnings, warning => warning.Contains("خرید") && warning.Contains("فروش"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(preview));
        Assert.Empty(await database.Context.Invoices.ToListAsync());
        Assert.Empty(await database.Context.Persons.ToListAsync());
    }

    [Fact]
    public async Task Preview_ValidatesFiscalPeriodForCashRowsBeforeIgnoringThem()
    {
        await using var database = await TestDatabase.CreateAsync();
        var cashRow = SyntheticRow.Cash("TAXCASHWRONGPERIOD001", "خریدار نقدی", "12345678902")
            with { IssueDate = "1405/10/02 00:00:00" };
        var file = SyntheticWorkbook.Create(cashRow);

        var service = new ExcelImportService(database.Context);
        var preview = await service.PreviewAsync(file, ImportDirection.Sales, 1405, 3);

        Assert.True(preview.RequiresDecision);
        Assert.Equal(1, preview.InvalidRows);
        Assert.Contains(preview.Rows, row =>
            row.ExcelRowNumber == 2 &&
            row.TaxInvoiceNumber == "TAXCASHWRONGPERIOD001" &&
            row.Message.Contains("1405") &&
            row.Message.Contains("4"));
        Assert.Contains(preview.Warnings, warning =>
            warning.Contains("ردیف 2") &&
            warning.Contains("TAXCASHWRONGPERIOD001") &&
            warning.Contains("1405/10/02"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(preview));
        Assert.Empty(await database.Context.Invoices.ToListAsync());
    }

    [Fact]
    public void Formatting_UsesJalaliCalendarAndCalculatesVatProportionally()
    {
        Assert.Equal("۱۴۰۵/۰۷/۱۴", PersianDateFormatter.Format(new DateOnly(2026, 10, 6)));
        Assert.Equal(625_000, TaxAmountCalculator.AddProportionalVat(500_000, 1_000_000, 250_000));
        Assert.Equal(500_000, TaxAmountCalculator.AddProportionalVat(500_000, 1_000_000, 0));
        Assert.Equal(0, TaxAmountCalculator.AddProportionalVat(0, 0, 0));

        // Pending allocations do not change InternalBalanceRial; confirmed allocations do.
        Assert.Equal(1_250_000, TaxAmountCalculator.GetOutstandingSettlementBalanceRial(1_000_000, 1_000_000, 250_000, 1_250_000));
        Assert.Equal(750_000, TaxAmountCalculator.GetOutstandingSettlementBalanceRial(1_000_000, 1_000_000, 250_000, 750_000));

        // If a later system export already reflects the same payment, the lower source
        // balance wins and the confirmed allocation is not deducted for a second time.
        Assert.Equal(750_000, TaxAmountCalculator.GetOutstandingSettlementBalanceRial(600_000, 1_000_000, 250_000, 750_000));
    }

    [Fact]
    public async Task Confirm_IsBlockedWhenPreviouslyCreditInvoiceChangesToCash()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new ExcelImportService(database.Context);
        var creditFile = SyntheticWorkbook.Create(
            SyntheticRow.Credit("TAXCREDIT004", "مشتری", "12345678901"));
        var creditPreview = await service.PreviewAsync(creditFile, ImportDirection.Sales);
        creditPreview.FiscalQuarter = 3;
        await service.ConfirmAsync(creditPreview);

        var cashFile = SyntheticWorkbook.Create(
            SyntheticRow.Cash("TAXCREDIT004", "مشتری", "12345678901"));
        var cashPreview = await service.PreviewAsync(cashFile, ImportDirection.Sales);

        Assert.True(cashPreview.RequiresDecision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ConfirmAsync(cashPreview));
        Assert.Equal(1, await database.Context.Invoices.CountAsync());
        Assert.Equal(1_250_000, (await database.Context.Invoices.SingleAsync()).TotalAmountRial);
    }

    [Fact]
    public async Task Preview_UsesActualVatRateAndZeroVatWithoutApplyingFixedTenPercent()
    {
        await using var database = await TestDatabase.CreateAsync();
        var proportional = SyntheticRow.Credit("TAXVATPARTIAL001", "شرکت الف", "12345678901",
            total: "1,250,000", balance: "500,000");
        var zeroVat = SyntheticRow.Credit("TAXVATZERO001", "شرکت ب", "12345678902",
            total: "1,000,000", balance: "500,000") with { BaseAmount = "1,000,000", VatAmount = "0" };
        var blankVat = SyntheticRow.Credit("TAXVATBLANK001", "شرکت پ", "12345678903",
            total: "1,000,000", balance: "500,000") with { BaseAmount = "1,000,000", VatAmount = "" };
        var file = SyntheticWorkbook.Create(proportional, zeroVat, blankVat);

        var preview = await new ExcelImportService(database.Context).PreviewAsync(file, ImportDirection.Sales, 1405, 3);

        Assert.Equal(625_000, Assert.Single(preview.Rows.Where(x => x.TaxInvoiceNumber == "TAXVATPARTIAL001")).SystemSettlementBalanceWithVatRial);
        Assert.Equal(500_000, Assert.Single(preview.Rows.Where(x => x.TaxInvoiceNumber == "TAXVATZERO001")).SystemSettlementBalanceWithVatRial);
        Assert.Equal(500_000, Assert.Single(preview.Rows.Where(x => x.TaxInvoiceNumber == "TAXVATBLANK001")).SystemSettlementBalanceWithVatRial);
        Assert.Equal(0, preview.InvalidRows);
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
            var options = new DbContextOptionsBuilder<MoadianDbContext>()
                .UseSqlite(connection)
                .Options;
            var context = new MoadianDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private static long ParseTestAmount(string value) => long.Parse(value.Replace(",", string.Empty));

    private static class SyntheticWorkbook
    {
        public static string Create(params SyntheticRow[] rows) =>
            CreateForDirection(ImportDirection.Sales, rows);

        public static string CreatePurchase(params SyntheticRow[] rows) =>
            CreateForDirection(ImportDirection.Purchase, rows);

        private static string CreateForDirection(ImportDirection direction, params SyntheticRow[] rows)
        {
            var party = direction == ImportDirection.Purchase ? "فروشنده" : "خریدار";
            var role = direction == ImportDirection.Purchase ? "خریدار" : "فروشنده";
            var headers = new[]
            {
                "شماره مالیاتی صورت‌حساب",
                "روش تسویه",
                $"نقش مودی (نقش {role})",
                $"نام {party}",
                $"نوع شخص {party}",
                "مجموع صورت‌حساب",
                "مجموع بهای کالا و خدمات صورت‌حساب بدون مالیات‌ها و عوارض (ریال)",
                "مانده تسویه صورت‌حساب",
                "مالیات بر ارزش افزوده",
                "وضعیت صورت‌حساب",
                "تاریخ صدور صورت‌حساب",
                "موضوع صورتحساب",
                "شماره مالیاتی صورت‌حساب مرجع",
                $"شناسه هویتی {party}",
                $"شناسه ملی {party}"
            };

            var path = Path.Combine(Path.GetTempPath(), $"moadian-test-{Guid.NewGuid():N}.xlsx");
            using var workbook = new XLWorkbook();
            var sheet = workbook.AddWorksheet("invoice");
            for (var column = 0; column < headers.Length; column++)
                sheet.Cell(1, column + 1).Value = headers[column];

            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var values = new[]
                {
                    row.TaxNumber, row.Settlement, "عادی", row.PersonName, "حقیقی",
                    row.Total, row.BaseAmount ?? (ParseTestAmount(row.Total) - ParseTestAmount(row.VatAmount ?? "250,000")).ToString(),
                    row.Balance, row.VatAmount ?? "250,000", row.Status, row.IssueDate, "اصلی", string.Empty,
                    row.Identifier, row.SecondaryIdentifier
                };
                for (var column = 0; column < values.Length; column++)
                    sheet.Cell(index + 2, column + 1).Value = values[column];
            }

            workbook.SaveAs(path);
            return path;
        }
    }

    private sealed record SyntheticRow(
        string TaxNumber, string Settlement, string PersonName, string Total,
        string Balance, string Status, string Identifier)
    {
        public string SecondaryIdentifier { get; init; } = string.Empty;
        public string? BaseAmount { get; init; }
        public string? VatAmount { get; init; }
        public string IssueDate { get; init; } = "1405/07/14 01:00:00";
        public static SyntheticRow Credit(string tax, string name, string identifier,
            string total = "1,250,000", string balance = "1,000,000",
            string secondaryIdentifier = "", string status = "تأیید شده") =>
            new(tax, "نسیه", name, total, balance, status, identifier)
            {
                SecondaryIdentifier = secondaryIdentifier
            };

        public static SyntheticRow Cash(string tax, string name, string identifier) =>
            new(tax, "نقدی", name, "500,000", "0", "تأیید شده", identifier);

        public static SyntheticRow IndividualSale(string tax) =>
            new(tax, "نسیه", string.Empty, "3,230,901", "2,937,183",
                "عدم نیاز به واکنش", string.Empty);
    }
}
