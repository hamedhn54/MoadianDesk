using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public partial class AllocationManagementPage : WorkspacePage
{
    private readonly ObservableCollection<AllocationRow> _rows = [];
    private readonly List<AllocationRow> _allRows = [];
    private bool _ready;
    private bool _loading;

    public AllocationManagementPage()
    {
        InitializeComponent();
        AllocationsGrid.ItemsSource = _rows;
        if (AccessControlContext.Current is { } session)
        {
            if (!session.HasPermission(CompanyPermission.ViewAllocations) &&
                !session.HasPermission(CompanyPermission.ManageAllocations))
                throw new UnauthorizedAccessException("دسترسی مشاهده تخصیص‌ها به کاربر داده نشده است.");
            if (!session.HasPermission(CompanyPermission.ManageAllocations))
            {
                if (AllocationsGrid.Columns.Count > 8)
                {
                    AllocationsGrid.Columns[7].Visibility = Visibility.Collapsed;
                    AllocationsGrid.Columns[8].Visibility = Visibility.Collapsed;
                }
                StatusNoteTextBox.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
        WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
        if (_ready) return;
        _ready = true;
        await LoadAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e)
    {
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
        _ready = false;
    }

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (IsLoaded) await LoadAsync();
    }

    private void ColumnFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || sender is not TextBox box || box.Tag is not string key) return;
        ApplyTextFilter(key, box.Text);
    }

    private void ColumnChoiceFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading || sender is not ComboBox combo || combo.Tag is not string key) return;
        var item = combo.SelectedItem as ComboBoxItem;
        var value = key is "Direction" or "InvoiceType" ? item?.Content?.ToString() : item?.Tag?.ToString();
        if (value == "همه") value = "";
        ApplyChoiceFilter(key, value);
    }

    private void ApplyTextFilter(string key, string? value)
    {
        _textFilters[key] = value?.Trim() ?? "";
        ApplyFilters();
    }

    private void ApplyChoiceFilter(string key, string? value)
    {
        _choiceFilters[key] = value ?? "";
        ApplyFilters();
    }

    private readonly Dictionary<string, string> _textFilters = new();
    private readonly Dictionary<string, string> _choiceFilters = new();

    private void ApplyFilters()
    {
        var filtered = _allRows.Where(row =>
            Matches(row.TransactionDateLabel, "Date") &&
            Matches(row.PersonName, "Person") &&
            Matches(row.InvoiceNumber, "Invoice") &&
            Matches(row.AmountLabel, "Amount") &&
            Matches(row.MethodLabel, "Method") &&
            Matches(row.DirectionLabel, "Direction", true) &&
            Matches(row.InvoiceTypeLabel, "InvoiceType", true) &&
            MatchesStatus(row.Status, "Status") &&
            MatchesStatus(row.SelectedStatus, "SelectedStatus")).ToList();

        _rows.Clear();
        foreach (var row in filtered) _rows.Add(row);
        StatusText.Text = $"{_rows.Count:N0} از {_allRows.Count:N0} تخصیص نمایش داده شد.";
    }

    private bool Matches(string source, string key, bool choice = false)
    {
        var filter = choice
            ? _choiceFilters.GetValueOrDefault(key, "")
            : _textFilters.GetValueOrDefault(key, "");
        return string.IsNullOrWhiteSpace(filter) || source.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesStatus(AllocationSystemStatus status, string key)
    {
        var filter = _choiceFilters.GetValueOrDefault(key, "");
        return string.IsNullOrWhiteSpace(filter) ||
            Enum.TryParse<AllocationSystemStatus>(filter, out var selected) && status == selected;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            if (AccessControlContext.Current is { } session &&
                !session.HasPermission(CompanyPermission.ViewAllocations) &&
                !session.HasPermission(CompanyPermission.ManageAllocations))
                throw new UnauthorizedAccessException("دسترسی مشاهده تخصیص‌ها به کاربر داده نشده است.");
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            return;
        }

        try
        {
            _loading = true;
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var allocations = await db.PaymentAllocations.AsNoTracking()
                .Include(a => a.Invoice).ThenInclude(i => i.Person)
                .Include(a => a.FinancialTransaction).ThenInclude(t => t.Person)
                .ToListAsync();
            // SQLite cannot translate DateTimeOffset ordering; sort after materializing.
            allocations = allocations.OrderByDescending(a => a.CreatedAtUtc).ToList();
            var voidedTransactionIds = (await db.FinancialTransactionEvents.AsNoTracking()
                .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                    e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
                .Select(e => e.FinancialTransactionId!.Value).ToListAsync()).ToHashSet();

            _allRows.Clear();
            foreach (var a in allocations)
            {
                var date = a.FinancialTransaction.TransactionDate.ToDateTime(TimeOnly.MinValue);
                var calendar = new PersianCalendar();
                var status = a.SystemStatus;
                _allRows.Add(new AllocationRow
                {
                    Id = a.Id,
                    TransactionDateLabel = $"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}",
                    DirectionLabel = a.FinancialTransaction.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                    InvoiceTypeLabel = a.Invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش",
                    PersonName = a.FinancialTransaction.Person.DisplayName,
                    InvoiceNumber = a.Invoice.TaxInvoiceNumber,
                    AmountRial = a.AmountRial,
                    AmountLabel = a.AmountRial.ToString("N0"),
                    MethodLabel = MethodText(a.FinancialTransaction.Method),
                    Status = status,
                    StatusLabel = GetStatusText(status),
                    SelectedStatus = status,
                    CanChangeStatus = !a.IsFinanciallyReversed && !voidedTransactionIds.Contains(a.FinancialTransactionId),
                    CanEdit = !a.IsFinanciallyReversed && !voidedTransactionIds.Contains(a.FinancialTransactionId),
                    CanDelete = !voidedTransactionIds.Contains(a.FinancialTransactionId),
                    IsFinanciallyReversed = a.IsFinanciallyReversed,
                    StatusOptions = StatusChoices.All
                });
            }
            ApplyFilters();
        }
        catch (Exception ex)
        {
            StatusText.Text = "بارگذاری تخصیص‌ها ناموفق بود: " + ex.Message;
        }
        finally { _loading = false; }
    }

    private void CopyInvoiceNumber_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TextBlock text || string.IsNullOrWhiteSpace(text.Text)) return;
        try
        {
            Clipboard.SetText(text.Text);
            StatusText.Text = "شماره مالیاتی صورتحساب کپی شد.";
            e.Handled = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), "کپی شماره مالیاتی ناموفق بود: " + ex.Message,
                "کپی شماره مالیاتی", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void EditAllocation_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        if ((sender as FrameworkElement)?.Tag is not AllocationRow row) return;
        var owner = Window.GetWindow(this);
        if (owner is null) return;
        var result = AmountEditDialog.ShowForAmount(owner, row.AmountRial, "ویرایش مبلغ تخصیص");
        if (result is null) return;

        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await new FinancialTransactionService(db).UpdateAllocationAsync(
                row.Id, new UpdateAllocationInput(result.Value.AmountRial, result.Value.Notes));
            WorkspacePage.PublishFinancialDataChanged();
            await LoadAsync();
            MessageBox.Show(owner, "مبلغ تخصیص اصلاح شد؛ اثر مالی مانده و سابقه اصلاح به‌روزرسانی شد.",
                "ویرایش موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "ویرایش تخصیص ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void DeleteAllocation_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        if ((sender as FrameworkElement)?.Tag is not AllocationRow row) return;
        var owner = Window.GetWindow(this);
        if (owner is null) return;

        var balanceMessage = row.IsFinanciallyReversed
            ? "این تخصیص قبلاً از نظر مالی معکوس شده است؛ مانده صورتحساب دوباره تغییر نخواهد کرد."
            : row.Status == AllocationSystemStatus.Confirmed
                ? $"مبلغ {row.AmountLabel} ریال به مانده داخلی صورتحساب بازگردانده می‌شود."
                : "این تخصیص هنوز اثر قطعی بر مانده داخلی صورتحساب نداشته است.";
        var prompt = $"تخصیص صورتحساب «{row.InvoiceNumber}» با مبلغ {row.AmountLabel} ریال حذف شود؟\n\n{balanceMessage}\n\nسوابق وضعیت این تخصیص حذف و رویداد حذف در تاریخچه عملیات مالی ثبت می‌شود.";
        if (MessageBox.Show(owner, prompt, "تأیید حذف تخصیص",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await new FinancialTransactionService(db).DeleteAllocationAsync(row.Id, "حذف از مدیریت تخصیص‌ها");
            WorkspacePage.PublishFinancialDataChanged();
            await LoadAsync();
            MessageBox.Show(owner, "تخصیص حذف شد و اثر مالی آن بدون برگشت تکراری اصلاح شد.",
                "حذف موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "حذف تخصیص ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void ChangeStatus_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        if ((sender as FrameworkElement)?.Tag is not AllocationRow row) return;
        if (row.SelectedStatus == row.Status)
        {
            MessageBox.Show(Window.GetWindow(this), "وضعیت جدیدی انتخاب نشده است.", "مدیریت تخصیص‌ها",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var oldText = GetStatusText(row.Status);
        var newText = GetStatusText(row.SelectedStatus);
        var prompt = row.IsFinanciallyReversed
            ? $"این تخصیص قبلاً به علت برگشت چک یا معکوس‌شدن عملیات، اثر مالی خود را از دست داده است. تغییر وضعیت از «{oldText}» به «{newText}» فقط سابقه واکنش سامانه را اصلاح می‌کند و مانده داخلی تغییر نخواهد کرد. ادامه می‌دهید؟"
            : row.Status == AllocationSystemStatus.Confirmed && row.SelectedStatus != AllocationSystemStatus.Confirmed
                ? $"وضعیت از «{oldText}» به «{newText}» تغییر می‌کند و مبلغ {row.AmountLabel} ریال به مانده داخلی صورتحساب بازمی‌گردد. ادامه می‌دهید؟"
                : row.SelectedStatus == AllocationSystemStatus.Confirmed
                    ? $"با تأیید این تخصیص، مبلغ {row.AmountLabel} ریال از مانده داخلی صورتحساب کسر می‌شود. ادامه می‌دهید؟"
                    : $"وضعیت تخصیص به «{newText}» تغییر کند؟";
        if (MessageBox.Show(Window.GetWindow(this), prompt, "تأیید تغییر وضعیت",
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await new FinancialTransactionService(db).ChangeAllocationStatusAsync(row.Id, row.SelectedStatus, StatusNoteTextBox.Text);
            WorkspacePage.PublishFinancialDataChanged();
            StatusNoteTextBox.Clear();
            await LoadAsync();
            MessageBox.Show(Window.GetWindow(this), "وضعیت تخصیص ثبت شد و اثر مالی صورتحساب به‌روزرسانی شد.",
                "ذخیره موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "تغییر وضعیت ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            await LoadAsync();
        }
    }

    private async void History_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not AllocationRow row) return;
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var history = await db.PaymentAllocationStatusHistory.AsNoTracking()
            .Where(x => x.PaymentAllocationId == row.Id).ToListAsync();
        var allocation = await db.PaymentAllocations.AsNoTracking()
            .Include(x => x.FinancialTransaction)
            .Include(x => x.Invoice)
            .SingleAsync(x => x.Id == row.Id);
        var statusLines = history.Select(x => (
            Time: x.ChangedAtUtc,
            Text: $"{(x.PreviousStatus.HasValue ? GetStatusText(x.PreviousStatus.Value) : "ایجاد تخصیص")} ← {GetStatusText(x.NewStatus)}" +
                (string.IsNullOrWhiteSpace(x.Notes) ? "" : $" | {x.Notes}")));
        var amountEvents = await db.FinancialTransactionEvents.AsNoTracking()
            .Where(x => x.FinancialTransactionId == allocation.FinancialTransactionId &&
                x.EventType == FinancialEventType.Updated)
            .ToListAsync();
        var amountLines = amountEvents
            .Where(x => x.Notes != null && x.Notes.Contains($"ویرایش مبلغ تخصیص صورتحساب {allocation.Invoice.TaxInvoiceNumber}"))
            .Select(x => (Time: x.CreatedAtUtc, Text: x.Notes!));
        var lines = statusLines.Concat(amountLines).OrderBy(x => x.Time)
            .Select(x => $"{x.Time.ToLocalTime():yyyy/MM/dd HH:mm} | {x.Text}");
        MessageBox.Show(Window.GetWindow(this), string.Join(Environment.NewLine, lines),
            "سابقه وضعیت و مبلغ تخصیص", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string GetStatusText(AllocationSystemStatus status) => status switch
    {
        AllocationSystemStatus.Pending => "در انتظار واکنش",
        AllocationSystemStatus.Confirmed => "تأییدشده",
        AllocationSystemStatus.Rejected => "ردشده",
        AllocationSystemStatus.NoResponse => "بدون پاسخ",
        _ => "نامشخص"
    };

    private static string MethodText(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.Check => "چک",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.BankTransfer => "حواله بانکی",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => "نامشخص"
    };

    private sealed class StatusChoice
    {
        public AllocationSystemStatus Value { get; init; }
        public string Label { get; init; } = "";
    }

    private static class StatusChoices
    {
        public static readonly ObservableCollection<StatusChoice> All =
        [
            new() { Value = AllocationSystemStatus.Pending, Label = "در انتظار واکنش" },
            new() { Value = AllocationSystemStatus.Confirmed, Label = "تأییدشده" },
            new() { Value = AllocationSystemStatus.Rejected, Label = "ردشده" },
            new() { Value = AllocationSystemStatus.NoResponse, Label = "بدون پاسخ" }
        ];
    }

    private sealed class AllocationRow
    {
        public Guid Id { get; init; }
        public string TransactionDateLabel { get; init; } = "";
        public string DirectionLabel { get; init; } = "";
        public string InvoiceTypeLabel { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string InvoiceNumber { get; init; } = "";
        public long AmountRial { get; init; }
        public string AmountLabel { get; init; } = "";
        public string MethodLabel { get; init; } = "";
        public AllocationSystemStatus Status { get; init; }
        public AllocationSystemStatus SelectedStatus { get; set; }
        public string StatusLabel { get; init; } = "";
        public bool CanChangeStatus { get; init; }
        public bool CanEdit { get; init; }
        public bool CanDelete { get; init; }
        public bool IsFinanciallyReversed { get; init; }
        public ObservableCollection<StatusChoice> StatusOptions { get; init; } = StatusChoices.All;
    }
}
