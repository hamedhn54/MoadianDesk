using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public partial class AllocationWorkspacePage : WorkspacePage
{
    private readonly ObservableCollection<InvoiceAllocationRow> _rows = [];
    private bool _ready;
    private bool _loading;
    private bool _suppressPersonFilter;
    private ICollectionView? _peopleView;

    public AllocationWorkspacePage()
    {
        InitializeComponent();
        PersonCombo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(PersonCombo_TextChanged));
        InvoicesGrid.ItemsSource = _rows;
        DirectionCombo.SelectedIndex = 0;
    }

    private FinancialTransactionDirection Direction =>
        (DirectionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() == "Receipt"
            ? FinancialTransactionDirection.Receipt : FinancialTransactionDirection.Payment;

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        if (_ready) return;
        _ready = true;
        await LoadPeopleAsync();
    }

    private async void DirectionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) await LoadPeopleAsync();
    }

    private async void PersonCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _loading) return;
        if (PersonCombo.SelectedItem is PersonChoice selected)
        {
            _suppressPersonFilter = true;
            if (_peopleView is not null) _peopleView.Filter = null;
            PersonCombo.Text = selected.DisplayName;
            _suppressPersonFilter = false;
        }
        await LoadTransactionsAsync();
    }

    private void PersonCombo_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressPersonFilter || _loading || _peopleView is null) return;
        var search = PersonCombo.Text?.Trim() ?? string.Empty;
        if (PersonCombo.SelectedItem is PersonChoice selected &&
            !string.Equals(search, selected.DisplayName, StringComparison.CurrentCulture))
        {
            _suppressPersonFilter = true;
            PersonCombo.SelectedIndex = -1;
            PersonCombo.Text = search;
            _suppressPersonFilter = false;
        }
        _peopleView.Filter = item => item is PersonChoice person &&
            (search.Length == 0 || person.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        _peopleView.Refresh();
        PersonCombo.IsDropDownOpen = true;
    }

    private async void TransactionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_loading) await LoadInvoicesAsync();
    }

    private async Task LoadPeopleAsync()
    {
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var role = Direction == FinancialTransactionDirection.Payment ? PersonRoleType.Supplier : PersonRoleType.Customer;
        var people = await db.Persons.AsNoTracking()
            .Where(p => p.Roles.Any(r => r.Role == role))
            .OrderBy(p => p.DisplayName)
            .Select(p => new PersonChoice { Id = p.Id, DisplayName = p.DisplayName })
            .ToListAsync();
        _loading = true;
        try
        {
            _peopleView = CollectionViewSource.GetDefaultView(people);
            PersonCombo.ItemsSource = _peopleView;
            PersonCombo.SelectedIndex = -1;
            PersonCombo.Text = string.Empty;
        }
        finally { _loading = false; }
        TransactionCombo.ItemsSource = null;
        _rows.Clear();
        TotalAmountText.Text = AllocatedAmountText.Text = UnallocatedAmountText.Text = "—";
        StatusText.Text = people.Count == 0
            ? "برای این نوع عملیات هنوز شخصی ثبت نشده است."
            : "شخص را جست‌وجو و از فهرست نتایج انتخاب کنید.";
    }

    private async Task LoadTransactionsAsync()
    {
        _rows.Clear();
        TotalAmountText.Text = AllocatedAmountText.Text = UnallocatedAmountText.Text = "—";
        if (PersonCombo.SelectedValue is not Guid personId) return;
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var reversedIds = await db.CheckInstruments.AsNoTracking()
            .Where(c => (c.Status == CheckStatus.Bounced || c.Status == CheckStatus.Cancelled) && c.FinancialTransactionId.HasValue)
            .Select(c => c.FinancialTransactionId!.Value).ToListAsync();
        var reversedCheckHistoryIds = await db.FinancialTransactionEvents.AsNoTracking()
            .Where(e => e.EventType == FinancialEventType.Reversed && e.CheckInstrumentId.HasValue && e.FinancialTransactionId.HasValue)
            .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync();
        reversedIds.AddRange(reversedCheckHistoryIds);
        var voidedIds = await db.FinancialTransactionEvents.AsNoTracking()
            .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
            .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync();
        var txs = await db.FinancialTransactions.AsNoTracking().Include(t => t.Allocations)
            .Where(t => t.PersonId == personId && t.Direction == Direction &&
                !reversedIds.Contains(t.Id) && !voidedIds.Contains(t.Id))
            .ToListAsync();
        var checkIds = txs.Where(t => t.Method == FinancialTransactionMethod.Check).Select(t => t.Id).ToList();
        var clearedChecks = await db.CheckInstruments.AsNoTracking()
            .Where(c => c.FinancialTransactionId.HasValue && checkIds.Contains(c.FinancialTransactionId.Value) && c.Status == CheckStatus.Cleared)
            .Select(c => new { TransactionId = c.FinancialTransactionId!.Value, c.CheckNumber })
            .ToListAsync();
        var clearedCheckNumbers = clearedChecks.ToDictionary(c => c.TransactionId, c => c.CheckNumber);
        var clearedCheckIds = clearedCheckNumbers.Keys.ToList();
        txs = txs.Where(t => t.Method != FinancialTransactionMethod.Check || clearedCheckIds.Contains(t.Id))
            .Where(t => t.AmountRial - t.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial) > 0)
            .OrderByDescending(t => t.TransactionDate).ThenByDescending(t => t.CreatedAtUtc).ToList();
        _loading = true;
        try
        {
            TransactionCombo.ItemsSource = txs.Select(t => new TransactionChoice
            {
                Id = t.Id, AmountRial = t.AmountRial,
                AllocatedRial = t.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial),
                DisplayLabel = $"{FormatJalali(t.TransactionDate)} | {t.AmountRial:N0} ریال | مانده تخصیص {t.AmountRial - t.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial):N0}" +
                    (clearedCheckNumbers.TryGetValue(t.Id, out var checkNumber) ? $" | شماره چک {checkNumber}" :
                        string.IsNullOrWhiteSpace(t.Description) ? "" : $" | سند/شرح {t.Description.Trim()}")
            }).ToList();
            TransactionCombo.SelectedIndex = txs.Count > 0 ? 0 : -1;
        }
        finally { _loading = false; }
        if (txs.Count == 0)
        {
            _rows.Clear();
            StatusText.Text = "برای این شخص عملیات مالی تخصیص‌نیافته‌ای وجود ندارد. چک فقط پس از وصول در این فهرست ظاهر می‌شود.";
        }
        else await LoadInvoicesAsync();
    }

    private async Task LoadInvoicesAsync()
    {
        _rows.Clear();
        if (TransactionCombo.SelectedValue is not Guid transactionId || PersonCombo.SelectedValue is not Guid personId) return;
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var invoiceDirection = Direction == FinancialTransactionDirection.Payment ? InvoiceDirection.Purchase : InvoiceDirection.Sales;
        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.PersonId == personId && i.Direction == invoiceDirection && i.InternalBalanceRial > 0 &&
                i.SystemSettlementBalanceRial > 0 && i.IsEligibleForDefinitiveBalance &&
                !i.IsRejected && !i.IsVoided && !i.IsAwaitingResponse)
            .OrderBy(i => i.IssueDate).ToListAsync();
        var existingAllocations = await db.PaymentAllocations.AsNoTracking()
            .Where(a => a.FinancialTransactionId == transactionId).ToListAsync();
        var existing = existingAllocations.Where(a => !a.IsFinanciallyReversed)
            .GroupBy(a => a.InvoiceId).ToDictionary(g => g.Key, g => g.Sum(a => a.AmountRial));
        var invoiceIds = invoices.Select(i => i.Id).ToList();
        var pendingAllocations = await db.PaymentAllocations.AsNoTracking()
            .Where(a => invoiceIds.Contains(a.InvoiceId) && !a.IsFinanciallyReversed &&
                (a.SystemStatus == AllocationSystemStatus.Pending || a.SystemStatus == AllocationSystemStatus.NoResponse)).ToListAsync();
        var pendingReserved = pendingAllocations.GroupBy(a => a.InvoiceId)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.AmountRial));
        foreach (var invoice in invoices)
        {
            var available = invoice.InternalBalanceRial -
                (pendingReserved.TryGetValue(invoice.Id, out var reserved) ? reserved : 0);
            if (available <= 0) continue;
            _rows.Add(new InvoiceAllocationRow
            {
                InvoiceId = invoice.Id, TaxInvoiceNumber = invoice.TaxInvoiceNumber,
                IssueDateLabel = PersianDateFormatter.Format(invoice.IssueDate),
                RemainingBalanceRial = available,
                RemainingBalanceLabel = available.ToString("N0"),
                ExistingAllocationLabel = existing.TryGetValue(invoice.Id, out var value) ? value.ToString("N0") : "۰",
                AllocationAmountText = "0"
            });
        }
        var choice = TransactionCombo.SelectedItem as TransactionChoice;
        if (choice is not null)
        {
            TotalAmountText.Text = choice.AmountRial.ToString("N0");
            AllocatedAmountText.Text = choice.AllocatedRial.ToString("N0");
            UnallocatedAmountText.Text = (choice.AmountRial - choice.AllocatedRial).ToString("N0");
        }
        StatusText.Text = _rows.Count == 0 ? "صورتحساب باز با مانده قابل تخصیص پس از کسر موارد در انتظار واکنش و بدون پاسخ وجود ندارد." :
            $"{_rows.Count:N0} صورتحساب با مانده قابل تخصیص در دسترس است.";
        UpdateAllocationSummary();
    }

    private void SuggestAllocation_Click(object sender, RoutedEventArgs e)
    {
        InvoicesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        InvoicesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        if (TransactionCombo.SelectedItem is not TransactionChoice transaction)
        {
            StatusText.Text = "ابتدا یک عملیات مالی را انتخاب کنید.";
            return;
        }

        var remaining = Math.Max(0, transaction.AmountRial - transaction.AllocatedRial);
        foreach (var row in _rows)
        {
            var amount = Math.Min(row.RemainingBalanceRial, remaining);
            row.AllocationAmountText = amount.ToString(CultureInfo.InvariantCulture);
            remaining -= amount;
        }
        InvoicesGrid.Items.Refresh();
        UpdateAllocationSummary("پیشنهاد بر اساس قدیمی‌ترین صورتحساب‌ها محاسبه شد؛ مبالغ را پیش از ثبت بازبینی کنید.");
    }

    private void InvoicesGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(new Action(() => UpdateAllocationSummary()));
    }

    private void UpdateAllocationSummary(string? prefix = null)
    {
        if (TransactionCombo.SelectedItem is not TransactionChoice transaction)
        {
            StatusText.Text = prefix ?? "ابتدا نوع عملیات، شخص و عملیات مالی را انتخاب کنید.";
            return;
        }
        var free = Math.Max(0, transaction.AmountRial - transaction.AllocatedRial);
        long total = 0;
        var invalid = false;
        var exceedsInvoice = false;
        foreach (var row in _rows)
        {
            if (!TryParseRial(row.AllocationAmountText, out var amount) || amount < 0) { invalid = true; continue; }
            total += amount;
            if (amount > row.RemainingBalanceRial) exceedsInvoice = true;
        }
        var remaining = free - total;
        var message = $"سبد تخصیص: {total:N0} ریال | ظرفیت آزاد عملیات: {free:N0} ریال | مانده ظرفیت: {Math.Max(0, remaining):N0} ریال";
        if (invalid) message += " | مبلغ نامعتبر";
        if (exceedsInvoice) message += " | تجاوز از مانده یک یا چند صورتحساب";
        if (remaining < 0) message += " | مجموع سبد از ظرفیت عملیات بیشتر است";
        StatusText.Text = string.IsNullOrWhiteSpace(prefix) ? message : $"{prefix}  {message}";
    }

    private async void SaveAllocation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            InvoicesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            InvoicesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            if (TransactionCombo.SelectedValue is not Guid transactionId)
                throw new InvalidOperationException("ابتدا یک عملیات مالی تخصیص‌نیافته انتخاب کنید.");
            var inputs = _rows.Select(r =>
            {
                if (!TryParseRial(r.AllocationAmountText, out var amount) || amount < 0)
                    throw new InvalidOperationException($"مبلغ تخصیص صورتحساب {r.TaxInvoiceNumber} معتبر نیست.");
                return new FinancialAllocationInput(r.InvoiceId, amount);
            }).Where(x => x.AmountRial > 0).ToList();
            if (inputs.Count == 0) throw new InvalidOperationException("مبلغ تخصیص را برای حداقل یک صورتحساب وارد کنید.");
            await using var db = MoadianDatabase.CreateContext();
            await new FinancialTransactionService(db).AllocateAsync(transactionId, inputs);
            WorkspacePage.PublishFinancialDataChanged();
            MessageBox.Show(Window.GetWindow(this), "تخصیص با موفقیت ذخیره شد.", "ذخیره موفق",
                MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadTransactionsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "ثبت تخصیص ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool TryParseRial(string? value, out long amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9")
            .Replace("٠","0").Replace("١","1").Replace("٢","2").Replace("٣","3").Replace("٤","4")
            .Replace("٥","5").Replace("٦","6").Replace("٧","7").Replace("٨","8").Replace("٩","9")
            .Replace(",","").Replace("٬","").Trim();
        return long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out amount);
    }

    private static string FormatJalali(DateOnly date) => PersianDateFormatter.Format(date);

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    private sealed class PersonChoice { public Guid Id { get; init; } public string DisplayName { get; init; } = ""; }
    private sealed class TransactionChoice
    {
        public Guid Id { get; init; }
        public long AmountRial { get; init; }
        public long AllocatedRial { get; init; }
        public string DisplayLabel { get; init; } = "";
    }
    private sealed class InvoiceAllocationRow
    {
        public Guid InvoiceId { get; init; }
        public string TaxInvoiceNumber { get; init; } = "";
        public string IssueDateLabel { get; init; } = "";
        public long RemainingBalanceRial { get; init; }
        public string RemainingBalanceLabel { get; init; } = "";
        public string ExistingAllocationLabel { get; init; } = "";
        public string AllocationAmountText { get; set; } = "0";
    }
}