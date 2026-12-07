using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public partial class FinancialTransactionsWindow : Window
{
    private readonly ObservableCollection<InvoiceAllocationRow> _allocations = [];
    private readonly FinancialTransactionDirection _fixedDirection;
    private bool _ready;
    private bool _loadingPeople;

    public FinancialTransactionsWindow(FinancialTransactionDirection direction)
    {
        _fixedDirection = direction;
        InitializeComponent();
        AllocationsGrid.ItemsSource = _allocations;
        DateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckActionDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckIssueDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckDueDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        Title = direction == FinancialTransactionDirection.Payment
            ? "پرداخت‌ها | MoadianDesk"
            : "دریافت‌ها | MoadianDesk";
        PageHeading.Text = direction == FinancialTransactionDirection.Payment
            ? "ثبت پرداخت‌های واقعی به تأمین‌کنندگان"
            : "ثبت دریافت‌های واقعی از مشتریان";
        PageSubtitle.Text = direction == FinancialTransactionDirection.Payment
            ? "ثبت پرداخت مستقل از پرداخت‌های سامانه‌ای؛ تخصیص به صورتحساب‌های خرید باز."
            : "ثبت دریافت مستقل از پرداخت‌های سامانه‌ای؛ تخصیص به صورتحساب‌های فروش باز.";
        LetterOfCreditItem.IsEnabled = direction != FinancialTransactionDirection.Receipt;
        MethodCombo.SelectedIndex = 0;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _ready = true;
        try
        {
            await LoadPeopleAsync();
            await LoadInvoicesAsync();
            await LoadRecentTransactionsAsync();
            await LoadChecksAsync();
        }
        catch (Exception exception)
        {
            StatusText.Text = "بارگذاری اطلاعات با خطا مواجه شد.";
            MessageBox.Show(this,
                $"اطلاعات پنجره پرداخت‌ها و دریافت‌ها بارگذاری نشد.\n\n{exception.Message}",
                "خطا در بارگذاری", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MethodCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CheckFieldsPanel is null) return;
        var isCheck = MethodCombo.SelectedItem is ComboBoxItem item && item.Tag?.ToString() == "Check";
        CheckFieldsPanel.Visibility = isCheck ? Visibility.Visible : Visibility.Collapsed;
        AmountText.IsEnabled = !isCheck;
    }

    private async void PersonCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_loadingPeople) await LoadInvoicesAsync();
    }

    private async Task LoadPeopleAsync()
    {
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var role = SelectedDirection == FinancialTransactionDirection.Payment
            ? PersonRoleType.Supplier
            : PersonRoleType.Customer;
        var people = await db.Persons.AsNoTracking()
            .Where(person => person.Roles.Any(personRole => personRole.Role == role))
            .OrderBy(person => person.DisplayName)
            .Select(person => new PersonChoice { Id = person.Id, DisplayName = person.DisplayName })
            .ToListAsync();
        _loadingPeople = true;
        try
        {
            PersonCombo.ItemsSource = people;
            PersonCombo.SelectedIndex = people.Count > 0 ? 0 : -1;
        }
        finally
        {
            _loadingPeople = false;
        }
        if (people.Count == 0)
            StatusText.Text = SelectedDirection == FinancialTransactionDirection.Payment
                ? "هنوز تأمین‌کننده‌ای ثبت نشده است؛ ابتدا فایل خرید نسیه را وارد کنید."
                : "هنوز خریداری ثبت نشده است؛ ابتدا فایل فروش نسیه را وارد کنید.";
    }

    private async Task LoadInvoicesAsync()
    {
        _allocations.Clear();
        if (PersonCombo.SelectedValue is not Guid personId) return;
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var invoiceDirection = SelectedDirection == FinancialTransactionDirection.Payment
            ? InvoiceDirection.Purchase
            : InvoiceDirection.Sales;
        var invoices = await db.Invoices.AsNoTracking()
            .Where(invoice => invoice.PersonId == personId &&
                invoice.Direction == invoiceDirection &&
                invoice.InternalBalanceRial > 0 &&
                invoice.SystemSettlementBalanceRial > 0 &&
                invoice.IsEligibleForDefinitiveBalance &&
                !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse)
            .OrderBy(invoice => invoice.IssueDate)
            .ToListAsync();
        foreach (var invoice in invoices)
        {
            _allocations.Add(new InvoiceAllocationRow
            {
                InvoiceId = invoice.Id,
                TaxInvoiceNumber = invoice.TaxInvoiceNumber,
                IssueDateLabel = PersianDateFormatter.Format(invoice.IssueDate),
                RemainingBalanceRial = invoice.InternalBalanceRial,
                RemainingBalanceLabel = invoice.InternalBalanceRial.ToString("N0")
            });
        }
        StatusText.Text = invoices.Count == 0
            ? "برای این شخص صورتحساب تأییدشده با مانده باز پیدا نشد."
            : $"{invoices.Count:N0} صورتحساب باز برای تخصیص در دسترس است.";
    }


    private async Task LoadChecksAsync()
    {
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var checkDirection = _fixedDirection == FinancialTransactionDirection.Payment
            ? CheckDirection.Issued : CheckDirection.Received;
        var checks = await db.CheckInstruments.AsNoTracking().Include(x => x.Person)
            .Where(x => x.Direction == checkDirection)
            .ToListAsync();
        // SQLite cannot translate DateTimeOffset ordering; sort after materializing.
        checks = checks.OrderByDescending(x => x.CreatedAtUtc).ToList();
        ChecksGrid.ItemsSource = checks.Select(x => new CheckRow
        {
            Id = x.Id, CheckNumber = x.CheckNumber, PersonName = x.Person.DisplayName,
            AmountLabel = x.AmountRial.ToString("N0"), DueDateLabel = FormatJalali(x.DueDate),
            StatusLabel = x.Status switch {
                CheckStatus.Pending => "در انتظار سررسید",
                CheckStatus.Cleared => "وصول‌شده",
                CheckStatus.Bounced => "برگشتی",
                CheckStatus.Cancelled => "باطل‌شده",
                _ => "نامشخص"
            }
        }).ToList();
    }

    private async void CheckStatus_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ChecksGrid.SelectedItem is not CheckRow selected)
                throw new InvalidOperationException("ابتدا چک موردنظر را از فهرست انتخاب کنید.");
            if (sender is not Button button || !Enum.TryParse<CheckStatus>(button.Tag?.ToString(), out var status))
                throw new InvalidOperationException("عملیات وضعیت چک معتبر نیست.");
            if (!TryParseJalaliDate(CheckActionDateText.Text, out var actionDate))
                throw new InvalidOperationException("تاریخ اقدام را به شکل شمسی معتبر وارد کنید.");
            await using var db = MoadianDatabase.CreateContext();
            var service = new FinancialTransactionService(db);
            await service.ChangeCheckStatusAsync(selected.Id, status, actionDate);
            await LoadChecksAsync();
            await LoadRecentTransactionsAsync();
            MessageBox.Show(this, "وضعیت چک به‌روزرسانی شد و سابقه آن حفظ شد.",
                "ثبت وضعیت چک", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "تغییر وضعیت چک ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task LoadRecentTransactionsAsync()
    {
        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var reversedCheckTransactionIds = await db.CheckInstruments.AsNoTracking()
            .Where(check => check.Status == CheckStatus.Bounced && check.FinancialTransactionId.HasValue)
            .Select(check => check.FinancialTransactionId!.Value)
            .ToListAsync();
        var transactions = await db.FinancialTransactions.AsNoTracking()
            .Include(transaction => transaction.Person)
            .Include(transaction => transaction.Allocations)
            .Where(transaction => transaction.Direction == _fixedDirection &&
                !reversedCheckTransactionIds.Contains(transaction.Id))
            .OrderByDescending(transaction => transaction.TransactionDate)
            .ToListAsync();
        // SQLite cannot translate DateTimeOffset ordering. Apply the UTC timestamp
        // tie-breaker after materializing the records, then keep the newest 50.
        transactions = transactions
            .OrderByDescending(transaction => transaction.TransactionDate)
            .ThenByDescending(transaction => transaction.CreatedAtUtc)
            .Take(50)
            .ToList();
        RecentTransactionsGrid.ItemsSource = transactions.Select(transaction => new RecentTransactionRow
        {
            DateLabel = FormatJalali(transaction.TransactionDate),
            PersonName = transaction.Person.DisplayName,
            MethodLabel = MethodLabel(transaction.Method),
            AmountLabel = transaction.AmountRial.ToString("N0"),
            AllocatedLabel = transaction.Allocations.Sum(allocation => allocation.AmountRial).ToString("N0")
        }).ToList();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            AllocationsGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AllocationsGrid.CommitEdit(DataGridEditingUnit.Row, true);
            if (PersonCombo.SelectedValue is not Guid personId)
                throw new InvalidOperationException("ابتدا شخص یا شرکت را انتخاب کنید.");
            if (MethodCombo.SelectedItem is not ComboBoxItem methodItem ||
                !Enum.TryParse<FinancialTransactionMethod>(methodItem.Tag?.ToString(), out var method))
                throw new InvalidOperationException("روش پرداخت یا دریافت را انتخاب کنید.");
            var amount = 0L;
            var transactionDate = default(DateOnly);
            if (method != FinancialTransactionMethod.Check)
            {
                if (!TryParseRial(AmountText.Text, out amount) || amount <= 0)
                    throw new InvalidOperationException("مبلغ کل باید عدد صحیح و بیشتر از صفر باشد.");
                if (!TryParseJalaliDate(DateText.Text, out transactionDate))
                    throw new InvalidOperationException("تاریخ شمسی را به شکل ۱۴۰۵/۰۷/۱۴ وارد کنید.");
            }

            if (method == FinancialTransactionMethod.Check)
            {
                if (string.IsNullOrWhiteSpace(CheckNumberText.Text))
                    throw new InvalidOperationException("شماره چک الزامی است.");
                if (!TryParseJalaliDate(CheckIssueDateText.Text, out var issueDate))
                    throw new InvalidOperationException("تاریخ صدور چک الزامی و باید معتبر باشد.");
                if (!TryParseJalaliDate(CheckDueDateText.Text, out var dueDate))
                    throw new InvalidOperationException("تاریخ سررسید چک الزامی و باید معتبر باشد.");
                if (!TryParseRial(CheckAmountText.Text, out var checkAmount) || checkAmount <= 0)
                    throw new InvalidOperationException("مبلغ چک الزامی و باید بیشتر از صفر باشد.");
                await using var checkDb = MoadianDatabase.CreateContext();
                var checkService = new FinancialTransactionService(checkDb);
                await checkService.CreateCheckAsync(personId, SelectedDirection, CheckNumberText.Text,
                    checkAmount, issueDate, dueDate, SayadIdentifierText.Text, BankNameText.Text,
                    BranchNameText.Text, AccountHolderText.Text, DescriptionText.Text);
                MessageBox.Show(this, "چک ثبت شد. تا زمان ثبت وصول، اثر مالی ندارد.",
                    "ثبت چک", MessageBoxButton.OK, MessageBoxImage.Information);
                CheckNumberText.Clear();
                CheckAmountText.Text = "0";
                SayadIdentifierText.Clear(); BankNameText.Clear(); BranchNameText.Clear(); AccountHolderText.Clear();
                DescriptionText.Clear();
                StatusText.Text = "چک با وضعیت ثبت‌شده ذخیره شد؛ پس از وصول در عملیات مالی اثر خواهد داشت.";
                return;
            }

            var allocationInputs = new List<FinancialAllocationInput>();
            foreach (var row in _allocations)
            {
                if (!TryParseRial(row.AllocationAmountText, out var allocationAmount))
                    throw new InvalidOperationException($"مبلغ تخصیص صورتحساب {row.TaxInvoiceNumber} معتبر نیست.");
                if (allocationAmount < 0)
                    throw new InvalidOperationException("مبلغ تخصیص نمی‌تواند منفی باشد.");
                if (allocationAmount > 0)
                    allocationInputs.Add(new FinancialAllocationInput(row.InvoiceId, allocationAmount));
            }

            var input = new CreateFinancialTransactionInput(
                personId, SelectedDirection, method, amount, transactionDate,
                DescriptionText.Text, allocationInputs);
            await using var db = MoadianDatabase.CreateContext();
            var service = new FinancialTransactionService(db);
            await service.CreateAsync(input);

            MessageBox.Show(this, "عملیات مالی ثبت شد و تخصیص‌ها در مانده صورتحساب‌ها اعمال شدند.",
                "ثبت موفق", MessageBoxButton.OK, MessageBoxImage.Information);
            AmountText.Text = "0";
            DescriptionText.Clear();
            await LoadInvoicesAsync();
            await LoadRecentTransactionsAsync();
            StatusText.Text = "پرداخت یا دریافت با موفقیت ثبت شد.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "ثبت عملیات ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private FinancialTransactionDirection SelectedDirection => _fixedDirection;

    private static bool TryParseRial(string? value, out long amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim()
            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3")
            .Replace("۴", "4").Replace("۵", "5").Replace("۶", "6").Replace("۷", "7")
            .Replace("۸", "8").Replace("۹", "9")
            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3")
            .Replace("٤", "4").Replace("٥", "5").Replace("٦", "6").Replace("٧", "7")
            .Replace("٨", "8").Replace("٩", "9")
            .Replace(",", string.Empty).Replace("٬", string.Empty).Replace("ریال", string.Empty).Trim();
        return long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out amount);
    }

    private static bool TryParseJalaliDate(string? value, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var normalized = value.Trim()
            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3")
            .Replace("۴", "4").Replace("۵", "5").Replace("۶", "6").Replace("۷", "7")
            .Replace("۸", "8").Replace("۹", "9");
        var parts = normalized.Split('/', '-', '.');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0], out var year) ||
            !int.TryParse(parts[1], out var month) ||
            !int.TryParse(parts[2], out var day)) return false;
        try
        {
            var calendar = new PersianCalendar();
            date = DateOnly.FromDateTime(calendar.ToDateTime(year, month, day, 0, 0, 0, 0));
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static string FormatJalali(DateOnly date)
    {
        var calendar = new PersianCalendar();
        return $"{calendar.GetYear(date.ToDateTime(TimeOnly.MinValue)):0000}/{calendar.GetMonth(date.ToDateTime(TimeOnly.MinValue)):00}/{calendar.GetDayOfMonth(date.ToDateTime(TimeOnly.MinValue)):00}";
    }

    private static string MethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.BankTransfer => "حواله / انتقال بانکی",
        FinancialTransactionMethod.Check => "چک",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => "نامشخص"
    };

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class PersonChoice
    {
        public Guid Id { get; init; }
        public string DisplayName { get; init; } = string.Empty;
    }

    private sealed class InvoiceAllocationRow
    {
        public Guid InvoiceId { get; init; }
        public string TaxInvoiceNumber { get; init; } = string.Empty;
        public string IssueDateLabel { get; init; } = string.Empty;
        public long RemainingBalanceRial { get; init; }
        public string RemainingBalanceLabel { get; init; } = string.Empty;
        public string AllocationAmountText { get; set; } = "0";
    }

    private sealed class CheckRow
    {
        public Guid Id { get; init; }
        public string CheckNumber { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public string AmountLabel { get; init; } = string.Empty;
        public string DueDateLabel { get; init; } = string.Empty;
        public string StatusLabel { get; init; } = string.Empty;
    }

    private sealed class RecentTransactionRow
    {
        public string DateLabel { get; init; } = string.Empty;
        public string DirectionLabel { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public string MethodLabel { get; init; } = string.Empty;
        public string AmountLabel { get; init; } = string.Empty;
        public string AllocatedLabel { get; init; } = string.Empty;
    }
}
