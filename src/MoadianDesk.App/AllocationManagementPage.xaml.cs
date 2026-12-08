using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public partial class AllocationManagementPage : WorkspacePage
{
    private readonly ObservableCollection<AllocationRow> _rows = [];
    private bool _ready;
    private bool _loading;

    public AllocationManagementPage()
    {
        InitializeComponent();
        AllocationsGrid.ItemsSource = _rows;
        FilterStatusCombo.SelectedIndex = 0;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_ready) return;
        _ready = true;
        await LoadAsync();
    }

    private async void FilterStatusCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_loading) await LoadAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async Task LoadAsync()
    {
        try
        {
            _loading = true;
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            IQueryable<PaymentAllocation> query = db.PaymentAllocations.AsNoTracking()
                .Include(a => a.Invoice).ThenInclude(i => i.Person)
                .Include(a => a.FinancialTransaction).ThenInclude(t => t.Person)
                .Include(a => a.StatusHistory)
                .AsQueryable();

            var filter = (FilterStatusCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            if (Enum.TryParse<AllocationSystemStatus>(filter, out var selected))
                query = query.Where(a => a.SystemStatus == selected);

            var allocations = (await query.ToListAsync())
                .OrderByDescending(a => a.CreatedAtUtc).ToList();
            _rows.Clear();
            foreach (var a in allocations)
            {
                var person = a.FinancialTransaction.Person.DisplayName;
                var date = a.FinancialTransaction.TransactionDate.ToDateTime(TimeOnly.MinValue);
                var calendar = new PersianCalendar();
                var status = a.SystemStatus;
                _rows.Add(new AllocationRow
                {
                    Id = a.Id,
                    TransactionDateLabel = $"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}",
                    DirectionLabel = a.FinancialTransaction.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                    PersonName = person,
                    InvoiceNumber = a.Invoice.TaxInvoiceNumber,
                    AmountLabel = a.AmountRial.ToString("N0"),
                    MethodLabel = MethodText(a.FinancialTransaction.Method),
                    Status = status,
                    StatusLabel = GetStatusText(status),
                    SelectedStatus = status,
                    CanChangeStatus = true,
                    IsFinanciallyReversed = a.IsFinanciallyReversed,
                    FinancialStateLabel = a.IsFinanciallyReversed ? "معکوس‌شده" :
                        status == AllocationSystemStatus.Confirmed ? "اثر مالی اعمال‌شده" : "بدون اثر مالی",
                    StatusOptions = StatusChoices.All
                });
            }
            StatusText.Text = $"{_rows.Count:N0} تخصیص نمایش داده شد. وضعیت تأییدشده تنها وضعیت دارای اثر بر مانده داخلی است.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "بارگذاری تخصیص‌ها ناموفق بود: " + ex.Message;
        }
        finally { _loading = false; }
    }

    private async void ChangeStatus_Click(object sender, RoutedEventArgs e)
    {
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
        var lines = history.OrderBy(x => x.ChangedAtUtc).Select(x =>
            $"{x.ChangedAtUtc.ToLocalTime():yyyy/MM/dd HH:mm} | {(x.PreviousStatus.HasValue ? GetStatusText(x.PreviousStatus.Value) : "ایجاد تخصیص")} ← {GetStatusText(x.NewStatus)}" +
            (string.IsNullOrWhiteSpace(x.Notes) ? "" : $" | {x.Notes}"));
        MessageBox.Show(Window.GetWindow(this), string.Join(Environment.NewLine, lines),
            "سابقه وضعیت تخصیص", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private static string GetStatusText(AllocationSystemStatus status) => status switch
    {
        AllocationSystemStatus.Pending => "در انتظار واکنش",
        AllocationSystemStatus.Confirmed => "تأییدشده",
        AllocationSystemStatus.Rejected => "ردشده",
        AllocationSystemStatus.NoResponse => "عدم امکان واکنش",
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
            new() { Value = AllocationSystemStatus.NoResponse, Label = "عدم امکان واکنش" }
        ];
    }

    private sealed class AllocationRow
    {
        public Guid Id { get; init; }
        public string TransactionDateLabel { get; init; } = "";
        public string DirectionLabel { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string InvoiceNumber { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string MethodLabel { get; init; } = "";
        public AllocationSystemStatus Status { get; init; }
        public AllocationSystemStatus SelectedStatus { get; set; }
        public string StatusLabel { get; init; } = "";
        public string FinancialStateLabel { get; init; } = "";
        public bool CanChangeStatus { get; init; }
        public bool IsFinanciallyReversed { get; init; }
        public ObservableCollection<StatusChoice> StatusOptions { get; init; } = StatusChoices.All;
    }
}