using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _dateTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private LocalUserSession? _session;

    public bool RequestCompanySwitch { get; private set; }

    public MainWindow() : this(AccessControlContext.Current) { }

    public MainWindow(LocalUserSession? session)
    {
        _session = session;
        InitializeComponent();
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
        Closed += (_, _) => _dateTimer.Stop();
        Loaded += async (_, _) => await LoadDashboardAsync();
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
            ConfirmedAllocationsText.Text = "—";
            PendingAllocationAmountText.Text = "دسترسی داشبورد مجاز نیست";
            ConfirmedAllocationAmountText.Text = "دسترسی داشبورد مجاز نیست";
            PersonsCountText.Text = "—";
            PaymentsSummaryText.Text = "—";
            ReceiptsSummaryText.Text = "—";
            return;
        }

        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);

            var openPurchaseInvoices = db.Invoices.Where(x =>
                x.Direction == InvoiceDirection.Purchase &&
                x.IsEligibleForDefinitiveBalance && !x.IsRejected && !x.IsVoided &&
                !x.IsAwaitingResponse && x.InternalBalanceRial > 0);
            var openSalesInvoices = db.Invoices.Where(x =>
                x.Direction == InvoiceDirection.Sales &&
                x.IsEligibleForDefinitiveBalance && !x.IsRejected && !x.IsVoided &&
                !x.IsAwaitingResponse && x.InternalBalanceRial > 0);

            var purchaseBalance = await openPurchaseInvoices.SumAsync(x => (long?)x.InternalBalanceRial) ?? 0;
            var salesBalance = await openSalesInvoices.SumAsync(x => (long?)x.InternalBalanceRial) ?? 0;
            var purchaseCount = await openPurchaseInvoices.CountAsync();
            var salesCount = await openSalesInvoices.CountAsync();

            var pendingAllocations = db.PaymentAllocations.Where(x =>
                !x.IsFinanciallyReversed &&
                (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse));
            var confirmedAllocations = db.PaymentAllocations.Where(x =>
                !x.IsFinanciallyReversed && x.SystemStatus == AllocationSystemStatus.Confirmed);

            var pendingCount = await pendingAllocations.CountAsync();
            var pendingAmount = await pendingAllocations.SumAsync(x => (long?)x.AmountRial) ?? 0;
            var confirmedCount = await confirmedAllocations.CountAsync();
            var confirmedAmount = await confirmedAllocations.SumAsync(x => (long?)x.AmountRial) ?? 0;

            var voidedTransactionIds = await db.FinancialTransactionEvents.AsNoTracking()
                .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                    e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
                .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync();
            var reversedCheckTransactionIds = await db.CheckInstruments.AsNoTracking()
                .Where(c => c.FinancialTransactionId.HasValue &&
                    (c.Status == CheckStatus.Bounced || c.Status == CheckStatus.Cancelled))
                .Select(c => c.FinancialTransactionId!.Value).ToListAsync();
            var operationalTransactions = db.FinancialTransactions.Where(x =>
                !voidedTransactionIds.Contains(x.Id) && !reversedCheckTransactionIds.Contains(x.Id));

            var personCount = await db.Persons.CountAsync();
            var paymentCount = await operationalTransactions
                .CountAsync(x => x.Direction == FinancialTransactionDirection.Payment);
            var paymentAmount = await operationalTransactions
                .Where(x => x.Direction == FinancialTransactionDirection.Payment)
                .SumAsync(x => (long?)x.AmountRial) ?? 0;
            var receiptCount = await operationalTransactions
                .CountAsync(x => x.Direction == FinancialTransactionDirection.Receipt);
            var receiptAmount = await operationalTransactions
                .Where(x => x.Direction == FinancialTransactionDirection.Receipt)
                .SumAsync(x => (long?)x.AmountRial) ?? 0;

            PurchaseBalanceText.Text = FormatRial(purchaseBalance);
            PurchaseInvoiceCountText.Text = $"صورتحساب باز: {purchaseCount:N0}";
            SalesBalanceText.Text = FormatRial(salesBalance);
            SalesInvoiceCountText.Text = $"صورتحساب باز: {salesCount:N0}";
            PendingAllocationsText.Text = pendingCount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
            PendingAllocationAmountText.Text = $"مبلغ: {FormatRial(pendingAmount)}";
            ConfirmedAllocationsText.Text = confirmedCount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
            ConfirmedAllocationAmountText.Text = $"مبلغ: {FormatRial(confirmedAmount)}";
            PersonsCountText.Text = personCount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
            PaymentsSummaryText.Text = $"{paymentCount:N0} مورد | {FormatRial(paymentAmount)}";
            ReceiptsSummaryText.Text = $"{receiptCount:N0} مورد | {FormatRial(receiptAmount)}";
        }
        catch
        {
            PurchaseBalanceText.Text = "خطا در خواندن";
            SalesBalanceText.Text = "خطا در خواندن";
            PendingAllocationsText.Text = "—";
            ConfirmedAllocationsText.Text = "—";
            PendingAllocationAmountText.Text = "اطلاعات در دسترس نیست";
            ConfirmedAllocationAmountText.Text = "اطلاعات در دسترس نیست";
            PersonsCountText.Text = "—";
            PaymentsSummaryText.Text = "—";
            ReceiptsSummaryText.Text = "—";
        }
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
        var page = new DataBrowserWindow(DataBrowserMode.PurchaseInvoices);
        page.InvoiceOpenRequested += OpenInvoiceWorkspace;
        OpenTab("صورتحساب‌های خرید", "purchase-invoices", page);
    }
    private void SalesInvoices_Click(object sender, RoutedEventArgs e)
    {
        Demand(CompanyPermission.ViewInvoices);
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
