using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class FinancialOperationsWorkspacePage : WorkspacePage
{
    private readonly TabControl _spaces = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _operationsMetric = new();
    private readonly TextBlock _freeMetric = new();
    private readonly TextBlock _pendingMetric = new();
    private readonly TextBlock _checksMetric = new();
    private readonly DataGrid _recentGrid = new();
    private TabControl? _transactionTabs;
    private TabItem? _paymentTab;
    private TabItem? _receiptTab;
    private bool _loaded;
    private readonly LocalUserSession? _session = AccessControlContext.Current;

    public FinancialOperationsWorkspacePage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brush("#F4F6FA");
        Content = BuildLayout();
        Loaded += async (_, _) =>
        {
            WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
            WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
            if (_loaded) return;
            _loaded = true;
            await LoadDashboardAsync();
        };
        Unloaded += (_, _) =>
        {
            WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
            _loaded = false;
        };
    }

    private UIElement BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(28, 22, 28, 24) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new Grid { Margin = new Thickness(0, 0, 0, 18) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = "مرکز هوشمند مدیریت عملیات مالی", FontSize = 23, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") });
        titles.Children.Add(new TextBlock { Text = "مدیریت یکپارچه دریافت، پرداخت، تخصیص‌ها و چرخه چک", FontSize = 12, Foreground = Brush("#718096"), Margin = new Thickness(0, 6, 0, 0) });
        heading.Children.Add(titles);
        var dateCard = new Border { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9, 14, 9), VerticalAlignment = VerticalAlignment.Center };
        dateCard.Child = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "نمای عملیاتی", FontSize = 10, Foreground = Brush("#8290A3"), HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = "اطلاعات برنامه", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush("#26364D"), Margin = new Thickness(0, 3, 0, 0) }
            }
        };
        Grid.SetColumn(dateCard, 1);
        heading.Children.Add(dateCard);
        root.Children.Add(heading);

        _spaces.Margin = new Thickness(0, 0, 0, 16);
        _spaces.BorderThickness = new Thickness(0);
        _spaces.Background = Brushes.Transparent;
        _spaces.SelectionChanged += (_, _) => UpdateWorkspaceStatus();
        _spaces.Items.Add(CreateTab("نمای کلی", BuildOverview(), "overview"));
        _spaces.Items.Add(CreateTab("دریافت و پرداخت", BuildTransactionsWorkspace(), "transactions"));
        _spaces.Items.Add(CreateTab("مدیریت تخصیص", new AllocationReconciliationWorkspacePage(), "allocations"));
        _spaces.Items.Add(CreateTab("پیگیری و سوابق", BuildGlobalHistory(), "tracking"));
        _spaces.Items.Add(CreateTab("مدیریت چک‌ها", new CheckManagementPage(), "checks"));
        ApplySessionPermissions();
        Grid.SetRow(_spaces, 1);
        root.Children.Add(_spaces);

        var footer = new Border { Background = Brushes.White, BorderBrush = Brush("#E2E8F0"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), VerticalAlignment = VerticalAlignment.Bottom };
        footer.Child = _status;
        _status.Text = "نمای کلی مرکز مالی";
        _status.FontSize = 11;
        _status.Foreground = Brush("#718096");
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        return root;
    }

    private void ApplySessionPermissions()
    {
        if (_session is null) return;
        var canViewDashboard = _session.HasPermission(CompanyPermission.ViewDashboard);
        var canCreateOrEditTransactions = _session.HasPermission(CompanyPermission.CreatePayment) ||
            _session.HasPermission(CompanyPermission.CreateReceipt) ||
            (_session.HasPermission(CompanyPermission.ViewFinancialOperations) &&
             (_session.HasPermission(CompanyPermission.EditFinancialOperations) || _session.HasPermission(CompanyPermission.VoidFinancialOperations)));
        var canViewOperations = _session.HasPermission(CompanyPermission.ViewFinancialOperations);
        var canViewAllocations = _session.HasPermission(CompanyPermission.ViewAllocations) ||
                                 _session.HasPermission(CompanyPermission.ManageAllocations);
        foreach (var tab in _spaces.Items.OfType<TabItem>())
        {
            var allowed = tab.Tag?.ToString() switch
            {
                "overview" => canViewDashboard,
                "transactions" => canCreateOrEditTransactions || _session.HasPermission(CompanyPermission.ManageChecks) || canViewOperations,
                "allocations" => canViewAllocations,
                "tracking" => canViewOperations,
                "checks" => _session.HasPermission(CompanyPermission.ManageChecks),
                _ => false
            };
            tab.Visibility = allowed ? Visibility.Visible : Visibility.Collapsed;
        }

        var firstAllowed = _spaces.Items.OfType<TabItem>().FirstOrDefault(x => x.Visibility == Visibility.Visible);
        if (firstAllowed is not null) _spaces.SelectedItem = firstAllowed;
        else
        {
            _spaces.Visibility = Visibility.Collapsed;
            _status.Text = "برای هیچ‌یک از فضاهای کاری مرکز عملیات مالی مجوزی صادر نشده است.";
        }
    }

    private void Demand(string permission) => AccessControlContext.Demand(permission);

    private TabItem CreateTab(string title, UIElement content, string key)
    {
        var tab = new TabItem { Header = title, Content = content, Tag = key, Padding = new Thickness(18, 9, 18, 9), MinWidth = 120 };
        tab.Foreground = Brush("#41516A");
        return tab;
    }

    private UIElement BuildOverview()
    {
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var panel = new StackPanel { Margin = new Thickness(2, 8, 2, 18) };
        panel.Children.Add(new TextBlock { Text = "نمای کلی عملیات مالی", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = Brush("#1D2B42"), Margin = new Thickness(0, 0, 0, 5) });
        panel.Children.Add(new TextBlock { Text = "وضعیت لحظه‌ای عملیات ثبت‌شده، ظرفیت تخصیص و موارد نیازمند پیگیری", FontSize = 11, Foreground = Brush("#7B8798"), Margin = new Thickness(0, 0, 0, 15) });

        var metrics = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 18) };
        metrics.Children.Add(MetricCard("عملیات مالی ثبت‌شده", _operationsMetric, "تعداد عملیات", "#4775B8"));
        metrics.Children.Add(MetricCard("مبلغ آزاد برای تخصیص", _freeMetric, "پس از کسر تخصیص‌های ثبت‌شده", "#299477"));
        metrics.Children.Add(MetricCard("تخصیص‌های نیازمند پیگیری", _pendingMetric, "در انتظار واکنش و بدون پاسخ", "#D18B37"));
        metrics.Children.Add(MetricCard("چک‌های نزدیک سررسید", _checksMetric, "چک‌های وصول‌نشده تا ۷ روز آینده یا معوق", "#B66A61"));
        panel.Children.Add(metrics);

        var actionsGrid = new Grid { Margin = new Thickness(0, 0, 0, 18) };
        actionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        actionsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.95, GridUnitType.Star) });
        var attention = Card();
        var attentionPanel = new StackPanel();
        attentionPanel.Children.Add(SectionTitle("اقدام‌های موردنیاز"));
        attentionPanel.Children.Add(ActionRow("بررسی تخصیص‌های نیازمند پیگیری", "مشاهده وضعیت تخصیص‌ها و پاسخ‌های ثبت‌نشده", 2));
        attentionPanel.Children.Add(Separator());
        attentionPanel.Children.Add(ActionRow("پیگیری چک‌های نزدیک سررسید", "کنترل چک‌های معوق و سررسیدشونده", 4));
        attentionPanel.Children.Add(Separator());
        attentionPanel.Children.Add(ActionRow("تخصیص مانده آزاد عملیات", "مشاهده عملیات دارای ظرفیت تخصیص", 2));
        attention.Child = attentionPanel;
        actionsGrid.Children.Add(attention);

        var quick = Card();
        quick.Margin = new Thickness(12, 0, 0, 0);
        var quickPanel = new StackPanel();
        quickPanel.Children.Add(SectionTitle("دسترسی سریع"));
        if (_session is null || _session.HasPermission(CompanyPermission.CreateReceipt))
            quickPanel.Children.Add(QuickAction("ثبت دریافت", "ورود به فرم دریافت از مشتریان", 1, () => OpenTransactionForm(FinancialTransactionDirection.Receipt)));
        if (_session is null || _session.HasPermission(CompanyPermission.CreatePayment))
            quickPanel.Children.Add(QuickAction("ثبت پرداخت", "ورود به فرم پرداخت به تأمین‌کنندگان", 1, () => OpenTransactionForm(FinancialTransactionDirection.Payment)));
        if (_session is null || _session.HasPermission(CompanyPermission.ViewAllocations) || _session.HasPermission(CompanyPermission.ManageAllocations))
            quickPanel.Children.Add(QuickAction("مدیریت تخصیص", "تطبیق عملیات و صورتحساب‌ها", 2, () => OpenAllocationWorkspace()));
        if (_session is null || _session.HasPermission(CompanyPermission.ManageChecks))
            quickPanel.Children.Add(QuickAction("پیگیری چک‌ها", "مشاهده چرخه عمر چک", 4));
        quick.Child = quickPanel;
        Grid.SetColumn(quick, 1);
        actionsGrid.Children.Add(quick);
        panel.Children.Add(actionsGrid);

        var recentCard = Card();
        var recentPanel = new StackPanel();
        recentPanel.Children.Add(SectionTitle("آخرین عملیات مالی"));
        recentPanel.Children.Add(new TextBlock { Text = "آخرین عملیات ثبت‌شده در برنامه؛ بدون احتساب پرداخت‌های سامانه‌ای مستقل", FontSize = 10, Foreground = Brush("#8290A3"), Margin = new Thickness(0, -4, 0, 10) });
        _recentGrid.AutoGenerateColumns = false;
        _recentGrid.IsReadOnly = true;
        _recentGrid.CanUserAddRows = false;
        _recentGrid.HeadersVisibility = DataGridHeadersVisibility.Column;
        _recentGrid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
        _recentGrid.RowHeight = 36;
        _recentGrid.FontSize = 11;
        _recentGrid.MinHeight = 190;
        _recentGrid.MaxHeight = 270;
        _recentGrid.Background = Brushes.White;
        _recentGrid.Columns.Add(TextColumn("تاریخ", "Date", 105));
        _recentGrid.Columns.Add(TextColumn("شخص", "Person", 190));
        _recentGrid.Columns.Add(TextColumn("نوع", "Direction", 75));
        _recentGrid.Columns.Add(TextColumn("روش", "Method", 110));
        _recentGrid.Columns.Add(TextColumn("مبلغ (ریال)", "Amount", 145));
        _recentGrid.Columns.Add(TextColumn("آزاد برای تخصیص", "Free", 145));
        recentPanel.Children.Add(_recentGrid);
        recentCard.Child = recentPanel;
        panel.Children.Add(recentCard);
        scroll.Content = panel;
        return scroll;
    }

    private UIElement BuildTransactionsWorkspace()
    {
        var tabs = new TabControl
        {
            Margin = new Thickness(0, 4, 0, 0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        var canPayment = _session is null || _session.HasPermission(CompanyPermission.CreatePayment) ||
                         _session.HasPermission(CompanyPermission.ViewFinancialOperations) ||
                         _session.HasPermission(CompanyPermission.ManageChecks);
        var canReceipt = _session is null || _session.HasPermission(CompanyPermission.CreateReceipt) ||
                         _session.HasPermission(CompanyPermission.ViewFinancialOperations) ||
                         _session.HasPermission(CompanyPermission.ManageChecks);
        if (canPayment)
        {
            var payment = new FinancialTransactionsWindow(FinancialTransactionDirection.Payment, _session);
            payment.AllocationRequested += (_, _) => OpenAllocationWorkspace();
            payment.OverviewRequested += (_, _) => _spaces.SelectedIndex = 0;
            _paymentTab = new TabItem { Header = "پرداخت به تأمین‌کنندگان", Content = payment };
            tabs.Items.Add(_paymentTab);
        }
        if (canReceipt)
        {
            var receipt = new FinancialTransactionsWindow(FinancialTransactionDirection.Receipt, _session);
            receipt.AllocationRequested += (_, _) => OpenAllocationWorkspace();
            receipt.OverviewRequested += (_, _) => _spaces.SelectedIndex = 0;
            _receiptTab = new TabItem { Header = "دریافت از مشتریان", Content = receipt };
            tabs.Items.Add(_receiptTab);
        }
        _transactionTabs = tabs;
        return tabs;
    }

    private void OpenTransactionForm(FinancialTransactionDirection direction)
    {
        Demand(direction == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        var required = direction == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt;
        Demand(required);
        _spaces.SelectedIndex = 1;
        if (_transactionTabs is not null)
        {
            var tab = direction == FinancialTransactionDirection.Payment ? _paymentTab : _receiptTab;
            if (tab is not null) _transactionTabs.SelectedItem = tab;
        }
    }

    private void OpenAllocationWorkspace()
    {
        if (_session is not null && !_session.HasPermission(CompanyPermission.ManageAllocations) && !_session.HasPermission(CompanyPermission.ViewAllocations))
            throw new UnauthorizedAccessException("دسترسی به مدیریت تخصیص‌ها فعال نیست.");
        if (_spaces.Items.OfType<TabItem>().FirstOrDefault(x => Equals(x.Tag, "allocations")) is not { } tab)
            return;
        if (tab.Content is not AllocationReconciliationWorkspacePage)
            tab.Content = new AllocationReconciliationWorkspacePage();
        _spaces.SelectedItem = tab;
    }

    private Border MetricCard(string title, TextBlock value, string caption, string accent)
    {
        var card = Card();
        card.Margin = new Thickness(0, 0, 10, 0);
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, FontSize = 11, Foreground = Brush("#68778C") });
        value.Text = "در حال محاسبه…";
        value.FontSize = 21;
        value.FontWeight = FontWeights.Bold;
        value.Foreground = Brush("#1B2B43");
        value.Margin = new Thickness(0, 12, 0, 3);
        body.Children.Add(value);
        body.Children.Add(new TextBlock { Text = caption, FontSize = 9, Foreground = Brush("#8995A5"), TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new Border { Height = 3, Background = Brush(accent), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 13, 0, 0) });
        card.Child = body;
        return card;
    }

    private Border Card() => new() { Background = Brushes.White, BorderBrush = Brush("#E2E8F0"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 0) };
    private TextBlock SectionTitle(string text) => new() { Text = text, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Brush("#26364D"), Margin = new Thickness(0, 0, 0, 12) };
    private UIElement Separator() => new Border { Height = 1, Background = Brush("#EDF1F5"), Margin = new Thickness(0, 8, 0, 8) };

    private UIElement ActionRow(string title, string subtitle, int targetTab)
    {
        var button = new Button { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(2, 7, 2, 7), HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = System.Windows.Input.Cursors.Hand };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brush("#33445C") });
        stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 9, Foreground = Brush("#8A96A6"), Margin = new Thickness(0, 3, 0, 0) });
        grid.Children.Add(stack);
        var arrow = new TextBlock { Text = "‹", FontSize = 20, Foreground = Brush("#718096"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(arrow, 1);
        grid.Children.Add(arrow);
        button.Content = grid;
        button.Click += (_, _) =>
        {
            if (targetTab == 2) OpenAllocationWorkspace();
            else _spaces.SelectedIndex = targetTab;
        };
        return button;
    }

    private UIElement QuickAction(string title, string subtitle, int targetTab, Action? action = null)
    {
        var button = new Button { Background = Brush("#F7F9FC"), BorderBrush = Brush("#E6EBF2"), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = System.Windows.Input.Cursors.Hand };
        button.Content = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brush("#2F4058") },
                new TextBlock { Text = subtitle, FontSize = 9, Foreground = Brush("#8491A2"), Margin = new Thickness(0, 3, 0, 0) }
            }
        };
        button.Click += (_, _) =>
        {
            if (action is not null) action();
            else _spaces.SelectedIndex = targetTab;
        };
        return button;
    }

    private UIElement BuildGlobalHistory()
    {
        var root = new Grid { Margin = new Thickness(4, 8, 4, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 10), VerticalAlignment = VerticalAlignment.Center };

        ComboBox direction = FilterCombo("همه دریافت و پرداخت");
        direction.Items.Add(new ComboBoxItem { Content = "فقط پرداخت", Tag = "Payment" });
        direction.Items.Add(new ComboBoxItem { Content = "فقط دریافت", Tag = "Receipt" });
        ComboBox methodFilter = FilterCombo("همه روش‌ها");
        methodFilter.Items.Add(new ComboBoxItem { Content = "حواله / انتقال بانکی", Tag = "BankTransfer" });
        methodFilter.Items.Add(new ComboBoxItem { Content = "تهاتر", Tag = "Setoff" });
        methodFilter.Items.Add(new ComboBoxItem { Content = "چک", Tag = "Check" });
        methodFilter.Items.Add(new ComboBoxItem { Content = "اعتبار اسنادی", Tag = "LetterOfCredit" });
        ComboBox operationStatus = FilterCombo("همه وضعیت‌های عملیات");
        operationStatus.Items.Add(new ComboBoxItem { Content = "فعال", Tag = "Active" });
        operationStatus.Items.Add(new ComboBoxItem { Content = "باطل‌شده", Tag = "Voided" });
        operationStatus.Items.Add(new ComboBoxItem { Content = "چک در انتظار سررسید", Tag = "CheckPending" });
        operationStatus.Items.Add(new ComboBoxItem { Content = "چک وصول‌شده", Tag = "CheckCleared" });
        operationStatus.Items.Add(new ComboBoxItem { Content = "چک برگشتی", Tag = "CheckBounced" });
        operationStatus.Items.Add(new ComboBoxItem { Content = "چک باطل‌شده", Tag = "CheckCancelled" });
        ComboBox person = new() { MinWidth = 155, Height = 34, Margin = new Thickness(4), Padding = new Thickness(6) };
        ComboBox year = FilterCombo("همه سال‌ها");
        for (var fiscalYear = 1402; fiscalYear <= 1410; fiscalYear++)
            year.Items.Add(new ComboBoxItem { Content = fiscalYear.ToString(CultureInfo.InvariantCulture), Tag = fiscalYear.ToString(CultureInfo.InvariantCulture) });
        ComboBox quarter = FilterCombo("همه فصل‌ها");
        quarter.Items.Add(new ComboBoxItem { Content = "بهار", Tag = "1" });
        quarter.Items.Add(new ComboBoxItem { Content = "تابستان", Tag = "2" });
        quarter.Items.Add(new ComboBoxItem { Content = "پاییز", Tag = "3" });
        quarter.Items.Add(new ComboBoxItem { Content = "زمستان", Tag = "4" });
        ComboBox allocationStatus = FilterCombo("همه وضعیت‌های تخصیص");
        allocationStatus.Items.Add(new ComboBoxItem { Content = "تأییدشده", Tag = "Confirmed" });
        allocationStatus.Items.Add(new ComboBoxItem { Content = "در انتظار واکنش", Tag = "Pending" });
        allocationStatus.Items.Add(new ComboBoxItem { Content = "بدون پاسخ", Tag = "NoResponse" });
        allocationStatus.Items.Add(new ComboBoxItem { Content = "ردشده", Tag = "Rejected" });
        allocationStatus.Items.Add(new ComboBoxItem { Content = "بدون تخصیص فعال", Tag = "Unallocated" });
        var search = new TextBox { Width = 205, Height = 34, Margin = new Thickness(4), Padding = new Thickness(7), ToolTip = "جست‌وجو بر اساس شخص، شماره مالیاتی، شناسه عملیات یا مبلغ" };
        var fromDate = new TextBox { Width = 112, Height = 34, Margin = new Thickness(4), Padding = new Thickness(7), ToolTip = "از تاریخ شمسی" };
        var toDate = new TextBox { Width = 112, Height = 34, Margin = new Thickness(4), Padding = new Thickness(7), ToolTip = "تا تاریخ شمسی" };
        var apply = new Button { Content = "اعمال فیلتر", Padding = new Thickness(16, 7, 16, 7), Margin = new Thickness(4), Background = Brush("#17243A"), Foreground = Brushes.White, BorderThickness = new Thickness(0) };
        filters.Children.Add(direction); filters.Children.Add(methodFilter); filters.Children.Add(operationStatus); filters.Children.Add(person);
        filters.Children.Add(year); filters.Children.Add(quarter); filters.Children.Add(allocationStatus);
        filters.Children.Add(search); filters.Children.Add(fromDate); filters.Children.Add(toDate); filters.Children.Add(apply);
        Grid.SetRow(filters, 0); root.Children.Add(filters);

        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            FlowDirection = FlowDirection.RightToLeft, RowHeight = 32, FontSize = 11,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        grid.Columns.Add(TextColumn("تاریخ", "Date", 105));
        grid.Columns.Add(TextColumn("سال / فصل", "Period", 100));
        grid.Columns.Add(TextColumn("نوع", "Direction", 75));
        grid.Columns.Add(TextColumn("شخص", "Person", 170));
        grid.Columns.Add(TextColumn("شماره مالیاتی", "InvoiceNumbers", 190));
        grid.Columns.Add(TextColumn("روش", "Method", 125));
        grid.Columns.Add(TextColumn("مبلغ (ریال)", "Amount", 135));
        grid.Columns.Add(TextColumn("تخصیص فعال (ریال)", "Allocated", 145));
        grid.Columns.Add(TextColumn("وضعیت تخصیص", "AllocationStatus", 145));
        grid.Columns.Add(TextColumn("وضعیت عملیات", "Status", 105));
        Grid.SetRow(grid, 1); root.Children.Add(grid);

        async Task LoadRows()
        {
            if (_session is not null && !_session.HasPermission(CompanyPermission.ViewFinancialOperations))
                return;
            if (!string.IsNullOrWhiteSpace(fromDate.Text) && !TryParseHistoryDate(fromDate.Text, out _))
            {
                MessageBox.Show(Window.GetWindow(this), "تاریخ شروع را به شکل شمسی معتبر وارد کنید.", "فیلتر تاریخ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!string.IsNullOrWhiteSpace(toDate.Text) && !TryParseHistoryDate(toDate.Text, out _))
            {
                MessageBox.Show(Window.GetWindow(this), "تاریخ پایان را به شکل شمسی معتبر وارد کنید.", "فیلتر تاریخ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var canViewAllocations = _session is null || _session.HasPermission(CompanyPermission.ViewAllocations) || _session.HasPermission(CompanyPermission.ManageAllocations);
            var canViewChecks = _session is null || _session.HasPermission(CompanyPermission.ManageChecks);
            foreach (ComboBoxItem item in operationStatus.Items)
            {
                var tag = item.Tag?.ToString();
                if (tag is not null && tag.StartsWith("Check", StringComparison.Ordinal))
                    item.IsEnabled = canViewChecks;
            }
            IQueryable<FinancialTransaction> query = db.FinancialTransactions.AsNoTracking().Include(x => x.Person);
            if (canViewAllocations) query = query.Include(x => x.Allocations).ThenInclude(a => a.Invoice);
            var all = await query.ToListAsync();
            var voidedIds = (await db.FinancialTransactionEvents.AsNoTracking()
                .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                    e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
                .Select(e => e.FinancialTransactionId!.Value).ToListAsync()).ToHashSet();
            var reversedCheckIds = (await db.FinancialTransactionEvents.AsNoTracking()
                .Where(e => e.EventType == FinancialEventType.Reversed && e.CheckInstrumentId.HasValue && e.FinancialTransactionId.HasValue)
                .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync()).ToHashSet();
            var checkStatuses = canViewChecks ? await db.CheckInstruments.AsNoTracking()
                .Where(c => c.FinancialTransactionId.HasValue)
                .Select(c => new { TransactionId = c.FinancialTransactionId!.Value, c.Status })
                .ToDictionaryAsync(c => c.TransactionId, c => c.Status)
                : new Dictionary<Guid, CheckStatus>();

            var directionTag = (direction.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            var methodTag = (methodFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            var operationStatusTag = (operationStatus.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            var yearTag = (year.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            var quarterTag = (quarter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            var allocationStatusTag = (allocationStatus.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            var personId = person.SelectedValue is Guid id && id != Guid.Empty ? id : (Guid?)null;
            var searchText = search.Text.Trim();
            DateOnly? from = TryParseHistoryDate(fromDate.Text, out var fromValue) ? fromValue : null;
            DateOnly? to = TryParseHistoryDate(toDate.Text, out var toValue) ? toValue : null;
            if (from.HasValue && to.HasValue && from.Value > to.Value)
            {
                MessageBox.Show(Window.GetWindow(this), "تاریخ شروع نمی‌تواند بعد از تاریخ پایان باشد.", "فیلتر تاریخ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var filtered = all.Where(x =>
            {
                if (directionTag != "All" &&
                    !((directionTag == "Payment" && x.Direction == FinancialTransactionDirection.Payment) ||
                      (directionTag == "Receipt" && x.Direction == FinancialTransactionDirection.Receipt))) return false;
                if (methodTag != "All" && x.Method.ToString() != methodTag) return false;
                var operationStatusCode = voidedIds.Contains(x.Id) ? "Voided" :
                    reversedCheckIds.Contains(x.Id) ? "CheckBounced" :
                    checkStatuses.TryGetValue(x.Id, out var operationCheckStatus) ? operationCheckStatus switch
                    {
                        CheckStatus.Pending => "CheckPending",
                        CheckStatus.Cleared => "CheckCleared",
                        CheckStatus.Bounced => "CheckBounced",
                        CheckStatus.Cancelled => "CheckCancelled",
                        _ => "Active"
                    } : "Active";
                if (operationStatusTag != "All" && operationStatusTag != operationStatusCode) return false;
                if (personId.HasValue && x.PersonId != personId.Value) return false;
                if (from.HasValue && x.TransactionDate < from.Value) return false;
                if (to.HasValue && x.TransactionDate > to.Value) return false;
                var (fiscalYear, fiscalQuarter) = JalaliFiscalCalendar.GetPeriod(x.TransactionDate);
                if (yearTag != "All" && fiscalYear.ToString(CultureInfo.InvariantCulture) != yearTag) return false;
                if (quarterTag != "All" && fiscalQuarter.ToString(CultureInfo.InvariantCulture) != quarterTag) return false;

                if (canViewAllocations)
                {
                    var allocations = x.Allocations.Where(a => !a.IsFinanciallyReversed).ToList();
                    if (allocationStatusTag == "Unallocated" &&
                        allocations.Any(a => a.SystemStatus != AllocationSystemStatus.Rejected)) return false;
                    if (allocationStatusTag != "All" && allocationStatusTag != "Unallocated" &&
                        !allocations.Any(a => a.SystemStatus.ToString() == allocationStatusTag)) return false;
                }
                else if (allocationStatusTag != "All") return false;

                if (searchText.Length > 0)
                {
                    var matches = x.Id.ToString("N").Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
                        x.Person.DisplayName.Contains(searchText, StringComparison.CurrentCultureIgnoreCase) ||
                        x.AmountRial.ToString(CultureInfo.InvariantCulture).Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
                        x.AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")).Contains(searchText, StringComparison.OrdinalIgnoreCase);
                    if (!matches && canViewAllocations)
                        matches = x.Allocations.Any(a => a.Invoice.TaxInvoiceNumber.Contains(searchText, StringComparison.OrdinalIgnoreCase));
                    if (!matches) return false;
                }
                return true;
            }).OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.CreatedAtUtc).ToList();

            var rows = filtered.Select(x =>
            {
                var allocations = canViewAllocations ? x.Allocations.Where(a => !a.IsFinanciallyReversed).ToList() : [];
                var activeAllocations = allocations.Where(a => a.SystemStatus != AllocationSystemStatus.Rejected).ToList();
                var allocationStatusLabel = !canViewAllocations ? "—" :
                    allocations.Count == 0 ? "بدون تخصیص" :
                    string.Join("، ", allocations.Select(a => a.SystemStatus switch
                    {
                        AllocationSystemStatus.Confirmed => "تأییدشده",
                        AllocationSystemStatus.Pending => "در انتظار واکنش",
                        AllocationSystemStatus.NoResponse => "بدون پاسخ",
                        AllocationSystemStatus.Rejected => "ردشده",
                        _ => "نامشخص"
                    }).Distinct());
                return new
                {
                    Date = FormatDate(x.TransactionDate),
                    Period = $"{JalaliFiscalCalendar.GetPeriod(x.TransactionDate).Year} / فصل {JalaliFiscalCalendar.GetPeriod(x.TransactionDate).Quarter}",
                    Direction = x.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                    Person = x.Person.DisplayName,
                    InvoiceNumbers = canViewAllocations
                        ? string.Join("، ", x.Allocations.Select(a => a.Invoice.TaxInvoiceNumber).Distinct())
                        : "—",
                    Method = MethodLabel(x.Method),
                    Amount = FormatRial(x.AmountRial),
                    Allocated = canViewAllocations ? FormatRial(activeAllocations.Sum(a => a.AmountRial)) : "—",
                    AllocationStatus = allocationStatusLabel,
                    Status = voidedIds.Contains(x.Id) ? "باطل‌شده" :
                        checkStatuses.TryGetValue(x.Id, out var checkStatus) ? checkStatus switch
                        {
                            CheckStatus.Pending => "در انتظار سررسید",
                            CheckStatus.Cleared => "وصول‌شده",
                            CheckStatus.Bounced => "برگشتی",
                            CheckStatus.Cancelled => "باطل‌شده",
                            _ => "ثبت‌شده"
                        } : "ثبت‌شده"
                };
            }).ToList();
            grid.ItemsSource = rows;
        }

        direction.SelectedIndex = 0; methodFilter.SelectedIndex = 0; operationStatus.SelectedIndex = 0; person.SelectedIndex = 0;
        year.SelectedIndex = 0; quarter.SelectedIndex = 0; allocationStatus.SelectedIndex = 0;
        apply.Click += async (_, _) => await LoadRows();
        root.Loaded += async (_, _) =>
        {
            if (_session is not null && !_session.HasPermission(CompanyPermission.ViewFinancialOperations))
                return;
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var people = await db.Persons.AsNoTracking().OrderBy(x => x.DisplayName)
                .Select(x => new { x.Id, x.DisplayName }).ToListAsync();
            person.ItemsSource = new[] { new { Id = Guid.Empty, DisplayName = "همه اشخاص" } }.Concat(people).ToList();
            person.DisplayMemberPath = "DisplayName"; person.SelectedValuePath = "Id"; person.SelectedIndex = 0;
            allocationStatus.IsEnabled = _session is null || _session.HasPermission(CompanyPermission.ViewAllocations) ||
                                         _session.HasPermission(CompanyPermission.ManageAllocations);
            await LoadRows();
        };
        var historyTabs = new TabControl { Margin = new Thickness(0, 4, 0, 4), Background = Brushes.Transparent };
        if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
            historyTabs.Items.Add(new TabItem { Header = "عملیات و تخصیص‌ها", Content = root });
        if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations) ||
            _session.HasPermission(CompanyPermission.ViewAllocations) || _session.HasPermission(CompanyPermission.ManageAllocations) ||
            _session.HasPermission(CompanyPermission.ManageChecks))
            historyTabs.Items.Add(new TabItem { Header = "رویدادهای حسابرسی", Content = new FinancialAuditEventsPage() });
        return historyTabs;
    }

    private static ComboBox FilterCombo(string first)
    {
        var combo = new ComboBox { MinWidth = 145, Height = 34, Margin = new Thickness(4), Padding = new Thickness(6) };
        combo.Items.Add(new ComboBoxItem { Content = first, Tag = "All" });
        combo.SelectedIndex = 0;
        return combo;
    }

    private static bool TryParseHistoryDate(string? value, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9");
        var parts = normalized.Split('/', '-', '.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var y) || !int.TryParse(parts[1], out var m) || !int.TryParse(parts[2], out var d)) return false;
        try { date = DateOnly.FromDateTime(new PersianCalendar().ToDateTime(y, m, d, 0, 0, 0, 0)); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (IsLoaded) await LoadDashboardAsync();
    }

    private async Task LoadDashboardAsync()
    {
        try
        {
            if (_session is not null && !_session.HasPermission(CompanyPermission.ViewDashboard))
            {
                _operationsMetric.Text = _freeMetric.Text = _pendingMetric.Text = _checksMetric.Text = "—";
                _status.Text = "مجوز مشاهده داشبورد مرکز عملیات مالی برای این کاربر صادر نشده است.";
                return;
            }
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transactions = await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.Allocations)
                .Where(x => !db.CheckInstruments.Any(c =>
                    c.FinancialTransactionId == x.Id &&
                    (c.Status == CheckStatus.Bounced || c.Status == CheckStatus.Cancelled)) &&
                    !db.FinancialTransactionEvents.Any(e => e.FinancialTransactionId == x.Id &&
                        e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                        e.Notes.StartsWith("ابطال عملیات مالی")))
                .ToListAsync();

            var freeAmounts = transactions.ToDictionary(x => x.Id, x =>
                FinancialAllocationCapacity.CalculateFreeAmount(x.AmountRial, x.Allocations.Select(a =>
                    new AllocationCapacityEntry(a.AmountRial, a.SystemStatus, a.IsFinanciallyReversed))));
            var freeAmount = freeAmounts.Values.Sum();
            _operationsMetric.Text = transactions.Count.ToString("N0", PersianCulture());
            _freeMetric.Text = FormatRial(freeAmount);
            var recent = transactions.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.CreatedAtUtc).Take(8).ToList();
            _recentGrid.ItemsSource = recent.Select(x => new RecentOperationRow(
                FormatDate(x.TransactionDate), x.Person.DisplayName,
                x.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                MethodLabel(x.Method), FormatRial(x.AmountRial), FormatRial(freeAmounts[x.Id]))).ToList();

            var pending = await db.PaymentAllocations.AsNoTracking()
                .Where(x => !x.IsFinanciallyReversed &&
                    (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse))
                .Select(x => new { x.AmountRial }).ToListAsync();
            _pendingMetric.Text = $"{pending.Count.ToString("N0", PersianCulture())} مورد";

            var today = DateOnly.FromDateTime(DateTime.Today);
            var checkCount = await db.CheckInstruments.AsNoTracking()
                .CountAsync(x => x.Status == CheckStatus.Pending && x.DueDate <= today.AddDays(7));
            _checksMetric.Text = checkCount.ToString("N0", PersianCulture());

            _status.Text = $"مبلغ تخصیص‌های نیازمند پیگیری: {FormatRial(pending.Sum(x => x.AmountRial))} · آخرین به‌روزرسانی: {DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)}";
        }
        catch (Exception ex)
        {
            _operationsMetric.Text = _freeMetric.Text = _pendingMetric.Text = _checksMetric.Text = "—";
            _status.Text = "بارگذاری داشبورد ناموفق بود: " + ex.Message;
        }
    }

    private void UpdateWorkspaceStatus()
    {
        if (_spaces.SelectedItem is not TabItem tab) return;
        if (tab.Tag?.ToString() == "allocations" && tab.Content is not AllocationReconciliationWorkspacePage)
            tab.Content = new AllocationReconciliationWorkspacePage();
        _status.Text = tab.Tag?.ToString() switch
        {
            "overview" => "نمای کلی مرکز مالی · شاخص‌ها از داده‌های ثبت‌شده در برنامه محاسبه می‌شوند.",
            "transactions" => "ثبت دریافت و پرداخت · عملیات عادی و اطلاعات چک در فرم‌های مستقل ثبت می‌شوند.",
            "allocations" => "مدیریت تخصیص · تخصیص‌ها، وضعیت واکنش و اثر آن‌ها بر مانده صورتحساب‌ها.",
            "tracking" => "پیگیری و سوابق · فهرست جامع عملیات دریافت و پرداخت با فیلترهای کاربردی.",
            "checks" => "مدیریت چک‌ها · فهرست یکپارچه، فیلتر وضعیت، وصول، برگشت و تاریخچه حسابرسی.",
            _ => $"فضای کاری «{tab.Header}»"
        };
        if (tab.Tag?.ToString() == "overview" && _loaded)
            _ = LoadDashboardAsync();
    }

    private static DataGridTextColumn TextColumn(string header, string binding, double width) =>
        new() { Header = header, Binding = new System.Windows.Data.Binding(binding), Width = new DataGridLength(width), IsReadOnly = true };

    private static string MethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.Check => "چک",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.BankTransfer => "حواله بانکی",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => "نامشخص"
    };

    private static string FormatRial(long value) => $"{value.ToString("N0", PersianCulture())} ریال";
    private static string FormatDate(DateOnly date) => PersianDateFormatter.Format(date);
    private static CultureInfo PersianCulture() => CultureInfo.GetCultureInfo("fa-IR");
    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));
    private sealed record RecentOperationRow(string Date, string Person, string Direction, string Method, string Amount, string Free);
}
