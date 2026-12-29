using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _dateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly DispatcherTimer _copyToastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private LocalUserSession? _session;

    public bool RequestCompanySwitch { get; private set; }

    public MainWindow() : this(AccessControlContext.Current) { }

    public MainWindow(LocalUserSession? session)
    {
        _session = session;
        InitializeComponent();
        CopyFeedbackService.NotificationRequested += CopyFeedbackService_NotificationRequested;
        WorkspacePage.FinancialDataChanged += MainWindow_FinancialDataChanged;
        _copyToastTimer.Tick += (_, _) => { _copyToastTimer.Stop(); CopyToast.Visibility = Visibility.Collapsed; };
        InitializeDashboardFilters();
        if (session?.Company is { } company)
        {
            CurrentCompanyText.Text = company.Name;
            Title = $"MoadianDesk | {company.Name}";
        }
        if (session is not null) CurrentUserText.Text = $"کاربر: {session.Username}";
        else
        {
            UserBadge.Visibility = Visibility.Collapsed;
            AccountSettingsButton.Visibility = Visibility.Collapsed;
        }
        ApplyPermissions();
        WorkspaceTabs.SelectedItem = session is null || session.HasPermission(CompanyPermission.ViewDashboard) ? DashboardTab : null;
        UpdateCurrentDate();
        _dateTimer.Tick += (_, _) => UpdateCurrentDate();
        _dateTimer.Start();
        Closed += (_, _) =>
        {
            _dateTimer.Stop();
            _copyToastTimer.Stop();
            CopyFeedbackService.NotificationRequested -= CopyFeedbackService_NotificationRequested;
            WorkspacePage.FinancialDataChanged -= MainWindow_FinancialDataChanged;
        };
        Loaded += async (_, _) => await LoadDashboardAsync();
    }

    private async void MainWindow_FinancialDataChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        try { await LoadDashboardAsync(); }
        catch { /* Dashboard refresh must not interrupt the committed financial operation. */ }
    }

    private void CopyFeedbackService_NotificationRequested(object? sender, string message)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            CopyToastText.Text = message;
            CopyToast.Visibility = Visibility.Visible;
            _copyToastTimer.Stop();
            _copyToastTimer.Start();
        }));
    }

    private void ApplyPermissions()
    {
        if (_session is null) return;
        DashboardTab.Visibility = _session.HasPermission(CompanyPermission.ViewDashboard) ? Visibility.Visible : Visibility.Collapsed;
        DashboardSidebar.Visibility = DashboardTab.Visibility;
        PurchaseInvoicesButton.Visibility = _session.HasPermission(CompanyPermission.ViewInvoices) ? Visibility.Visible : Visibility.Collapsed;
        SalesInvoicesButton.Visibility = PurchaseInvoicesButton.Visibility;
        PurchaseImportButton.Visibility = _session.HasPermission(CompanyPermission.ImportExcel) ? Visibility.Visible : Visibility.Collapsed;
        SalesImportButton.Visibility = PurchaseImportButton.Visibility;
        SuppliersButton.Visibility = _session.HasPermission(CompanyPermission.ViewPeople) ? Visibility.Visible : Visibility.Collapsed;
        CustomersButton.Visibility = SuppliersButton.Visibility;
        var financeAccess = new[]
        {
            CompanyPermission.ViewFinancialOperations, CompanyPermission.CreatePayment, CompanyPermission.CreateReceipt,
            CompanyPermission.EditFinancialOperations, CompanyPermission.VoidFinancialOperations,
            CompanyPermission.ViewAllocations, CompanyPermission.ManageAllocations,
            CompanyPermission.ManageChecks
        }.Any(_session.HasPermission);
        FinancialOperationsButton.Visibility = financeAccess ? Visibility.Visible : Visibility.Collapsed;
        FinancialReportsButton.Visibility = _session.HasPermission(CompanyPermission.ViewReports) ? Visibility.Visible : Visibility.Collapsed;
        AccountingAssistantButton.Visibility = _session.HasPermission(CompanyPermission.ViewPeople) &&
            _session.HasPermission(CompanyPermission.ViewInvoices) ? Visibility.Visible : Visibility.Collapsed;
        BackupRestoreButton.Visibility = _session.HasPermission(CompanyPermission.BackupCompany) ||
                                         _session.HasPermission(CompanyPermission.RestoreCompany)
            ? Visibility.Visible : Visibility.Collapsed;
        OperationalResetButton.Visibility = _session.IsSuperAdmin ? Visibility.Visible : Visibility.Collapsed;
        CompanyManagementButton.Visibility = _session.IsSuperAdmin ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Demand(string permission)
    {
        if (_session is null) return;
        _session.Demand(permission);
    }

    private void SwitchCompany_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "با تغییر شرکت، همه Workspaceهای باز و فرم‌های ثبت‌نشده بسته می‌شوند و اطلاعات ذخیره‌نشده منتقل نخواهد شد.\n\nآیا می‌خواهید به انتخاب شرکت بازگردید؟",
            "تغییر شرکت فعال", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        RequestCompanySwitch = true;
        Close();
    }

    private void CompanyManagement_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not { IsSuperAdmin: true }) return;
        new CompanyManagementWindow(new CentralDatabase(), _session) { Owner = this }.ShowDialog();
    }

    private void AccountSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        var settings = new AccountSettingsWindow(_session) { Owner = this };
        settings.ShowDialog();
        var updatedSession = settings.UpdatedSession;
        _session = updatedSession;
        AccessControlContext.SetSession(updatedSession);
        CurrentUserText.Text = $"کاربر: {updatedSession.Username}";
    }

    private void Calendar_Click(object sender, RoutedEventArgs e)
    {
        var page = new JalaliCalendarPage();
        page.SourceRecordOpenRequested += OpenCalendarSourceRecord;
        OpenTab("تقویم شمسی", "jalali-calendar", page);
    }

    private void OpenCalendarSourceRecord(Guid recordId, string source)
    {
        var parts = source.Split('|', 2);
        var isCheck = parts.Length > 0 && parts[0] == "Check";
        var kind = parts.Length > 1 ? parts[1] : string.Empty;
        var direction = kind.Contains("پرداخت", StringComparison.Ordinal)
            ? FinancialTransactionDirection.Payment : FinancialTransactionDirection.Receipt;
        var page = new FinancialTransactionsWindow(direction, recordId, isCheck);
        var title = isCheck ? $"پرونده چک {recordId.ToString("N")[..8]}" : $"عملیات {recordId.ToString("N")[..8]}";
        OpenTab(title, $"calendar-source-{recordId:N}", page);
    }

    private void UpdateCurrentDate()
    {
        var calendar = new PersianCalendar();
        var now = DateTime.Now;
        CurrentDateText.Text = $"امروز: {calendar.GetYear(now):0000}/{calendar.GetMonth(now):00}/{calendar.GetDayOfMonth(now):00}";
    }

    private async void WorkspaceTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, WorkspaceTabs) || !ReferenceEquals(WorkspaceTabs.SelectedItem, DashboardTab))
            return;

        await LoadDashboardAsync();
    }

    private bool _dashboardFiltersReady;

    private void InitializeDashboardFilters()
    {
        var calendar = new PersianCalendar();
        var currentYear = calendar.GetYear(DateTime.Now);
        for (var year = Math.Max(1402, currentYear - 3); year <= Math.Max(1410, currentYear); year++)
            DashboardYearFilter.Items.Add(new ComboBoxItem { Content = year.ToString("0000"), Tag = year });
        DashboardYearFilter.SelectedItem = DashboardYearFilter.Items.OfType<ComboBoxItem>().FirstOrDefault(x => Equals(x.Tag, currentYear));
        DashboardQuarterFilter.Items.Add(new ComboBoxItem { Content = "کل سال", Tag = 0 });
        for (var quarter = 1; quarter <= 4; quarter++)
            DashboardQuarterFilter.Items.Add(new ComboBoxItem { Content = $"فصل {quarter}", Tag = quarter });
        DashboardQuarterFilter.SelectedIndex = 0;
        DashboardMonthFilter.Items.Add(new ComboBoxItem { Content = "تمام ماه‌ها", Tag = 0 });
        var months = new[] { "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور", "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند" };
        for (var month = 1; month <= 12; month++)
            DashboardMonthFilter.Items.Add(new ComboBoxItem { Content = months[month - 1], Tag = month });
        DashboardMonthFilter.SelectedIndex = 0;
        _dashboardFiltersReady = true;
    }

    private void DashboardFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_dashboardFiltersReady && IsLoaded)
            _ = LoadDashboardAsync();
    }

    private (DateOnly Start, DateOnly End, int Year, int Quarter, int Month) GetDashboardPeriod()
    {
        var calendar = new PersianCalendar();
        var year = (DashboardYearFilter.SelectedItem as ComboBoxItem)?.Tag is int y ? y : calendar.GetYear(DateTime.Now);
        var quarter = (DashboardQuarterFilter.SelectedItem as ComboBoxItem)?.Tag is int q ? q : 0;
        var month = (DashboardMonthFilter.SelectedItem as ComboBoxItem)?.Tag is int m ? m : 0;
        if (month > 0) quarter = ((month - 1) / 3) + 1;
        var startMonth = month > 0 ? month : quarter > 0 ? ((quarter - 1) * 3) + 1 : 1;
        var endMonth = month > 0 ? month : quarter > 0 ? startMonth + 2 : 12;
        var start = DateOnly.FromDateTime(calendar.ToDateTime(year, startMonth, 1, 0, 0, 0, 0));
        var endDate = calendar.ToDateTime(year, endMonth, 1, 0, 0, 0, 0).AddMonths(1).AddDays(-1);
        var end = DateOnly.FromDateTime(endDate);
        return (start, end, year, quarter, month);
    }

    private async Task LoadDashboardAsync()
    {
        try
        {
            Demand(CompanyPermission.ViewDashboard);
        }
        catch (UnauthorizedAccessException)
        {
            PurchaseBalanceText.Text = "بدون مجوز";
            SalesBalanceText.Text = "بدون مجوز";
            PendingAllocationsText.Text = "—";
            PendingAllocationAmountText.Text = "دسترسی داشبورد مجاز نیست";
            return;
        }

        try
        {
            var period = GetDashboardPeriod();
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);

            // Current balances are deliberately not period-filtered: they represent today's open balances.
            var eligibleInvoices = await db.Invoices.AsNoTracking()
                .Where(x => x.IsEligibleForDefinitiveBalance && !x.IsRejected && !x.IsVoided && !x.IsAwaitingResponse)
                .Include(x => x.Person).ToListAsync();
            var openPurchaseInvoices = eligibleInvoices.Where(x =>
                x.Direction == InvoiceDirection.Purchase && GetDashboardSettlementBalance(x) > 0).ToList();
            var openSalesInvoices = eligibleInvoices.Where(x =>
                x.Direction == InvoiceDirection.Sales && GetDashboardSettlementBalance(x) > 0).ToList();

            var purchaseBalance = openPurchaseInvoices.Sum(GetDashboardSettlementBalance);
            var salesBalance = openSalesInvoices.Sum(GetDashboardSettlementBalance);
            var purchaseCount = openPurchaseInvoices.Count;
            var salesCount = openSalesInvoices.Count;

            var pendingAllocations = db.PaymentAllocations.Where(x =>
                !x.IsFinanciallyReversed &&
                (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse));
            var pendingCount = await pendingAllocations.CountAsync();
            var pendingAmount = await pendingAllocations.SumAsync(x => (long?)x.AmountRial) ?? 0;
            var voidedTransactionIds = await db.FinancialTransactionEvents.AsNoTracking()
                .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                    e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
                .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync();
            var reversedCheckTransactionIds = await db.CheckInstruments.AsNoTracking()
                .Where(c => c.FinancialTransactionId.HasValue &&
                    (c.Status == CheckStatus.Bounced || c.Status == CheckStatus.Cancelled))
                .Select(c => c.FinancialTransactionId!.Value).ToListAsync();
            var operationalTransactions = db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Where(x => !voidedTransactionIds.Contains(x.Id) && !reversedCheckTransactionIds.Contains(x.Id));
            var periodTransactions = operationalTransactions.Where(x => x.TransactionDate >= period.Start && x.TransactionDate <= period.End);
            var payments = periodTransactions.Where(x => x.Direction == FinancialTransactionDirection.Payment);
            var receipts = periodTransactions.Where(x => x.Direction == FinancialTransactionDirection.Receipt);
            var paymentCount = await payments.CountAsync();
            var paymentAmount = await payments.SumAsync(x => (long?)x.AmountRial) ?? 0;
            var receiptCount = await receipts.CountAsync();
            var receiptAmount = await receipts.SumAsync(x => (long?)x.AmountRial) ?? 0;

            var dueChecks = db.CheckInstruments.AsNoTracking().Where(x =>
                x.Status == CheckStatus.Pending && x.DueDate >= period.Start && x.DueDate <= period.End);
            var dueCheckCount = await dueChecks.CountAsync();
            var dueCheckAmount = await dueChecks.SumAsync(x => (long?)x.AmountRial) ?? 0;

            PurchaseBalanceText.Text = FormatRial(purchaseBalance);
            PurchaseInvoiceCountText.Text = $"صورتحساب باز: {purchaseCount:N0}";
            SalesBalanceText.Text = FormatRial(salesBalance);
            SalesInvoiceCountText.Text = $"صورتحساب باز: {salesCount:N0}";
            PendingAllocationsText.Text = pendingCount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
            PendingAllocationAmountText.Text = $"مبلغ: {FormatRial(pendingAmount)}";
            ReceiptsSummaryText.Text = FormatRial(receiptAmount);
            ReceiptCountText.Text = $"تعداد عملیات: {receiptCount:N0}";
            PaymentsSummaryText.Text = FormatRial(paymentAmount);
            PaymentCountText.Text = $"تعداد عملیات: {paymentCount:N0}";
            DueChecksText.Text = dueCheckCount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
            DueChecksAmountText.Text = $"مبلغ: {FormatRial(dueCheckAmount)}";
            DashboardUpdatedText.Text = $"به‌روزرسانی: {DateTime.Now:HH:mm}";

            // Load entities (including Person) first, then shape the dashboard rows in memory.
            // This avoids provider-specific translation of navigation null checks and DateOnly projections.
            var latestCandidates = await periodTransactions
                .Include(x => x.Person)
                .ToListAsync();
            var latestRows = latestCandidates
                .OrderByDescending(x => x.TransactionDate)
                .ThenByDescending(x => x.CreatedAtUtc)
                .Take(10)
                .ToList();
            var latest = latestRows.Select(x => new DashboardLatestOperationRow
            {
                Id = x.Id,
                Date = FormatJalaliDate(x.TransactionDate),
                Person = x.Person?.DisplayName ?? "—",
                Direction = x.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                TransactionDirection = x.Direction,
                Amount = x.AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))
            }).ToList();
            _isLoadingDashboard = true;
            DashboardLatestOperationsGrid.SelectedItem = null;
            DashboardTopBalancesGrid.SelectedItem = null;
            DashboardLatestOperationsGrid.ItemsSource = latest;

            var topPurchase = openPurchaseInvoices;
            var topSales = openSalesInvoices;
            var topBalances = topPurchase.Select(x => new { x.PersonId, Person = x.Person.DisplayName, Role = "تأمین‌کننده", Direction = InvoiceDirection.Purchase, Balance = GetDashboardSettlementBalance(x) })
                .Concat(topSales.Select(x => new { x.PersonId, Person = x.Person.DisplayName, Role = "مشتری", Direction = InvoiceDirection.Sales, Balance = GetDashboardSettlementBalance(x) }))
                .GroupBy(x => new { x.PersonId, x.Person, x.Role, x.Direction })
                .Select(g => new DashboardTopBalanceRow { PersonId = g.Key.PersonId, Person = g.Key.Person, Role = g.Key.Role, Direction = g.Key.Direction, BalanceValue = g.Sum(x => x.Balance), Balance = g.Sum(x => x.Balance).ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) })
                .OrderByDescending(x => x.BalanceValue)
                .Take(10).ToList();
            DashboardTopBalancesGrid.ItemsSource = topBalances;
            _isLoadingDashboard = false;

            var jalaliCalendar = new PersianCalendar();
            var yearStart = DateOnly.FromDateTime(jalaliCalendar.ToDateTime(period.Year, 1, 1, 0, 0, 0, 0));
            var yearEnd = DateOnly.FromDateTime(jalaliCalendar.ToDateTime(period.Year + 1, 1, 1, 0, 0, 0, 0).AddDays(-1));
            var chartInvoices = await db.Invoices.AsNoTracking()
                .Where(x => x.FiscalYearJalaliYear == period.Year && x.IssueDate.HasValue &&
                    x.IssueDate.Value >= yearStart && x.IssueDate.Value <= yearEnd)
                .Select(x => new { x.IssueDate, x.Direction, x.TotalAmountRial }).ToListAsync();
            RenderPurchaseSalesChart(chartInvoices.Select(x => (x.IssueDate!.Value, x.Direction, x.TotalAmountRial)));

            var alerts = new List<string>();
            if (dueCheckCount > 0) alerts.Add($"• {dueCheckCount:N0} چک در بازه انتخابی سررسید دارد ({FormatRial(dueCheckAmount)})");
            if (pendingCount > 0) alerts.Add($"• {pendingCount:N0} تخصیص در انتظار واکنش یا بدون پاسخ است ({FormatRial(pendingAmount)})");
            if (alerts.Count == 0) alerts.Add("موردی برای پیگیری در شاخص‌های بررسی‌شده وجود ندارد.");
            DashboardAlertsText.Text = string.Join(Environment.NewLine, alerts);
            await LoadDashboardAnalyticsAsync();
        }
        catch (Exception ex)
        {
            _isLoadingDashboard = false;
            System.Diagnostics.Debug.WriteLine($"Dashboard load failed: {ex}");
            PurchaseBalanceText.Text = "خطا در خواندن";
            SalesBalanceText.Text = "خطا در خواندن";
            PendingAllocationsText.Text = "—";
            PendingAllocationAmountText.Text = "اطلاعات در دسترس نیست";
            PaymentsSummaryText.Text = "—";
            ReceiptsSummaryText.Text = "—";
            DashboardAlertsText.Text = $"بارگذاری داشبورد با خطا مواجه شد. جزئیات فنی: {ex.GetType().Name} - {ex.Message}";
        }
    }

    private bool _isLoadingDashboard;

    private async void DashboardCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: string key }) return;
        await ShowDashboardCardDetailsAsync(key);
        e.Handled = true;
    }

    private async void DashboardMonthColumn_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int month }) return;
        await ShowDashboardMonthDetailsAsync(month);
        e.Handled = true;
    }

    private async void DashboardMethodChartItem_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: FinancialTransactionMethod method }) return;
        await ShowDashboardMethodDetailsAsync(method);
        e.Handled = true;
    }

    private async void DashboardLatestOperationsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingDashboard || DashboardLatestOperationsGrid.SelectedItem is not DashboardLatestOperationRow row) return;
        await ShowDashboardTransactionDetailsAsync(row.Id);
    }

    private async void DashboardTopBalancesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingDashboard || DashboardTopBalancesGrid.SelectedItem is not DashboardTopBalanceRow row) return;
        await ShowDashboardPersonInvoiceDetailsAsync(row);
    }

    private void DashboardDetailsClose_Click(object sender, RoutedEventArgs e)
    {
        DashboardDetailsPanel.Visibility = Visibility.Collapsed;
        DashboardDetailsGrid.ItemsSource = null;
        DashboardLatestOperationsGrid.SelectedItem = null;
        DashboardTopBalancesGrid.SelectedItem = null;
    }

    private void DashboardDetailsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DashboardDetailsGrid.SelectedItem is not DashboardDetailRow row || row.SourceId is not Guid id) return;
        if (row.SourceType == "Invoice")
            OpenInvoiceWorkspace(id, row.TaxInvoiceNumber ?? row.Reference);
        else if (row.SourceType == "Transaction")
        {
            var direction = row.TransactionDirection ?? FinancialTransactionDirection.Payment;
            var page = new FinancialTransactionsWindow(direction, id, false);
            OpenTab(direction == FinancialTransactionDirection.Payment ? "جزئیات پرداخت" : "جزئیات دریافت",
                $"dashboard-transaction-{id:N}", page);
        }
    }

    private void ShowDashboardDetails(string title, string subtitle, IEnumerable<DashboardDetailRow> rows)
    {
        DashboardDetailsTitle.Text = title;
        DashboardDetailsSubtitle.Text = subtitle;
        DashboardDetailsGrid.ItemsSource = rows.ToList();
        DashboardDetailsPanel.Visibility = Visibility.Visible;
        DashboardDetailsPanel.BringIntoView();
    }

    private async Task ShowDashboardCardDetailsAsync(string key)
    {
        try
        {
            var period = GetDashboardPeriod();
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            switch (key)
            {
                case "PurchaseBalance":
                case "SalesBalance":
                {
                    Demand(CompanyPermission.ViewInvoices);
                    var direction = key == "PurchaseBalance" ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
                    var invoices = await db.Invoices.AsNoTracking().Include(x => x.Person)
                        .Where(x => x.Direction == direction && x.IsEligibleForDefinitiveBalance &&
                            !x.IsRejected && !x.IsVoided && !x.IsAwaitingResponse)
                        .ToListAsync();
                    invoices = invoices.Where(x => GetDashboardSettlementBalance(x) > 0).ToList();
                    var rows = invoices.OrderByDescending(GetDashboardSettlementBalance).Select(x => new DashboardDetailRow
                    {
                        Date = x.IssueDate.HasValue ? FormatJalaliDate(x.IssueDate.Value) : "—",
                        Person = x.Person.DisplayName,
                        Reference = x.TaxInvoiceNumber,
                        Type = direction == InvoiceDirection.Purchase ? "خرید نسیه" : "فروش نسیه",
                        Amount = FormatRial(x.TotalAmountRial),
                        Balance = FormatRial(GetDashboardSettlementBalance(x)),
                        Status = x.SystemStatus,
                        SourceId = x.Id,
                        SourceType = "Invoice",
                        TaxInvoiceNumber = x.TaxInvoiceNumber
                    });
                    ShowDashboardDetails(direction == InvoiceDirection.Purchase ? "صورتحساب‌های خرید نسیه مانده‌دار" : "صورتحساب‌های فروش نسیه مانده‌دار",
                        "مانده جاری صورتحساب‌ها؛ مستقل از فیلتر دوره بالای داشبورد.", rows);
                    break;
                }
                case "Receipts":
                case "Payments":
                {
                    Demand(CompanyPermission.ViewFinancialOperations);
                    var direction = key == "Payments" ? FinancialTransactionDirection.Payment : FinancialTransactionDirection.Receipt;
                    var transactions = await LoadDashboardOperationalTransactionsAsync(db, period.Start, period.End);
                    var rows = transactions.Where(x => x.Direction == direction)
                        .OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.CreatedAtUtc)
                        .Select(x => new DashboardDetailRow
                        {
                            Date = FormatJalaliDate(x.TransactionDate),
                            Person = x.Person.DisplayName,
                            Reference = x.Description ?? DashboardMethodLabel(x.Method),
                            Type = direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                            Amount = FormatRial(x.AmountRial),
                            Balance = "—",
                            Status = DashboardMethodLabel(x.Method),
                            SourceId = x.Id,
                            SourceType = "Transaction",
                            TransactionDirection = x.Direction
                        });
                    ShowDashboardDetails(direction == FinancialTransactionDirection.Payment ? "پرداخت‌های دوره انتخاب‌شده" : "دریافت‌های دوره انتخاب‌شده",
                        $"بازه: {FormatJalaliDate(period.Start)} تا {FormatJalaliDate(period.End)}", rows);
                    break;
                }
                case "PendingAllocations":
                {
                    if (_session is not null && !_session.HasPermission(CompanyPermission.ViewAllocations) && !_session.HasPermission(CompanyPermission.ManageAllocations))
                        throw new UnauthorizedAccessException("مجوز مشاهده تخصیص‌ها برای این کاربر صادر نشده است.");
                    var allocations = await db.PaymentAllocations.AsNoTracking()
                        .Include(x => x.Invoice).ThenInclude(x => x.Person)
                        .Include(x => x.FinancialTransaction).ThenInclude(x => x.Person)
                        .Where(x => !x.IsFinanciallyReversed &&
                            (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
                        .ToListAsync();
                    var rows = allocations.OrderByDescending(x => x.CreatedAtUtc).Select(x => new DashboardDetailRow
                    {
                        Date = FormatJalaliDate(x.FinancialTransaction.TransactionDate),
                        Person = x.Invoice.Person.DisplayName,
                        Reference = x.Invoice.TaxInvoiceNumber,
                        Type = "تخصیص",
                        Amount = FormatRial(x.AmountRial),
                        Balance = FormatRial(GetDashboardSettlementBalance(x.Invoice)),
                        Status = x.SystemStatus == AllocationSystemStatus.Pending ? "در انتظار واکنش" : "بدون پاسخ",
                        SourceId = x.InvoiceId,
                        SourceType = "Invoice",
                        TaxInvoiceNumber = x.Invoice.TaxInvoiceNumber
                    });
                    ShowDashboardDetails("تخصیص‌های نیازمند پیگیری", "تخصیص‌های فعال با وضعیت در انتظار واکنش یا بدون پاسخ.", rows);
                    break;
                }
                case "DueChecks":
                {
                    Demand(CompanyPermission.ManageChecks);
                    var checks = await db.CheckInstruments.AsNoTracking().Include(x => x.Person)
                        .Where(x => x.Status == CheckStatus.Pending && x.DueDate >= period.Start && x.DueDate <= period.End)
                        .ToListAsync();
                    var rows = checks.OrderBy(x => x.DueDate).Select(x => new DashboardDetailRow
                    {
                        Date = FormatJalaliDate(x.DueDate),
                        Person = x.Person.DisplayName,
                        Reference = $"چک شماره {x.CheckNumber}",
                        Type = "چک در انتظار سررسید",
                        Amount = FormatRial(x.AmountRial),
                        Balance = "—",
                        Status = "در انتظار سررسید",
                        SourceId = x.Id,
                        SourceType = "Check"
                    });
                    ShowDashboardDetails("چک‌های در انتظار سررسید", $"بازه: {FormatJalaliDate(period.Start)} تا {FormatJalaliDate(period.End)}", rows);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            ShowDashboardDetails("خطا در نمایش جزئیات", ex.Message, []);
        }
    }

    private async Task ShowDashboardMonthDetailsAsync(int month)
    {
        try
        {
            Demand(CompanyPermission.ViewInvoices);
            var period = GetDashboardPeriod();
            var calendar = new PersianCalendar();
            var start = DateOnly.FromDateTime(calendar.ToDateTime(period.Year, month, 1, 0, 0, 0, 0));
            var endDate = month == 12
                ? calendar.ToDateTime(period.Year + 1, 1, 1, 0, 0, 0, 0).AddDays(-1)
                : calendar.ToDateTime(period.Year, month + 1, 1, 0, 0, 0, 0).AddDays(-1);
            var end = DateOnly.FromDateTime(endDate);
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var invoices = await db.Invoices.AsNoTracking().Include(x => x.Person)
                .Where(x => x.FiscalYearJalaliYear == period.Year && x.IssueDate.HasValue &&
                    x.IssueDate.Value >= start && x.IssueDate.Value <= end)
                .ToListAsync();
            var rows = invoices.OrderByDescending(x => x.TotalAmountRial).Select(x => new DashboardDetailRow
            {
                Date = x.IssueDate.HasValue ? FormatJalaliDate(x.IssueDate.Value) : "—",
                Person = x.Person.DisplayName,
                Reference = x.TaxInvoiceNumber,
                Type = x.Direction == InvoiceDirection.Purchase ? "صورتحساب خرید" : "صورتحساب فروش",
                Amount = FormatRial(x.TotalAmountRial),
                Balance = FormatRial(GetDashboardSettlementBalance(x)),
                Status = x.SystemStatus,
                SourceId = x.Id,
                SourceType = "Invoice",
                TaxInvoiceNumber = x.TaxInvoiceNumber
            });
            ShowDashboardDetails($"صورتحساب‌های ماه {month}", $"سال مالی {period.Year} · برای ورود به پرونده، روی ردیف دوبار کلیک کن.", rows);
        }
        catch (Exception ex)
        {
            ShowDashboardDetails("خطا در نمایش جزئیات ماه", ex.Message, []);
        }
    }

    private async Task ShowDashboardMethodDetailsAsync(FinancialTransactionMethod method)
    {
        try
        {
            Demand(CompanyPermission.ViewFinancialOperations);
            var period = GetDashboardPeriod();
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transactions = await LoadDashboardOperationalTransactionsAsync(db, period.Start, period.End);
            var rows = transactions.Where(x => x.Method == method)
                .OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.CreatedAtUtc)
                .Select(x => new DashboardDetailRow
                {
                    Date = FormatJalaliDate(x.TransactionDate),
                    Person = x.Person.DisplayName,
                    Reference = x.Description ?? "—",
                    Type = x.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                    Amount = FormatRial(x.AmountRial),
                    Balance = "—",
                    Status = DashboardMethodLabel(x.Method),
                    SourceId = x.Id,
                    SourceType = "Transaction",
                    TransactionDirection = x.Direction
                });
            ShowDashboardDetails($"عملیات با روش {DashboardMethodLabel(method)}",
                $"بازه: {FormatJalaliDate(period.Start)} تا {FormatJalaliDate(period.End)}", rows);
        }
        catch (Exception ex)
        {
            ShowDashboardDetails("خطا در نمایش عملیات", ex.Message, []);
        }
    }

    private async Task ShowDashboardPersonInvoiceDetailsAsync(DashboardTopBalanceRow person)
    {
        try
        {
            Demand(CompanyPermission.ViewInvoices);
            var direction = person.Direction;
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var invoices = await db.Invoices.AsNoTracking().Include(x => x.Person)
                .Where(x => x.PersonId == person.PersonId && x.Direction == direction &&
                    x.IsEligibleForDefinitiveBalance && !x.IsRejected && !x.IsVoided &&
                    !x.IsAwaitingResponse)
                .ToListAsync();
            invoices = invoices.Where(x => GetDashboardSettlementBalance(x) > 0).ToList();
            var rows = invoices.OrderByDescending(GetDashboardSettlementBalance).Select(x => new DashboardDetailRow
            {
                Date = x.IssueDate.HasValue ? FormatJalaliDate(x.IssueDate.Value) : "—",
                Person = x.Person.DisplayName,
                Reference = x.TaxInvoiceNumber,
                Type = direction == InvoiceDirection.Purchase ? "خرید نسیه" : "فروش نسیه",
                Amount = FormatRial(x.TotalAmountRial),
                Balance = FormatRial(GetDashboardSettlementBalance(x)),
                Status = x.SystemStatus,
                SourceId = x.Id,
                SourceType = "Invoice",
                TaxInvoiceNumber = x.TaxInvoiceNumber
            });
            ShowDashboardDetails($"صورتحساب‌های باز {person.Person}", "برای مشاهده پرونده هر صورتحساب، روی ردیف دوبار کلیک کن.", rows);
        }
        catch (Exception ex)
        {
            ShowDashboardDetails("خطا در نمایش مانده شخص", ex.Message, []);
        }
    }

    private async Task ShowDashboardTransactionDetailsAsync(Guid transactionId)
    {
        try
        {
            Demand(CompanyPermission.ViewFinancialOperations);
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transaction = await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.Allocations).ThenInclude(x => x.Invoice).ThenInclude(x => x.Person)
                .SingleOrDefaultAsync(x => x.Id == transactionId);
            if (transaction is null) return;
            var rows = new List<DashboardDetailRow>
            {
                new()
                {
                    Date = FormatJalaliDate(transaction.TransactionDate),
                    Person = transaction.Person.DisplayName,
                    Reference = transaction.Description ?? "—",
                    Type = transaction.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                    Amount = FormatRial(transaction.AmountRial),
                    Balance = "—",
                    Status = DashboardMethodLabel(transaction.Method),
                    SourceId = transaction.Id,
                    SourceType = "Transaction",
                    TransactionDirection = transaction.Direction
                }
            };
            rows.AddRange(transaction.Allocations.Where(x => !x.IsFinanciallyReversed).Select(x => new DashboardDetailRow
            {
                Date = FormatJalaliDate(transaction.TransactionDate),
                Person = x.Invoice.Person.DisplayName,
                Reference = x.Invoice.TaxInvoiceNumber,
                Type = "صورتحساب تخصیص‌یافته",
                Amount = FormatRial(x.AmountRial),
                Balance = FormatRial(GetDashboardSettlementBalance(x.Invoice)),
                Status = x.SystemStatus switch
                {
                    AllocationSystemStatus.Confirmed => "تأییدشده",
                    AllocationSystemStatus.Pending => "در انتظار واکنش",
                    AllocationSystemStatus.NoResponse => "بدون پاسخ",
                    AllocationSystemStatus.Rejected => "ردشده",
                    _ => "نامشخص"
                },
                SourceId = x.InvoiceId,
                SourceType = "Invoice",
                TaxInvoiceNumber = x.Invoice.TaxInvoiceNumber
            }));
            ShowDashboardDetails("جزئیات عملیات مالی", "عملیات و صورتحساب‌های مرتبط با آن.", rows);
        }
        catch (Exception ex)
        {
            ShowDashboardDetails("خطا در نمایش جزئیات عملیات", ex.Message, []);
        }
    }

    private static long GetDashboardSettlementBalance(Invoice invoice) =>
        TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial);

    private async Task<List<FinancialTransaction>> LoadDashboardOperationalTransactionsAsync(
        MoadianDbContext db, DateOnly start, DateOnly end)
    {
        var voidedIds = await db.FinancialTransactionEvents.AsNoTracking()
            .Where(x => x.EventType == FinancialEventType.Reversed && x.Notes != null &&
                x.Notes.StartsWith("ابطال عملیات مالی") && x.FinancialTransactionId.HasValue)
            .Select(x => x.FinancialTransactionId!.Value).ToListAsync();
        var reversedCheckIds = await db.CheckInstruments.AsNoTracking()
            .Where(x => x.FinancialTransactionId.HasValue &&
                (x.Status == CheckStatus.Bounced || x.Status == CheckStatus.Cancelled))
            .Select(x => x.FinancialTransactionId!.Value).ToListAsync();
        var candidates = await db.FinancialTransactions.AsNoTracking().Include(x => x.Person)
            .Where(x => x.TransactionDate >= start && x.TransactionDate <= end)
            .ToListAsync();
        return candidates.Where(x => !voidedIds.Contains(x.Id) && !reversedCheckIds.Contains(x.Id)).ToList();
    }

    private static string DashboardMethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.Check => "چک",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.BankTransfer => "حواله / انتقال بانکی",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => "نامشخص"
    };

    private void RenderPaymentMethodChart(IEnumerable<(FinancialTransactionMethod Method, long Amount)> source)
    {
        DashboardMethodChart.Children.Clear();
        var rows = source.ToList();
        var max = Math.Max(1L, rows.Select(x => x.Amount).DefaultIfEmpty(0).Max());
        foreach (var row in rows.OrderByDescending(x => x.Amount))
        {
            var title = DashboardMethodLabel(row.Method);
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 9), Cursor = Cursors.Hand, Tag = row.Method };
            group.MouseLeftButtonUp += DashboardMethodChartItem_Click;
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(new TextBlock { Text = title, FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(55, 69, 87)) });
            var amount = new TextBlock { Text = FormatRial(row.Amount), FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(105, 118, 135)) };
            Grid.SetColumn(amount, 1);
            header.Children.Add(amount);
            group.Children.Add(header);
            var track = new Border { Height = 7, Background = new SolidColorBrush(Color.FromRgb(235, 239, 244)), CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            var fill = new Border { Height = 7, Width = Math.Max(4, 240d * row.Amount / max), MaxWidth = 240, Background = new SolidColorBrush(Color.FromRgb(64, 117, 171)), CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left };
            track.Child = fill;
            group.Children.Add(track);
            DashboardMethodChart.Children.Add(group);
        }
        if (rows.Count == 0)
            DashboardMethodChart.Children.Add(new TextBlock { Text = "در دوره انتخاب‌شده عملیات مالی ثبت نشده است.", FontSize = 11, Foreground = new SolidColorBrush(Color.FromRgb(105, 118, 135)), Margin = new Thickness(0, 16, 0, 0) });
    }

    private void RenderPurchaseSalesChart(IEnumerable<(DateOnly Date, InvoiceDirection Direction, long Amount)> rows)
    {
        DashboardPurchaseSalesChart.Children.Clear();
        var calendar = new PersianCalendar();
        var values = rows.GroupBy(x => calendar.GetMonth(x.Date.ToDateTime(TimeOnly.MinValue)))
            .Select(g => new { Month = g.Key, Purchase = g.Where(x => x.Direction == InvoiceDirection.Purchase).Sum(x => x.Amount), Sales = g.Where(x => x.Direction == InvoiceDirection.Sales).Sum(x => x.Amount) })
            .ToDictionary(x => x.Month);
        var max = Math.Max(1L, values.Values.SelectMany(x => new[] { x.Purchase, x.Sales }).DefaultIfEmpty(0).Max());
        var root = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(126) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var axis = new Grid();
        for (var i = 0; i < 4; i++) axis.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 4; i++)
        {
            var value = max * (3 - i) / 3d / 1_000_000_000d;
            var label = new TextBlock { Text = value.ToString("0.##", CultureInfo.GetCultureInfo("fa-IR")), FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(105, 118, 135)), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -5, 5, 0), ToolTip = "میلیارد ریال" };
            Grid.SetRow(label, i);
            axis.Children.Add(label);
        }
        Grid.SetColumn(axis, 0);
        root.Children.Add(axis);

        var plot = new Grid { ClipToBounds = true };
        for (var i = 0; i < 4; i++)
        {
            plot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var line = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)), BorderThickness = new Thickness(0, 0, 0, 1), VerticalAlignment = VerticalAlignment.Stretch };
            Grid.SetRow(line, i);
            plot.Children.Add(line);
        }
        var barsGrid = new UniformGrid { Columns = 12 };
        for (var month = 1; month <= 12; month++)
        {
            values.TryGetValue(month, out var v);
            var purchase = v?.Purchase ?? 0;
            var sales = v?.Sales ?? 0;
            var column = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, Tag = month, ToolTip = $"ماه {month} | خرید: {FormatRial(purchase)} | فروش: {FormatRial(sales)}" };
            ToolTipService.SetInitialShowDelay(column, 0);
            column.MouseLeftButtonUp += DashboardMonthColumn_Click;
            var bars = new StackPanel { Orientation = Orientation.Horizontal, Height = 116, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center };
            if (purchase > 0) bars.Children.Add(new Border { Width = 8, Height = Math.Max(2, 108d * purchase / max), Background = new SolidColorBrush(Color.FromRgb(48, 145, 112)), CornerRadius = new CornerRadius(3, 3, 0, 0), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(1, 0, 1, 0) });
            else bars.Children.Add(new Border { Width = 8, Height = 1, Background = Brushes.Transparent, Margin = new Thickness(1, 0, 1, 0) });
            if (sales > 0) bars.Children.Add(new Border { Width = 8, Height = Math.Max(2, 108d * sales / max), Background = new SolidColorBrush(Color.FromRgb(72, 118, 190)), CornerRadius = new CornerRadius(3, 3, 0, 0), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(1, 0, 1, 0) });
            else bars.Children.Add(new Border { Width = 8, Height = 1, Background = Brushes.Transparent, Margin = new Thickness(1, 0, 1, 0) });
            column.Children.Add(bars);
            barsGrid.Children.Add(column);
        }
        Grid.SetRowSpan(barsGrid, 4);
        plot.Children.Add(barsGrid);
        Grid.SetColumn(plot, 1);
        root.Children.Add(plot);

        var months = new UniformGrid { Columns = 12, Margin = new Thickness(0, 4, 0, 0) };
        for (var month = 1; month <= 12; month++)
            months.Children.Add(new TextBlock { Text = month.ToString("00", CultureInfo.GetCultureInfo("fa-IR")), FontSize = 9, Foreground = new SolidColorBrush(Color.FromRgb(105, 118, 135)), HorizontalAlignment = HorizontalAlignment.Center });
        Grid.SetColumn(months, 1);
        Grid.SetRow(months, 1);
        root.Children.Add(months);
        DashboardPurchaseSalesChart.Children.Add(root);
    }

    private static string FormatJalaliDate(DateOnly date)
    {
        var calendar = new PersianCalendar();
        var value = date.ToDateTime(TimeOnly.MinValue);
        return $"{calendar.GetYear(value):0000}/{calendar.GetMonth(value):00}/{calendar.GetDayOfMonth(value):00}";
    }

    private static string FormatRial(long amount) =>
        $"{amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";

    private void WorkspaceTabs_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateWorkspaceTabWidths();

    private void UpdateWorkspaceTabWidths()
    {
        foreach (var tab in WorkspaceTabs.Items.OfType<TabItem>())
        {
            if (tab.Header is not Grid header)
                continue;

            var title = header.Children.OfType<TextBlock>().FirstOrDefault();
            if (title is null)
                continue;

            var typeface = new System.Windows.Media.Typeface(
                title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch);
            var formattedTitle = new System.Windows.Media.FormattedText(
                title.Text ?? string.Empty,
                CultureInfo.CurrentCulture,
                FlowDirection.RightToLeft,
                typeface,
                title.FontSize,
                System.Windows.Media.Brushes.Black,
                VisualTreeHelper.GetDpi(this).PixelsPerDip);

            // Reserve room for the close button, spacing, padding and borders.
            var desiredWidth = formattedTitle.WidthIncludingTrailingWhitespace + 44;
            var tabWidth = Math.Clamp(desiredWidth, 90, 180);

            tab.MinWidth = 90;
            tab.MaxWidth = 180;
            tab.Width = tabWidth;
            header.Width = tabWidth - 18;
            title.Width = Math.Max(24, header.Width - 25);
        }
    }

    private sealed class DashboardDetailRow
    {
        public string Date { get; init; } = "—";
        public string Person { get; init; } = "—";
        public string Reference { get; init; } = "—";
        public string Type { get; init; } = "—";
        public string Amount { get; init; } = "—";
        public string Balance { get; init; } = "—";
        public string Status { get; init; } = "—";
        public Guid? SourceId { get; init; }
        public string SourceType { get; init; } = "";
        public string? TaxInvoiceNumber { get; init; }
        public FinancialTransactionDirection? TransactionDirection { get; init; }
    }

    private sealed class DashboardLatestOperationRow
    {
        public Guid Id { get; init; }
        public string Date { get; init; } = "";
        public string Person { get; init; } = "";
        public string Direction { get; init; } = "";
        public FinancialTransactionDirection TransactionDirection { get; init; }
        public string Amount { get; init; } = "";
    }

    private sealed class DashboardTopBalanceRow
    {
        public Guid PersonId { get; init; }
        public string Person { get; init; } = "";
        public string Role { get; init; } = "";
        public InvoiceDirection Direction { get; init; }
        public long BalanceValue { get; init; }
        public string Balance { get; init; } = "";
    }

    private void PurchaseImport_Click(object sender, RoutedEventArgs e) { Demand(CompanyPermission.ImportExcel); OpenTab("ورود اطلاعات خرید", "import-purchase", new ImportWindow(ImportDirection.Purchase)); }
    private void SalesImport_Click(object sender, RoutedEventArgs e) { Demand(CompanyPermission.ImportExcel); OpenTab("ورود اطلاعات فروش", "import-sales", new ImportWindow(ImportDirection.Sales)); }
    private void Suppliers_Click(object sender, RoutedEventArgs e)
    {
        Demand(CompanyPermission.ViewPeople);
        var page = new DataBrowserWindow(DataBrowserMode.Suppliers);
        page.PersonOpenRequested += OpenPersonWorkspace;
        OpenTab("تأمین‌کنندگان", "suppliers", page);
    }
    private void Customers_Click(object sender, RoutedEventArgs e)
    {
        Demand(CompanyPermission.ViewPeople);
        var page = new DataBrowserWindow(DataBrowserMode.Customers);
        page.PersonOpenRequested += OpenPersonWorkspace;
        OpenTab("مشتریان", "customers", page);
    }

    private void OpenPersonWorkspace(Guid personId, PersonRoleType role)
    {
        Demand(CompanyPermission.ViewPeople);
        var key = $"person-{personId:N}-{role}";
        var existing = WorkspaceTabs.Items.OfType<TabItem>().FirstOrDefault(tab => Equals(tab.Tag, key));
        if (existing is not null)
        {
            WorkspaceTabs.SelectedItem = existing;
            return;
        }

        var page = new PersonWorkspacePage(personId, role);
        page.InvoiceOpenRequested += OpenInvoiceWorkspace;
        page.PersonNameLoaded += name => UpdateWorkspaceTabTitle(key, name);
        OpenTab("در حال بارگذاری پرونده...", key, page);
    }
    private void PurchaseInvoices_Click(object sender, RoutedEventArgs e)
    {
        Demand(CompanyPermission.ViewInvoices);
        var existing = WorkspaceTabs.Items.OfType<TabItem>()
            .FirstOrDefault(tab => Equals(tab.Tag, "purchase-invoices"));
        if (existing is not null) { ActivateWorkspaceTab(existing); return; }

        var page = new DataBrowserWindow(DataBrowserMode.PurchaseInvoices);
        page.InvoiceOpenRequested += OpenInvoiceWorkspace;
        OpenTab("صورتحساب‌های خرید", "purchase-invoices", page);
    }
    private void SalesInvoices_Click(object sender, RoutedEventArgs e)
    {
        Demand(CompanyPermission.ViewInvoices);
        var existing = WorkspaceTabs.Items.OfType<TabItem>()
            .FirstOrDefault(tab => Equals(tab.Tag, "sales-invoices"));
        if (existing is not null) { ActivateWorkspaceTab(existing); return; }

        var page = new DataBrowserWindow(DataBrowserMode.SalesInvoices);
        page.InvoiceOpenRequested += OpenInvoiceWorkspace;
        OpenTab("صورتحساب‌های فروش", "sales-invoices", page);
    }

    private void OpenInvoiceWorkspace(Guid invoiceId, string taxInvoiceNumber)
    {
        Demand(CompanyPermission.ViewInvoices);
        var page = new InvoiceWorkspacePage(invoiceId);
        page.InvoiceOpenRequested += OpenInvoiceWorkspace;
        page.PersonOpenRequested += OpenPersonWorkspace;
        OpenTab($"پرونده {taxInvoiceNumber}", $"invoice-{invoiceId:N}", page);
    }
    private void FinancialOperations_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not null && !new[] { CompanyPermission.ViewFinancialOperations, CompanyPermission.CreatePayment, CompanyPermission.CreateReceipt, CompanyPermission.EditFinancialOperations, CompanyPermission.VoidFinancialOperations, CompanyPermission.ViewAllocations, CompanyPermission.ManageAllocations, CompanyPermission.ManageChecks }.Any(_session.HasPermission))
            throw new UnauthorizedAccessException("دسترسی به مرکز عملیات مالی برای این کاربر فعال نیست.");
        OpenTab("مرکز عملیات مالی", "financial-operations", new FinancialOperationsWorkspacePage());
    }

    private void Payments_Click(object sender, RoutedEventArgs e) => OpenTab("پرداخت‌ها", "payments", new FinancialTransactionsWindow(FinancialTransactionDirection.Payment));
    private void Receipts_Click(object sender, RoutedEventArgs e) => OpenTab("دریافت‌ها", "receipts", new FinancialTransactionsWindow(FinancialTransactionDirection.Receipt));
    private void Allocations_Click(object sender, RoutedEventArgs e) => OpenTab("تخصیص به صورتحساب", "invoice-allocations", new AllocationReconciliationWorkspacePage());
    private void AllocationManagement_Click(object sender, RoutedEventArgs e) => OpenTab("مدیریت تخصیص‌ها", "allocation-management", new AllocationReconciliationWorkspacePage());
    private void OperationalReset_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not { IsSuperAdmin: true }) throw new UnauthorizedAccessException("فقط مدیر اصلی می‌تواند اطلاعات عملیاتی را بازنشانی کند.");
        OpenTab("ریست اطلاعات عملیاتی", "operational-reset", new OperationalResetWindow());
    }
    private void BackupRestore_Click(object sender, RoutedEventArgs e) => OpenTab("پشتیبان‌گیری و بازیابی", "backup-restore", new BackupRestoreWindow(_session));
    private void FinancialReports_Click(object sender, RoutedEventArgs e) { Demand(CompanyPermission.ViewReports); OpenTab("گزارش‌های مالی و صورتحساب‌ها", "financial-reports", new FinancialReportsPage()); }
    private void AccountingAssistant_Click(object sender, RoutedEventArgs e)
    {
        Demand(CompanyPermission.ViewPeople);
        Demand(CompanyPermission.ViewInvoices);
        var page = new AccountingAssistantPage();
        page.InvoiceOpenRequested += OpenInvoiceWorkspace;
        page.PersonOpenRequested += OpenPersonWorkspace;
        page.CheckOpenRequested += OpenCheckManagement;
        page.TransactionOpenRequested += OpenFinancialTransaction;
        OpenTab("دستیار اطلاعات حسابداری", "accounting-assistant", page);
    }



    private void OpenCheckManagement(Guid? focusCheckId = null)
    {
        Demand(CompanyPermission.ManageChecks);
        var key = focusCheckId.HasValue ? $"check-{focusCheckId.Value:N}" : "checks";
        OpenTab("سوابق عملیات و چک‌ها", key,
            new FinancialTransactionsWindow(FinancialTransactionDirection.Payment, focusCheckId, focusCheck: true));
    }

    private void OpenFinancialTransaction(Guid transactionId, FinancialTransactionDirection direction)
    {
        Demand(CompanyPermission.ViewFinancialOperations);
        var key = $"financial-record-{transactionId:N}";
        OpenTab(direction == FinancialTransactionDirection.Payment ? "جزئیات پرداخت" : "جزئیات دریافت",
            key, new FinancialTransactionsWindow(direction, transactionId, focusCheck: false));
    }

    private void UpdateWorkspaceTabTitle(string key, string title)
    {
        var tab = WorkspaceTabs.Items.OfType<TabItem>().FirstOrDefault(item => Equals(item.Tag, key));
        if (tab?.Header is not Grid header) return;
        var titleText = header.Children.OfType<TextBlock>().FirstOrDefault();
        if (titleText is not null) titleText.Text = title;
        UpdateWorkspaceTabWidths();
    }

    private void OpenTab(string title, string key, WorkspacePage page)
    {
        var existing = WorkspaceTabs.Items.OfType<TabItem>().FirstOrDefault(tab => Equals(tab.Tag, key));
        if (existing is not null) { ActivateWorkspaceTab(existing); return; }
        var tab = new TabItem { Tag = key, Content = page, MinWidth = 90, MaxWidth = 180 };
        var header = new Grid { Width = 134, MinWidth = 64 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleText = new TextBlock
        {
            Text = title,
            Width = double.NaN,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 11,
            Margin = new Thickness(2, 0, 3, 0)
        };
        Grid.SetColumn(titleText, 0);
        header.Children.Add(titleText);
        var close = new Button
        {
            Content = "×",
            Tag = tab,
            Width = 18,
            Height = 18,
            Padding = new Thickness(0),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Background = System.Windows.Media.Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(82, 101, 121)),
            Cursor = Cursors.Hand,
            ToolTip = "بستن تب",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(close, 1);
        close.Click += (_, _) => CloseTab(tab);
        header.Children.Add(close);
        tab.Header = header;
        page.CloseRequested += (_, _) => CloseTab(tab);
        WorkspaceTabs.Items.Add(tab);
        UpdateWorkspaceTabWidths();
        ActivateWorkspaceTab(tab);
    }

    private void ActivateWorkspaceTab(TabItem tab)
    {
        WorkspaceTabs.SelectedItem = tab;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!WorkspaceTabs.Items.Contains(tab)) return;
            WorkspaceTabs.SelectedItem = tab;
            tab.Focus();
            if (tab.Content is UIElement content) Keyboard.Focus(content);
        }));
    }

    private void CloseTab(TabItem tab)
    {
        if (WorkspaceTabs.Items.Contains(tab)) WorkspaceTabs.Items.Remove(tab);
        UpdateWorkspaceTabWidths();
        if (WorkspaceTabs.Items.Count > 0 && WorkspaceTabs.SelectedIndex < 0) WorkspaceTabs.SelectedIndex = 0;
    }

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || WorkspaceTabs.SelectedItem is not TabItem tab || WorkspaceTabs.SelectedIndex == 0) return;
        CloseTab(tab);
        e.Handled = true;
    }
}
