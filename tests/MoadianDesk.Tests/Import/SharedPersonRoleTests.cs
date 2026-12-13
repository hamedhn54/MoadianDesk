using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Services.Import;
using MoadianDesk.Data;
using Xunit;

namespace MoadianDesk.Tests.Import;

public sealed class SharedPersonRoleTests
{
    [Fact]
    public async Task PurchaseAndSalesImportsShareIdentityAndCreateIndependentRoles()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = new ExcelImportService(database.Context);
        const string identifier = "12345678901";

        var purchaseFile = SyntheticWorkbook.CreatePurchase(
            SyntheticRow.Credit("TAXSHARED001", "شرکت مشترک", identifier));
        await service.ConfirmAsync(await service.PreviewAsync(purchaseFile, ImportDirection.Purchase, 1405, 3));

        var salesFile = SyntheticWorkbook.CreateSales(
            SyntheticRow.Credit("TAXSHARED002", "شرکت مشترک", identifier));
        await service.ConfirmAsync(await service.PreviewAsync(salesFile, ImportDirection.Sales, 1405, 3));

        var person = await database.Context.Persons
            .Include(x => x.Roles)
            .Include(x => x.Invoices)
            .SingleAsync();

        Assert.Contains(person.Roles, role => role.Role == PersonRoleType.Supplier);
        Assert.Contains(person.Roles, role => role.Role == PersonRoleType.Customer);
        Assert.Equal(2, person.Invoices.Count);
        Assert.Contains(person.Invoices, invoice => invoice.Direction == InvoiceDirection.Purchase);
        Assert.Contains(person.Invoices, invoice => invoice.Direction == InvoiceDirection.Sales);
        Assert.Single(await database.Context.PersonIdentifiers.ToListAsync());
    }

    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly Microsoft.Data.Sqlite.SqliteConnection _connection;
        public MoadianDbContext Context { get; }

        private TestDatabase(Microsoft.Data.Sqlite.SqliteConnection connection, MoadianDbContext context)
        {
            _connection = connection;
            Context = context;
        }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<MoadianDbContext>().UseSqlite(connection).Options;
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

    private static class SyntheticWorkbook
    {
        public static string CreateSales(params SyntheticRow[] rows) => Create(ImportDirection.Sales, rows);
        public static string CreatePurchase(params SyntheticRow[] rows) => Create(ImportDirection.Purchase, rows);

        private static string Create(ImportDirection direction, params SyntheticRow[] rows)
        {
            var party = direction == ImportDirection.Purchase ? "فروشنده" : "خریدار";
            var role = direction == ImportDirection.Purchase ? "خریدار" : "فروشنده";
            var headers = new[] { "شماره مالیاتی صورت‌حساب", "روش تسویه", $"نقش مودی (نقش {role})",
                $"نام {party}", $"نوع شخص {party}", "مجموع صورت‌حساب", "مجموع بهای کالا و خدمات صورت‌حساب بدون مالیات‌ها و عوارض (ریال)",
                "مانده تسویه صورت‌حساب", "مالیات بر ارزش افزوده", "وضعیت صورت‌حساب", "تاریخ صدور صورت‌حساب", "موضوع صورتحساب",
                "شماره مالیاتی صورت‌حساب مرجع", $"شناسه هویتی {party}", $"شناسه ملی {party}" };
            var path = Path.Combine(Path.GetTempPath(), $"moadian-shared-{Guid.NewGuid():N}.xlsx");
            using var workbook = new ClosedXML.Excel.XLWorkbook();
            var sheet = workbook.AddWorksheet("invoice");
            for (var column = 0; column < headers.Length; column++) sheet.Cell(1, column + 1).Value = headers[column];
            for (var index = 0; index < rows.Length; index++)
            {
                var row = rows[index];
                var values = new[] { row.TaxNumber, "نسیه", "عادی", row.PersonName, "حقوقی",
                    "1,250,000", "1,000,000", "1,000,000", "250,000", "تأیید شده", "1405/07/14 01:00:00", "اصلی", "", row.Identifier, "" };
                for (var column = 0; column < values.Length; column++) sheet.Cell(index + 2, column + 1).Value = values[column];
            }
            workbook.SaveAs(path);
            return path;
        }
    }

    private sealed record SyntheticRow(string TaxNumber, string PersonName, string Identifier)
    {
        public static SyntheticRow Credit(string tax, string name, string identifier) => new(tax, name, identifier);
    }
}
