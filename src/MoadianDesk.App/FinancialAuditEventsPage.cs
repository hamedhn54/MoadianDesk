using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class FinancialAuditEventsPage : WorkspacePage
{
    private readonly TextBox _search = new() { Width = 260, Height = 34, Margin = new Thickness(4), Padding = new Thickness(7), ToolTip = "جست‌وجو بر اساس شخص، شماره چک، شناسه عملیات یا شرح" };
    private readonly ComboBox _type = new() { Width = 190, Height = 34, Margin = new Thickness(4), Padding = new Thickness(6) };
    private readonly TextBox _from = new() { Width = 112, Height = 34, Margin = new Thickness(4), Padding = new Thickness(7), ToolTip = "از تاریخ شمسی" };
    private readonly TextBox _to = new() { Width = 112, Height = 34, Margin = new Thickness(4), Padding = new Thickness(7), ToolTip = "تا تاریخ شمسی" };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 36, FontSize = 11 };
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.DimGray, VerticalAlignment = VerticalAlignment.Center };
    private List<EventRow> _rows = [];
    private bool _loaded;

    public FinancialAuditEventsPage()
    {
        FlowDirection = FlowDirection.RightToLeft;
        var root = new Grid { Margin = new Thickness(12, 10, 12, 10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        _type.Items.Add(new ComboBoxItem { Content = "همه رویدادها", Tag = "All" });
        AddType(FinancialEventType.Created, "ثبت عملیات");
        AddType(FinancialEventType.Updated, "ویرایش عملیات");
        AddType(FinancialEventType.Cleared, "وصول چک");
        AddType(FinancialEventType.Bounced, "برگشت چک");
        AddType(FinancialEventType.Reversed, "ابطال / معکوس‌سازی");
        AddType(FinancialEventType.AllocationCreated, "ایجاد تخصیص");
        AddType(FinancialEventType.AllocationReversed, "برگشت تخصیص");
        AddType(FinancialEventType.AllocationStatusChanged, "تغییر وضعیت تخصیص");
        _type.SelectedIndex = 0;
        var refresh = new Button { Content = "به‌روزرسانی و اعمال فیلتر", Padding = new Thickness(15, 7, 15, 7), Margin = new Thickness(4) };
        refresh.Click += async (_, _) => await LoadAsync();
        filters.Children.Add(_type); filters.Children.Add(_search); filters.Children.Add(_from); filters.Children.Add(_to); filters.Children.Add(refresh);
        root.Children.Add(filters);

        _grid.Columns.Add(Column("تاریخ و زمان", "Date", 155));
        _grid.Columns.Add(Column("رویداد", "Event", 145));
        _grid.Columns.Add(Column("شخص / شرکت", "Person", 170));
        _grid.Columns.Add(Column("شناسه / شماره مرجع", "Reference", 180));
        _grid.Columns.Add(Column("مبلغ (ریال)", "Amount", 135));
        _grid.Columns.Add(Column("تاریخ اثر", "EffectiveDate", 110));
        _grid.Columns.Add(new DataGridTextColumn { Header = "شرح", Binding = new System.Windows.Data.Binding("Notes"), Width = new DataGridLength(3, DataGridLengthUnitType.Star) });
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);
        _status.Margin = new Thickness(4, 8, 4, 0);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await LoadAsync();
        };
    }

    private void AddType(FinancialEventType type, string label) =>
        _type.Items.Add(new ComboBoxItem { Content = label, Tag = type.ToString() });

    private static DataGridTextColumn Column(string header, string binding, double width) =>
        new() { Header = header, Binding = new System.Windows.Data.Binding(binding), Width = width };

    private async Task LoadAsync()
    {
        try
        {
            var session = AccessControlContext.Current;
            var canViewFinance = session is null || session.HasPermission(CompanyPermission.ViewFinancialOperations);
            var canViewChecks = session is null || session.HasPermission(CompanyPermission.ManageChecks);
            var canViewAllocations = session is null || session.HasPermission(CompanyPermission.ViewAllocations) ||
                                     session.HasPermission(CompanyPermission.ManageAllocations);
            if (!canViewFinance && !canViewChecks && !canViewAllocations)
            {
                _status.Text = "مجوز مشاهده سوابق مالی برای این کاربر صادر نشده است.";
                return;
            }

            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            IQueryable<FinancialTransactionEvent> eventQuery = db.FinancialTransactionEvents.AsNoTracking();
            if (!canViewChecks)
                eventQuery = eventQuery.Where(x => !x.CheckInstrumentId.HasValue &&
                    x.EventType != FinancialEventType.Cleared && x.EventType != FinancialEventType.Bounced);
            if (!canViewAllocations)
                eventQuery = eventQuery.Where(x => x.EventType != FinancialEventType.AllocationCreated &&
                    x.EventType != FinancialEventType.AllocationReversed && x.EventType != FinancialEventType.AllocationStatusChanged);
            if (!canViewFinance)
            {
                if (canViewChecks && canViewAllocations)
                    eventQuery = eventQuery.Where(x => x.CheckInstrumentId.HasValue ||
                        x.EventType == FinancialEventType.Cleared || x.EventType == FinancialEventType.Bounced ||
                        x.EventType == FinancialEventType.AllocationCreated || x.EventType == FinancialEventType.AllocationReversed ||
                        x.EventType == FinancialEventType.AllocationStatusChanged);
                else if (canViewChecks)
                    eventQuery = eventQuery.Where(x => x.CheckInstrumentId.HasValue ||
                        x.EventType == FinancialEventType.Cleared || x.EventType == FinancialEventType.Bounced);
                else if (canViewAllocations)
                    eventQuery = eventQuery.Where(x => x.EventType == FinancialEventType.AllocationCreated ||
                        x.EventType == FinancialEventType.AllocationReversed || x.EventType == FinancialEventType.AllocationStatusChanged);
            }
            var events = await eventQuery
                .Include(x => x.FinancialTransaction).ThenInclude(x => x!.Person)
                .Include(x => x.CheckInstrument).ThenInclude(x => x!.Person)
                .ToListAsync();

            static bool IsCheckEvent(FinancialTransactionEvent item) =>
                item.CheckInstrumentId.HasValue || item.EventType is FinancialEventType.Cleared or FinancialEventType.Bounced;
            _rows = events.OrderByDescending(x => x.CreatedAtUtc)
                .Select(x =>
                {
                    var isCheck = IsCheckEvent(x);
                    var canSeeCheckDetails = !isCheck || canViewChecks;
                    var personName = x.FinancialTransaction?.Person?.DisplayName ?? x.CheckInstrument?.Person?.DisplayName ?? "—";
                    var reference = canSeeCheckDetails
                        ? x.CheckInstrument?.CheckNumber ?? x.FinancialTransactionId?.ToString("N") ?? "—"
                        : "جزئیات محدود";
                    var notes = canSeeCheckDetails ? x.Notes ?? "—" : "جزئیات چک نیازمند مجوز مدیریت چک است.";
                    return new EventRow(
                        PersianDateFormatter.Format(x.CreatedAtUtc),
                        EventLabel(x.EventType), personName, reference,
                        x.AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")),
                        x.EffectiveDate.HasValue ? PersianDateFormatter.Format(x.EffectiveDate.Value) : "—",
                        notes, x.CreatedAtUtc, x.EventType.ToString(), personName,
                        reference, x.AmountRial, notes);
                }).ToList();
            await ApplyFiltersAsync();
        }
        catch (Exception ex)
        {
            _status.Text = "بارگذاری رویدادهای حسابرسی ناموفق بود: " + ex.Message;
        }
    }

    private Task ApplyFiltersAsync()
    {
        if (!string.IsNullOrWhiteSpace(_from.Text) && !TryParseDate(_from.Text, out _))
        {
            _status.Text = "تاریخ شروع شمسی معتبر نیست.";
            return Task.CompletedTask;
        }
        if (!string.IsNullOrWhiteSpace(_to.Text) && !TryParseDate(_to.Text, out _))
        {
            _status.Text = "تاریخ پایان شمسی معتبر نیست.";
            return Task.CompletedTask;
        }
        DateOnly? from = TryParseDate(_from.Text, out var fromValue) ? fromValue : null;
        DateOnly? to = TryParseDate(_to.Text, out var toValue) ? toValue : null;
        if (from.HasValue && to.HasValue && from.Value > to.Value)
        {
            _status.Text = "تاریخ شروع نمی‌تواند بعد از تاریخ پایان باشد.";
            return Task.CompletedTask;
        }

        var type = (_type.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        var search = _search.Text.Trim();
        var filtered = _rows.Where(x =>
        {
            if (type != "All" && x.TypeFilter != type) return false;
            var eventDate = DateOnly.FromDateTime(x.CreatedAt.LocalDateTime);
            if (from.HasValue && eventDate < from.Value) return false;
            if (to.HasValue && eventDate > to.Value) return false;
            if (search.Length > 0 &&
                !x.PersonSearch.Contains(search, StringComparison.CurrentCultureIgnoreCase) &&
                !x.ReferenceSearch.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !x.NotesSearch.Contains(search, StringComparison.CurrentCultureIgnoreCase) &&
                !x.AmountRial.ToString(CultureInfo.InvariantCulture).Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !x.AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")).Contains(search, StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }).ToList();
        _grid.ItemsSource = filtered;
        _status.Text = $"نمایش {filtered.Count:N0} رویداد از مجموع {_rows.Count:N0} رویداد قابل مشاهده.";
        return Task.CompletedTask;
    }

    private static string EventLabel(FinancialEventType type) => type switch
    {
        FinancialEventType.Created => "ثبت عملیات",
        FinancialEventType.Updated => "ویرایش عملیات",
        FinancialEventType.Cleared => "وصول چک",
        FinancialEventType.Bounced => "برگشت چک",
        FinancialEventType.Reversed => "ابطال / معکوس‌سازی",
        FinancialEventType.AllocationCreated => "ایجاد تخصیص",
        FinancialEventType.AllocationReversed => "برگشت تخصیص",
        FinancialEventType.AllocationStatusChanged => "تغییر وضعیت تخصیص",
        _ => "رویداد مالی"
    };

    private static bool TryParseDate(string? value, out DateOnly date)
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

    private sealed record EventRow(string Date, string Event, string Person, string Reference, string Amount,
        string EffectiveDate, string Notes, DateTimeOffset CreatedAt, string TypeFilter, string PersonSearch,
        string ReferenceSearch, long AmountRial, string NotesSearch);
}
