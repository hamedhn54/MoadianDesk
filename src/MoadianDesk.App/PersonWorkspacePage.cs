using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

/// <summary>
/// Role-specific view over a shared person identity. All financial queries are scoped
/// to the selected role; the underlying Person remains shared across customer/supplier roles.
/// </summary>
public sealed class PersonWorkspacePage : WorkspacePage
{
    private readonly Guid _personId;
    private readonly PersonRoleType _role;
    private readonly ObservableCollection<InvoiceRow> _invoices = [];
    private readonly ObservableCollection<TransactionRow> _transactions = [];
    private readonly ObservableCollection<AllocationRow> _allocations = [];
    private readonly ObservableCollection<HistoryRow> _history = [];
    private readonly TextBlock _name = new();
    private readonly TextBlock _identity = new();
    private readonly TextBlock _roleBadge = new();
    private readonly TextBlock _status = new();
    private Border _identityDetails = new();
    private readonly Border _internalDetails = new();
    private readonly Border _systemDetails = new();
    private readonly TextBlock _internalAmount = new();
    private readonly TextBlock _systemAmount = new();
    private readonly TextBlock _pendingAmount = new();
    private readonly TextBlock _totalAmount = new();
    private readonly DataGrid _invoiceGrid = CreateGrid();
    private readonly DataGrid _transactionGrid = CreateGrid();
    private readonly DataGrid _allocationGrid = CreateGrid();
    private readonly DataGrid _historyGrid = CreateGrid();
    private Person? _person;
    private List<Invoice> _personInvoices = [];
    private List<FinancialTransaction> _personTransactions = [];
    private List<PaymentAllocation> _personAllocations = [];
    private string _invoiceSearch = string.Empty;
    private bool _loadStarted;

    public event Action<Guid, string>? InvoiceOpenRequested;
    public event Action<string>? PersonNameLoaded;

    public PersonWorkspacePage(Guid personId, PersonRoleType role)
    {
        _personId = personId;
        _role = role;
        FlowDirection = FlowDirection.RightToLeft;
        Background = (Brush)Application.Current.FindResource("Brush.Canvas");
        BuildLayout();
        Loaded += async (_, _) =>
        {
            WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
            WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
            await LoadAsync();
        };
        Unloaded += (_, _) => WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
    }

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        _loadStarted = false;
        _invoices.Clear();
        _transactions.Clear();
        _allocations.Clear();
        _history.Clear();
        await LoadAsync();
    }

    private string RoleTitle => _role == PersonRoleType.Customer ? "مشتری" : "تأمین‌کننده";
    private InvoiceDirection Direction => _role == PersonRoleType.Customer ? InvoiceDirection.Sales : InvoiceDirection.Purchase;
    private FinancialTransactionDirection TransactionDirection => _role == PersonRoleType.Customer
        ? FinancialTransactionDirection.Receipt : FinancialTransactionDirection.Payment;
    private string BalanceTitle => _role == PersonRoleType.Customer ? "دریافتنی" : "پرداختنی";

    private void BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(20, 14, 20, 12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = Card();
        header.Padding = new Thickness(16, 12, 16, 12);
        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        headerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var identityStack = new StackPanel();
        _name.FontSize = 21; _name.FontWeight = FontWeights.Bold; _name.Foreground = BrushResource("Brush.Text");
        _name.Cursor = Cursors.Hand;
        _name.ToolTip = "برای کپی نام شخص کلیک کنید";
        _name.MouseLeftButtonUp += (_, e) => { CopyFeedbackService.Copy(_person?.DisplayName ?? _name.Text, "نام شرکت کپی شد"); e.Handled = true; };
        _identity.FontSize = 11; _identity.Foreground = BrushResource("Brush.Muted"); _identity.Margin = new Thickness(0, 5, 0, 0);
        identityStack.Children.Add(_name); identityStack.Children.Add(_identity);
        headerGrid.Children.Add(identityStack);
        var rolePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        _roleBadge.Text = RoleTitle;
        _roleBadge.FontWeight = FontWeights.SemiBold; _roleBadge.Foreground = Brushes.White;
        _roleBadge.Background = _role == PersonRoleType.Customer ? BrushResource("Brush.Blue") : BrushResource("Brush.Green");
        _roleBadge.Padding = new Thickness(13, 7, 13, 7);
        var detailsButton = new Button { Content = "جزئیات بیشتر  ﹀", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
        detailsButton.Click += (_, _) => _identityDetails.Visibility =
            _identityDetails.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        rolePanel.Children.Add(_roleBadge); rolePanel.Children.Add(detailsButton);
        Grid.SetColumn(rolePanel, 1); headerGrid.Children.Add(rolePanel);

        _identityDetails = new Border
        {
            Visibility = Visibility.Collapsed, Background = BrushResource("Brush.Canvas"),
            BorderBrush = BrushResource("Brush.Border"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 12, 0, 0)
        };
        Grid.SetRow(_identityDetails, 1); Grid.SetColumnSpan(_identityDetails, 2);
        headerGrid.Children.Add(_identityDetails);
        header.Child = headerGrid;
        root.Children.Add(header);

        var session = AccessControlContext.Current;
        var canViewInvoices = session is null || session.HasPermission(CompanyPermission.ViewInvoices);
        var canViewOperations = session is null || session.HasPermission(CompanyPermission.ViewFinancialOperations);
        var canViewAllocations = session is null || session.HasPermission(CompanyPermission.ViewAllocations) || session.HasPermission(CompanyPermission.ManageAllocations);
        var canViewChecks = session is null || session.HasPermission(CompanyPermission.ManageChecks);

        var balanceGrid = new Grid { Margin = new Thickness(0, 10, 0, 12), Visibility = canViewInvoices ? Visibility.Visible : Visibility.Collapsed };
        for (var i = 0; i < 3; i++) balanceGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var confirmedCard = BalanceCard("جمع مانده صورتحساب‌های تأییدشده", _systemAmount, _systemDetails, "#EEF2F8");
        var pendingCard = BalanceCard("جمع مانده صورتحساب‌های در انتظار واکنش", _pendingAmount, _internalDetails, "#FFF6E8");
        var totalCard = BalanceCard("جمع کل صورتحساب‌ها", _totalAmount, new Border(), "#EAF4F0");
        Grid.SetColumn(pendingCard, 1);
        Grid.SetColumn(totalCard, 2);
        balanceGrid.Children.Add(confirmedCard);
        balanceGrid.Children.Add(pendingCard);
        balanceGrid.Children.Add(totalCard);
        Grid.SetRow(balanceGrid, 1); root.Children.Add(balanceGrid);

        var tabs = new TabControl { Background = BrushResource("Brush.Canvas"), BorderThickness = new Thickness(0) };
        var overviewTab = CreateOverviewTab();
        var invoicesTab = CreateInvoicesTab();
        var transactionsTab = CreateTransactionsTab();
        var historyTab = CreateHistoryTab();
        overviewTab.Visibility = canViewInvoices || canViewOperations || canViewAllocations ? Visibility.Visible : Visibility.Collapsed;
        invoicesTab.Visibility = canViewInvoices || canViewAllocations ? Visibility.Visible : Visibility.Collapsed;
        transactionsTab.Visibility = canViewOperations ? Visibility.Visible : Visibility.Collapsed;
        historyTab.Visibility = canViewInvoices || canViewOperations || canViewAllocations || canViewChecks
            ? Visibility.Visible : Visibility.Collapsed;
        tabs.Items.Add(overviewTab);
        tabs.Items.Add(invoicesTab);
        tabs.Items.Add(transactionsTab);
        tabs.Items.Add(historyTab);
        if (!canViewInvoices && !canViewOperations && !canViewAllocations && !canViewChecks)
            tabs.Visibility = Visibility.Collapsed;
        Grid.SetRow(tabs, 2); root.Children.Add(tabs);

        _status.Text = "اطلاعات پرونده از پایگاه داده محلی خوانده می‌شود.";
        _status.Foreground = BrushResource("Brush.Muted"); _status.FontSize = 10;
        _status.Margin = new Thickness(3, 7, 3, 0);
        Grid.SetRow(_status, 3); root.Children.Add(_status);
        Content = root;
    }

    private Border BalanceCard(string title, TextBlock amount, Border details, string background)
    {
        var panel = new StackPanel();
        var label = new TextBlock { Text = title, FontSize = 11, Foreground = BrushResource("Brush.Muted") };
        amount.Text = "در حال محاسبه...";
        amount.FontSize = 22; amount.FontWeight = FontWeights.Bold; amount.Margin = new Thickness(0, 8, 0, 3);
        amount.Foreground = BrushResource("Brush.Text");
        var button = new Button { Content = "مشاهده جزئیات  ﹀", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 4, 0, 2), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = BrushResource("Brush.Blue"), FontSize = 10 };
        button.Click += (_, _) => details.Visibility = details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        panel.Children.Add(label); panel.Children.Add(amount); panel.Children.Add(button);
        details.Visibility = Visibility.Collapsed;
        details.Margin = new Thickness(0, 9, 0, 0);
        panel.Children.Add(details);
        var cardColor = background == "#EAF4F0" ? Color.FromRgb(234, 244, 240) : Color.FromRgb(238, 242, 248);
        return new Border { Background = new SolidColorBrush(cardColor), BorderBrush = BrushResource("Brush.Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(11), Padding = new Thickness(15, 11, 15, 10), Margin = new Thickness(0, 0, 6, 0), Child = panel };
    }

    private TabItem CreateOverviewTab()
    {
        var panel = new StackPanel { Margin = new Thickness(4, 12, 4, 10) };
        var metrics = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var title in new[] { "تعداد صورتحساب‌ها", "مجموع مبلغ صورتحساب‌ها", "جمع تخصیص تأییدشده", "جمع تخصیص در انتظار واکنش", "مانده عملیات مالی تخصیص‌نیافته", "موارد نیازمند پیگیری" })
        {
            var value = new TextBlock { Text = "—", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = BrushResource("Brush.Text"), Margin = new Thickness(0, 8, 0, 0) };
            var box = Card(); box.Padding = new Thickness(13); box.Margin = new Thickness(0, 0, 7, 7);
            var stack = new StackPanel(); stack.Children.Add(new TextBlock { Text = title, FontSize = 10, Foreground = BrushResource("Brush.Muted") }); stack.Children.Add(value);
            box.Child = stack; metrics.Children.Add(box); _overviewMetricTexts.Add(value);
        }
        panel.Children.Add(metrics);
        panel.Children.Add(SectionLabel("موارد نیازمند پیگیری"));
        var followUpCard = Card(); followUpCard.Padding = new Thickness(14);
        var followUpStack = new StackPanel();
        _followUpText.TextWrapping = TextWrapping.Wrap;
        _followUpText.Foreground = BrushResource("Brush.Text");
        followUpStack.Children.Add(_followUpText);
        var quickActions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var allocate = new Button { Content = "تخصیص به صورتحساب انتخاب‌شده" };
        allocate.Click += async (_, _) => await AllocateSelectedInvoiceAsync();
        quickActions.Children.Add(allocate);
        followUpStack.Children.Add(quickActions);
        followUpCard.Child = followUpStack; panel.Children.Add(followUpCard);
        panel.Children.Add(SectionLabel("روند مالی"));
        var trendCard = Card(); trendCard.Padding = new Thickness(14); trendCard.Child = _trendPanel; panel.Children.Add(trendCard);
        return new TabItem { Header = "نمای کلی", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel } };
    }

    private readonly List<TextBlock> _overviewMetricTexts = [];
    private readonly TextBlock _followUpText = new();
    private readonly StackPanel _trendPanel = new();

    private TabItem CreateInvoicesTab()
    {
        var panel = new DockPanel { Margin = new Thickness(4, 12, 4, 10) };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 9) };
        var search = new TextBox { Width = 260, Height = 34, Padding = new Thickness(9, 6, 9, 6), VerticalContentAlignment = VerticalAlignment.Center };
        search.TextChanged += (_, _) => { _invoiceSearch = search.Text.Trim(); ApplyInvoiceFilter(); };
        toolbar.Children.Add(search);
        var year = new ComboBox { Width = 120, Height = 34, Margin = new Thickness(8, 0, 0, 0) };
        year.Items.Add(new ComboBoxItem { Content = "همه سال‌ها", Tag = "All" });
        foreach (var y in Enumerable.Range(1402, 9)) year.Items.Add(new ComboBoxItem { Content = y.ToString(), Tag = y.ToString() });
        year.SelectedIndex = 0;
        year.SelectionChanged += (_, _) => ApplyInvoiceFilter();
        toolbar.Children.Add(year);
        var statusFilter = new ComboBox { Width = 190, Height = 34, Margin = new Thickness(8, 0, 0, 0) };
        statusFilter.Items.Add(new ComboBoxItem { Content = "همه وضعیت‌های تخصیص", Tag = "All" });
        statusFilter.Items.Add(new ComboBoxItem { Content = "بدون تخصیص", Tag = "None" });
        statusFilter.Items.Add(new ComboBoxItem { Content = "در انتظار واکنش", Tag = "Pending" });
        statusFilter.Items.Add(new ComboBoxItem { Content = "دارای تخصیص تأییدشده", Tag = "Confirmed" });
        statusFilter.Items.Add(new ComboBoxItem { Content = "دارای تخصیص ردشده", Tag = "Rejected" });
        statusFilter.SelectedIndex = 0;
        statusFilter.SelectionChanged += (_, _) => ApplyInvoiceFilter();
        toolbar.Children.Add(statusFilter);
        var allocateButton = new Button { Content = "تخصیص جدید", Margin = new Thickness(8, 0, 0, 0) };
        allocateButton.Click += async (_, _) => await AllocateSelectedInvoiceAsync();
        toolbar.Children.Add(allocateButton);
        var manageButton = new Button { Content = "مدیریت تخصیص‌ها", Margin = new Thickness(8, 0, 0, 0) };
        manageButton.Click += async (_, _) => await ManageSelectedInvoiceAllocationsAsync();
        toolbar.Children.Add(manageButton);
        var allocateExistingButton = new Button { Content = "تخصیص عملیات ثبت‌شده", Margin = new Thickness(8, 0, 0, 0) };
        allocateExistingButton.Click += async (_, _) => await AllocateExistingTransactionAsync();
        allocateExistingButton.IsEnabled = AccessControlContext.Current is null ||
            (AccessControlContext.Current.HasPermission(CompanyPermission.ManageAllocations) && AccessControlContext.Current.HasPermission(CompanyPermission.ViewFinancialOperations));
        toolbar.Children.Add(allocateExistingButton);
        allocateButton.IsEnabled = AccessControlContext.Current is null ||
            (AccessControlContext.Current.HasPermission(CompanyPermission.ManageAllocations) &&
             AccessControlContext.Current.HasPermission(_role == PersonRoleType.Customer ? CompanyPermission.CreateReceipt : CompanyPermission.CreatePayment));
        manageButton.IsEnabled = AccessControlContext.Current is null ||
            AccessControlContext.Current.HasPermission(CompanyPermission.ViewAllocations) ||
            AccessControlContext.Current.HasPermission(CompanyPermission.ManageAllocations);
        DockPanel.SetDock(toolbar, Dock.Top); panel.Children.Add(toolbar);
        ConfigureInvoiceGrid();
        panel.Children.Add(_invoiceGrid);
        SetHandCursorForRows(_invoiceGrid);
        _invoiceGrid.MouseDoubleClick += (_, _) =>
        {
            if (_invoiceGrid.SelectedItem is InvoiceRow row) InvoiceOpenRequested?.Invoke(row.Id, row.TaxNumber);
        };
        _invoiceYearFilter = year;
        _allocationStatusFilter = statusFilter;
        return new TabItem { Header = "صورتحساب‌ها و تخصیص‌ها", Content = panel };
    }

    private ComboBox? _invoiceYearFilter;
    private ComboBox? _allocationStatusFilter;

    private TabItem CreateTransactionsTab()
    {
        ConfigureTransactionGrid();
        var panel = Card(); panel.Padding = new Thickness(10); panel.Margin = new Thickness(4, 12, 4, 10);
        panel.Child = _transactionGrid;
        if (AccessControlContext.Current is { } session &&
            !session.HasPermission(CompanyPermission.ViewAllocations) &&
            !session.HasPermission(CompanyPermission.ManageAllocations) && _transactionGrid.Columns.Count > 4)
            _transactionGrid.Columns[4].Visibility = Visibility.Collapsed;
        return new TabItem { Header = "عملیات مالی", Content = panel };
    }

    private TabItem CreateHistoryTab()
    {
        ConfigureHistoryGrid();
        var panel = Card(); panel.Padding = new Thickness(10); panel.Margin = new Thickness(4, 12, 4, 10);
        panel.Child = _historyGrid;
        return new TabItem { Header = "تاریخچه و رویدادها", Content = panel };
    }

    private static void SetHandCursorForRows(DataGrid grid)
    {
        var style = new Style(typeof(DataGridRow))
        {
            BasedOn = Application.Current?.Resources[typeof(DataGridRow)] as Style
        };
        style.Setters.Add(new Setter(Control.CursorProperty, Cursors.Hand));
        grid.RowStyle = style;
    }

    private void ConfigureInvoiceGrid()
    {
        AddColumn(_invoiceGrid, "شماره مالیاتی", "TaxNumber", 220);
        AddColumn(_invoiceGrid, "سال", "Year", 65); AddColumn(_invoiceGrid, "فصل", "Quarter", 85);
        AddColumn(_invoiceGrid, "تاریخ صدور", "Date", 105); AddColumn(_invoiceGrid, "مبلغ ارزش افزوده (ریال)", "VatAmount", 145);
        AddColumn(_invoiceGrid, "مبلغ کل (ریال)", "Total", 130);
        AddColumn(_invoiceGrid, "مانده تسویه (ریال)", "SystemBalance", 145);
        AddColumn(_invoiceGrid, "وضعیت سامانه", "Status", 135);
        AddColumn(_invoiceGrid, "جمع تخصیص تأییدشده (ریال)", "ConfirmedAllocation", 170);
        AddColumn(_invoiceGrid, "جمع تخصیص در انتظار واکنش (ریال)", "PendingAllocation", 190);
        AddColumn(_invoiceGrid, "وضعیت تخصیص", "AllocationStatus", 140);
    }

    private void ConfigureTransactionGrid()
    {
        AddColumn(_transactionGrid, "تاریخ", "Date", 120); AddColumn(_transactionGrid, "نوع", "Direction", 100);
        AddColumn(_transactionGrid, "روش", "Method", 145); AddColumn(_transactionGrid, "مبلغ کل (ریال)", "Amount", 145);
        AddColumn(_transactionGrid, "تخصیص‌یافته (ریال)", "Allocated", 150); AddColumn(_transactionGrid, "توضیحات", "Description", 240);
    }

    private void ConfigureAllocationGrid()
    {
        AddColumn(_allocationGrid, "تاریخ عملیات", "Date", 120); AddColumn(_allocationGrid, "شماره مالیاتی", "TaxNumber", 220);
        AddColumn(_allocationGrid, "جهت", "InvoiceDirection", 90); AddColumn(_allocationGrid, "مبلغ (ریال)", "Amount", 145);
        AddColumn(_allocationGrid, "وضعیت", "Status", 120); AddColumn(_allocationGrid, "تاریخ ثبت", "Created", 120);
        AddColumn(_allocationGrid, "شرح", "Notes", 220);
    }

    private void ConfigureHistoryGrid()
    {
        AddColumn(_historyGrid, "تاریخ و زمان", "Date", 160); AddColumn(_historyGrid, "رویداد", "Event", 160);
        AddColumn(_historyGrid, "شماره مالیاتی / مرجع", "Reference", 220); AddColumn(_historyGrid, "مبلغ (ریال)", "Amount", 145);
        AddColumn(_historyGrid, "شرح", "Description", 320);
    }

    private async Task LoadAsync()
    {
        if (_loadStarted) return;
        _loadStarted = true;
        try
        {
            AccessControlContext.Demand(CompanyPermission.ViewPeople);
            var session = AccessControlContext.Current;
            var canViewInvoices = session is null || session.HasPermission(CompanyPermission.ViewInvoices);
            var canViewOperations = session is null || session.HasPermission(CompanyPermission.ViewFinancialOperations);
            var canViewAllocations = session is null || session.HasPermission(CompanyPermission.ViewAllocations) || session.HasPermission(CompanyPermission.ManageAllocations);
            var canViewChecks = session is null || session.HasPermission(CompanyPermission.ManageChecks);
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            _person = await db.Persons.AsNoTracking().Include(x => x.Identifiers).Include(x => x.Roles)
                .SingleOrDefaultAsync(x => x.Id == _personId);
            if (_person is null) { _status.Text = "شخص موردنظر پیدا نشد."; return; }
            if (!_person.Roles.Any(x => x.Role == _role)) { _status.Text = "این نقش برای شخص ثبت نشده است."; return; }

            _personInvoices = canViewInvoices ? await db.Invoices.AsNoTracking()
                .Where(x => x.PersonId == _personId && x.Direction == Direction)
                .OrderByDescending(x => x.IssueDate).ToListAsync() : [];
            var transactionQuery = db.FinancialTransactions.AsNoTracking()
                .Where(x => x.PersonId == _personId && x.Direction == TransactionDirection);
            if (canViewAllocations) transactionQuery = transactionQuery.Include(x => x.Allocations);
            _personTransactions = canViewOperations ? await transactionQuery.ToListAsync() : [];
            _personTransactions = _personTransactions.OrderByDescending(x => x.TransactionDate).ThenByDescending(x => x.CreatedAtUtc).ToList();
            _personAllocations = canViewAllocations ? (await db.PaymentAllocations.AsNoTracking()
                .Include(x => x.Invoice).Include(x => x.FinancialTransaction)
                .Where(x => x.Invoice.PersonId == _personId && x.Invoice.Direction == Direction)
                .ToListAsync())
                .OrderByDescending(x => x.CreatedAtUtc)
                .ToList() : [];

            _name.Text = _person.DisplayName;
            PersonNameLoaded?.Invoke(_person.DisplayName);
            _identity.Text = $"{(_person.Kind == PersonKind.LegalEntity ? "شخص حقوقی" : _person.Kind == PersonKind.Individual ? "شخص حقیقی" : "نوع نامشخص")}  ·  شناسه: {PrimaryIdentifier(_person)}";
            _identityDetails.Child = BuildIdentityDetails(_person);
            var validInvoices = _personInvoices.Where(IsOperationalInvoice).ToList();
            var pendingInvoices = _personInvoices.Where(x => x.IsAwaitingResponse && !x.IsRejected && !x.IsVoided).ToList();
            var confirmedBalance = validInvoices.Sum(x => TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial));
            var pendingBalance = pendingInvoices.Sum(x => TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial));
            _systemAmount.Text = FormatRial(confirmedBalance);
            _pendingAmount.Text = FormatRial(pendingBalance);
            _totalAmount.Text = FormatRial(confirmedBalance + pendingBalance);
            _systemDetails.Child = BuildBalanceDetails(validInvoices);
            _internalDetails.Child = BuildBalanceDetails(pendingInvoices);

            foreach (var invoice in _personInvoices)
                _invoices.Add(new InvoiceRow(invoice, _personAllocations.Where(a => a.InvoiceId == invoice.Id).ToList()));
            foreach (var transaction in _personTransactions)
                _transactions.Add(new TransactionRow(transaction));
            foreach (var allocation in _personAllocations)
                _allocations.Add(new AllocationRow(allocation));

            var confirmed = _personAllocations.Where(x => !x.IsFinanciallyReversed && x.SystemStatus == AllocationSystemStatus.Confirmed).Sum(x => x.AmountRial);
            var pending = _personAllocations.Where(x => !x.IsFinanciallyReversed &&
                (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse)).Sum(x => x.AmountRial);
            var total = validInvoices.Sum(x => x.TotalAmountRial);
            _overviewMetricTexts[0].Text = canViewInvoices ? _personInvoices.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) : "—";
            _overviewMetricTexts[1].Text = canViewInvoices ? FormatRial(total) : "—";
            _overviewMetricTexts[2].Text = canViewAllocations ? FormatRial(confirmed) : "—";
            _overviewMetricTexts[3].Text = canViewAllocations ? FormatRial(pending) : "—";
            var unallocated = _personTransactions.Sum(x => Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)));
            _overviewMetricTexts[4].Text = canViewOperations ? FormatRial(unallocated) : "—";
            var pendingCount = _personAllocations.Count(x => !x.IsFinanciallyReversed && (x.SystemStatus == AllocationSystemStatus.Pending || x.SystemStatus == AllocationSystemStatus.NoResponse));
            var noAllocationCount = _personInvoices.Count(x => !_personAllocations.Any(a => a.InvoiceId == x.Id && !a.IsFinanciallyReversed));
            _overviewMetricTexts[5].Text = canViewAllocations || canViewInvoices ? (pendingCount + noAllocationCount).ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) : "—";
            var rejectedCount = _personAllocations.Count(x => !x.IsFinanciallyReversed && x.SystemStatus == AllocationSystemStatus.Rejected);
            _followUpText.Text = $"تخصیص در انتظار واکنش: {pendingCount:N0} مورد | تخصیص ردشده: {rejectedCount:N0} مورد | صورتحساب بدون تخصیص: {noAllocationCount:N0} مورد | مانده عملیات تخصیص‌نیافته: {FormatRial(unallocated)}";
            BuildTrend();
            _transactionGrid.MouseDoubleClick += async (_, _) => await ShowTransactionDetailsAsync(_transactionGrid.SelectedItem as TransactionRow);

            var allEvents = new List<HistoryRow>();
            if (canViewInvoices)
            {
                var invoiceChanges = await db.InvoiceChangeHistory.AsNoTracking().Include(x => x.Invoice)
                    .Where(x => x.Invoice.PersonId == _personId && x.Invoice.Direction == Direction)
                    .ToListAsync();
                allEvents.AddRange(invoiceChanges.Select(x => new HistoryRow(PersianDateFormatter.Format(x.ObservedAtUtc), "تغییر صورتحساب", x.Invoice.TaxInvoiceNumber, 0, x.ChangeType)));
            }
            if (canViewAllocations)
            {
                var allocationHistory = await db.PaymentAllocationStatusHistory.AsNoTracking().Include(x => x.PaymentAllocation).ThenInclude(x => x.Invoice)
                    .Where(x => x.PaymentAllocation.Invoice.PersonId == _personId && x.PaymentAllocation.Invoice.Direction == Direction)
                    .ToListAsync();
                allEvents.AddRange(allocationHistory.Select(x => new HistoryRow(PersianDateFormatter.Format(x.ChangedAtUtc), "تغییر وضعیت تخصیص", x.PaymentAllocation.Invoice.TaxInvoiceNumber, x.PaymentAllocation.AmountRial, $"{x.PreviousStatus?.ToString() ?? "—"} ← {x.NewStatus}؛ {x.Notes}")));
            }
            if (canViewOperations || canViewChecks)
            {
                var checkDirectionForRole = _role == PersonRoleType.Customer ? CheckDirection.Received : CheckDirection.Issued;
                var financialEvents = await db.FinancialTransactionEvents.AsNoTracking()
                    .Where(x =>
                        (canViewOperations && x.FinancialTransaction != null && x.FinancialTransaction.PersonId == _personId &&
                         x.FinancialTransaction.Direction == TransactionDirection) ||
                        (canViewChecks && x.CheckInstrument != null && x.CheckInstrument.PersonId == _personId &&
                         x.CheckInstrument.Direction == checkDirectionForRole))
                    .ToListAsync();
                allEvents.AddRange(financialEvents.Select(x => new HistoryRow(PersianDateFormatter.Format(x.CreatedAtUtc), "رویداد مالی", x.CheckInstrumentId?.ToString() ?? x.FinancialTransactionId?.ToString() ?? "—", x.AmountRial, x.Notes ?? x.EventType.ToString())));
            }
            foreach (var item in allEvents.OrderByDescending(x => x.SortKey)) _history.Add(item);
            _invoiceGrid.ItemsSource = _invoices;
            _transactionGrid.ItemsSource = _transactions;
            _allocationGrid.ItemsSource = _allocations;
            _historyGrid.ItemsSource = _history;
            ApplyInvoiceFilter();
            _status.Text = $"پرونده {RoleTitle} · {_personInvoices.Count:N0} صورتحساب · {_personTransactions.Count:N0} عملیات مالی";
        }
        catch (Exception ex)
        {
            _status.Text = "بارگذاری پرونده با خطا مواجه شد: " + ex.Message;
        }
    }

    private async Task ShowTransactionDetailsAsync(TransactionRow? row)
    {
        AccessControlContext.Demand(CompanyPermission.ViewFinancialOperations);
        if (AccessControlContext.Current is { } session &&
            !session.HasPermission(CompanyPermission.ViewAllocations) &&
            !session.HasPermission(CompanyPermission.ManageAllocations)) return;
        if (row is null) return;
        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transaction = await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Allocations).ThenInclude(x => x.Invoice)
                .SingleOrDefaultAsync(x => x.Id == row.Id);
            if (transaction is null) return;
            var lines = transaction.Allocations.OrderBy(x => x.Invoice.TaxInvoiceNumber)
                .Select(x => $"{x.Invoice.TaxInvoiceNumber} | {x.AmountRial:N0} ریال | {(x.IsFinanciallyReversed ? "اثر معکوس‌شده" : AllocationStatusLabel(x.SystemStatus))}")
                .ToList();
            var body = lines.Count == 0 ? "این عملیات هنوز به صورتحسابی تخصیص نیافته است." : string.Join(Environment.NewLine, lines);
            MessageBox.Show(Window.GetWindow(this), $"مبلغ عملیات: {transaction.AmountRial:N0} ریال{Environment.NewLine}{Environment.NewLine}صورتحساب‌های مرتبط:{Environment.NewLine}{body}",
                "جزئیات عملیات مالی", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "خواندن جزئیات عملیات ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string AllocationStatusLabel(AllocationSystemStatus status) => status switch
    {
        AllocationSystemStatus.Confirmed => "تأییدشده",
        AllocationSystemStatus.Pending => "در انتظار واکنش",
        AllocationSystemStatus.Rejected => "ردشده",
        _ => "بدون پاسخ"
    };

    private async Task AllocateSelectedInvoiceAsync()
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        AccessControlContext.Demand(_role == PersonRoleType.Customer ? CompanyPermission.CreateReceipt : CompanyPermission.CreatePayment);
        if (_invoiceGrid.SelectedItem is not InvoiceRow row)
        {
            MessageBox.Show(Window.GetWindow(this), "ابتدا یک صورتحساب را انتخاب کنید.", "تخصیص جدید", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var invoice = _personInvoices.FirstOrDefault(x => x.Id == row.Id);
        if (invoice is null) return;
        var remaining = TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial);
        if (!IsOperationalInvoice(invoice) || remaining <= 0)
        {
            MessageBox.Show(Window.GetWindow(this), "فقط صورتحساب تأییدشده و دارای مانده قابل تخصیص است.", "تخصیص جدید", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new InvoiceSettlementWindow(invoice.Id, _personId, TransactionDirection, _person?.DisplayName ?? "", invoice.TaxInvoiceNumber, remaining) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
        {
            WorkspacePage.PublishFinancialDataChanged();
            _loadStarted = false; _invoices.Clear(); _transactions.Clear(); _allocations.Clear(); _history.Clear();
            await LoadAsync();
        }
    }

    private async Task AllocateExistingTransactionAsync()
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        if (_invoiceGrid.SelectedItem is not InvoiceRow row)
        {
            MessageBox.Show(Window.GetWindow(this), "ابتدا یک صورتحساب را انتخاب کنید.", "تخصیص عملیات موجود", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var invoice = _personInvoices.FirstOrDefault(x => x.Id == row.Id);
        if (invoice is null || !IsOperationalInvoice(invoice) || invoice.InternalBalanceRial <= 0)
        {
            MessageBox.Show(Window.GetWindow(this), "صورتحساب انتخاب‌شده مانده داخلی قابل تخصیص ندارد یا تأیید نشده است.", "تخصیص عملیات موجود", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var choices = _personTransactions.Select(x => new ExistingTransactionChoice(x.Id,
            $"{PersianDateFormatter.Format(x.TransactionDate)} | {x.AmountRial:N0} ریال | مانده تخصیص {Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)):N0} ریال",
            Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial))))
            .Where(x => x.AvailableAmount > 0).ToList();
        if (choices.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "برای این شخص عملیات مالی تخصیص‌نیافته‌ای وجود ندارد.", "تخصیص عملیات موجود", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Label", SelectedIndex = 0, MinWidth = 480, Margin = new Thickness(0, 0, 0, 10) };
        var amount = new TextBox { MinWidth = 220, Text = Math.Min(choices[0].AvailableAmount, invoice.InternalBalanceRial).ToString("N0"), Margin = new Thickness(0, 0, 0, 10) };
        var save = new Button { Content = "ثبت تخصیص", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Left };
        var layout = new StackPanel { Margin = new Thickness(16) };
        layout.Children.Add(new TextBlock { Text = "عملیات مالی", Margin = new Thickness(0, 0, 0, 5) }); layout.Children.Add(combo);
        layout.Children.Add(new TextBlock { Text = "مبلغ تخصیص (ریال)", Margin = new Thickness(0, 0, 0, 5) }); layout.Children.Add(amount); layout.Children.Add(save);
        var window = new Window { Title = "تخصیص عملیات موجود به صورتحساب " + invoice.TaxInvoiceNumber, Width = 620, Height = 250, MinWidth = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Content = layout, FlowDirection = FlowDirection.RightToLeft };
        save.Click += async (_, _) =>
        {
            if (combo.SelectedItem is not ExistingTransactionChoice selected || !TryParseRial(amount.Text, out var value) || value <= 0)
            {
                MessageBox.Show(window, "عملیات و مبلغ معتبر انتخاب کنید.", "اطلاعات نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (value > selected.AvailableAmount || value > invoice.InternalBalanceRial)
            {
                MessageBox.Show(window, "مبلغ تخصیص از ظرفیت آزاد عملیات یا مانده صورتحساب بیشتر است.", "کنترل مبلغ", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try
            {
                await using var updateDb = MoadianDatabase.CreateContext();
                await new FinancialTransactionService(updateDb).AllocateAsync(selected.Id, [new FinancialAllocationInput(invoice.Id, value)]);
                WorkspacePage.PublishFinancialDataChanged();
                window.DialogResult = true; window.Close();
            }
            catch (Exception ex) { MessageBox.Show(window, ex.Message, "ثبت تخصیص ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        if (window.ShowDialog() == true)
        {
            _loadStarted = false; _invoices.Clear(); _transactions.Clear(); _allocations.Clear(); _history.Clear();
            await LoadAsync();
        }
    }

    private static bool TryParseRial(string? text, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9")
            .Replace("٬", "").Replace(",", "").Replace("ریال", "").Trim();
        return long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private sealed record ExistingTransactionChoice(Guid Id, string Label, long AvailableAmount);

    private async Task ManageSelectedInvoiceAllocationsAsync()
    {
        if (AccessControlContext.Current is { } session && !session.HasPermission(CompanyPermission.ViewAllocations) && !session.HasPermission(CompanyPermission.ManageAllocations))
            AccessControlContext.Demand(CompanyPermission.ViewAllocations);
        if (_invoiceGrid.SelectedItem is not InvoiceRow row)
        {
            MessageBox.Show(Window.GetWindow(this), "ابتدا یک صورتحساب را انتخاب کنید.", "مدیریت تخصیص‌ها", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var canManage = AccessControlContext.Current is null || AccessControlContext.Current.HasPermission(CompanyPermission.ManageAllocations);
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(x => x.Id == row.Id);
        if (invoice is null) return;
        // SQLite cannot translate DateTimeOffset ordering. Materialize the filtered
        // allocations first, then sort by CreatedAtUtc on the client.
        var records = await db.PaymentAllocations.AsNoTracking().Include(x => x.FinancialTransaction)
            .Where(x => x.InvoiceId == row.Id).ToListAsync();
        records = records.OrderByDescending(x => x.CreatedAtUtc).ToList();
        var data = records.Select(x => new AllocationActionRow(x.Id, PersianDateFormatter.Format(x.FinancialTransaction.TransactionDate),
            FormatRial(x.AmountRial), x.IsFinanciallyReversed ? "اثر مالی معکوس‌شده" : AllocationStatusLabel(x.SystemStatus))).ToList();
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, MinHeight = 220, ItemsSource = data };
        AddColumn(grid, "تاریخ عملیات", "Date", 140); AddColumn(grid, "مبلغ تخصیص", "Amount", 170); AddColumn(grid, "وضعیت", "Status", 180);
        var choices = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
        choices.Items.Add(new ComboBoxItem { Content = "در انتظار واکنش", Tag = AllocationSystemStatus.Pending });
        choices.Items.Add(new ComboBoxItem { Content = "تأییدشده", Tag = AllocationSystemStatus.Confirmed });
        choices.Items.Add(new ComboBoxItem { Content = "ردشده", Tag = AllocationSystemStatus.Rejected });
        choices.Items.Add(new ComboBoxItem { Content = "بدون پاسخ", Tag = AllocationSystemStatus.NoResponse });
        choices.SelectedIndex = 0;
        var update = new Button { Content = "ثبت وضعیت", IsEnabled = canManage, Margin = new Thickness(0, 0, 8, 0) };
        var delete = new Button { Content = "حذف تخصیص", IsEnabled = canManage };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(choices); actions.Children.Add(update); actions.Children.Add(delete);
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(actions, Dock.Bottom); layout.Children.Add(actions); layout.Children.Add(grid);
        var window = new Window { Title = "تخصیص‌های صورتحساب " + invoice.TaxInvoiceNumber, Width = 680, Height = 420, MinWidth = 540, MinHeight = 320, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Content = layout, FlowDirection = FlowDirection.RightToLeft };
        update.Click += async (_, _) =>
        {
            if (grid.SelectedItem is not AllocationActionRow selected || choices.SelectedItem is not ComboBoxItem choice || choice.Tag is not AllocationSystemStatus status) return;
            try
            {
                await using var updateDb = MoadianDatabase.CreateContext();
                await new FinancialTransactionService(updateDb).ChangeAllocationStatusAsync(selected.Id, status, "تغییر وضعیت از پرونده شخص");
                WorkspacePage.PublishFinancialDataChanged(); window.DialogResult = true; window.Close();
            }
            catch (Exception ex) { MessageBox.Show(window, ex.Message, "تغییر وضعیت ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        delete.Click += async (_, _) =>
        {
            if (grid.SelectedItem is not AllocationActionRow selected) return;
            if (MessageBox.Show(window, "تخصیص انتخاب‌شده حذف شود؟", "تأیید حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try
            {
                await using var updateDb = MoadianDatabase.CreateContext();
                await new FinancialTransactionService(updateDb).DeleteAllocationAsync(selected.Id, "حذف از پرونده شخص");
                WorkspacePage.PublishFinancialDataChanged(); window.DialogResult = true; window.Close();
            }
            catch (Exception ex) { MessageBox.Show(window, ex.Message, "حذف تخصیص ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        if (window.ShowDialog() == true)
        {
            _loadStarted = false; _invoices.Clear(); _transactions.Clear(); _allocations.Clear(); _history.Clear();
            await LoadAsync();
        }
    }

    private void BuildTrend()
    {
        _trendPanel.Children.Clear();
        var calendar = new PersianCalendar();
        (int Year, int Month) MonthPeriod(DateOnly date)
        {
            var value = date.ToDateTime(TimeOnly.MinValue);
            return (calendar.GetYear(value), calendar.GetMonth(value));
        }
        var periods = _personTransactions.Select(x => MonthPeriod(x.TransactionDate))
            .Concat(_personInvoices.Where(x => x.IssueDate.HasValue).Select(x => MonthPeriod(x.IssueDate!.Value)))
            .Distinct().OrderBy(x => x.Year).ThenBy(x => x.Month).TakeLast(8).ToList();
        if (periods.Count == 0)
        {
            _trendPanel.Children.Add(new TextBlock { Text = "برای نمایش روند مالی، هنوز صورتحساب یا عملیات مالی ثبت نشده است.", Foreground = BrushResource("Brush.Muted") });
            return;
        }
        var values = periods.Select(period => new
        {
            Period = period,
            Invoices = _personInvoices.Where(x => x.IssueDate.HasValue && MonthPeriod(x.IssueDate.Value) == period).Sum(x => x.TotalAmountRial),
            Operations = _personTransactions.Where(x => MonthPeriod(x.TransactionDate) == period).Sum(x => x.AmountRial),
            ConfirmedAllocations = _personAllocations.Where(x => !x.IsFinanciallyReversed && x.SystemStatus == AllocationSystemStatus.Confirmed &&
                MonthPeriod(x.FinancialTransaction.TransactionDate) == period).Sum(x => x.AmountRial)
        }).ToList();
        var maximum = Math.Max(1L, values.Max(x => Math.Max(x.Invoices, Math.Max(x.Operations, x.ConfirmedAllocations))));
        foreach (var value in values)
        {
            _trendPanel.Children.Add(new TextBlock { Text = $"سال {value.Period.Year} · ماه {value.Period.Month}", FontWeight = FontWeights.SemiBold, FontSize = 11, Foreground = BrushResource("Brush.Text"), Margin = new Thickness(0, 7, 0, 3) });
            AddTrendBar("صورتحساب‌ها", value.Invoices, maximum, BrushResource("Brush.Blue"));
            AddTrendBar("پرداخت / دریافت", value.Operations, maximum, BrushResource("Brush.Orange"));
            AddTrendBar("تخصیص تأییدشده", value.ConfirmedAllocations, maximum, BrushResource("Brush.Green"));
        }
    }

    private void AddTrendBar(string label, long value, long maximum, Brush color)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(125) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock { Text = label, FontSize = 9, Foreground = BrushResource("Brush.Muted"), VerticalAlignment = VerticalAlignment.Center });
        var track = new Grid { Height = 10, Background = BrushResource("Brush.Canvas"), HorizontalAlignment = HorizontalAlignment.Stretch };
        var bar = new Border { Height = 10, Width = Math.Max(2, 360d * value / maximum), HorizontalAlignment = HorizontalAlignment.Right, Background = color, CornerRadius = new CornerRadius(4) };
        track.Children.Add(bar);
        Grid.SetColumn(track, 1); row.Children.Add(track);
        var amount = new TextBlock { Text = FormatRial(value), FontSize = 9, Foreground = BrushResource("Brush.Text"), Margin = new Thickness(0, 0, 0, 3) };
        _trendPanel.Children.Add(row);
        _trendPanel.Children.Add(amount);
    }

    private sealed record AllocationActionRow(Guid Id, string Date, string Amount, string Status);

    private void ApplyInvoiceFilter()
    {
        if (_invoiceGrid.ItemsSource is null) return;
        var year = (_invoiceYearFilter?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var allocationStatus = (_allocationStatusFilter?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var filtered = _invoices.Where(x =>
            (string.IsNullOrWhiteSpace(_invoiceSearch) || x.Search.Contains(_invoiceSearch, StringComparison.CurrentCultureIgnoreCase)) &&
            (!int.TryParse(year, out var y) || x.Year == y) &&
            (allocationStatus == "All" ||
             allocationStatus == "None" && x.AllocationStatus == "بدون تخصیص" ||
             allocationStatus == "Pending" && x.PendingAllocation != "0" && x.PendingAllocation != "۰" ||
             allocationStatus == "Confirmed" && x.ConfirmedAllocation != "0" && x.ConfirmedAllocation != "۰" ||
             allocationStatus == "Rejected" && x.AllocationStatus == "دارای تخصیص ردشده")).ToList();
        _invoiceGrid.ItemsSource = filtered;
    }

    private Border BuildIdentityDetails(Person person)
    {
        var grid = new UniformGrid { Columns = 3 };
        AddInfo(grid, "نام حقوقی", person.LegalName);
        AddInfo(grid, "نام اقتصادی", person.EconomicName);
        AddInfo(grid, "شماره تماس", person.PhoneNumber);
        AddInfo(grid, "نشانی", person.Address);
        AddInfo(grid, "کد پستی", person.PostalCode);
        AddInfo(grid, "شرح", person.Description);
        AddInfo(grid, "شناسه هویتی", string.Join("، ", person.Identifiers.Select(x => x.Value)));
        return new Border { Child = grid };
    }

    private Border BuildBalanceDetails(List<Invoice> invoices)
    {
        var grid = new UniformGrid { Columns = 3 };
        var current = JalaliFiscalCalendar.GetPeriod(DateOnly.FromDateTime(DateTime.Today)).Year;
        var opening = invoices.Where(x => x.FiscalYearJalaliYear < current).Sum(x =>
            TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial));
        var currentYear = invoices.Where(x => x.FiscalYearJalaliYear == current).Sum(x =>
            TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial));
        AddInfo(grid, "مانده سال‌های قبل", FormatRial(opening));
        AddInfo(grid, "مانده سال جاری", FormatRial(currentYear));
        AddInfo(grid, "تعداد صورتحساب‌های باز", invoices.Count(x => TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial) > 0).ToString("N0"));
        return new Border { Child = grid };
    }

    private static bool IsOperationalInvoice(Invoice x) =>
        x.IsEligibleForDefinitiveBalance && !x.IsRejected && !x.IsVoided && !x.IsAwaitingResponse;

    private static string PrimaryIdentifier(Person person)
    {
        var id = person.Identifiers.FirstOrDefault(x => x.Type == PersonIdentifierType.LegalNationalId && x.NormalizedValue.Length == 11)
            ?? person.Identifiers.FirstOrDefault(x => x.Type == PersonIdentifierType.NationalId && x.NormalizedValue.Length == 10)
            ?? person.Identifiers.FirstOrDefault();
        return id?.Value ?? "—";
    }

    private static void AddInfo(Panel panel, string label, string? value)
    {
        var stack = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
        stack.Children.Add(new TextBlock { Text = label, FontSize = 10, Foreground = Brushes.Gray });
        stack.Children.Add(new TextBlock { Text = string.IsNullOrWhiteSpace(value) ? "—" : value, FontSize = 11, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        panel.Children.Add(stack);
    }

    private static Border Card() => new() { Background = BrushResource("Brush.Surface"), BorderBrush = BrushResource("Brush.Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12) };
    private static TextBlock SectionLabel(string text) => new() { Text = text, FontSize = 14, FontWeight = FontWeights.Bold, Foreground = BrushResource("Brush.Text"), Margin = new Thickness(0, 0, 0, 9) };
    private static Brush BrushResource(string key) => (Brush)Application.Current.FindResource(key);
    private static string FormatRial(long value) => $"{value.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";
    private static DataGrid CreateGrid() => new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 38, FontSize = 11, MinHeight = 360, Background = Brushes.White, AlternatingRowBackground = new SolidColorBrush(Color.FromRgb(247, 249, 252)), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private static void AddColumn(DataGrid grid, string header, string binding, double width) =>
        grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(binding), Width = new DataGridLength(width), IsReadOnly = true });

    private sealed record InvoiceRow(Guid Id, string TaxNumber, int? Year, string Quarter, string Date, string VatAmount, string Total, string SystemBalance, string Status, string ConfirmedAllocation, string PendingAllocation, string AllocationStatus, string Search)
    {
        public InvoiceRow(Invoice x, List<PaymentAllocation> allocations) : this(x.Id, x.TaxInvoiceNumber, x.FiscalYearJalaliYear, x.FiscalQuarter?.ToString() ?? "—",
            PersianDateFormatter.Format(x.IssueDate), x.VatAmountRial.ToString("N0"), x.TotalAmountRial.ToString("N0"),
            TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial).ToString("N0"),
            x.SystemStatus,
            allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus == AllocationSystemStatus.Confirmed).Sum(a => a.AmountRial).ToString("N0"),
            allocations.Where(a => !a.IsFinanciallyReversed && (a.SystemStatus == AllocationSystemStatus.Pending || a.SystemStatus == AllocationSystemStatus.NoResponse)).Sum(a => a.AmountRial).ToString("N0"),
            allocations.Count == 0 ? "بدون تخصیص" :
                allocations.Any(a => !a.IsFinanciallyReversed && a.SystemStatus == AllocationSystemStatus.Confirmed) ? "دارای تخصیص تأییدشده" :
                allocations.Any(a => !a.IsFinanciallyReversed && (a.SystemStatus == AllocationSystemStatus.Pending || a.SystemStatus == AllocationSystemStatus.NoResponse)) ? "در انتظار واکنش" : "دارای تخصیص ردشده",
            $"{x.TaxInvoiceNumber} {x.SystemStatus} {x.FiscalYearJalaliYear}") { }
    }
    private sealed record TransactionRow(Guid Id, string Date, string Direction, string Method, string Amount, string Allocated, string Description)
    {
        public TransactionRow(FinancialTransaction x) : this(x.Id, PersianDateFormatter.Format(x.TransactionDate),
            x.Direction == FinancialTransactionDirection.Receipt ? "دریافت" : "پرداخت",
            x.Method switch { FinancialTransactionMethod.Check => "چک", FinancialTransactionMethod.Setoff => "تهاتر", FinancialTransactionMethod.BankTransfer => "حواله بانکی", FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی", _ => "—" },
            x.AmountRial.ToString("N0"), x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial).ToString("N0"), x.Description ?? "—") { }
    }
    private sealed record AllocationRow(string Date, string TaxNumber, string InvoiceDirection, string Amount, string Status, string Created, string Notes)
    {
        public AllocationRow(PaymentAllocation x) : this(PersianDateFormatter.Format(x.FinancialTransaction.TransactionDate),
            x.Invoice.TaxInvoiceNumber, x.Invoice.Direction == MoadianDesk.Core.Entities.InvoiceDirection.Sales ? "فروش" : "خرید",
            x.AmountRial.ToString("N0"), x.IsFinanciallyReversed ? "برگشت‌خورده" : x.SystemStatus switch { AllocationSystemStatus.Confirmed => "تأییدشده", AllocationSystemStatus.Pending => "در انتظار واکنش", AllocationSystemStatus.Rejected => "ردشده", _ => "بدون پاسخ" },
            PersianDateFormatter.Format(x.CreatedAtUtc), "—") { }
    }
    private sealed record HistoryRow(string Date, string Event, string Reference, long Amount, string Description)
    {
        public string AmountLabel => Amount.ToString("N0");
        public string SortKey => Date;
    }
}
