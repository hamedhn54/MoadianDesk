using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class FinancialReportsPage : WorkspacePage
{
    private readonly ObservableCollection<InvoiceReportRow> _invoiceRows = [];
    private readonly ObservableCollection<TransactionReportRow> _transactionRows = [];
    private readonly ObservableCollection<CheckReportRow> _checkRows = [];
    private ICollectionView? _invoiceView;
    private ICollectionView? _transactionView;
    private ICollectionView? _checkView;
    private bool _loading;

    public FinancialReportsPage()
    {
        InitializeComponent();
        InvoicesGrid.ItemsSource = _invoiceRows;
        TransactionsGrid.ItemsSource = _transactionRows;
        ChecksGrid.ItemsSource = _checkRows;
        _invoiceView = CollectionViewSource.GetDefaultView(_invoiceRows);
        _transactionView = CollectionViewSource.GetDefaultView(_transactionRows);
        _checkView = CollectionViewSource.GetDefaultView(_checkRows);
        _invoiceView.Filter = MatchesInvoice;
        _transactionView.Filter = MatchesTransaction;
        _checkView.Filter = MatchesCheck;
        InitializeFilters();
    }

    private void InitializeFilters()
    {
        _loading = true;
        AddYearOptions(InvoiceYearFilter);
        AddYearOptions(TransactionYearFilter);
        SetAllSelected(InvoiceDirectionFilter, InvoiceQuarterFilter, InvoiceStatusFilter,
            TransactionDirectionFilter, TransactionQuarterFilter, TransactionMethodFilter,
            CheckDirectionFilter, CheckStatusFilter);
        _loading = false;
    }

    private static void AddYearOptions(ComboBox combo)
    {
        combo.Items.Clear();
        combo.Items.Add(new ComboBoxItem { Content = "همه سال‌ها", Tag = "All" });
        for (var year = 1402; year <= 1410; year++)
            combo.Items.Add(new ComboBoxItem { Content = year.ToString(CultureInfo.InvariantCulture), Tag = year.ToString(CultureInfo.InvariantCulture) });
        combo.SelectedIndex = 0;
    }

    private static void SetAllSelected(params ComboBox[] combos)
    {
        foreach (var combo in combos)
            combo.SelectedIndex = 0;
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e) => await LoadReportsAsync();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadReportsAsync();

    private async Task LoadReportsAsync()
    {
        try
        {
            StatusText.Text = "در حال تهیه گزارش‌ها از پایگاه داده محلی...";
            IsEnabled = false;
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);

            var people = await db.Persons.AsNoTracking().OrderBy(x => x.DisplayName)
                .Select(x => new PersonChoice(x.Id, x.DisplayName)).ToListAsync();
            var choices = new List<PersonChoice> { new(Guid.Empty, "همه اشخاص") };
            choices.AddRange(people);

            _loading = true;
            InvoicePersonFilter.ItemsSource = choices;
            TransactionPersonFilter.ItemsSource = choices;
            CheckPersonFilter.ItemsSource = choices;
            InvoicePersonFilter.SelectedValue = Guid.Empty;
            TransactionPersonFilter.SelectedValue = Guid.Empty;
            CheckPersonFilter.SelectedValue = Guid.Empty;
            _loading = false;

            var invoices = await db.Invoices.AsNoTracking().Include(x => x.Person).ToListAsync();
            _invoiceRows.Clear();
            foreach (var invoice in invoices)
            {
                var state = GetInvoiceState(invoice);
                _invoiceRows.Add(new InvoiceReportRow(
                    invoice.Id, invoice.PersonId, invoice.TaxInvoiceNumber,
                    invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش",
                    PersianDateFormatter.Format(invoice.IssueDate),
                    invoice.FiscalYearJalaliYear, invoice.FiscalQuarter,
                    invoice.FiscalYearJalaliYear is null ? "نامشخص" : $"{invoice.FiscalYearJalaliYear} / فصل {invoice.FiscalQuarter?.ToString() ?? "—"}",
                    invoice.Person.DisplayName, invoice.TotalAmountRial,
                    TaxAmountCalculator.AddTenPercentVat(invoice.SystemSettlementBalanceRial),
                    invoice.InternalBalanceRial, invoice.SystemStatus, state.Label, state.FilterKey,
                    invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse));
            }

            var transactions = await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person).Include(x => x.Allocations).ToListAsync();
            _transactionRows.Clear();
            foreach (var transaction in transactions)
            {
                var activeAllocations = transaction.Allocations.Where(x => !x.IsFinanciallyReversed && x.SystemStatus != AllocationSystemStatus.Rejected).ToList();
                var allocated = activeAllocations.Sum(x => x.AmountRial);
                var confirmed = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Confirmed).Sum(x => x.AmountRial);
                var pending = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Pending).Sum(x => x.AmountRial);
                var noResponse = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.NoResponse).Sum(x => x.AmountRial);
                var (year, quarter) = JalaliFiscalCalendar.GetPeriod(transaction.TransactionDate);
                var method = transaction.Method switch
                {
                    FinancialTransactionMethod.BankTransfer => "حواله بانکی",
                    FinancialTransactionMethod.Setoff => "تهاتر",
                    FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
                    FinancialTransactionMethod.Check => "چک نقدشده",
                    _ => "نامشخص"
                };
                _transactionRows.Add(new TransactionReportRow(
                    transaction.Id, transaction.TransactionDate, PersianDateFormatter.Format(transaction.TransactionDate),
                    year, quarter, transaction.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                    transaction.Direction == FinancialTransactionDirection.Payment ? "Payment" : "Receipt",
                    transaction.PersonId, transaction.Person.DisplayName, transaction.Method.ToString(), method,
                    transaction.AmountRial, allocated, confirmed, pending, noResponse,
                    Math.Max(0, transaction.AmountRial - allocated), transaction.Description ?? ""));
            }

            var checks = await db.CheckInstruments.AsNoTracking().Include(x => x.Person).ToListAsync();
            _checkRows.Clear();
            foreach (var check in checks.OrderByDescending(x => x.DueDate).ThenBy(x => x.CheckNumber))
            {
                _checkRows.Add(new CheckReportRow(
                    check.Id, check.CheckNumber,
                    check.Direction == CheckDirection.Issued ? "صادره" : "دریافتی",
                    check.Direction.ToString(), check.PersonId, check.Person.DisplayName,
                    check.BankName ?? "—", check.AmountRial,
                    PersianDateFormatter.Format(check.InstrumentDate), PersianDateFormatter.Format(check.DueDate),
                    PersianDateFormatter.Format(check.ClearedDate),
                    check.Status switch
                    {
                        CheckStatus.Pending => "در انتظار",
                        CheckStatus.Cleared => "وصول‌شده",
                        CheckStatus.Bounced => "برگشتی",
                        CheckStatus.Cancelled => "باطل‌شده",
                        _ => "نامشخص"
                    }, check.Status.ToString()));
            }

            ApplyFilters();
            StatusText.Text = $"گزارش‌ها به‌روزرسانی شد | صورتحساب: {_invoiceRows.Count:N0} | عملیات مالی: {_transactionRows.Count:N0} | چک: {_checkRows.Count:N0}";
        }
        catch (Exception exception)
        {
            StatusText.Text = "تهیه گزارش‌ها با خطا مواجه شد.";
            MessageBox.Show(Window.GetWindow(this), $"گزارش‌ها بارگذاری نشدند.\n\n{exception.Message}",
                "خطا در تهیه گزارش", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && _invoiceView is not null)
            ApplyFilters();
    }

    private void ReportTabs_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private void ApplyFilters()
    {
        _invoiceView?.Refresh();
        _transactionView?.Refresh();
        _checkView?.Refresh();
        UpdateInvoiceSummary();
        UpdateTransactionSummary();
        UpdateCheckSummary();
    }

    private bool MatchesInvoice(object item)
    {
        if (item is not InvoiceReportRow row) return false;
        var direction = GetFilterTag(InvoiceDirectionFilter);
        var year = GetFilterTag(InvoiceYearFilter);
        var quarter = GetFilterTag(InvoiceQuarterFilter);
        var status = GetFilterTag(InvoiceStatusFilter);
        var personId = InvoicePersonFilter.SelectedValue is Guid id ? id : Guid.Empty;
        if (direction != "All" && direction != (row.DirectionLabel == "خرید" ? "Purchase" : "Sales")) return false;
        if (year != "All" && row.FiscalYear?.ToString(CultureInfo.InvariantCulture) != year) return false;
        if (quarter == "Unknown" && row.FiscalQuarter.HasValue) return false;
        if (quarter is not ("All" or "Unknown") && row.FiscalQuarter?.ToString(CultureInfo.InvariantCulture) != quarter) return false;
        if (status != "All" && row.StatusFilter != status) return false;
        return personId == Guid.Empty || row.PersonId == personId;
    }

    private bool MatchesTransaction(object item)
    {
        if (item is not TransactionReportRow row) return false;
        var direction = GetFilterTag(TransactionDirectionFilter);
        var year = GetFilterTag(TransactionYearFilter);
        var quarter = GetFilterTag(TransactionQuarterFilter);
        var method = GetFilterTag(TransactionMethodFilter);
        var personId = TransactionPersonFilter.SelectedValue is Guid id ? id : Guid.Empty;
        return (direction == "All" || direction == row.DirectionFilter) &&
               (year == "All" || row.FiscalYear.ToString(CultureInfo.InvariantCulture) == year) &&
               (quarter == "All" || row.FiscalQuarter.ToString(CultureInfo.InvariantCulture) == quarter) &&
               (method == "All" || row.MethodFilter == method) &&
               (personId == Guid.Empty || row.PersonId == personId);
    }

    private bool MatchesCheck(object item)
    {
        if (item is not CheckReportRow row) return false;
        var direction = GetFilterTag(CheckDirectionFilter);
        var status = GetFilterTag(CheckStatusFilter);
        var personId = CheckPersonFilter.SelectedValue is Guid id ? id : Guid.Empty;
        return (direction == "All" || row.DirectionFilter == direction) &&
               (status == "All" || row.StatusFilter == status) &&
               (personId == Guid.Empty || row.PersonId == personId);
    }

    private void UpdateInvoiceSummary()
    {
        var rows = _invoiceView?.Cast<InvoiceReportRow>().ToList() ?? [];
        InvoiceCountText.Text = rows.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        InvoiceTotalText.Text = FormatRial(rows.Sum(x => x.TotalAmountRial));
        InvoiceSystemBalanceText.Text = FormatRial(rows.Sum(x => x.SystemBalanceRial));
        InvoiceInternalBalanceText.Text = FormatRial(rows.Where(x => x.IsOperationallyEligible).Sum(x => x.InternalBalanceRial));
    }

    private void UpdateTransactionSummary()
    {
        var rows = _transactionView?.Cast<TransactionReportRow>().ToList() ?? [];
        TransactionCountText.Text = rows.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        PaymentTotalText.Text = FormatRial(rows.Where(x => x.DirectionFilter == "Payment").Sum(x => x.AmountRial));
        ReceiptTotalText.Text = FormatRial(rows.Where(x => x.DirectionFilter == "Receipt").Sum(x => x.AmountRial));
        ConfirmedTotalText.Text = FormatRial(rows.Sum(x => x.ConfirmedRial));
    }

    private void UpdateCheckSummary()
    {
        var rows = _checkView?.Cast<CheckReportRow>().ToList() ?? [];
        CheckCountText.Text = rows.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        PendingCheckTotalText.Text = FormatRial(rows.Where(x => x.StatusFilter == "Pending").Sum(x => x.AmountRial));
        ClearedCheckTotalText.Text = FormatRial(rows.Where(x => x.StatusFilter == "Cleared").Sum(x => x.AmountRial));
        BouncedCheckTotalText.Text = FormatRial(rows.Where(x => x.StatusFilter == "Bounced").Sum(x => x.AmountRial));
    }

    private static (string Label, string FilterKey) GetInvoiceState(Invoice invoice)
    {
        if (invoice.IsVoided) return ("باطل‌شده؛ خارج از عملیات", "Voided");
        if (invoice.IsRejected) return ("ردشده؛ خارج از عملیات", "Rejected");
        if (invoice.SystemSettlementBalanceRial == 0) return ("مانده نسیه صفر", "Other");
        if (invoice.IsAwaitingResponse) return ("در انتظار واکنش", "Awaiting");
        if (invoice.IsEligibleForDefinitiveBalance) return ("قابل اتکا در مانده قطعی", "Eligible");
        return ("غیرقطعی / سایر", "Other");
    }

    private static string GetFilterTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";

    private static string FormatRial(long amount) =>
        $"{amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";

    private sealed record PersonChoice(Guid Id, string DisplayName);

    private sealed record InvoiceReportRow(
        Guid Id, Guid PersonId, string TaxNumber, string DirectionLabel, string IssueDateLabel,
        int? FiscalYear, int? FiscalQuarter, string PeriodLabel, string PersonName,
        long TotalAmountRial, long SystemBalanceRial, long InternalBalanceRial,
        string SystemStatus, string StateLabel, string StatusFilter, bool IsOperationallyEligible)
    {
        public string TotalAmountLabel => TotalAmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string SystemBalanceLabel => SystemBalanceRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string InternalBalanceLabel => InternalBalanceRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    private sealed record TransactionReportRow(
        Guid Id, DateOnly TransactionDate, string DateLabel, int FiscalYear, int FiscalQuarter,
        string DirectionLabel, string DirectionFilter, Guid PersonId, string PersonName,
        string MethodFilter, string MethodLabel, long AmountRial, long AllocatedRial,
        long ConfirmedRial, long PendingRial, long NoResponseRial, long UnallocatedRial, string Description)
    {
        public string AmountLabel => AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string AllocatedLabel => AllocatedRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string ConfirmedLabel => ConfirmedRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string PendingLabel => PendingRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string NoResponseLabel => NoResponseRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string UnallocatedLabel => UnallocatedRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    private sealed record CheckReportRow(
        Guid Id, string CheckNumber, string DirectionLabel, string DirectionFilter,
        Guid PersonId, string PersonName, string BankName, long AmountRial,
        string InstrumentDateLabel, string DueDateLabel, string ClearedDateLabel,
        string StatusLabel, string StatusFilter)
    {
        public string AmountLabel => AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }
}
