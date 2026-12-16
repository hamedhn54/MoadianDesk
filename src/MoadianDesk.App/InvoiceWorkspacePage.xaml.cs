using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class InvoiceWorkspacePage : WorkspacePage
{
    public event Action<Guid, string>? InvoiceOpenRequested;
    public event Action<Guid, PersonRoleType>? PersonOpenRequested;
    private readonly Guid _invoiceId;
    private List<PaymentAllocation> _allocations = [];
    private Guid _personId;
    private FinancialTransactionDirection _transactionDirection;
    private string _personName = string.Empty;
    private string _invoiceNumber = string.Empty;
    private long _remainingBalance;

    public InvoiceWorkspacePage(Guid invoiceId)
    {
        _invoiceId = invoiceId;
        InitializeComponent();
        ApplyPermissions();
    }


    private void ApplyPermissions()
    {
        var session = AccessControlContext.Current;
        if (session is null) return;
        session.Demand(CompanyPermission.ViewInvoices);
        TransactionsTab.Visibility = session.HasPermission(CompanyPermission.ViewFinancialOperations)
            ? Visibility.Visible : Visibility.Collapsed;
        AllocationsTab.Visibility = session.HasPermission(CompanyPermission.ViewAllocations) ||
                                    session.HasPermission(CompanyPermission.ManageAllocations)
            ? Visibility.Visible : Visibility.Collapsed;
        StatusHistoryTab.Visibility = AllocationsTab.Visibility;
        EventsTab.Visibility = session.HasPermission(CompanyPermission.ViewFinancialOperations) ||
                               session.HasPermission(CompanyPermission.ManageChecks)
            ? Visibility.Visible : Visibility.Collapsed;
        PersonNameText.Visibility = session.HasPermission(CompanyPermission.ViewPeople)
            ? Visibility.Visible : Visibility.Collapsed;
        OpenPersonProfileButton.Visibility = PersonNameText.Visibility;
        CreateAllocatedTransactionButton.Visibility =
            session.HasPermission(CompanyPermission.ManageAllocations) &&
            (session.HasPermission(CompanyPermission.CreatePayment) || session.HasPermission(CompanyPermission.CreateReceipt))
                ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PersonNameText_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        CopyFeedbackService.Copy(_personName, "نام شرکت کپی شد");
        e.Handled = true;
    }

    private void InvoiceNumberText_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        CopyFeedbackService.Copy(_invoiceNumber, "شماره مالیاتی کپی شد");
        e.Handled = true;
    }

    private void OpenPersonProfile_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ViewPeople);
        if (_personId == Guid.Empty) return;
        var role = _transactionDirection == FinancialTransactionDirection.Payment
            ? PersonRoleType.Supplier : PersonRoleType.Customer;
        PersonOpenRequested?.Invoke(_personId, role);
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
        WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
        await LoadInvoiceAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) =>
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (IsLoaded) await LoadInvoiceAsync();
    }

    private async Task LoadInvoiceAsync()
    {
        try
        {
            AccessControlContext.Demand(CompanyPermission.ViewInvoices);
            IsEnabled = false;
            StatusText.Text = "در حال بارگذاری پرونده صورتحساب...";
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);

            var invoice = await db.Invoices.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.ChangeHistory)
                .SingleOrDefaultAsync(x => x.Id == _invoiceId)
                ?? throw new InvalidOperationException("صورتحساب موردنظر در پایگاه داده پیدا نشد.");

            var canViewAllocations = AccessControlContext.Current?.HasPermission(CompanyPermission.ViewAllocations) == true ||
                                     AccessControlContext.Current?.HasPermission(CompanyPermission.ManageAllocations) == true;
            var canViewOperations = AccessControlContext.Current?.HasPermission(CompanyPermission.ViewFinancialOperations) == true;
            _allocations = canViewAllocations ? await db.PaymentAllocations.AsNoTracking()
                .Include(x => x.FinancialTransaction).ThenInclude(x => x.Person)
                .Where(x => x.InvoiceId == _invoiceId)
                .ToListAsync() : [];
            _allocations = _allocations.OrderByDescending(x => x.CreatedAtUtc).ToList();

            var transactionIds = _allocations.Select(x => x.FinancialTransactionId).Distinct().ToList();
            var transactions = canViewOperations ? await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.Allocations).ThenInclude(x => x.Invoice).ThenInclude(x => x.Person)
                .Where(x => transactionIds.Contains(x.Id))
                .ToListAsync() : [];
            transactions = transactions.OrderByDescending(x => x.TransactionDate)
                .ThenByDescending(x => x.CreatedAtUtc).ToList();

            var statusHistory = canViewAllocations ? await db.PaymentAllocationStatusHistory.AsNoTracking()
                .Include(x => x.PaymentAllocation)
                .Where(x => x.PaymentAllocation.InvoiceId == _invoiceId)
                .ToListAsync() : [];
            statusHistory = statusHistory.OrderByDescending(x => x.ChangedAtUtc).ToList();

            List<FinancialTransactionEvent> transactionEvents = !canViewOperations || transactionIds.Count == 0
                ? []
                : await db.FinancialTransactionEvents.AsNoTracking()
                    .Where(x => x.FinancialTransactionId.HasValue && transactionIds.Contains(x.FinancialTransactionId.Value))
                    .ToListAsync();
            var invoiceEvents = invoice.ChangeHistory.Select(x => new EventRow
            {
                DateLabel = PersianDateFormatter.Format(x.ObservedAtUtc),
                EventLabel = InvoiceChangeEventLabel(x.ChangeType),
                AmountLabel = "—",
                Notes = FormatInvoiceChangeNotes(x.ChangedFieldsJson, x.NewValuesJson)
            });
            var financeEvents = transactionEvents.Select(x => new EventRow
            {
                DateLabel = PersianDateFormatter.Format(x.CreatedAtUtc),
                EventLabel = EventLabel(x.EventType),
                AmountLabel = x.AmountRial.ToString("N0"),
                Notes = x.Notes ?? string.Empty
            });

            _personId = invoice.PersonId;
            _transactionDirection = invoice.Direction == InvoiceDirection.Purchase
                ? FinancialTransactionDirection.Payment : FinancialTransactionDirection.Receipt;
            _personName = invoice.Person.DisplayName;
            _invoiceNumber = invoice.TaxInvoiceNumber;
            _remainingBalance = invoice.InternalBalanceRial;
            InvoiceNumberText.Text = invoice.TaxInvoiceNumber;
            InvoiceMetaText.Text = $"{DirectionLabel(invoice.Direction)}  •  تاریخ صدور: {PersianDateFormatter.Format(invoice.IssueDate)}  •  سال مالی: {invoice.FiscalYearJalaliYear?.ToString() ?? "نامشخص"}  •  فصل: {QuarterLabel(invoice.FiscalQuarter)}";
            PersonNameText.Text = invoice.Person.DisplayName;
            SystemStatusText.Text = string.IsNullOrWhiteSpace(invoice.SystemStatus) ? "نامشخص" : invoice.SystemStatus;
            TotalAmountText.Text = $"{FormatRial(invoice.TotalAmountRial)} ریال";
            SystemBalanceText.Text = $"{FormatRial(TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial))} ریال";
            var session = AccessControlContext.Current;
            var canCreateForDirection = session is null ||
                session.HasPermission(_transactionDirection == FinancialTransactionDirection.Payment
                    ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
            CreateAllocatedTransactionButton.Visibility = session is null ||
                (canCreateForDirection && session.HasPermission(CompanyPermission.ManageAllocations))
                    ? Visibility.Visible : Visibility.Collapsed;
            CreateAllocatedTransactionButton.IsEnabled = canCreateForDirection && invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse && invoice.SystemSettlementBalanceRial > 0 && invoice.InternalBalanceRial > 0;
            EligibilityText.Text = invoice.IsVoided ? "این صورتحساب باطل شده و در مانده قطعی عملیاتی لحاظ نمی‌شود."
                : invoice.IsRejected ? "این صورتحساب رد شده و در مانده قطعی عملیاتی لحاظ نمی‌شود."
                : invoice.IsAwaitingResponse ? "وضعیت صورتحساب در انتظار واکنش است؛ مانده داخلی قطعی از آن محاسبه نمی‌شود."
                : !invoice.IsEligibleForDefinitiveBalance ? "وضعیت این صورتحساب هنوز قطعی نیست."
                : invoice.SystemSettlementBalanceRial == 0 ? "مانده سامانه صفر است؛ رکورد صرفاً برای حفظ سابقه نمایش داده می‌شود."
                : "صورتحساب واجد شرایط محاسبه مانده قطعی است.";

            var activeAllocations = _allocations.Where(x => !x.IsFinanciallyReversed).ToList();
            var confirmed = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Confirmed).Sum(x => x.AmountRial);
            var pending = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Pending).Sum(x => x.AmountRial);
            var noResponse = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.NoResponse).Sum(x => x.AmountRial);
            var rejected = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Rejected).Sum(x => x.AmountRial);
            ConfirmedAmountText.Text = canViewAllocations ? $"{FormatRial(confirmed)} ریال" : "—";
            PendingAmountText.Text = canViewAllocations ? $"{FormatRial(pending)} ریال" : "—";
            NoResponseAmountText.Text = canViewAllocations ? $"{FormatRial(noResponse)} ریال" : "—";
            RejectedAmountText.Text = canViewAllocations ? $"{FormatRial(rejected)} ریال" : "—";
            TransactionCountText.Text = canViewOperations ? transactions.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) : "—";

            var allocationRows = _allocations.Select(x => new AllocationRow
            {
                DateLabel = PersianDateFormatter.Format(x.FinancialTransaction.TransactionDate),
                PersonName = x.FinancialTransaction.Person.DisplayName,
                AmountLabel = FormatRial(x.AmountRial),
                StatusLabel = AllocationStatusLabel(x),
                StatusChangedLabel = PersianDateFormatter.Format(x.StatusChangedAtUtc),
                Notes = x.IsFinanciallyReversed ? "اثر مالی معکوس شده" : x.FinancialTransaction.Description ?? string.Empty
            }).ToList();
            AllocationsGrid.ItemsSource = allocationRows;
            RecentAllocationsGrid.ItemsSource = allocationRows.Take(8).ToList();
            TransactionsGrid.ItemsSource = transactions.Select(x => new TransactionRow
            {
                Id = x.Id,
                DateLabel = PersianDateFormatter.Format(x.TransactionDate),
                PersonName = x.Person.DisplayName,
                DirectionLabel = x.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                MethodLabel = MethodLabel(x.Method),
                AmountLabel = FormatRial(x.AmountRial),
                InvoiceAllocatedLabel = FormatRial(x.Allocations.Where(a => a.InvoiceId == _invoiceId && !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)),
                UnallocatedLabel = FormatRial(Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)))
            }).ToList();

            StatusHistoryGrid.ItemsSource = statusHistory.Select(x => new StatusHistoryRow
            {
                DateLabel = PersianDateFormatter.Format(x.ChangedAtUtc),
                PreviousStatus = x.PreviousStatus.HasValue ? AllocationStatusLabel(x.PreviousStatus.Value) : "—",
                NewStatus = AllocationStatusLabel(x.NewStatus),
                InvoiceNumber = invoice.TaxInvoiceNumber,
                Notes = x.Notes ?? string.Empty
            }).ToList();
            EventsGrid.ItemsSource = invoiceEvents.Concat(financeEvents)
                .OrderByDescending(x => x.DateLabel, StringComparer.Ordinal).ToList();
            StatusText.Text = $"پرونده بارگذاری شد | {_allocations.Count:N0} تخصیص ثبت‌شده";
        }
        catch (Exception ex)
        {
            StatusText.Text = "بارگذاری پرونده با خطا مواجه شد.";
            MessageBox.Show(Window.GetWindow(this), ex.Message, "خطا در پرونده صورتحساب", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void CreateAllocatedTransaction_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(_transactionDirection == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        if (_remainingBalance <= 0)
        {
            MessageBox.Show(Window.GetWindow(this), "این صورتحساب مانده داخلی قابل تخصیص ندارد.",
                "ثبت عملیات", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new InvoiceSettlementWindow(_invoiceId, _personId, _transactionDirection,
            _personName, _invoiceNumber, _remainingBalance)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() == true)
            await LoadInvoiceAsync();
    }

    private async void TransactionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ViewFinancialOperations);
        if (TransactionsGrid.SelectedItem is not TransactionRow row) return;
        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transaction = await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.Allocations).ThenInclude(x => x.Invoice).ThenInclude(x => x.Person)
                .SingleOrDefaultAsync(x => x.Id == row.Id)
                ?? throw new InvalidOperationException("عملیات مالی پیدا نشد.");

            TransactionDetailsSummaryText.Text =
                $"{transaction.Person.DisplayName} | {DirectionLabel(transaction.Direction == FinancialTransactionDirection.Payment ? InvoiceDirection.Purchase : InvoiceDirection.Sales)} | {MethodLabel(transaction.Method)} | {transaction.AmountRial:N0} ریال | {PersianDateFormatter.Format(transaction.TransactionDate)}";
            TransactionAllocationsGrid.ItemsSource = transaction.Allocations
                .OrderBy(x => x.Invoice.TaxInvoiceNumber)
                .Select(x => new TransactionAllocationRow
                {
                    InvoiceId = x.InvoiceId,
                    TaxInvoiceNumber = x.Invoice.TaxInvoiceNumber,
                    PersonName = x.Invoice.Person.DisplayName,
                    DirectionLabel = DirectionLabel(x.Invoice.Direction),
                    AmountLabel = FormatRial(x.AmountRial),
                    StatusLabel = AllocationStatusLabel(x)
                }).ToList();
            TransactionDetailsPanel.Visibility = Visibility.Visible;
            TransactionListRow.Height = new GridLength(2, GridUnitType.Star);
            TransactionDetailsRow.Height = new GridLength(1, GridUnitType.Star);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"نمایش جزئیات عملیات ناموفق بود: {ex.Message}";
        }
    }

    private void TransactionAllocationsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ViewInvoices);
        if (TransactionAllocationsGrid.SelectedItem is TransactionAllocationRow row &&
            row.InvoiceId != _invoiceId)
            InvoiceOpenRequested?.Invoke(row.InvoiceId, row.TaxInvoiceNumber);
    }

    private static string InvoiceChangeEventLabel(string changeType) => changeType switch
    {
        "Created" => "ثبت صورتحساب",
        "Updated" => "به‌روزرسانی صورتحساب",
        "Imported" => "ورود صورتحساب از اکسل",
        "Deleted" => "حذف صورتحساب",
        _ => "تغییر اطلاعات صورتحساب"
    };

    private static string FormatInvoiceChangeNotes(string? changedFieldsJson, string? newValuesJson)
    {
        var json = !string.IsNullOrWhiteSpace(changedFieldsJson) ? changedFieldsJson : newValuesJson;
        if (string.IsNullOrWhiteSpace(json))
            return "تغییرات صورتحساب ثبت شد.";

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return "جزئیات تغییرات صورتحساب ثبت شده است.";

            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SystemStatus"] = "وضعیت سامانه",
                ["SettlementMethod"] = "روش تسویه",
                ["IssueDate"] = "تاریخ صدور",
                ["SubjectType"] = "نوع شخص",
                ["TotalAmountRial"] = "مبلغ کل",
                ["TaxInvoiceNumber"] = "شماره مالیاتی",
                ["SettlementStatus"] = "وضعیت تسویه",
                ["Buyer"] = "خریدار",
                ["Seller"] = "فروشنده",
                ["Description"] = "شرح"
            };

            var parts = document.RootElement.EnumerateObject()
                .Select(property =>
                {
                    if (!labels.TryGetValue(property.Name, out var label))
                        return null;

                    var value = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString(),
                        JsonValueKind.Number => property.Value.ToString(),
                        JsonValueKind.True => "بله",
                        JsonValueKind.False => "خیر",
                        JsonValueKind.Null => "—",
                        _ => null
                    };

                    if (string.IsNullOrWhiteSpace(value))
                        return null;

                    if (property.Name.Equals("TotalAmountRial", StringComparison.OrdinalIgnoreCase) &&
                        long.TryParse(value, out var amount))
                        value = $"{amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";

                    return $"{label}: {value}";
                })
                .Where(x => x is not null)
                .ToList();

            return parts.Count > 0
                ? string.Join(" | ", parts)
                : "اطلاعات صورتحساب به‌روزرسانی شد.";
        }
        catch (JsonException)
        {
            return "اطلاعات صورتحساب به‌روزرسانی شد.";
        }
    }

    private static string AllocationStatusLabel(PaymentAllocation allocation) =>
        allocation.IsFinanciallyReversed ? "معکوس‌شده" : AllocationStatusLabel(allocation.SystemStatus);

    private static string AllocationStatusLabel(AllocationSystemStatus status) => status switch
    {
        AllocationSystemStatus.Confirmed => "تأییدشده",
        AllocationSystemStatus.Pending => "در انتظار واکنش",
        AllocationSystemStatus.Rejected => "ردشده",
        AllocationSystemStatus.NoResponse => "بدون پاسخ",
        _ => "نامشخص"
    };

    private static string EventLabel(FinancialEventType type) => type switch
    {
        FinancialEventType.Created => "ثبت عملیات",
        FinancialEventType.Updated => "ویرایش عملیات",
        FinancialEventType.Cleared => "وصول چک",
        FinancialEventType.Bounced => "برگشت چک",
        FinancialEventType.Reversed => "معکوس‌سازی",
        FinancialEventType.AllocationCreated => "ایجاد تخصیص",
        FinancialEventType.AllocationReversed => "برگشت اثر تخصیص",
        FinancialEventType.AllocationStatusChanged => "تغییر وضعیت تخصیص",
        _ => "رویداد مالی"
    };

    private static string MethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.BankTransfer => "حواله / انتقال بانکی",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.Check => "چک",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => "نامشخص"
    };

    private static string DirectionLabel(InvoiceDirection direction) => direction == InvoiceDirection.Purchase ? "خرید" : "فروش";
    private static string QuarterLabel(int? quarter) => quarter switch { 1 => "بهار", 2 => "تابستان", 3 => "پاییز", 4 => "زمستان", _ => "نامشخص" };
    private static string FormatRial(long amount) => amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    
    private sealed class AllocationRow
    {
        public string DateLabel { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string StatusLabel { get; init; } = "";
        public string StatusChangedLabel { get; init; } = "";
        public string Notes { get; init; } = "";
    }
    private sealed class TransactionRow
    {
        public Guid Id { get; init; }
        public string DateLabel { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string DirectionLabel { get; init; } = "";
        public string MethodLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string InvoiceAllocatedLabel { get; init; } = "";
        public string UnallocatedLabel { get; init; } = "";
    }
    private sealed class TransactionAllocationRow
    {
        public Guid InvoiceId { get; init; }
        public string TaxInvoiceNumber { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string DirectionLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string StatusLabel { get; init; } = "";
    }
    private sealed class StatusHistoryRow
    {
        public string DateLabel { get; init; } = "";
        public string PreviousStatus { get; init; } = "";
        public string NewStatus { get; init; } = "";
        public string InvoiceNumber { get; init; } = "";
        public string Notes { get; init; } = "";
    }
    private sealed class EventRow
    {
        public string DateLabel { get; init; } = "";
        public string EventLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string Notes { get; init; } = "";
    }
}