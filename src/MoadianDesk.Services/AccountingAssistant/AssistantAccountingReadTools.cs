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
        new SearchAllocationsTool(),
        new DashboardSummaryTool(),
        new SearchLegalKnowledgeTool()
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
        "search_people", "جست‌وجوی اشخاص و شرکت‌ها با نام یا بخشی از نام. ورودی: query (اختیاری؛ خالی یعنی آخرین موارد) و limit.", AssistantReadOnlyArea.People))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length == 1) return Json(new { error = "برای جست‌وجوی شخص حداقل دو نویسه وارد کن؛ برای فهرست آخرین اشخاص query را خالی بفرست." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.Persons.AsNoTracking()
                .Where(x => query.Length == 0 || EF.Functions.Like(x.DisplayName, "%" + query + "%"))
                .OrderBy(x => x.DisplayName)
                .Take(ReadLimit(arguments))
                .Select(x => new { x.Id, x.DisplayName, x.Kind })
                .ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }

    private sealed class SearchInvoicesTool() : ReadTool(new(
        "search_invoices", "جست‌وجوی صورتحساب خرید و فروش بر اساس شماره یا نام شخص. ورودی: query (اختیاری؛ خالی یعنی آخرین موارد) و limit.", AssistantReadOnlyArea.Invoices))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length == 1) return Json(new { error = "برای جست‌وجوی صورتحساب حداقل دو نویسه وارد کن؛ برای فهرست آخرین صورتحساب‌ها query را خالی بفرست." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.Invoices.AsNoTracking()
                .Where(x => query.Length == 0 || x.TaxInvoiceNumber.Contains(query) || x.Person.DisplayName.Contains(query))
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
        "search_checks", "جست‌وجوی چک‌های صادره و دریافتی با شماره چک یا نام شخص. ورودی: query (اختیاری؛ خالی یعنی آخرین موارد) و limit. چک‌های باطل‌شده را نیز فقط با وضعیت مشخص نمایش بده.", AssistantReadOnlyArea.Checks))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length == 1) return Json(new { error = "برای جست‌وجوی چک حداقل دو نویسه وارد کن؛ برای فهرست آخرین چک‌ها query را خالی بفرست." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.CheckInstruments.AsNoTracking()
                .Where(x => query.Length == 0 || x.CheckNumber.Contains(query) ||
                            (x.Person != null && x.Person.DisplayName.Contains(query)))
                .OrderByDescending(x => x.DueDate)
                .Take(ReadLimit(arguments))
                .Select(x => new
                {
                    x.Id, x.CheckNumber, x.Direction, x.AmountRial, x.InstrumentDate,
                    x.DueDate, x.BankName, x.BranchName, x.AccountHolder,
                    Person = x.Person == null ? null : x.Person.DisplayName, x.Status
                }).ToListAsync(cancellationToken);
            return Json(new { count = rows.Count, items = rows });
        }
    }

    private sealed class SearchFinancialOperationsTool() : ReadTool(new(
        "search_financial_operations", "جست‌وجوی پرداخت‌ها و دریافت‌های ثبت‌شده بر اساس شرح یا نام شخص. ورودی: query (اختیاری؛ خالی یعنی آخرین موارد) و limit.", AssistantReadOnlyArea.FinancialOperations))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length == 1) return Json(new { error = "برای جست‌وجوی عملیات مالی حداقل دو نویسه وارد کن؛ برای فهرست آخرین عملیات query را خالی بفرست." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.FinancialTransactions.AsNoTracking()
                .Where(x => query.Length == 0 || (x.Description != null && x.Description.Contains(query)) ||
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

    private sealed class DashboardSummaryTool() : ReadTool(new(
        "get_dashboard_summary", "خلاصه آماری داشبورد شرکت جاری شامل تعداد اشخاص، صورتحساب‌ها، عملیات مالی، تخصیص‌ها و چک‌ها. بدون دریافت ردیف‌های خام.", AssistantReadOnlyArea.Dashboard))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            await using var db = MoadianDatabase.CreateContext();
            var people = await db.Persons.AsNoTracking().CountAsync(cancellationToken);
            var invoices = await db.Invoices.AsNoTracking().CountAsync(cancellationToken);
            var transactions = await db.FinancialTransactions.AsNoTracking().CountAsync(cancellationToken);
            var allocations = await db.PaymentAllocations.AsNoTracking().CountAsync(cancellationToken);
            var checks = await db.CheckInstruments.AsNoTracking().CountAsync(cancellationToken);
            var pendingAllocations = await db.PaymentAllocations.AsNoTracking()
                .CountAsync(x => !x.IsFinanciallyReversed &&
                    (x.SystemStatus == AllocationSystemStatus.Pending ||
                     x.SystemStatus == AllocationSystemStatus.NoResponse), cancellationToken);
            var rejectedAllocations = await db.PaymentAllocations.AsNoTracking()
                .CountAsync(x => x.SystemStatus == AllocationSystemStatus.Rejected ||
                    x.IsFinanciallyReversed, cancellationToken);
            return Json(new
            {
                companyScope = "شرکت جاری برنامه",
                extractedAtUtc = DateTimeOffset.UtcNow,
                peopleCount = people,
                invoiceCount = invoices,
                financialOperationCount = transactions,
                allocationCount = allocations,
                checkCount = checks,
                pendingOrNoResponseAllocationCount = pendingAllocations,
                rejectedOrReversedAllocationCount = rejectedAllocations
            });
        }
    }

    private sealed class SearchLegalKnowledgeTool() : ReadTool(new(
        "search_legal_documents", "جست‌وجوی متن و گزیده اسناد قانونی واردشده در پایگاه دانش محلی. ورودی: query و limit. برای مدل آنلاین، ارسال گزیده‌ها فقط در صورت فعال بودن اجازه صریح کاربر مجاز است.", AssistantReadOnlyArea.LegalKnowledge))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length < 3) return Json(new { error = "برای جست‌وجوی سند قانونی، موضوع یا عبارت دقیق‌تری وارد کن." });
            var settings = AssistantModelSettingsStore.Read();
            if (settings.Mode == AssistantModelMode.Online && !LegalKnowledgeBasePrivacySettings.AllowOnlineSynthesis)
                return Json(new
                {
                    blocked = true,
                    message = "ارسال گزیده اسناد به مدل آنلاین مجاز نشده است. می‌توانی این گزینه را در منابع قوانین و مقررات فعال کنی یا از مدل محلی استفاده کنی."
                });

            var service = new LegalKnowledgeBaseService();
            var matches = await service.SearchAsync(query, Math.Clamp(ReadLimit(arguments), 1, 6), cancellationToken);
            return Json(new
            {
                count = matches.Count,
                items = matches.Select(match => new
                {
                    document = match.Document.Title,
                    authority = match.Document.Authority,
                    referenceNumber = match.Document.ReferenceNumber,
                    issueDate = match.Document.IssueDateLabel,
                    validity = match.Document.Validity.ToString(),
                    location = match.Location,
                    excerpt = match.Text.Length > 1800 ? match.Text[..1800] : match.Text,
                    relevance = Math.Round(match.Score, 3)
                })
            });
        }
    }

    private sealed class SearchAllocationsTool() : ReadTool(new(
        "search_allocations", "جست‌وجوی تخصیص‌ها بر اساس شماره صورتحساب یا نام شخص. ورودی: query (اختیاری؛ خالی یعنی آخرین موارد) و limit.", AssistantReadOnlyArea.Allocations))
    {
        public override async Task<string> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken)
        {
            var query = ReadQuery(arguments);
            if (query.Length == 1) return Json(new { error = "برای جست‌وجوی تخصیص حداقل دو نویسه وارد کن؛ برای فهرست آخرین تخصیص‌ها query را خالی بفرست." });
            await using var db = MoadianDatabase.CreateContext();
            var rows = await db.PaymentAllocations.AsNoTracking()
                .Where(x => query.Length == 0 || x.Invoice.TaxInvoiceNumber.Contains(query) ||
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
