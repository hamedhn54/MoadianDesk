using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public sealed class CheckManagementPage : WorkspacePage
{
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, RowHeight = 34, FontSize = 11, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal };
    private readonly ComboBox _direction = new() { Width = 145, Height = 34, Margin = new Thickness(4) };
    private readonly ComboBox _status = new() { Width = 150, Height = 34, Margin = new Thickness(4) };
    private readonly TextBox _search = new() { Width = 210, Height = 34, Margin = new Thickness(4), Padding = new Thickness(8, 5, 8, 5) };
    private readonly TextBox _actionDate = new() { Width = 125, Height = 34, Margin = new Thickness(4), Padding = new Thickness(8, 5, 8, 5) };
    private readonly TextBlock _message = new() { Margin = new Thickness(4, 8, 4, 0), TextWrapping = TextWrapping.Wrap };
    private List<CheckRow> _rows = [];
    private readonly Guid? _focusCheckId;

    public CheckManagementPage(Guid? focusCheckId = null)
    {
        _focusCheckId = focusCheckId;
        FlowDirection = FlowDirection.RightToLeft;
        BuildLayout();
        _grid.SelectionChanged += (_, _) => UpdateActionDateFromSelection();
        _grid.CurrentCellChanged += (_, _) => UpdateActionDateFromSelection();
        _grid.PreviewMouseLeftButtonDown += (_, e) =>
        {
            var element = e.OriginalSource as DependencyObject;
            while (element is not null && element is not DataGridRow)
                element = System.Windows.Media.VisualTreeHelper.GetParent(element);
            if (element is DataGridRow row && row.Item is CheckRow selected)
            {
                _grid.SelectedItem = selected;
                _actionDate.Text = selected.DueDate;
            }
        };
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
        if (IsLoaded) await LoadAsync();
    }

    private void UpdateActionDateFromSelection()
    {
        if (_grid.SelectedItem is CheckRow selected && !string.IsNullOrWhiteSpace(selected.DueDate))
            _actionDate.Text = selected.DueDate;
    }

    private void BuildLayout()
    {
        var root = new Grid { Margin = new Thickness(4, 8, 4, 8) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _direction.Items.Add(new ComboBoxItem { Content = "همه چک‌ها", Tag = "All" });
        _direction.Items.Add(new ComboBoxItem { Content = "صادرشده", Tag = "Issued" });
        _direction.Items.Add(new ComboBoxItem { Content = "دریافتی", Tag = "Received" });
        _direction.SelectedIndex = 0;
        _status.Items.Add(new ComboBoxItem { Content = "همه وضعیت‌ها", Tag = "All" });
        foreach (var status in Enum.GetValues<CheckStatus>())
            _status.Items.Add(new ComboBoxItem { Content = Label(status), Tag = status.ToString() });
        _status.SelectedIndex = 0;
        _search.ToolTip = "جست‌وجوی شماره چک، شخص یا بانک";
        var apply = new Button { Content = "اعمال فیلتر", Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(4) };
        apply.Click += (_, _) => ApplyFilter();
        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        filters.Children.Add(_direction); filters.Children.Add(_status); filters.Children.Add(_search); filters.Children.Add(apply);
        Grid.SetRow(filters, 0); root.Children.Add(filters);
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        actions.Children.Add(new TextBlock { Text = "تاریخ اقدام (شمسی)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4) });
        _actionDate.Text = FormatDate(DateOnly.FromDateTime(DateTime.Today)); actions.Children.Add(_actionDate);
        AddAction(actions, "ثبت وصول", CheckStatus.Cleared); AddAction(actions, "ثبت برگشت", CheckStatus.Bounced); AddAction(actions, "ابطال چک", CheckStatus.Cancelled);
        var history = new Button { Content = "مشاهده تاریخچه", Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(4) };
        history.Click += async (_, _) => await ShowHistoryAsync(); actions.Children.Add(history);
        Grid.SetRow(actions, 1); root.Children.Add(actions);
        AddColumn("شماره چک", "Number", 130); AddColumn("شخص", "Person", 190); AddColumn("جهت", "Direction", 85);
        AddColumn("مبلغ (ریال)", "Amount", 135); AddColumn("تاریخ صدور", "IssueDate", 105); AddColumn("سررسید", "DueDate", 105);
        AddColumn("بانک", "Bank", 110); AddColumn("وضعیت", "Status", 120);
        Grid.SetRow(_grid, 2); root.Children.Add(_grid); Grid.SetRow(_message, 3); root.Children.Add(_message);
        Content = root;
    }

    private void AddColumn(string header, string binding, double width) =>
        _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(binding), Width = width });

    private void AddAction(Panel panel, string title, CheckStatus target)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(4) };
        button.Click += async (_, _) => await ChangeStatusAsync(target); panel.Children.Add(button);
    }

    private async Task LoadAsync()
    {
        try
        {
            AccessControlContext.Demand(CompanyPermission.ManageChecks);
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var checks = await db.CheckInstruments.AsNoTracking().Include(x => x.Person).ToListAsync();
            _rows = checks.OrderByDescending(x => x.CreatedAtUtc).Select(x => new CheckRow(x.Id, x.CheckNumber,
                x.Person.DisplayName, x.Direction == CheckDirection.Issued ? "صادرشده" : "دریافتی", x.Direction.ToString(),
                x.AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")), FormatDate(x.InstrumentDate),
                FormatDate(x.DueDate), x.BankName ?? "—", Label(x.Status), x.Status)).ToList();
            ApplyFilter();
            if (_focusCheckId.HasValue)
            {
                var target = _rows.FirstOrDefault(x => x.Id == _focusCheckId.Value);
                if (target is not null)
                {
                    _direction.SelectedIndex = 0;
                    _status.SelectedIndex = 0;
                    _search.Clear();
                    ApplyFilter();
                    _grid.SelectedItem = target;
                    _grid.ScrollIntoView(target);
                }
            }
            UpdateActionDateFromSelection();
            _message.Text = $"تعداد چک‌های ثبت‌شده: {_rows.Count:N0}";
        }
        catch (Exception ex) { _message.Text = ex.Message; }
    }

    private void ApplyFilter()
    {
        var direction = (_direction.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var status = (_status.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var query = _search.Text.Trim();
        _grid.ItemsSource = _rows.Where(x => (direction == "All" || x.DirectionCode == direction) &&
            (status == "All" || x.StatusCode.ToString() == status) &&
            (string.IsNullOrWhiteSpace(query) || x.Number.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             x.Person.Contains(query, StringComparison.OrdinalIgnoreCase) || x.Bank.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private async Task ChangeStatusAsync(CheckStatus target)
    {
        try
        {
            AccessControlContext.Demand(CompanyPermission.ManageChecks);
            if (_grid.SelectedItem is not CheckRow selected) throw new InvalidOperationException("ابتدا یک چک را از فهرست انتخاب کنید.");
            if (!TryParseDate(_actionDate.Text, out var date)) throw new InvalidOperationException("تاریخ اقدام شمسی معتبر نیست.");
            if (MessageBox.Show(Window.GetWindow(this), $"آیا وضعیت چک {selected.Number} به «{Label(target)}» تغییر کند؟",
                "تأیید عملیات چک", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await using var db = MoadianDatabase.CreateContext();
            await new FinancialTransactionService(db).ChangeCheckStatusAsync(selected.Id, target, date);
            WorkspacePage.PublishFinancialDataChanged();
            await LoadAsync();
        }
        catch (Exception ex) { _message.Text = ex.Message; }
    }

    private async Task ShowHistoryAsync()
    {
        try
        {
            AccessControlContext.Demand(CompanyPermission.ManageChecks);
            if (_grid.SelectedItem is not CheckRow selected) throw new InvalidOperationException("ابتدا یک چک را انتخاب کنید.");
            await using var db = MoadianDatabase.CreateContext();
            var events = await db.FinancialTransactionEvents.AsNoTracking().Where(x => x.CheckInstrumentId == selected.Id).ToListAsync();
            var history = string.Join(Environment.NewLine, events.OrderBy(x => x.CreatedAtUtc).Select(x =>
                $"{PersianDateFormatter.Format(x.CreatedAtUtc)} | {x.EventType} | {x.AmountRial:N0} ریال" +
                (x.EffectiveDate.HasValue ? $" | تاریخ اثر: {FormatDate(x.EffectiveDate.Value)}" : "") +
                (string.IsNullOrWhiteSpace(x.Notes) ? "" : $" | {x.Notes}")));
            MessageBox.Show(Window.GetWindow(this), string.IsNullOrWhiteSpace(history) ? "برای این چک رویدادی ثبت نشده است." : history,
                "تاریخچه چک", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { _message.Text = ex.Message; }
    }

    private static string Label(CheckStatus status) => status switch
    {
        CheckStatus.Pending => "در انتظار سررسید", CheckStatus.Cleared => "وصول‌شده",
        CheckStatus.Bounced => "برگشتی", CheckStatus.Cancelled => "باطل‌شده", _ => "نامشخص"
    };
    private static string FormatDate(DateOnly date) => PersianDateFormatter.Format(date);
    private static bool TryParseDate(string value, out DateOnly date)
    {
        date = default;
        var normalized = (value ?? "").Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9");
        var parts = normalized.Split('/', '-', '.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var y) || !int.TryParse(parts[1], out var m) || !int.TryParse(parts[2], out var d)) return false;
        try { date = DateOnly.FromDateTime(new PersianCalendar().ToDateTime(y, m, d, 0, 0, 0, 0)); return true; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
    private sealed record CheckRow(Guid Id, string Number, string Person, string Direction, string DirectionCode,
        string Amount, string IssueDate, string DueDate, string Bank, string Status, CheckStatus StatusCode);
}
