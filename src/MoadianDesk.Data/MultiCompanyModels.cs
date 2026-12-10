namespace MoadianDesk.Data;

public static class CompanyPermission
{
    public const string ViewDashboard = "view.dashboard";
    public const string ViewInvoices = "view.invoices";
    public const string ImportExcel = "import.excel";
    public const string ViewPeople = "view.people";
    public const string ViewFinancialOperations = "finance.operations.view";
    public const string CreatePayment = "finance.payment.create";
    public const string CreateReceipt = "finance.receipt.create";
    public const string EditFinancialOperations = "finance.operations.edit";
    public const string VoidFinancialOperations = "finance.operations.void";
    public const string ViewAllocations = "allocations.view";
    public const string ManageAllocations = "allocations.manage";
    public const string ManageChecks = "checks.manage";
    public const string ViewReports = "reports.view";
    public const string BackupCompany = "backup.create";
    public const string RestoreCompany = "backup.restore";

    public static readonly IReadOnlyDictionary<string, string> Catalog =
        new Dictionary<string, string>
        {
            [ViewDashboard] = "مشاهده داشبورد",
            [ViewInvoices] = "مشاهده صورتحساب‌ها",
            [ImportExcel] = "ورود و به‌روزرسانی اکسل",
            [ViewPeople] = "مشاهده مشتریان و تأمین‌کنندگان",
            [ViewFinancialOperations] = "مشاهده عملیات مالی",
            [CreatePayment] = "ثبت پرداخت",
            [CreateReceipt] = "ثبت دریافت",
            [EditFinancialOperations] = "ویرایش عملیات مالی",
            [VoidFinancialOperations] = "ابطال عملیات مالی",
            [ViewAllocations] = "مشاهده تخصیص‌ها",
            [ManageAllocations] = "مدیریت تخصیص‌ها",
            [ManageChecks] = "مدیریت چرخه چک",
            [ViewReports] = "مشاهده گزارش‌ها",
            [BackupCompany] = "تهیه پشتیبان شرکت",
            [RestoreCompany] = "بازیابی پشتیبان شرکت"
        };
}

public sealed record LocalCompany(Guid Id, string Name, string DatabasePath, bool IsActive = true);

public sealed class LocalUserSession
{
    public required Guid UserId { get; init; }
    public required string Username { get; init; }
    public required bool IsSuperAdmin { get; init; }
    public required bool IsOperational { get; init; }
    public HashSet<string> Permissions { get; init; } = [];
    public LocalCompany? Company { get; set; }

    public bool HasPermission(string permission) =>
        IsSuperAdmin || IsOperational || Permissions.Contains(permission);

    public void Demand(string permission)
    {
        if (!HasPermission(permission))
            throw new UnauthorizedAccessException("دسترسی لازم برای انجام این عملیات به کاربر داده نشده است.");
    }

    public LocalUserSession ForCompany(LocalCompany company, IEnumerable<string> permissions, bool operational) =>
        new()
        {
            UserId = UserId,
            Username = Username,
            IsSuperAdmin = IsSuperAdmin,
            IsOperational = operational,
            Permissions = permissions.ToHashSet(StringComparer.Ordinal),
            Company = company
        };
}

public sealed record LocalUserSummary(Guid Id, string Username, string DisplayName, bool IsSuperAdmin, bool IsActive);

public sealed record LocalUserAccessProfile(bool IsOperational, IReadOnlyList<Guid> CompanyIds, IReadOnlyList<string> Permissions);
public sealed record SecurityAuditEventSummary(DateTime CreatedAtUtc, string? ActorUsername, string EventType, string? Details);
