using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;

namespace MoadianDesk.Services.AccountingAssistant;

/// <summary>
/// Explicit, bounded read-only tools for the assistant. Each tool projects only
/// the fields needed for an answer; no entity graph or raw import payload is exposed.
/// </summary>
public static class AssistantAccountingReadTools
{
    public static IReadOnlyList<IAssistantReadOnlyTool> CreateDefault() =>
    [
        new SearchPeopleTool(),
        new SearchInvoicesTool(),
        new SearchChecksTool(),
        new SearchFinancialOperationsTool(),
        new SearchAllocationsTool()
    ];

    private static string ReadQuery(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object ||
            !args.TryGetProperty("query", out var value) ||
            value.ValueKind != JsonValueKind.String)
            return string.Empty;
        return (value.GetString() ?? string.Empty).Trim();
    }

    private static int ReadLimit(JsonElement args)
    {
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty("limit", out var value) &&
            value.TryGetInt32(out var limit))
            return Math.Clamp(limit, 1, 50);
        return 20;
    }

    private abstract class ReadTool(AssistantReadOnlyToolDescriptor descriptor) : IAssistantReadOnlyTool
    {
        public AssistantReadOnlyToolDescriptor Descriptor { get; } = descriptor;
        public abstract Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken);
        protected static string Json<T>(T value) => JsonSerializer.Serialize(value);
    }

    private sealed class SearchPeopleTool() : ReadTool(new(
        "search_people", "جست‌وجوی اشخاص و شرکت‌ها با نام یا بخشی از نام. ورودی: query و limit.", AssistantReadOnlyArea.People))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length < 2) return Json(new { error = "برای جست‌وجوی شخص حداقل دو نویسه وارد کن." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.Persons.AsNoTracking()
                .Where(x => EF.Functions.Like(x.DisplayName, "%" + query + "%"))
                .OrderBy(x => x.DisplayName)
                .Take(ReadLimit(arguments))
                .Select(x => new { x.Id, x.DisplayName, x.Kind })
                .ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }

    private sealed class SearchInvoicesTool() : ReadTool(new(
        "search_invoices", "جست‌وجوی صورتحساب خرید و فروش بر اساس شماره یا نام شخص. ورودی: query و limit.", AssistantReadOnlyArea.Invoices))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length < 2) return Json(new { error = "عبارت جست‌وجوی صورتحساب کافی نیست." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.Invoices.AsNoTracking()
                .Where(x => x.TaxInvoiceNumber.Contains(query) || x.Person.DisplayName.Contains(query))
                .OrderByDescending(x => x.IssueDate)
                .Take(ReadLimit(arguments))
                .Select(x => new
                {
                    x.Id, x.TaxInvoiceNumber, x.Direction, x.IssueDate,
                    Person = x.Person.DisplayName, x.TotalAmountRial, x.VatAmountRial,
                    x.SystemSettlementBalanceRial, x.InternalBalanceRial,
                    x.SystemStatus, x.IsVoided, x.IsRejected, x.IsAwaitingResponse,
                    x.IsEligibleForDefinitiveBalance
                }).ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }

    private sealed class SearchChecksTool() : ReadTool(new(
        "search_checks", "جست‌وجوی چک‌های صادره و دریافتی با شماره چک یا نام شخص. ورودی: query و limit. چک‌های باطل‌شده را نیز فقط با وضعیت مشخص نمایش بده.", AssistantReadOnlyArea.Checks))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length < 2) return Json(new { error = "شماره چک یا نام شخص را مشخص کن." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.CheckInstruments.AsNoTracking()
                .Where(x => x.CheckNumber.Contains(query) ||
                            (x.Person != null && x.Person.DisplayName.Contains(query)))
                .OrderByDescending(x => x.DueDate)
                .Take(ReadLimit(arguments))
                .Select(x => new
                {
                    x.Id, x.CheckNumber, x.Direction, x.AmountRial, x.InstrumentDate,
                    x.DueDate, x.BankName, x.BranchName, x.AccountHolder,
                    Person = x.Person.DisplayName, x.Status
                }).ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }

    private sealed class SearchFinancialOperationsTool() : ReadTool(new(
        "search_financial_operations", "جست‌وجوی پرداخت‌ها و دریافت‌های ثبت‌شده بر اساس شرح یا نام شخص. ورودی: query و limit.", AssistantReadOnlyArea.FinancialOperations))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length < 2) return Json(new { error = "نام شخص یا بخشی از شرح عملیات را وارد کن." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.FinancialTransactions.AsNoTracking()
                .Where(x => (x.Description != null && x.Description.Contains(query)) ||
                            x.Person.DisplayName.Contains(query))
                .OrderByDescending(x => x.TransactionDate)
                .Take(ReadLimit(arguments))
                .Select(x => new
                {
                    x.Id, x.Direction, x.Method, x.AmountRial, x.TransactionDate,
                    Person = x.Person.DisplayName, x.Description,
                    AllocationCount = x.Allocations.Count,
                    AllocatedAmountRial = x.Allocations
                        .Where(a => !a.IsFinanciallyReversed &&
                            (a.SystemStatus == AllocationSystemStatus.Confirmed ||
                             a.SystemStatus == AllocationSystemStatus.Pending ||
                             a.SystemStatus == AllocationSystemStatus.NoResponse))
                        .Sum(a => (long?)a.AmountRial) ?? 0
                }).ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }

    private sealed class SearchAllocationsTool() : ReadTool(new(
        "search_allocations", "جست‌وجوی تخصیص‌ها بر اساس شماره صورتحساب یا نام شخص. ورودی: query و limit.", AssistantReadOnlyArea.Allocations))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length < 2) return Json(new { error = "شماره صورتحساب یا نام شخص را وارد کن." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.PaymentAllocations.AsNoTracking()
                .Where(x => x.Invoice.TaxInvoiceNumber.Contains(query) ||
                            x.Invoice.Person.DisplayName.Contains(query))
                .OrderByDescending(x => x.CreatedAtUtc)
                .Take(ReadLimit(arguments))
                .Select(x => new
                {
                    x.Id, x.AmountRial, x.SystemStatus, x.IsFinanciallyReversed,
                    x.CreatedAtUtc, InvoiceId = x.Invoice.Id,
                    InvoiceNumber = x.Invoice.TaxInvoiceNumber,
                    Person = x.Invoice.Person.DisplayName,
                    TransactionId = x.FinancialTransaction.Id,
                    TransactionDate = x.FinancialTransaction.TransactionDate,
                    TransactionDirection = x.FinancialTransaction.Direction
                }).ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }
}
