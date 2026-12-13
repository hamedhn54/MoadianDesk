using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class JalaliCalendarPage : WorkspacePage
{
    public event Action<Guid, string>? SourceRecordOpenRequested;
    private static readonly string[] MonthNames =
    [
        "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
        "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
    ];
    private static readonly string[] WeekDays =
    ["شنبه", "یکشنبه", "دوشنبه", "سه‌شنبه", "چهارشنبه", "پنجشنبه", "جمعه"];

    private readonly PersianCalendar _calendar = new();
    private readonly Grid _days = new() { Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBlock _monthTitle = new() { FontSize = 21, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") };
    private readonly TextBlock _message = new() { Margin = new Thickness(4, 8, 4, 0), TextWrapping = TextWrapping.Wrap, Foreground = Brush("#526176") };
    private readonly TextBlock _selectedTitle = new() { FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") };
    private readonly TextBlock _daySummary = new() { FontSize = 12, Foreground = Brush("#64748B"), Margin = new Thickness(0, 4, 0, 8) };
    private readonly TextBlock _upcomingText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Brush("#8A4B10") };
    private readonly DataGrid _eventGrid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 38, FontSize = 12, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal };
    private readonly DataGrid _dayGrid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 34, FontSize = 12, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, MinHeight = 185, MaxHeight = 230 };
    private readonly ComboBox _typeFilter = new() { Width = 150, Height = 32, Margin = new Thickness(3) };
    private readonly ComboBox _statusFilter = new() { Width = 150, Height = 32, Margin = new Thickness(3) };
    private readonly ComboBox _personFilter = new() { Width = 190, Height = 32, Margin = new Thickness(3), IsEditable = true, IsTextSearchEnabled = true };
    private readonly TextBox _search = new() { Width = 180, Height = 32, Margin = new Thickness(3), Padding = new Thickness(7, 4, 7, 4) };
    private readonly StackPanel _stats = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _monthPicker = new() { Width = 125, Height = 34, Margin = new Thickness(3), FontSize = 12 };
    private readonly ComboBox _yearPicker = new() { Width = 100, Height = 34, Margin = new Thickness(3), FontSize = 12 };
    private bool _syncingPeriod;
    private readonly Border _calendarCard = new() { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14) };
    private readonly Border _listCard = new() { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14), Visibility = Visibility.Collapsed };
    private readonly List<EventRow> _monthEvents = [];
    private readonly List<EventRow> _allEvents = [];
        private DateOnly _selectedDate;
    private int _year;
    private int _month;
    private bool _listMode;

    public JalaliCalendarPage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brush("#F4F6FA");
        var today = DateTime.Today;
        _selectedDate = DateOnly.FromDateTime(today);
        _year = _calendar.GetYear(today);
        _month = _calendar.GetMonth(today);
        BuildLayout();
        Loaded += async (_, _) => await LoadAsync();
    }

    private void BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(22, 18, 22, 18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel();
        titleStack.Children.Add(new TextBlock { Text = "تقویم مالی", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Brush("#17243A") });
        titleStack.Children.Add(new TextBlock { Text = "پیگیری دریافت‌ها، پرداخت‌ها، چک‌ها و تعهدات مالی شرکت", FontSize = 12, Foreground = Brush("#718096"), Margin = new Thickness(0, 4, 0, 0) });
        heading.Children.Add(titleStack);
        var controls = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        controls.Children.Add(ActionButton("ماه قبل", (_, _) => ChangeMonth(-1)));
        for (var i = 0; i < MonthNames.Length; i++) _monthPicker.Items.Add(MonthNames[i]);
        for (var y = Math.Max(1300, _year - 20); y <= _year + 10; y++) _yearPicker.Items.Add(ToPersianDigits(y.ToString(CultureInfo.InvariantCulture)));
        _monthPicker.SelectedIndex = _month - 1;
        _yearPicker.SelectedItem = ToPersianDigits(_year.ToString(CultureInfo.InvariantCulture));
        _monthPicker.SelectionChanged += (_, _) => ChangePeriodFromPickers();
        _yearPicker.SelectionChanged += (_, _) => ChangePeriodFromPickers();
        controls.Children.Add(_monthPicker);
        controls.Children.Add(_yearPicker);
        controls.Children.Add(ActionButton("امروز", (_, _) => GoToday()));
        controls.Children.Add(ActionButton("ماه بعد", (_, _) => ChangeMonth(1)));
        controls.Children.Add(ActionButton("به‌روزرسانی", async (_, _) => await LoadAsync()));
        controls.Children.Add(ActionButton("نمای فهرستی", (_, _) => SetListMode(true)));
        controls.Children.Add(ActionButton("نمای ماهانه", (_, _) => SetListMode(false)));
        Grid.SetColumn(controls, 1);
        heading.Children.Add(controls);
        root.Children.Add(heading);

        _monthTitle.Margin = new Thickness(0, 0, 0, 10);
        _monthTitle.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(_monthTitle, 1);
        root.Children.Add(_monthTitle);

        ConfigureFilters();
        var filterPanel = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        filterPanel.Children.Add(_typeFilter);
        filterPanel.Children.Add(_statusFilter);
        filterPanel.Children.Add(_personFilter);
        _search.ToolTip = "جست‌وجوی نام شخص، شماره چک یا شناسه عملیات";
        filterPanel.Children.Add(_search);
        var apply = ActionButton("اعمال فیلتر", (_, _) => ApplyFilters());
        filterPanel.Children.Add(apply);
        Grid.SetRow(filterPanel, 2);
        root.Children.Add(filterPanel);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _stats.Children.Add(StatCard("دریافت‌های ماه", "—", "#15803D"));
        _stats.Children.Add(StatCard("پرداخت‌های ماه", "—", "#B45309"));
        _stats.Children.Add(StatCard("چک‌های سررسید ماه", "—", "#2563EB"));
        _stats.Children.Add(StatCard("تعهدات باز", "—", "#B91C1C"));
        Grid.SetRow(_stats, 0);
        body.Children.Add(_stats);

        BuildCalendarCard();
        Grid.SetRow(_calendarCard, 1);
        body.Children.Add(_calendarCard);

        BuildListCard();
        Grid.SetRow(_listCard, 1);
        body.Children.Add(_listCard);

        var detail = new StackPanel { Margin = new Thickness(2, 10, 2, 0) };
        _selectedTitle.Text = $"رویدادهای {FormatDate(_selectedDate)}";
        detail.Children.Add(_selectedTitle);
        detail.Children.Add(_daySummary);
        ConfigureDayGrid();
        detail.Children.Add(_dayGrid);
        detail.Children.Add(_upcomingText);
        Grid.SetRow(detail, 2);
        body.Children.Add(detail);
        Grid.SetRow(body, 3);
        root.Children.Add(body);

        Grid.SetRow(_message, 4);
        root.Children.Add(_message);
        Content = root;

        _eventGrid.MouseDoubleClick += (_, _) => ShowSelectedEvent(_eventGrid);
        _dayGrid.MouseDoubleClick += (_, _) => ShowSelectedEvent(_dayGrid);
    }

    private void ConfigureFilters()
    {
        AddFilter(_typeFilter, "همه رویدادها", "All");
        AddFilter(_typeFilter, "دریافت", "Receipt");
        AddFilter(_typeFilter, "پرداخت", "Payment");
        AddFilter(_typeFilter, "چک دریافتی", "ReceivedCheck");
        AddFilter(_typeFilter, "چک پرداختی", "IssuedCheck");
        AddFilter(_typeFilter, "وصول چک", "ClearedCheck");
        AddFilter(_typeFilter, "چک برگشتی", "BouncedCheck");
        AddFilter(_typeFilter, "تخصیص", "Allocation");
        _typeFilter.SelectedIndex = 0;
        AddFilter(_statusFilter, "همه وضعیت‌ها", "All");
        AddFilter(_statusFilter, "در انتظار", "Pending");
        AddFilter(_statusFilter, "تأییدشده", "Confirmed");
        AddFilter(_statusFilter, "ردشده", "Rejected");
        AddFilter(_statusFilter, "بدون واکنش", "NoResponse");
        AddFilter(_statusFilter, "وصول‌شده", "Cleared");
        AddFilter(_statusFilter, "برگشتی", "Bounced");
        AddFilter(_statusFilter, "باطل‌شده", "Cancelled");
        _statusFilter.SelectedIndex = 0;
        _personFilter.Items.Add(new PersonOption(Guid.Empty, "همه اشخاص"));
        _personFilter.SelectedIndex = 0;
    }

    private static void AddFilter(ComboBox combo, string label, string value) =>
        combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });

    private void BuildCalendarCard()
    {
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var weekHeader = new Grid();
        for (var i = 0; i < 7; i++) weekHeader.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 7; i++)
        {
            var label = new TextBlock { Text = WeekDays[i], HorizontalAlignment = HorizontalAlignment.Center, FontWeight = FontWeights.SemiBold, Foreground = Brush("#64748B"), Margin = new Thickness(2, 5, 2, 8) };
            Grid.SetColumn(label, i);
            weekHeader.Children.Add(label);
        }
        layout.Children.Add(weekHeader);
        for (var i = 0; i < 7; i++) _days.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 6; i++) _days.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_days, 1);
        layout.Children.Add(_days);
        _calendarCard.Child = layout;
    }

    private void BuildListCard()
    {
        AddColumn("تاریخ", "Date", 100);
        AddColumn("نوع رویداد", "Type", 115);
        AddColumn("شخص", "Person", 155);
        AddColumn("شناسه / شماره", "Reference", 130);
        AddColumn("مبلغ (ریال)", "Amount", 125);
        AddColumn("روش", "Method", 100);
        AddColumn("وضعیت", "Status", 105);
        AddColumn("توضیحات", "Notes", new DataGridLength(1, DataGridLengthUnitType.Star));
        _listCard.Child = _eventGrid;
    }

    private void AddColumn(string header, string binding, double width) =>
        _eventGrid.Columns.Add(new DataGridTextColumn { Header = header, Binding = CreateGridBinding(binding), Width = new DataGridLength(width) });

    private void AddColumn(string header, string binding, DataGridLength width) =>
        _eventGrid.Columns.Add(new DataGridTextColumn { Header = header, Binding = CreateGridBinding(binding), Width = width });

    private static System.Windows.Data.Binding CreateGridBinding(string path) =>
        new(path) { StringFormat = path == "Amount" ? "{0:N0}" : null };

    private void ConfigureDayGrid()
    {
        _dayGrid.Columns.Add(new DataGridTextColumn { Header = "نوع رویداد", Binding = new System.Windows.Data.Binding("Kind"), Width = 105 });
        _dayGrid.Columns.Add(new DataGridTextColumn { Header = "شخص", Binding = new System.Windows.Data.Binding("Person"), Width = 140 });
        _dayGrid.Columns.Add(new DataGridTextColumn { Header = "شماره / شناسه", Binding = new System.Windows.Data.Binding("Reference"), Width = 115 });
        _dayGrid.Columns.Add(new DataGridTextColumn { Header = "مبلغ (ریال)", Binding = new System.Windows.Data.Binding("Amount") { StringFormat = "{0:N0}" }, Width = 115 });
        _dayGrid.Columns.Add(new DataGridTextColumn { Header = "وضعیت", Binding = new System.Windows.Data.Binding("Status"), Width = 105 });
        _dayGrid.Columns.Add(new DataGridTextColumn { Header = "توضیحات", Binding = new System.Windows.Data.Binding("Notes"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
    }

    private void ChangeMonth(int offset)
    {
        var target = _month + offset;
        if (target < 1) { _year--; target = 12; }
        else if (target > 12) { _year++; target = 1; }
        _month = target;
        SyncPeriodPickers();
        var days = _calendar.GetDaysInMonth(_year, _month);
        if (_calendar.GetYear(_selectedDate.ToDateTime(TimeOnly.MinValue)) != _year ||
            _calendar.GetMonth(_selectedDate.ToDateTime(TimeOnly.MinValue)) != _month)
            _selectedDate = DateOnly.FromDateTime(_calendar.ToDateTime(_year, _month, Math.Min(1, days), 0, 0, 0, 0));
        _ = LoadAsync();
    }

    private void ChangePeriodFromPickers()
    {
        if (_syncingPeriod || _monthPicker.SelectedIndex < 0 || _yearPicker.SelectedItem is null) return;
        _month = _monthPicker.SelectedIndex + 1;
        var yearText = _yearPicker.SelectedItem.ToString() ?? string.Empty;
        var latinYear = yearText.Replace('۰','0').Replace('۱','1').Replace('۲','2').Replace('۳','3')
            .Replace('۴','4').Replace('۵','5').Replace('۶','6').Replace('۷','7')
            .Replace('۸','8').Replace('۹','9');
        if (!int.TryParse(latinYear, out _year)) return;
        var maxDay = _calendar.GetDaysInMonth(_year, _month);
        var selectedDay = Math.Min(_calendar.GetDayOfMonth(_selectedDate.ToDateTime(TimeOnly.MinValue)), maxDay);
        _selectedDate = DateOnly.FromDateTime(_calendar.ToDateTime(_year, _month, selectedDay, 0, 0, 0, 0));
        _ = LoadAsync();
    }

    private void SyncPeriodPickers()
    {
        _syncingPeriod = true;
        try
        {
            _monthPicker.SelectedIndex = _month - 1;
            var year = ToPersianDigits(_year.ToString(CultureInfo.InvariantCulture));
            if (!_yearPicker.Items.Contains(year)) _yearPicker.Items.Add(year);
            _yearPicker.SelectedItem = year;
        }
        finally { _syncingPeriod = false; }
    }

    private void GoToday()
    {
        var today = DateTime.Today;
        _selectedDate = DateOnly.FromDateTime(today);
        _year = _calendar.GetYear(today);
        _month = _calendar.GetMonth(today);
        SyncPeriodPickers();
        _ = LoadAsync();
    }

    private void SetListMode(bool enabled)
    {
        _listMode = enabled;
        _calendarCard.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        _listCard.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        ApplyFilters();
    }

    private async Task LoadAsync()
    {
        try
        {
            var session = AccessControlContext.Current;
            if (session is not null &&
                !session.HasPermission(CompanyPermission.ViewFinancialOperations) &&
                !session.HasPermission(CompanyPermission.ManageChecks) &&
                !session.HasPermission(CompanyPermission.CreatePayment) &&
                !session.HasPermission(CompanyPermission.CreateReceipt))
                throw new UnauthorizedAccessException("دسترسی مشاهده تقویم مالی برای این کاربر تعریف نشده است.");

            _message.Text = "در حال دریافت اطلاعات شرکت فعال…";
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var firstDate = DateOnly.FromDateTime(_calendar.ToDateTime(_year, _month, 1, 0, 0, 0, 0));
            var lastDate = DateOnly.FromDateTime(_calendar.ToDateTime(_year, _month, _calendar.GetDaysInMonth(_year, _month), 0, 0, 0, 0));

            var voidedIds = await db.FinancialTransactionEvents.AsNoTracking()
                .Where(x => x.EventType == FinancialEventType.Reversed && x.Notes != null &&
                    x.Notes.StartsWith("ابطال عملیات مالی") && x.FinancialTransactionId.HasValue)
                .Select(x => x.FinancialTransactionId!.Value).Distinct().ToListAsync();
            var reversedCheckIds = await db.CheckInstruments.AsNoTracking()
                .Where(x => x.FinancialTransactionId.HasValue &&
                    (x.Status == CheckStatus.Bounced || x.Status == CheckStatus.Cancelled))
                .Select(x => x.FinancialTransactionId!.Value).ToListAsync();

            var transactions = await db.FinancialTransactions.AsNoTracking().Include(x => x.Person)
                .Where(x => x.TransactionDate >= firstDate && x.TransactionDate <= lastDate &&
                    !voidedIds.Contains(x.Id) && !reversedCheckIds.Contains(x.Id))
                .ToListAsync();
            var checks = await db.CheckInstruments.AsNoTracking().Include(x => x.Person).Include(x => x.Events)
                .Where(x => x.DueDate >= firstDate && x.DueDate <= lastDate ||
                    x.ClearedDate >= firstDate && x.ClearedDate <= lastDate ||
                    x.Events.Any(e => e.EffectiveDate >= firstDate && e.EffectiveDate <= lastDate &&
                        (e.EventType == FinancialEventType.Bounced || e.EventType == FinancialEventType.Cleared)))
                .ToListAsync();
            var allocationEvents = await db.FinancialTransactionEvents.AsNoTracking()
                .Include(x => x.FinancialTransaction).ThenInclude(x => x!.Person)
                .Where(x => x.EffectiveDate >= firstDate && x.EffectiveDate <= lastDate &&
                    (x.EventType == FinancialEventType.AllocationCreated || x.EventType == FinancialEventType.AllocationStatusChanged))
                .ToListAsync();

            _monthEvents.Clear();
            foreach (var transaction in transactions)
            {
                _monthEvents.Add(new EventRow(transaction.TransactionDate, transaction.Direction == FinancialTransactionDirection.Receipt ? "دریافت" : "پرداخت",
                    transaction.Person.DisplayName, transaction.Id.ToString("N")[..8], transaction.AmountRial, MethodLabel(transaction.Method),
                    "ثبت‌شده", transaction.Description ?? "عملیات مالی", transaction.Id, "Transaction"));
            }

            foreach (var check in checks.Where(x => x.Status != CheckStatus.Cancelled))
            {
                var kind = check.Direction == CheckDirection.Received ? "چک دریافتی" : "چک پرداختی";
                _monthEvents.Add(new EventRow(check.DueDate, kind, check.Person.DisplayName, check.CheckNumber, check.AmountRial,
                    "چک", CheckLabel(check.Status), $"سررسید چک | صدور: {FormatDate(check.InstrumentDate)}", check.Id, "Check"));
                if (check.ClearedDate.HasValue)
                    _monthEvents.Add(new EventRow(check.ClearedDate.Value, "وصول چک", check.Person.DisplayName, check.CheckNumber,
                        check.AmountRial, "چک", "وصول‌شده", "تاریخ وصول ثبت‌شده", check.Id, "Check"));
                foreach (var evt in check.Events.Where(x => x.EventType == FinancialEventType.Bounced && x.EffectiveDate.HasValue))
                    _monthEvents.Add(new EventRow(evt.EffectiveDate!.Value, "چک برگشتی", check.Person.DisplayName, check.CheckNumber,
                        check.AmountRial, "چک", "برگشتی", evt.Notes ?? "رویداد برگشت چک", check.Id, "Check"));
            }

            foreach (var evt in allocationEvents)
            {
                var status = evt.EventType == FinancialEventType.AllocationCreated ? "در انتظار" : evt.Notes ?? "تغییر وضعیت";
                _monthEvents.Add(new EventRow(evt.EffectiveDate!.Value, "تخصیص", evt.FinancialTransaction?.Person.DisplayName ?? "—",
                    evt.FinancialTransactionId?.ToString("N")[..8] ?? "—", evt.AmountRial, "تخصیص", status,
                    evt.Notes ?? "رویداد تخصیص", evt.FinancialTransactionId ?? Guid.Empty, "Allocation"));
            }

            var people = _monthEvents.Select(x => x.Person).Where(x => x != "—").Distinct(StringComparer.Ordinal).OrderBy(x => x).ToList();
            var oldSelection = (_personFilter.SelectedItem as PersonOption)?.Name;
            _personFilter.Items.Clear();
            _personFilter.Items.Add(new PersonOption(Guid.Empty, "همه اشخاص"));
            foreach (var person in people) _personFilter.Items.Add(new PersonOption(Guid.NewGuid(), person));
            _personFilter.SelectedIndex = 0;
            if (!string.IsNullOrWhiteSpace(oldSelection))
                _personFilter.Text = oldSelection;

            var upcomingStart = DateOnly.FromDateTime(DateTime.Today);
            var upcomingEnd = upcomingStart.AddDays(7);
            var upcoming = await db.CheckInstruments.AsNoTracking().Include(x => x.Person)
                .Where(x => x.Status == CheckStatus.Pending && x.DueDate >= upcomingStart && x.DueDate <= upcomingEnd)
                .OrderBy(x => x.DueDate).ToListAsync();
            _upcomingText.Text = upcoming.Count == 0 ? "در هفت روز آینده چک سررسیدنشده‌ای ثبت نشده است." :
                "سررسیدهای هفت روز آینده: " + string.Join("  |  ", upcoming.Take(6).Select(x => $"{FormatDate(x.DueDate)} · {x.CheckNumber} · {x.AmountRial:N0} ریال · {x.Person.DisplayName}"));

            _monthTitle.Text = $"{MonthNames[_month - 1]} {ToPersianDigits(_year.ToString(CultureInfo.InvariantCulture))}";
            SyncPeriodPickers();
            _selectedTitle.Text = $"رویدادهای {FormatDate(_selectedDate)}";
            UpdateStats(transactions, checks);
            ApplyFilters();
            RenderMonth();
            _message.Text = $"اطلاعات شرکت فعال بارگذاری شد. تعداد رویدادهای این ماه: {_monthEvents.Count:N0}";
        }
        catch (Exception ex)
        {
            _message.Text = $"بارگذاری تقویم انجام نشد: {ex.Message}";
            _eventGrid.ItemsSource = null;
        }
    }

    private void UpdateStats(IReadOnlyCollection<FinancialTransaction> transactions, IReadOnlyCollection<CheckInstrument> checks)
    {
        var receipt = transactions.Where(x => x.Direction == FinancialTransactionDirection.Receipt).ToList();
        var payment = transactions.Where(x => x.Direction == FinancialTransactionDirection.Payment).ToList();
        var dueChecks = checks.Where(x => x.Status == CheckStatus.Pending).ToList();
        var openChecks = checks.Where(x => x.Status == CheckStatus.Pending && x.DueDate >= DateOnly.FromDateTime(DateTime.Today)).ToList();
        SetStat(0, receipt.Count, receipt.Sum(x => (decimal)x.AmountRial));
        SetStat(1, payment.Count, payment.Sum(x => (decimal)x.AmountRial));
        SetStat(2, dueChecks.Count, dueChecks.Sum(x => (decimal)x.AmountRial));
        SetStat(3, openChecks.Count, openChecks.Sum(x => (decimal)x.AmountRial));
    }

    private void SetStat(int index, int count, decimal amount)
    {
        if (_stats.Children[index] is not Border border || border.Child is not StackPanel stack) return;
        var value = stack.Children.OfType<TextBlock>().Last();
        value.Text = $"{count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} مورد · {amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";
    }

    private static Border StatCard(string title, string initial, string accent)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 11, Foreground = Brush("#64748B") });
        stack.Children.Add(new TextBlock { Text = initial, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brush(accent), Margin = new Thickness(0, 5, 0, 0) });
        return new Border { Background = Brushes.White, BorderBrush = Brush("#E0E6EE"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 8, 0), MinWidth = 175, Child = stack };
    }

    private void RenderMonth()
    {
        _days.Children.Clear();
        var first = _calendar.ToDateTime(_year, _month, 1, 0, 0, 0, 0);
        var offset = ((int)first.DayOfWeek + 1) % 7;
        var daysInMonth = _calendar.GetDaysInMonth(_year, _month);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var filtered = FilteredEvents();
        for (var cell = 0; cell < 42; cell++)
        {
            var day = cell - offset + 1;
            var date = day < 1 || day > daysInMonth ? (DateOnly?)null :
                DateOnly.FromDateTime(_calendar.ToDateTime(_year, _month, day, 0, 0, 0, 0));
            var events = date.HasValue ? filtered.Where(x => x.DateValue == date.Value).ToList() : [];
            var selected = date.HasValue && date.Value == _selectedDate;
            var isToday = date.HasValue && date.Value == today;
            var panel = new StackPanel { Margin = new Thickness(3) };
            if (date.HasValue)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = ToPersianDigits(day.ToString(CultureInfo.InvariantCulture)),
                    FontSize = 16, FontWeight = selected || isToday ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = selected ? Brushes.White : Brush("#26364D"), HorizontalAlignment = HorizontalAlignment.Center
                });
                if (events.Count > 0)
                {
                    var summary = events.GroupBy(x => x.Kind).OrderBy(x => x.Key).Take(3)
                        .Select(x => $"{KindDot(x.Key)} {ToPersianDigits(x.Count().ToString(CultureInfo.InvariantCulture))} {x.Key}");
                    panel.Children.Add(new TextBlock { Text = string.Join(Environment.NewLine, summary), FontSize = 10, TextWrapping = TextWrapping.Wrap,
                        Foreground = selected ? Brushes.White : Brush("#526176"), Margin = new Thickness(0, 4, 0, 0), TextAlignment = TextAlignment.Center });
                }
                else panel.Children.Add(new TextBlock { Text = "—", FontSize = 9, Foreground = selected ? Brushes.White : Brush("#CBD5E1"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
            }
            var button = new Button
            {
                Content = panel, IsEnabled = date.HasValue, Margin = new Thickness(2), MinHeight = 82,
                Background = selected ? Brush("#263957") : isToday ? Brush("#E8EFF8") : Brushes.White,
                BorderBrush = selected ? Brush("#263957") : isToday ? Brush("#9DB2CE") : Brush("#EDF0F4"),
                BorderThickness = new Thickness(isToday ? 1.5 : 1), Padding = new Thickness(4), Cursor = date.HasValue ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow,
                ToolTip = date.HasValue ? $"{FormatDate(date.Value)} | {events.Count} رویداد" : null
            };
            if (date.HasValue) button.Click += (_, _) => { _selectedDate = date.Value; RenderMonth(); UpdateDaySummary(); };
            Grid.SetRow(button, cell / 7);
            Grid.SetColumn(button, cell % 7);
            _days.Children.Add(button);
        }
        UpdateDaySummary();
    }

    private void UpdateDaySummary()
    {
        var events = FilteredEvents().Where(x => x.DateValue == _selectedDate).OrderBy(x => x.Kind).ThenBy(x => x.Person).ToList();
        _selectedTitle.Text = $"رویدادهای {FormatDate(_selectedDate)}";
        var receipts = events.Where(x => x.Kind == "دریافت").Sum(x => (decimal)x.Amount);
        var payments = events.Where(x => x.Kind == "پرداخت").Sum(x => (decimal)x.Amount);
        var checks = events.Count(x => x.Kind.Contains("چک", StringComparison.Ordinal));
        _daySummary.Text = events.Count == 0 ? "برای این روز رویداد مالی ثبت نشده است." :
            $"دریافت: {receipts:N0} ریال   |   پرداخت: {payments:N0} ریال   |   رویداد چک: {checks:N0}   |   مجموع رویدادها: {events.Count:N0}";
        _dayGrid.ItemsSource = events;
    }

    private void ApplyFilters()
    {
        var events = FilteredEvents();
        if (_listMode) _eventGrid.ItemsSource = events.OrderBy(x => x.DateValue).ThenBy(x => x.Kind).ToList();
        else _eventGrid.ItemsSource = events.Where(x => x.DateValue == _selectedDate).OrderBy(x => x.Kind).ToList();
        UpdateDaySummary();
        if (_days.Children.Count > 0) RenderMonth();
    }

    private List<EventRow> FilteredEvents()
    {
        var type = (_typeFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var status = (_statusFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var person = _personFilter.Text.Trim();
        var query = _search.Text.Trim();
        return _monthEvents.Where(x =>
            (type == "All" || x.TypeCode == type) &&
            (status == "All" || x.StatusCode == status) &&
            (string.IsNullOrWhiteSpace(person) || person == "همه اشخاص" || x.Person.Contains(person, StringComparison.OrdinalIgnoreCase)) &&
            (string.IsNullOrWhiteSpace(query) || x.Person.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                x.Reference.Contains(query, StringComparison.OrdinalIgnoreCase) || x.Notes.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void ShowSelectedEvent(DataGrid source)
    {
        if (source.SelectedItem is not EventRow row) return;
        var details = $"نوع: {row.Kind}\nتاریخ: {FormatDate(row.DateValue)}\nشخص: {row.Person}\nشناسه: {row.Reference}\nمبلغ: {row.Amount:N0} ریال\nروش: {row.Method}\nوضعیت: {row.Status}\n\n{row.Notes}\n\nشناسه رکورد: {row.RecordId}";
        var result = MessageBox.Show(Window.GetWindow(this), details + "\n\nبرای باز کردن پرونده اصلی این رویداد، «بله» را انتخاب کنید.",
            "جزئیات رویداد مالی", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (result == MessageBoxResult.Yes)
            SourceRecordOpenRequested?.Invoke(row.RecordId, row.TypeCode + "|" + row.Kind);
    }

    private static string KindDot(string kind) => kind switch
    {
        "دریافت" => "+", "پرداخت" => "−", "چک دریافتی" => "○",
        "چک پرداختی" => "□", "وصول چک" => "✓", "چک برگشتی" => "!",
        "تخصیص" => "◆", _ => "·"
    };

    private static string MethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.BankTransfer => "انتقال بانکی",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        FinancialTransactionMethod.Check => "چک",
        _ => "نامشخص"
    };

    private static string CheckLabel(CheckStatus status) => status switch
    {
        CheckStatus.Pending => "در انتظار سررسید",
        CheckStatus.Cleared => "وصول‌شده",
        CheckStatus.Bounced => "برگشتی",
        CheckStatus.Cancelled => "باطل‌شده",
        _ => "نامشخص"
    };

    private static string FormatDate(DateOnly date) => PersianDateFormatter.Format(date);
    private static string ToPersianDigits(string value) => value
        .Replace('0', '۰').Replace('1', '۱').Replace('2', '۲').Replace('3', '۳')
        .Replace('4', '۴').Replace('5', '۵').Replace('6', '۶').Replace('7', '۷')
        .Replace('8', '۸').Replace('9', '۹');

    private static Button ActionButton(string title, RoutedEventHandler action)
    {
        var button = new Button { Content = title, Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(3), Background = Brushes.White, BorderBrush = Brush("#D8E0EA"), Foreground = Brush("#26364D") };
        button.Click += action;
        return button;
    }

    private static SolidColorBrush Brush(string color) => new((Color)ColorConverter.ConvertFromString(color));

    private sealed record EventRow(DateOnly DateValue, string Kind, string Person, string Reference, long Amount,
        string Method, string Status, string Notes, Guid RecordId, string TypeCode)
    {
        public string Date => FormatDate(DateValue);
        public string StatusCode => Status switch
        {
            "در انتظار سررسید" or "در انتظار" => "Pending",
            "تأییدشده" or "تأیید" => "Confirmed",
            "ردشده" or "رد" => "Rejected",
            "بدون واکنش" => "NoResponse",
            "وصول‌شده" => "Cleared",
            "برگشتی" => "Bounced",
            "باطل‌شده" => "Cancelled",
            _ => "Registered"
        };
    }

    private sealed record PersonOption(Guid Id, string Name)
    {
        public override string ToString() => Name;
    }
}