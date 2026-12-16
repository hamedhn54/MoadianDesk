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
        balanceGrid.ColumnDefinitions.Add(new ColumnDefinition());
        var systemCard = BalanceCard("مانده تسویه " + BalanceTitle, _systemAmount, _systemDetails, "#EEF2F8");
        balanceGrid.Children.Add(systemCard);
        Grid.SetRow(balanceGrid, 1); root.Children.Add(balanceGrid);

        var tabs = new TabControl { Background = BrushResource("Brush.Canvas"), BorderThickness = new Thickness(0) };
        var overviewTab = CreateOverviewTab();
        var invoicesTab = CreateInvoicesTab();
        var transactionsTab = CreateTransactionsTab();
        var allocationsTab = CreateAllocationsTab();
        var historyTab = CreateHistoryTab();
        overviewTab.Visibility = canViewInvoices || canViewOperations || canViewAllocations ? Visibility.Visible : Visibility.Collapsed;
        invoicesTab.Visibility = canViewInvoices ? Visibility.Visible : Visibility.Collapsed;
        transactionsTab.Visibility = canViewOperations ? Visibility.Visible : Visibility.Collapsed;
        allocationsTab.Visibility = canViewAllocations ? Visibility.Visible : Visibility.Collapsed;
        historyTab.Visibility = canViewInvoices || canViewOperations || canViewAllocations || canViewChecks
            ? Visibility.Visible : Visibility.Collapsed;
        tabs.Items.Add(overviewTab);
        tabs.Items.Add(invoicesTab);
        tabs.Items.Add(transactionsTab);
        tabs.Items.Add(allocationsTab);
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
        foreach (var title in new[] { "تعداد صورتحساب‌ها", "مجموع مبلغ صورتحساب‌ها", "تعداد عملیات مالی", "مجموع عملیات مالی", "تخصیص تأییدشده", "تخصیص‌های نیازمند پیگیری" })
        {
            var value = new TextBlock { Text = "—", FontSize = 17, FontWeight = FontWeights.Bold, Foreground = BrushResource("Brush.Text"), Margin = new Thickness(0, 8, 0, 0) };
            var box = Card(); box.Padding = new Thickness(13); box.Margin = new Thickness(0, 0, 7, 0);
            var stack = new StackPanel(); stack.Children.Add(new TextBlock { Text = title, FontSize = 10, Foreground = BrushResource("Brush.Muted") }); stack.Children.Add(value);
            box.Child = stack; metrics.Children.Add(box);
            _overviewMetricTexts.Add(value);
        }
        panel.Children.Add(metrics);
        panel.Children.Add(SectionLabel("آخرین عملیات مالی"));
        var recent = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 35, FontSize = 11, MinHeight = 260, ItemsSource = _transactions };
        SetHandCursorForRows(recent);
        AddColumn(recent, "تاریخ", "Date", 120); AddColumn(recent, "نوع عملیات", "Direction", 110);
        AddColumn(recent, "روش", "Method", 130); AddColumn(recent, "مبلغ (ریال)", "Amount", 150);
        recent.MouseDoubleClick += async (_, _) => await ShowTransactionDetailsAsync(recent.SelectedItem as TransactionRow);
        panel.Children.Add(recent);
        return new TabItem { Header = "نمای کلی", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel } };
    }

    private readonly List<TextBlock> _overviewMetricTexts = [];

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
        DockPanel.SetDock(toolbar, Dock.Top); panel.Children.Add(toolbar);
        ConfigureInvoiceGrid();
        panel.Children.Add(_invoiceGrid);
        SetHandCursorForRows(_invoiceGrid);
        _invoiceGrid.MouseDoubleClick += (_, _) =>
        {
            if (_invoiceGrid.SelectedItem is InvoiceRow row) InvoiceOpenRequested?.Invoke(row.Id, row.TaxNumber);
        };
        _invoiceYearFilter = year;
        return new TabItem { Header = "صورتحساب‌ها", Content = panel };
    }

    private ComboBox? _invoiceYearFilter;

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

    private TabItem CreateAllocationsTab()
    {
        ConfigureAllocationGrid();
        var panel = Card(); panel.Padding = new Thickness(10); panel.Margin = new Thickness(4, 12, 4, 10);
        panel.Child = _allocationGrid;
        return new TabItem { Header = "تخصیص‌ها", Content = panel };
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
            var systemBalance = validInvoices.Sum(x => TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial));
            _systemAmount.Text = FormatRial(systemBalance);
            _systemDetails.Child = BuildBalanceDetails(validInvoices);

            foreach (var invoice in _personInvoices)
                _invoices.Add(new InvoiceRow(invoice));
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
            _overviewMetricTexts[2].Text = canViewOperations ? _personTransactions.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) : "—";
            _overviewMetricTexts[3].Text = canViewOperations ? FormatRial(_personTransactions.Sum(x => x.AmountRial)) : "—";
            _overviewMetricTexts[4].Text = canViewAllocations ? FormatRial(confirmed) : "—";
            _overviewMetricTexts[5].Text = canViewAllocations ? FormatRial(pending) : "—";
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

    private void ApplyInvoiceFilter()
    {
        if (_invoiceGrid.ItemsSource is null) return;
        var year = (_invoiceYearFilter?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var filtered = _invoices.Where(x =>
            (string.IsNullOrWhiteSpace(_invoiceSearch) || x.Search.Contains(_invoiceSearch, StringComparison.CurrentCultureIgnoreCase)) &&
            (!int.TryParse(year, out var y) || x.Year == y)).ToList();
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

    private sealed record InvoiceRow(Guid Id, string TaxNumber, int? Year, string Quarter, string Date, string VatAmount, string Total, string SystemBalance, string Status, string Search)
    {
        public InvoiceRow(Invoice x) : this(x.Id, x.TaxInvoiceNumber, x.FiscalYearJalaliYear, x.FiscalQuarter?.ToString() ?? "—",
            PersianDateFormatter.Format(x.IssueDate), x.VatAmountRial.ToString("N0"), x.TotalAmountRial.ToString("N0"),
            TaxAmountCalculator.AddProportionalVat(x.SystemSettlementBalanceRial, x.BaseAmountRial, x.VatAmountRial).ToString("N0"),
            x.SystemStatus,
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
