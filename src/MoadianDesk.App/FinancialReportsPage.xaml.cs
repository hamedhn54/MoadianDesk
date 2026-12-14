using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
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
    private readonly ObservableCollection<PersonBalanceReportRow> _managementPeople = [];
    private TextBlock _managementInvoiceCountText = null!;
    private TextBlock _managementOutstandingText = null!;
    private TextBlock _managementPaymentText = null!;
    private TextBlock _managementReceiptText = null!;
    private TextBlock _managementPendingAllocationText = null!;
    private TextBlock _managementPendingChecksText = null!;
    private TextBlock _managementPurchaseTotalText = null!;
    private TextBlock _managementSalesTotalText = null!;
    private readonly List<(Border Panel, Func<(string Label, long Value)[]> ValuesFactory, Action<string> OpenDetails)> _managementCharts = [];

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
        ReportTabs.Items.Insert(0, BuildManagementTab());
        InitializeFilters();
    }

    private void InitializeFilters()
    {
        _loading = true;
        AddYearOptions(InvoiceYearFilter);
        AddYearOptions(TransactionYearFilter);
        AddYearOptions(CheckYearFilter);
        SetAllSelected(InvoiceDirectionFilter, InvoiceQuarterFilter, InvoiceStatusFilter,
            TransactionDirectionFilter, TransactionQuarterFilter, TransactionMethodFilter,
            CheckDirectionFilter, CheckStatusFilter, CheckQuarterFilter);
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
                    invoice.Id, invoice.PersonId, invoice.IssueDate, invoice.TaxInvoiceNumber,
                    invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش",
                    PersianDateFormatter.Format(invoice.IssueDate),
                    invoice.FiscalYearJalaliYear, invoice.FiscalQuarter,
                    invoice.FiscalYearJalaliYear is null ? "نامشخص" : $"{invoice.FiscalYearJalaliYear} / فصل {invoice.FiscalQuarter?.ToString() ?? "—"}",
                    invoice.Person.DisplayName, invoice.TotalAmountRial, invoice.VatAmountRial,
                    TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial),
                    invoice.SystemStatus, state.Label, state.FilterKey,
                    invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse));
            }

            var voidedTransactionIds = await db.FinancialTransactionEvents.AsNoTracking()
                .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                    e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
                .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync();
            var reversedCheckTransactionIds = await db.CheckInstruments.AsNoTracking()
                .Where(c => c.FinancialTransactionId.HasValue &&
                    (c.Status == CheckStatus.Bounced || c.Status == CheckStatus.Cancelled))
                .Select(c => c.FinancialTransactionId!.Value).Distinct().ToListAsync();
            var transactions = await db.FinancialTransactions.AsNoTracking()
                .Where(x => !voidedTransactionIds.Contains(x.Id) && !reversedCheckTransactionIds.Contains(x.Id))
                .Include(x => x.Person).Include(x => x.Allocations).ToListAsync();
            _transactionRows.Clear();
            foreach (var transaction in transactions)
            {
                var activeAllocations = transaction.Allocations.Where(x => !x.IsFinanciallyReversed && x.SystemStatus != AllocationSystemStatus.Rejected).ToList();
                var allocated = activeAllocations.Sum(x => x.AmountRial);
                var confirmed = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Confirmed).Sum(x => x.AmountRial);
                var pending = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Pending).Sum(x => x.AmountRial);
                var noResponse = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.NoResponse).Sum(x => x.AmountRial);
                var rejected = transaction.Allocations.Where(x => !x.IsFinanciallyReversed && x.SystemStatus == AllocationSystemStatus.Rejected).Sum(x => x.AmountRial);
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
                    transaction.AmountRial, allocated, confirmed, pending, noResponse, rejected,
                    Math.Max(0, transaction.AmountRial - allocated), transaction.Description ?? ""));
            }

            var checks = await db.CheckInstruments.AsNoTracking().Include(x => x.Person).ToListAsync();
            _checkRows.Clear();
            foreach (var check in checks.OrderByDescending(x => x.DueDate).ThenBy(x => x.CheckNumber))
            {
                var (checkYear, checkQuarter) = JalaliFiscalCalendar.GetPeriod(check.DueDate);
                _checkRows.Add(new CheckReportRow(
                    check.Id, check.InstrumentDate, check.DueDate, checkYear, checkQuarter, check.CheckNumber,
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
            UpdateManagementSummary();
            RefreshManagementCharts();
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

    private void Filter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ApplyFilters();
        StatusText.Text = AreDateFiltersValid()
            ? "فیلترهای گزارش اعمال شدند."
            : "قالب تاریخ باید به‌صورت شمسی yyyy/MM/dd باشد؛ نمونه: ۱۴۰۴/۰۱/۰۱";
    }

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
        var search = InvoiceSearchFilter.Text.Trim();
        if (!MatchesDateRange(row.IssueDate, InvoiceFromDateFilter, InvoiceToDateFilter)) return false;
        if (search.Length > 0 && !ContainsAny(search, row.TaxNumber, row.PersonName, row.SystemStatus, row.StateLabel)) return false;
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
        var search = TransactionSearchFilter.Text.Trim();
        return MatchesDateRange(row.TransactionDate, TransactionFromDateFilter, TransactionToDateFilter) &&
               (search.Length == 0 || ContainsAny(search, row.PersonName, row.Description, row.MethodLabel, row.DirectionLabel)) &&
               (direction == "All" || direction == row.DirectionFilter) &&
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
        var year = GetFilterTag(CheckYearFilter);
        var quarter = GetFilterTag(CheckQuarterFilter);
        var personId = CheckPersonFilter.SelectedValue is Guid id ? id : Guid.Empty;
        var search = CheckSearchFilter.Text.Trim();
        return MatchesDateRange(row.DueDate, CheckFromDateFilter, CheckToDateFilter) &&
               (search.Length == 0 || ContainsAny(search, row.CheckNumber, row.PersonName, row.BankName)) &&
               (direction == "All" || row.DirectionFilter == direction) &&
               (status == "All" || row.StatusFilter == status) &&
               (year == "All" || row.FiscalYear.ToString(CultureInfo.InvariantCulture) == year) &&
               (quarter == "All" || row.FiscalQuarter.ToString(CultureInfo.InvariantCulture) == quarter) &&
               (personId == Guid.Empty || row.PersonId == personId);
    }

    private void UpdateInvoiceSummary()
    {
        var rows = _invoiceView?.Cast<InvoiceReportRow>().ToList() ?? [];
        InvoiceCountText.Text = rows.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        InvoiceTotalText.Text = FormatRial(rows.Sum(x => x.TotalAmountRial));
        InvoiceSystemBalanceText.Text = FormatRial(rows.Sum(x => x.SystemBalanceRial));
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

    private static bool ContainsAny(string search, params string?[] values) =>
        values.Any(value => value?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true);

    private static bool MatchesDateRange(DateOnly? date, TextBox fromBox, TextBox toBox)
    {
        var from = ParseJalaliDate(fromBox.Text.Trim(), out var invalidFrom);
        var to = ParseJalaliDate(toBox.Text.Trim(), out var invalidTo);
        if (invalidFrom || invalidTo || (from.HasValue && to.HasValue && from.Value > to.Value))
            return false;
        if (!from.HasValue && !to.HasValue) return true;
        if (!date.HasValue) return false;
        return (!from.HasValue || date.Value >= from.Value) && (!to.HasValue || date.Value <= to.Value);
    }

    private bool AreDateFiltersValid()
    {
        var ranges = new[]
        {
            (InvoiceFromDateFilter, InvoiceToDateFilter),
            (TransactionFromDateFilter, TransactionToDateFilter),
            (CheckFromDateFilter, CheckToDateFilter)
        };
        foreach (var (fromBox, toBox) in ranges)
        {
            var from = ParseJalaliDate(fromBox.Text.Trim(), out var invalidFrom);
            var to = ParseJalaliDate(toBox.Text.Trim(), out var invalidTo);
            if (invalidFrom || invalidTo || (from.HasValue && to.HasValue && from.Value > to.Value))
                return false;
        }
        return true;
    }

    private static DateOnly? ParseJalaliDate(string value, out bool invalid)
    {
        invalid = false;
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = NormalizeDigits(value.Trim()).Replace('-', '/');
        if (!DateOnly.TryParseExact(normalized, "yyyy/MM/dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var jalali))
        {
            invalid = true;
            return null;
        }
        try
        {
            return DateOnly.FromDateTime(new PersianCalendar().ToDateTime(
                jalali.Year, jalali.Month, jalali.Day, 0, 0, 0, 0));
        }
        catch (ArgumentOutOfRangeException)
        {
            invalid = true;
            return null;
        }
    }

    private static string NormalizeDigits(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is >= '۰' and <= '۹') builder.Append((char)('0' + character - '۰'));
            else if (character is >= '٠' and <= '٩') builder.Append((char)('0' + character - '٠'));
            else builder.Append(character);
        }
        return builder.ToString();
    }

    private static string GetFilterTag(ComboBox combo) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";

    private static string FormatRial(long amount) =>
        $"{amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";

    private void ExportExcel_Click(object sender, RoutedEventArgs e)
    {
        var grid = GetSelectedReportGrid();
        if (grid is null)
        {
            MessageBox.Show(Window.GetWindow(this), "برای دریافت خروجی، یکی از گزارش‌های صورتحساب‌ها، عملیات مالی یا دفتر چک را انتخاب کنید.",
                "خروجی گزارش", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            ReportOutputService.ExportToExcel(Window.GetWindow(this), grid, GetSelectedReportTitle(),
                GetSelectedReportMetadata());
        }
        catch (Exception exception)
        {
            MessageBox.Show(Window.GetWindow(this), $"ساخت فایل Excel انجام نشد.\n\n{exception.Message}",
                "خطا در خروجی Excel", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PrintReport_Click(object sender, RoutedEventArgs e)
    {
        var grid = GetSelectedReportGrid();
        if (grid is null)
        {
            MessageBox.Show(Window.GetWindow(this), "برای پیش‌نمایش، یکی از گزارش‌های صورتحساب‌ها، عملیات مالی یا دفتر چک را انتخاب کنید.",
                "پیش‌نمایش گزارش", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var title = GetSelectedReportTitle();
        var document = ReportOutputService.CreatePrintDocument(grid, title, GetSelectedReportMetadata());
        new ReportPrintPreviewWindow(document, title) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private DataGrid? GetSelectedReportGrid() => ReportTabs.SelectedIndex switch
    {
        1 => InvoicesGrid, 2 => TransactionsGrid, 3 => ChecksGrid, _ => null
    };

    private string GetSelectedReportTitle() => ReportTabs.SelectedIndex switch
    {
        1 => "گزارش صورتحساب‌ها", 2 => "گزارش پرداخت‌ها و دریافت‌ها", 3 => "دفتر چک‌ها", _ => "گزارش مدیریتی"
    };

    private string GetSelectedReportMetadata()
    {
        var filters = ReportTabs.SelectedIndex switch
        {
            1 => new[]
            {
                $"جهت: {GetSelectedFilterLabel(InvoiceDirectionFilter)}",
                $"سال مالی: {GetSelectedFilterLabel(InvoiceYearFilter)}",
                $"فصل: {GetSelectedFilterLabel(InvoiceQuarterFilter)}",
                $"شخص: {GetSelectedFilterLabel(InvoicePersonFilter)}",
                $"وضعیت: {GetSelectedFilterLabel(InvoiceStatusFilter)}",
                $"از تاریخ: {InvoiceFromDateFilter.Text.Trim()}",
                $"تا تاریخ: {InvoiceToDateFilter.Text.Trim()}"
            },
            2 => new[]
            {
                $"جهت: {GetSelectedFilterLabel(TransactionDirectionFilter)}",
                $"سال مالی: {GetSelectedFilterLabel(TransactionYearFilter)}",
                $"فصل: {GetSelectedFilterLabel(TransactionQuarterFilter)}",
                $"شخص: {GetSelectedFilterLabel(TransactionPersonFilter)}",
                $"روش: {GetSelectedFilterLabel(TransactionMethodFilter)}",
                $"از تاریخ: {TransactionFromDateFilter.Text.Trim()}",
                $"تا تاریخ: {TransactionToDateFilter.Text.Trim()}"
            },
            3 => new[]
            {
                $"جهت: {GetSelectedFilterLabel(CheckDirectionFilter)}",
                $"وضعیت: {GetSelectedFilterLabel(CheckStatusFilter)}",
                $"سال مالی سررسید: {GetSelectedFilterLabel(CheckYearFilter)}",
                $"فصل سررسید: {GetSelectedFilterLabel(CheckQuarterFilter)}",
                $"شخص: {GetSelectedFilterLabel(CheckPersonFilter)}",
                $"از سررسید: {CheckFromDateFilter.Text.Trim()}",
                $"تا سررسید: {CheckToDateFilter.Text.Trim()}"
            },
            _ => Array.Empty<string>()
        };
        var detail = string.Join(" | ", filters.Where(x => !x.EndsWith(": ", StringComparison.Ordinal)));
        return $"تاریخ تهیه: {PersianDateFormatter.Format(DateTime.Now)}" +
               (detail.Length == 0 ? string.Empty : $" | {detail}");
    }

    private static string GetSelectedFilterLabel(ComboBox combo)
    {
        if (combo.SelectedItem is ComboBoxItem item)
            return Convert.ToString(item.Content, CultureInfo.CurrentCulture) ?? "همه";
        return combo.SelectedItem?.GetType().GetProperty("DisplayName")?.GetValue(combo.SelectedItem)?.ToString() ?? "همه";
    }

    private TabItem BuildManagementTab()
    {
        var root = new Grid { Margin = new Thickness(22, 18, 22, 18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        heading.Children.Add(new TextBlock { Text = "نمای مدیریتی", FontSize = 21, FontWeight = FontWeights.Bold, Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 43, 64)) });
        heading.Children.Add(new TextBlock { Text = "نمای کلی اطلاعات شرکت فعال؛ ارقام بر اساس وضعیت جاری پایگاه داده و قواعد مالی برنامه محاسبه می‌شوند.", Margin = new Thickness(0, 5, 0, 0), Foreground = System.Windows.Media.Brushes.Gray });
        root.Children.Add(heading);
        var firstRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 10) };
        _managementInvoiceCountText = AddManagementCard(firstRow, "تعداد صورتحساب‌ها");
        _managementOutstandingText = AddManagementCard(firstRow, "مانده تسویه");
        _managementPaymentText = AddManagementCard(firstRow, "مجموع پرداخت‌های ثبت‌شده");
        _managementReceiptText = AddManagementCard(firstRow, "مجموع دریافت‌های ثبت‌شده");
        Grid.SetRow(firstRow, 1); root.Children.Add(firstRow);
        var secondRow = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        _managementPendingAllocationText = AddManagementCard(secondRow, "تخصیص‌های در انتظار واکنش");
        _managementPendingChecksText = AddManagementCard(secondRow, "مبلغ چک‌های در انتظار");
        _managementPurchaseTotalText = AddManagementCard(secondRow, "مبلغ صورتحساب‌های خرید");
        _managementSalesTotalText = AddManagementCard(secondRow, "مبلغ صورتحساب‌های فروش");
        Grid.SetRow(secondRow, 2); root.Children.Add(secondRow);
        var charts = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        charts.ColumnDefinitions.Add(new ColumnDefinition());
        charts.RowDefinitions.Add(new RowDefinition());
        charts.RowDefinitions.Add(new RowDefinition());
        charts.Children.Add(BuildChartPanel("مانده تسویه نسیه به تفکیک خرید و فروش", () =>
        [
            ("خرید", _invoiceRows.Where(x => x.DirectionLabel == "خرید" && x.IsOperationallyEligible).Sum(x => x.SystemBalanceRial)),
            ("فروش", _invoiceRows.Where(x => x.DirectionLabel == "فروش" && x.IsOperationallyEligible).Sum(x => x.SystemBalanceRial))
        ], label => ShowInvoiceManagementDetails($"صورتحساب‌های دارای مانده - {label}",
            _invoiceRows.Where(x => x.DirectionLabel == label && x.IsOperationallyEligible && x.SystemBalanceRial > 0))));
        var allocationChart = BuildChartPanel("تخصیص‌ها و پرداخت / دریافت تأییدشده", () =>
        [
            ("پرداخت تأییدشده", _transactionRows.Where(x => x.DirectionFilter == "Payment").Sum(x => x.ConfirmedRial)),
            ("دریافت تأییدشده", _transactionRows.Where(x => x.DirectionFilter == "Receipt").Sum(x => x.ConfirmedRial)),
            ("در انتظار واکنش", _transactionRows.Sum(x => x.PendingRial)),
            ("بدون پاسخ", _transactionRows.Sum(x => x.NoResponseRial)),
            ("ردشده", _transactionRows.Sum(x => x.RejectedRial))
        ], label =>
        {
            var rows = _transactionRows.Where(x => label switch
            {
                "پرداخت تأییدشده" => x.DirectionFilter == "Payment" && x.ConfirmedRial > 0,
                "دریافت تأییدشده" => x.DirectionFilter == "Receipt" && x.ConfirmedRial > 0,
                "در انتظار واکنش" => x.PendingRial > 0,
                "بدون پاسخ" => x.NoResponseRial > 0,
                "ردشده" => x.RejectedRial > 0,
                _ => false
            }).Select(x => new ManagementDetailRow(x.DateLabel, x.PersonName, x.MethodLabel,
                x.DirectionLabel, x.AmountRial, x.ConfirmedRial,
                $"تأیید: {FormatRial(x.ConfirmedRial)} | انتظار: {FormatRial(x.PendingRial)} | بدون پاسخ: {FormatRial(x.NoResponseRial)} | رد: {FormatRial(x.RejectedRial)}"));
            ShowManagementDetails($"جزئیات {label}", rows);
        });
        Grid.SetColumn(allocationChart, 1); charts.Children.Add(allocationChart);
        var checkChart = BuildChartPanel("وضعیت چک‌ها بر اساس مبلغ", () =>
        [
            ("در انتظار", _checkRows.Where(x => x.StatusFilter == "Pending").Sum(x => x.AmountRial)),
            ("وصول‌شده", _checkRows.Where(x => x.StatusFilter == "Cleared").Sum(x => x.AmountRial)),
            ("برگشتی", _checkRows.Where(x => x.StatusFilter == "Bounced").Sum(x => x.AmountRial)),
            ("باطل‌شده", _checkRows.Where(x => x.StatusFilter == "Cancelled").Sum(x => x.AmountRial))
        ], label =>
        {
            var key = label switch { "در انتظار" => "Pending", "وصول‌شده" => "Cleared", "برگشتی" => "Bounced", "باطل‌شده" => "Cancelled", _ => "" };
            var rows = _checkRows.Where(x => x.StatusFilter == key).Select(x =>
                new ManagementDetailRow(x.DueDateLabel, x.PersonName, x.CheckNumber, x.DirectionLabel,
                    x.AmountRial, 0, x.StatusLabel));
            ShowManagementDetails($"چک‌های {label}", rows);
        });
        Grid.SetRow(checkChart, 1); charts.Children.Add(checkChart);
        var quarterChart = BuildChartPanel("مقایسه مبلغ صورتحساب‌های خرید و فروش بر اساس فصل", () =>
            Enumerable.Range(1, 4).SelectMany(q => new[]
            {
                ($"فصل {q} خرید", _invoiceRows.Where(x => x.FiscalQuarter == q && x.DirectionLabel == "خرید" && x.IsOperationallyEligible).Sum(x => x.TotalAmountRial)),
                ($"فصل {q} فروش", _invoiceRows.Where(x => x.FiscalQuarter == q && x.DirectionLabel == "فروش" && x.IsOperationallyEligible).Sum(x => x.TotalAmountRial))
            }).ToArray(), label =>
            {
                var parts = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 || !int.TryParse(parts[1], out var quarter)) return;
                var direction = parts[2];
                ShowInvoiceManagementDetails($"صورتحساب‌های {direction} فصل {quarter}",
                    _invoiceRows.Where(x => x.FiscalQuarter == quarter && x.DirectionLabel == direction && x.IsOperationallyEligible));
            });
        Grid.SetRow(quarterChart, 1); Grid.SetColumn(quarterChart, 1); charts.Children.Add(quarterChart);
        Grid.SetRow(charts, 3); root.Children.Add(charts);

        var panel = new Border
        {
            Background = System.Windows.Media.Brushes.White,
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(222, 229, 238)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12)
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.Children.Add(new TextBlock { Text = "اشخاص با بیشترین مانده تسویه", FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });
        var peopleGrid = new DataGrid
        {
            ItemsSource = _managementPeople, AutoGenerateColumns = false, IsReadOnly = true,
            CanUserAddRows = false, RowHeight = 34, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, FlowDirection = FlowDirection.RightToLeft,
            SelectionMode = DataGridSelectionMode.Single
        };
        peopleGrid.RowStyle = new Style(typeof(DataGridRow))
        {
            BasedOn = Application.Current.TryFindResource(typeof(DataGridRow)) as Style
        };
        peopleGrid.RowStyle.Setters.Add(new Setter(Control.CursorProperty, System.Windows.Input.Cursors.Hand));
        peopleGrid.SelectionChanged += (_, _) =>
        {
            if (peopleGrid.SelectedItem is not PersonBalanceReportRow person) return;
            ShowInvoiceManagementDetails($"صورتحساب‌های دارای مانده - {person.PersonName}",
                _invoiceRows.Where(x => x.PersonId == person.PersonId && x.IsOperationallyEligible && x.SystemBalanceRial > 0));
        };
        peopleGrid.Columns.Add(new DataGridTextColumn { Header = "شخص / شرکت", Binding = new System.Windows.Data.Binding(nameof(PersonBalanceReportRow.PersonName)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        peopleGrid.Columns.Add(new DataGridTextColumn { Header = "تعداد صورتحساب باز", Binding = new System.Windows.Data.Binding(nameof(PersonBalanceReportRow.InvoiceCount)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        peopleGrid.Columns.Add(new DataGridTextColumn { Header = "مانده تسویه (ریال)", Binding = new System.Windows.Data.Binding(nameof(PersonBalanceReportRow.BalanceLabel)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        Grid.SetRow(peopleGrid, 1); layout.Children.Add(peopleGrid); panel.Child = layout;
        Grid.SetRow(panel, 4); root.Children.Add(panel);
        return new TabItem { Header = "نمای مدیریتی", Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = root
        } };
    }

    private Border BuildChartPanel(string title, Func<(string Label, long Value)[]> valuesFactory, Action<string> openDetails)
    {
        var panel = new Border
        {
            Background = System.Windows.Media.Brushes.White,
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(222, 229, 238)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 8, 8)
        };
        _managementCharts.Add((panel, valuesFactory, openDetails));
        RenderChartPanel(panel, title, valuesFactory(), openDetails);
        return panel;
    }

    private void RefreshManagementCharts()
    {
        foreach (var (panel, valuesFactory, openDetails) in _managementCharts)
        {
            var title = (panel.Child as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text
                ?? string.Empty;
            RenderChartPanel(panel, title, valuesFactory(), openDetails);
        }
    }

    private static void RenderChartPanel(Border panel, string title, (string Label, long Value)[] sourceValues, Action<string> openDetails)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 43, 64)),
            Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        var values = sourceValues.Where(x => x.Value >= 0).ToArray();
        var max = values.Select(x => x.Value).DefaultIfEmpty(0).Max();
        if (values.Length == 0 || max == 0)
        {
            stack.Children.Add(new TextBlock { Text = "داده‌ای برای نمایش وجود ندارد.", Foreground = System.Windows.Media.Brushes.Gray,
                Margin = new Thickness(0, 8, 0, 8) });
        }
        else
        {
            foreach (var item in values)
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3), Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"مشاهده جزئیات: {item.Label}" };
                ToolTipService.SetInitialShowDelay(row, 0);
                row.MouseEnter += (_, _) => row.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(241, 245, 250));
                row.MouseLeave += (_, _) => row.Background = System.Windows.Media.Brushes.Transparent;
                row.MouseLeftButtonUp += (_, e) => { openDetails(item.Label); e.Handled = true; };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = new TextBlock { Text = item.Label, FontSize = 10, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = System.Windows.Media.Brushes.DimGray, TextTrimming = TextTrimming.CharacterEllipsis };
                var track = new Border { Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(238, 242, 247)),
                    Height = 12, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center };
                var bar = new Border { Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(58, 125, 145)),
                    Height = 12, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left,
                    Width = Math.Max(2, 150d * item.Value / max) };
                track.Child = bar;
                var amount = new TextBlock { Text = item.Value.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")),
                    FontSize = 10, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.DarkSlateGray };
                Grid.SetColumn(label, 0); Grid.SetColumn(track, 1); Grid.SetColumn(amount, 2);
                row.Children.Add(label); row.Children.Add(track); row.Children.Add(amount); stack.Children.Add(row);
            }
        }
        panel.Child = stack;
    }

    private void ShowInvoiceManagementDetails(string title, IEnumerable<InvoiceReportRow> source)
    {
        var rows = source.OrderByDescending(x => x.SystemBalanceRial).Select(x =>
            new ManagementDetailRow(x.IssueDateLabel, x.PersonName, x.TaxNumber, x.DirectionLabel,
                x.TotalAmountRial, x.SystemBalanceRial, x.SystemStatus + " | " + x.StateLabel));
        ShowManagementDetails(title, rows);
    }

    private void ShowManagementDetails(string title, IEnumerable<ManagementDetailRow> source)
    {
        var rows = source.ToList();
        var window = new Window
        {
            Title = title, Width = 1120, Height = 680, MinWidth = 850, MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = Window.GetWindow(this), FlowDirection = FlowDirection.RightToLeft,
            Background = System.Windows.Media.Brushes.White, FontFamily = new System.Windows.Media.FontFamily("Segoe UI")
        };
        var root = new DockPanel { Margin = new Thickness(18) };
        var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        heading.Children.Add(new TextBlock { Text = title, FontSize = 19, FontWeight = FontWeights.Bold,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 43, 64)) });
        heading.Children.Add(new TextBlock { Text = $"تعداد ردیف‌ها: {rows.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} | برای مرتب‌سازی روی عنوان ستون کلیک کنید.",
            Margin = new Thickness(0, 5, 0, 0), Foreground = System.Windows.Media.Brushes.Gray, FontSize = 11 });
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var grid = new DataGrid
        {
            ItemsSource = rows, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            CanUserSortColumns = true, CanUserResizeColumns = true, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 38,
            ClipboardCopyMode = DataGridClipboardCopyMode.IncludeHeader, MinHeight = 300
        };
        grid.Columns.Add(new DataGridTextColumn { Header = "تاریخ", Binding = new Binding(nameof(ManagementDetailRow.Date)), Width = 105 });
        grid.Columns.Add(new DataGridTextColumn { Header = "شخص / شرکت", Binding = new Binding(nameof(ManagementDetailRow.Person)), Width = new DataGridLength(1.5, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "شماره / مرجع", Binding = new Binding(nameof(ManagementDetailRow.Reference)), Width = new DataGridLength(1.4, DataGridLengthUnitType.Star) });
        grid.Columns.Add(new DataGridTextColumn { Header = "نوع", Binding = new Binding(nameof(ManagementDetailRow.Type)), Width = 105 });
        grid.Columns.Add(new DataGridTextColumn { Header = "مبلغ (ریال)", Binding = new Binding(nameof(ManagementDetailRow.AmountLabel)), Width = 145 });
        grid.Columns.Add(new DataGridTextColumn { Header = "مانده / تخصیص (ریال)", Binding = new Binding(nameof(ManagementDetailRow.BalanceLabel)), Width = 155 });
        grid.Columns.Add(new DataGridTextColumn { Header = "وضعیت / توضیحات", Binding = new Binding(nameof(ManagementDetailRow.Status)), Width = new DataGridLength(1.5, DataGridLengthUnitType.Star) });
        var gridHost = new Grid();
        gridHost.Children.Add(grid);
        if (rows.Count == 0)
            gridHost.Children.Add(new TextBlock
            {
                Text = "برای این بخش اطلاعاتی وجود ندارد.",
                Foreground = System.Windows.Media.Brushes.Gray,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            });
        root.Children.Add(gridHost);
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 0, 0) };
        var close = new Button { Content = "بستن", Padding = new Thickness(18, 8, 18, 8), MinWidth = 90 };
        close.Click += (_, _) => window.Close();
        var export = new Button { Content = "خروجی Excel", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) };
        export.Click += (_, _) =>
        {
            try { ReportOutputService.ExportToExcel(window, grid, title, $"تاریخ تهیه: {PersianDateFormatter.Format(DateTime.Now)}"); }
            catch (Exception ex) { MessageBox.Show(window, $"ساخت فایل Excel انجام نشد.\\n\\n{ex.Message}", "خطا در خروجی Excel", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        var print = new Button { Content = "پیش‌نمایش و چاپ", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 8, 0) };
        print.Click += (_, _) =>
        {
            var document = ReportOutputService.CreatePrintDocument(grid, title, $"تاریخ تهیه: {PersianDateFormatter.Format(DateTime.Now)}");
            new ReportPrintPreviewWindow(document, title) { Owner = window }.ShowDialog();
        };
        footer.Children.Add(close);
        footer.Children.Add(export);
        footer.Children.Add(print);
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        window.Content = root;
        window.ShowDialog();
    }

    private static TextBlock AddManagementCard(Panel parent, string label)
    {
        var border = new Border
        {
            Background = System.Windows.Media.Brushes.White,
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(222, 229, 238)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12), Margin = new Thickness(0, 0, 8, 0)
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = System.Windows.Media.Brushes.Gray, TextWrapping = TextWrapping.Wrap });
        var value = new TextBlock { Text = "—", FontSize = 17, FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 7, 0, 0), Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 43, 64)) };
        stack.Children.Add(value); border.Child = stack; parent.Children.Add(border);
        return value;
    }

    private void UpdateManagementSummary()
    {
        var eligible = _invoiceRows.Where(x => x.IsOperationallyEligible && x.SystemBalanceRial > 0).ToList();
        _managementInvoiceCountText.Text = _invoiceRows.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        _managementOutstandingText.Text = FormatRial(eligible.Sum(x => x.SystemBalanceRial));
        _managementPaymentText.Text = FormatRial(_transactionRows.Where(x => x.DirectionFilter == "Payment").Sum(x => x.AmountRial));
        _managementReceiptText.Text = FormatRial(_transactionRows.Where(x => x.DirectionFilter == "Receipt").Sum(x => x.AmountRial));
        _managementPendingAllocationText.Text = FormatRial(_transactionRows.Sum(x => x.PendingRial + x.NoResponseRial));
        _managementPendingChecksText.Text = FormatRial(_checkRows.Where(x => x.StatusFilter == "Pending").Sum(x => x.AmountRial));
        _managementPurchaseTotalText.Text = FormatRial(_invoiceRows.Where(x => x.DirectionLabel == "خرید").Sum(x => x.TotalAmountRial));
        _managementSalesTotalText.Text = FormatRial(_invoiceRows.Where(x => x.DirectionLabel == "فروش").Sum(x => x.TotalAmountRial));
        _managementPeople.Clear();
        foreach (var person in eligible.GroupBy(x => new { x.PersonId, x.PersonName })
                     .Select(group => new PersonBalanceReportRow(group.Key.PersonId, group.Key.PersonName, group.Count(), group.Sum(x => x.SystemBalanceRial)))
                     .OrderByDescending(x => x.BalanceRial).Take(10))
            _managementPeople.Add(person);
    }



    private sealed record ManagementDetailRow(string Date, string Person, string Reference, string Type, long AmountRial, long BalanceRial, string Status)
    {
        public string AmountLabel => AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string BalanceLabel => BalanceRial == 0 ? "—" : BalanceRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }
    private sealed record PersonChoice(Guid Id, string DisplayName);
    private sealed record PersonBalanceReportRow(Guid PersonId, string PersonName, int InvoiceCount, long BalanceRial)
    {
        public string BalanceLabel => BalanceRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    private sealed record InvoiceReportRow(
        Guid Id, Guid PersonId, DateOnly? IssueDate, string TaxNumber, string DirectionLabel, string IssueDateLabel,
        int? FiscalYear, int? FiscalQuarter, string PeriodLabel, string PersonName,
        long TotalAmountRial, long VatAmountRial, long SystemBalanceRial,
        string SystemStatus, string StateLabel, string StatusFilter, bool IsOperationallyEligible)
    {
        public string VatAmountLabel => VatAmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string TotalAmountLabel => TotalAmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string SystemBalanceLabel => SystemBalanceRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    private sealed record TransactionReportRow(
        Guid Id, DateOnly TransactionDate, string DateLabel, int FiscalYear, int FiscalQuarter,
        string DirectionLabel, string DirectionFilter, Guid PersonId, string PersonName,
        string MethodFilter, string MethodLabel, long AmountRial, long AllocatedRial,
        long ConfirmedRial, long PendingRial, long NoResponseRial, long RejectedRial, long UnallocatedRial, string Description)
    {
        public string AmountLabel => AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string AllocatedLabel => AllocatedRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string ConfirmedLabel => ConfirmedRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string PendingLabel => PendingRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string NoResponseLabel => NoResponseRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        public string UnallocatedLabel => UnallocatedRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }

    private sealed record CheckReportRow(
        Guid Id, DateOnly InstrumentDate, DateOnly DueDate, int FiscalYear, int FiscalQuarter, string CheckNumber, string DirectionLabel, string DirectionFilter,
        Guid PersonId, string PersonName, string BankName, long AmountRial,
        string InstrumentDateLabel, string DueDateLabel, string ClearedDateLabel,
        string StatusLabel, string StatusFilter)
    {
        public string AmountLabel => AmountRial.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    }
}
