using System.Globalization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public sealed class InvoiceAllocationWorkspacePage : WorkspacePage
{
    private readonly ComboBox _direction = new() { Height = 36, MinWidth = 160, Margin = new Thickness(4) };
    private readonly ComboBox _person = new() { Height = 36, MinWidth = 220, Margin = new Thickness(4), IsEditable = true, IsTextSearchEnabled = false, StaysOpenOnEdit = true, DisplayMemberPath = "DisplayName", SelectedValuePath = "Id" };
    private readonly ComboBox _invoice = new() { Height = 36, MinWidth = 320, Margin = new Thickness(4), DisplayMemberPath = "DisplayLabel", SelectedValuePath = "Id" };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, CanUserDeleteRows = false, IsReadOnly = false, RowHeight = 38, FontSize = 12, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal };
    private readonly TextBlock _invoiceBalance = new() { FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Brush("#1D8069") };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#718096"), VerticalAlignment = VerticalAlignment.Center };
    private readonly List<TransactionAllocationRow> _rows = [];
    private bool _ready;
    private bool _loading;
    private bool _suppressPersonFilter;
    private ICollectionView? _peopleView;

    public InvoiceAllocationWorkspacePage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brush("#F4F6FA");
        BuildLayout();
        _person.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(Person_TextChanged));
        Loaded += async (_, _) =>
        {
            if (_ready) return;
            _ready = true;
            await LoadPeopleAsync();
        };
    }

    private void BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(22, 18, 22, 16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        heading.Children.Add(new TextBlock { Text = "تخصیص چند عملیات به یک صورتحساب", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") });
        heading.Children.Add(new TextBlock { Text = "صورتحساب را انتخاب کنید، ظرفیت آزاد عملیات همان شخص را بررسی کنید و مبالغ را به‌صورت گروهی تخصیص دهید.", FontSize = 11, Foreground = Brush("#718096"), Margin = new Thickness(0, 5, 0, 0) });
        root.Children.Add(heading);

        var selectors = new Border { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 12) };
        var selectorGrid = new Grid();
        selectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        selectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
        selectorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        AddSelector(selectorGrid, "نوع عملیات", _direction, 0);
        AddSelector(selectorGrid, "شخص / شرکت", _person, 1);
        AddSelector(selectorGrid, "صورتحساب مقصد", _invoice, 2);
        selectors.Child = selectorGrid;
        Grid.SetRow(selectors, 1);
        root.Children.Add(selectors);

        var balanceCard = new Border { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12) };
        var balancePanel = new StackPanel();
        balancePanel.Children.Add(new TextBlock { Text = "مانده آزاد صورتحساب پس از کسر تخصیص‌های در انتظار واکنش و بدون پاسخ", FontSize = 10, Foreground = Brush("#718096") });
        balancePanel.Children.Add(_invoiceBalance);
        balanceCard.Child = balancePanel;
        Grid.SetRow(balanceCard, 2);
        root.Children.Add(balanceCard);

        var tableCard = new Border { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 12) };
        var tableLayout = new Grid();
        tableLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tableLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        tableLayout.Children.Add(new TextBlock { Text = "عملیات مالی قابل تخصیص — مبالغ پیشنهادی را پیش از ثبت بازبینی کنید", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brush("#26364D"), Margin = new Thickness(4, 4, 4, 10) });
        _grid.Columns.Add(Column("تاریخ", "DateLabel", 105));
        _grid.Columns.Add(Column("روش", "MethodLabel", 115));
        _grid.Columns.Add(Column("مبلغ عملیات (ریال)", "AmountLabel", 145));
        _grid.Columns.Add(Column("ظرفیت آزاد (ریال)", "FreeLabel", 150));
        var amountEditor = new FrameworkElementFactory(typeof(TextBox));
        amountEditor.SetBinding(TextBox.TextProperty, new Binding(nameof(TransactionAllocationRow.AllocationAmountText))
        {
            UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged
        });
        amountEditor.SetValue(AmountTextBoxBehavior.IsEnabledProperty, true);
        amountEditor.SetValue(TextBox.BackgroundProperty, Brush("#FFF4D9"));
        amountEditor.SetValue(TextBox.BorderBrushProperty, Brush("#D5A33B"));
        amountEditor.SetValue(TextBox.BorderThicknessProperty, new Thickness(1));
        amountEditor.SetValue(TextBox.PaddingProperty, new Thickness(7, 4, 7, 4));
        amountEditor.SetValue(TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center);
        amountEditor.SetValue(FrameworkElement.ToolTipProperty, "مبلغ را به‌صورت دستی وارد کنید؛ این خانه قابل ویرایش است.");
        var amountColumn = new DataGridTemplateColumn
        {
            Header = "مبلغ تخصیص جدید (ریال)",
            CellTemplate = new DataTemplate { VisualTree = amountEditor },
            Width = 190
        };
        _grid.Columns.Add(amountColumn);
        _grid.ItemsSource = _rows;
        Grid.SetRow(_grid, 1);
        tableLayout.Children.Add(_grid);
        tableCard.Child = tableLayout;
        Grid.SetRow(tableCard, 3);
        root.Children.Add(tableCard);

        var footer = new Grid();
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(_status);
        var suggest = new Button { Content = "پیشنهاد تخصیص هوشمند", Padding = new Thickness(15, 9, 15, 9), Margin = new Thickness(6, 0, 6, 0), Background = Brush("#E8EFF8"), BorderBrush = Brush("#C7D5E7"), Foreground = Brush("#263957") };
        suggest.Click += (_, _) => SuggestAllocations();
        Grid.SetColumn(suggest, 1);
        footer.Children.Add(suggest);
        var save = new Button { Content = "ثبت تخصیص گروهی", Padding = new Thickness(18, 9, 18, 9), Margin = new Thickness(6, 0, 6, 0), Background = Brush("#17243A"), BorderThickness = new Thickness(0), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        save.Click += async (_, _) => await SaveAsync();
        Grid.SetColumn(save, 2);
        footer.Children.Add(save);
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        Content = root;

        _direction.Items.Add(new ComboBoxItem { Content = "پرداخت به تأمین‌کننده", Tag = "Payment" });
        _direction.Items.Add(new ComboBoxItem { Content = "دریافت از مشتری", Tag = "Receipt" });
        _direction.SelectedIndex = 0;
        _direction.SelectionChanged += async (_, _) => { if (_ready && !_loading) await LoadPeopleAsync(); };
        _person.SelectionChanged += Person_SelectionChanged;
        _invoice.SelectionChanged += async (_, _) => { if (_ready && !_loading) await LoadTransactionsAsync(); };
    }

    private static void AddSelector(Grid grid, string label, Control control, int column)
    {
        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 10, Foreground = Brush("#718096"), Margin = new Thickness(2, 0, 2, 5) });
        panel.Children.Add(control);
        Grid.SetColumn(panel, column);
        grid.Children.Add(panel);
    }

    private async Task LoadPeopleAsync()
    {
        List<PersonChoice> people;
        _loading = true;
        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var role = Direction == FinancialTransactionDirection.Payment ? PersonRoleType.Supplier : PersonRoleType.Customer;
            people = await db.Persons.AsNoTracking().Where(p => p.Roles.Any(r => r.Role == role))
                .OrderBy(p => p.DisplayName).Select(p => new PersonChoice { Id = p.Id, DisplayName = p.DisplayName }).ToListAsync();
            _peopleView = CollectionViewSource.GetDefaultView(people);
            _person.ItemsSource = _peopleView;
            _person.SelectedIndex = -1;
            _person.Text = string.Empty;
        }
        finally { _loading = false; }
        _invoice.ItemsSource = null;
        _rows.Clear();
        _status.Text = people.Count == 0
            ? "برای این جهت عملیاتی شخصی ثبت نشده است."
            : "شخص را جست‌وجو و از فهرست نتایج انتخاب کنید.";
    }

    private async void Person_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        if (_person.SelectedItem is PersonChoice selected)
        {
            _suppressPersonFilter = true;
            if (_peopleView is not null) _peopleView.Filter = null;
            _person.Text = selected.DisplayName;
            _suppressPersonFilter = false;
        }
        await LoadInvoicesAsync();
    }

    private void Person_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressPersonFilter || _loading || _peopleView is null) return;
        var search = _person.Text?.Trim() ?? string.Empty;
        if (_person.SelectedItem is PersonChoice selected &&
            !string.Equals(search, selected.DisplayName, StringComparison.CurrentCulture))
        {
            _suppressPersonFilter = true;
            _person.SelectedIndex = -1;
            _person.Text = search;
            _suppressPersonFilter = false;
        }
        _peopleView.Filter = item => item is PersonChoice person &&
            (search.Length == 0 || person.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        _peopleView.Refresh();
        _person.IsDropDownOpen = true;
    }

    private FinancialTransactionDirection Direction =>
        (_direction.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Receipt"
            ? FinancialTransactionDirection.Receipt : FinancialTransactionDirection.Payment;

    private async Task LoadInvoicesAsync()
    {
        _rows.Clear();
        _invoiceBalance.Text = "—";
        if (_person.SelectedValue is not Guid personId) return;
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var direction = Direction == FinancialTransactionDirection.Payment ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.PersonId == personId && i.Direction == direction && i.InternalBalanceRial > 0 &&
                i.SystemSettlementBalanceRial > 0 && i.IsEligibleForDefinitiveBalance &&
                !i.IsRejected && !i.IsVoided && !i.IsAwaitingResponse)
            .OrderBy(i => i.IssueDate).ToListAsync();
        var ids = invoices.Select(i => i.Id).ToList();
        var reservations = await db.PaymentAllocations.AsNoTracking()
            .Where(a => ids.Contains(a.InvoiceId) && !a.IsFinanciallyReversed &&
                (a.SystemStatus == AllocationSystemStatus.Pending || a.SystemStatus == AllocationSystemStatus.NoResponse))
            .GroupBy(a => a.InvoiceId).Select(g => new { InvoiceId = g.Key, Amount = g.Sum(x => x.AmountRial) })
            .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount);
        var choices = invoices.Select(i =>
        {
            var reserved = reservations.TryGetValue(i.Id, out var value) ? value : 0;
            var available = Math.Max(0, i.InternalBalanceRial - reserved);
            return new InvoiceChoice
            {
                Id = i.Id, AvailableRial = available,
                DisplayLabel = $"{i.TaxInvoiceNumber} | مانده آزاد {available:N0} ریال"
            };
        }).Where(x => x.AvailableRial > 0).ToList();
        _loading = true;
        try { _invoice.ItemsSource = choices; _invoice.SelectedIndex = choices.Count > 0 ? 0 : -1; }
        finally { _loading = false; }
        if (choices.Count > 0) await LoadTransactionsAsync();
        else { _rows.Clear(); _status.Text = "صورتحساب واجد شرایط با ظرفیت آزاد برای تخصیص وجود ندارد."; }
    }

    private async Task LoadTransactionsAsync()
    {
        _rows.Clear();
        if (_person.SelectedValue is not Guid personId || _invoice.SelectedValue is not Guid invoiceId) return;
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var direction = Direction;
        var voidedIds = (await db.FinancialTransactionEvents.AsNoTracking()
            .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
            .Select(e => e.FinancialTransactionId!.Value).ToListAsync()).ToHashSet();
        var transactions = await db.FinancialTransactions.AsNoTracking().Include(x => x.Allocations)
            .Where(x => x.PersonId == personId && x.Direction == direction)
            .ToListAsync();
        // SQLite cannot translate DateTimeOffset ordering. Materialize first, then sort in memory.
        transactions = transactions.OrderBy(x => x.TransactionDate).ThenBy(x => x.CreatedAtUtc).ToList();
        var checkIds = transactions.Where(x => x.Method == FinancialTransactionMethod.Check).Select(x => x.Id).ToList();
        var clearedCheckIds = await db.CheckInstruments.AsNoTracking()
            .Where(x => x.FinancialTransactionId.HasValue && checkIds.Contains(x.FinancialTransactionId.Value) && x.Status == CheckStatus.Cleared)
            .Select(x => x.FinancialTransactionId!.Value).ToListAsync();
        var choices = transactions.Where(x => !voidedIds.Contains(x.Id) &&
            (x.Method != FinancialTransactionMethod.Check || clearedCheckIds.Contains(x.Id)))
            .Select(x =>
            {
                var free = FinancialAllocationCapacity.CalculateFreeAmount(x.AmountRial,
                    x.Allocations.Select(a => new AllocationCapacityEntry(a.AmountRial, a.SystemStatus, a.IsFinanciallyReversed)));
                return new TransactionAllocationRow
                {
                    Id = x.Id, DateLabel = PersianDateFormatter.Format(x.TransactionDate), DateSort = x.TransactionDate,
                    MethodLabel = MethodLabel(x.Method), AmountRial = x.AmountRial,
                    FreeRial = free, AmountLabel = FormatRial(x.AmountRial),
                    FreeLabel = FormatRial(free), AllocationAmountText = "0"
                };
            }).Where(x => x.FreeRial > 0).ToList();
        _rows.AddRange(choices);
        var invoice = (InvoiceChoice)_invoice.SelectedItem;
        _invoiceBalance.Text = FormatRial(invoice.AvailableRial);
        _status.Text = $"{_rows.Count:N0} عملیات دارای ظرفیت آزاد برای این صورتحساب وجود دارد.";
        UpdateSummary();
    }

    private void SuggestAllocations()
    {
        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_invoice.SelectedItem is not InvoiceChoice invoice) return;
        var remaining = invoice.AvailableRial;
        foreach (var row in _rows.OrderBy(x => x.DateSort))
        {
            var amount = Math.Min(row.FreeRial, remaining);
            row.AllocationAmountText = amount.ToString("N0", CultureInfo.InvariantCulture);
            remaining -= amount;
        }
        _grid.Items.Refresh();
        UpdateSummary("پیشنهاد بر اساس قدیمی‌ترین عملیات محاسبه شد؛ مبالغ را پیش از ثبت بازبینی کنید.");
    }

    private void UpdateSummary(string? prefix = null)
    {
        if (_invoice.SelectedItem is not InvoiceChoice invoice)
        {
            _status.Text = prefix ?? "ابتدا صورتحساب مقصد را انتخاب کنید.";
            return;
        }
        long proposed = 0;
        long totalFreeTransactions = 0;
        var invalid = false;
        var exceedsTransaction = false;
        foreach (var row in _rows)
        {
            totalFreeTransactions += row.FreeRial;
            if (!TryParseRial(row.AllocationAmountText, out var amount) || amount < 0) { invalid = true; continue; }
            proposed += amount;
            if (amount > row.FreeRial) exceedsTransaction = true;
        }
        var remaining = invoice.AvailableRial - proposed;
        var message = $"سبد تخصیص: {FormatRial(proposed)} | مانده آزاد صورتحساب: {FormatRial(invoice.AvailableRial)} | مانده پس از سبد: {FormatRial(Math.Max(0, remaining))} | ظرفیت آزاد عملیات: {FormatRial(totalFreeTransactions)}";
        if (invalid) message += " | مبلغ نامعتبر";
        if (exceedsTransaction) message += " | تجاوز از ظرفیت یک یا چند عملیات";
        if (remaining < 0) message += " | مجموع سبد از مانده صورتحساب بیشتر است";
        _status.Text = string.IsNullOrWhiteSpace(prefix) ? message : $"{prefix}  {message}";
    }

    private async Task SaveAsync()
    {
        try
        {
            _grid.CommitEdit(DataGridEditingUnit.Cell, true);
            _grid.CommitEdit(DataGridEditingUnit.Row, true);
            if (_invoice.SelectedValue is not Guid invoiceId) throw new InvalidOperationException("ابتدا صورتحساب مقصد را انتخاب کنید.");
            var inputs = _rows.Select(x =>
            {
                if (!TryParseRial(x.AllocationAmountText, out var amount) || amount < 0)
                    throw new InvalidOperationException("یکی از مبالغ تخصیص معتبر نیست.");
                return new FinancialTransactionAllocationInput(x.Id, amount);
            }).Where(x => x.AmountRial > 0).ToList();
            if (inputs.Count == 0) throw new InvalidOperationException("برای حداقل یک عملیات مبلغ تخصیص وارد کنید.");
            await using var db = MoadianDatabase.CreateContext();
            await new FinancialTransactionService(db).AllocateTransactionsToInvoiceAsync(invoiceId, inputs);
            WorkspacePage.PublishFinancialDataChanged();
            MessageBox.Show(Window.GetWindow(this), "تخصیص‌های گروهی با موفقیت ثبت شدند.", "ثبت موفق", MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadInvoicesAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "ثبت تخصیص ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static DataGridTextColumn Column(string header, string binding, double width) =>
        new() { Header = header, Binding = new Binding(binding), Width = width, IsReadOnly = true };

    private static string MethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.Check => "چک وصول‌شده",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.BankTransfer => "حواله بانکی",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => method.ToString()
    };

    private static string FormatRial(long amount) => amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) + " ریال";

    private static bool TryParseRial(string? value, out long amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9")
            .Replace("٠","0").Replace("١","1").Replace("٢","2").Replace("٣","3").Replace("٤","4")
            .Replace("٥","5").Replace("٦","6").Replace("٧","7").Replace("٨","8").Replace("٩","9")
            .Replace(",", "").Replace("٬", "").Trim();
        return long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out amount);
    }

    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));

    private sealed class PersonChoice { public Guid Id { get; init; } public string DisplayName { get; init; } = ""; }
    private sealed class InvoiceChoice { public Guid Id { get; init; } public long AvailableRial { get; init; } public string DisplayLabel { get; init; } = ""; }
    private sealed class TransactionAllocationRow
    {
        public Guid Id { get; init; }
        public string DateLabel { get; init; } = "";
        public DateOnly DateSort { get; init; }
        public string MethodLabel { get; init; } = "";
        public long AmountRial { get; init; }
        public long FreeRial { get; init; }
        public string AmountLabel { get; init; } = "";
        public string FreeLabel { get; init; } = "";
        public string AllocationAmountText { get; set; } = "0";
    }
}
