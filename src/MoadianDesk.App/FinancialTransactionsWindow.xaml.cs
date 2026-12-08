using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public partial class FinancialTransactionsWindow : WorkspacePage
{
    private readonly FinancialTransactionDirection _fixedDirection;
    private Guid? _editingTransactionId;
    private Guid? _editingCheckId;

    public FinancialTransactionsWindow(FinancialTransactionDirection direction)
    {
        _fixedDirection = direction;
        InitializeComponent();
        DateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckActionDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckIssueDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckDueDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        PageHeading.Text = direction == FinancialTransactionDirection.Payment
            ? "ثبت پرداختی به تأمین‌کنندگان"
            : "ثبت دریافتی از مشتریان";
        PageSubtitle.Text = direction == FinancialTransactionDirection.Payment
            ? "ثبت پرداخت مستقل از پرداخت‌های سامانه‌ای؛ تخصیص به صورتحساب‌های خرید باز."
            : "ثبت دریافت مستقل از پرداخت‌های سامانه‌ای؛ تخصیص به صورتحساب‌های فروش باز.";
        LetterOfCreditItem.IsEnabled = direction != FinancialTransactionDirection.Receipt;
        MethodCombo.SelectedIndex = 0;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await LoadPeopleAsync();
            await LoadRecentTransactionsAsync();
            await LoadChecksAsync();
        }
        catch (Exception exception)
        {
            StatusText.Text = "بارگذاری اطلاعات با خطا مواجه شد.";
            MessageBox.Show(Window.GetWindow(this),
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

    private void PersonCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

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
        PersonCombo.ItemsSource = people;
        PersonCombo.SelectedIndex = people.Count > 0 ? 0 : -1;
        if (people.Count == 0)
            StatusText.Text = SelectedDirection == FinancialTransactionDirection.Payment
                ? "هنوز تأمین‌کننده‌ای ثبت نشده است؛ ابتدا فایل خرید نسیه را وارد کنید."
                : "هنوز خریداری ثبت نشده است؛ ابتدا فایل فروش نسیه را وارد کنید.";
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
            AmountLabel = x.AmountRial.ToString("N0"), AmountRial = x.AmountRial,
            IssueDateLabel = FormatJalali(x.InstrumentDate), DueDateLabel = FormatJalali(x.DueDate),
            SayadIdentifier = x.SayadIdentifier ?? "", BankName = x.BankName ?? "",
            BranchName = x.BranchName ?? "", AccountHolder = x.AccountHolder ?? "",
            CanEdit = x.Status == CheckStatus.Pending && !x.FinancialTransactionId.HasValue,
            StatusLabel = x.Status switch {
                CheckStatus.Pending => "در انتظار سررسید",
                CheckStatus.Cleared => "وصول‌شده",
                CheckStatus.Bounced => "برگشتی",
                CheckStatus.Cancelled => "باطل‌شده",
                _ => "نامشخص"
            }
        }).ToList();
    }

    private async void EditCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { Tag: Guid checkId })
                throw new InvalidOperationException("چک انتخاب‌شده معتبر نیست.");
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var check = await db.CheckInstruments.AsNoTracking().SingleOrDefaultAsync(x => x.Id == checkId)
                ?? throw new InvalidOperationException("چک موردنظر پیدا نشد.");
            if (check.Status != CheckStatus.Pending || check.FinancialTransactionId.HasValue)
                throw new InvalidOperationException("فقط چک‌های ثبت‌شده و هنوز وصول‌نشده قابل ویرایش هستند.");

            _editingCheckId = check.Id;
            _editingTransactionId = null;
            PersonCombo.SelectedValue = check.PersonId;
            foreach (var item in MethodCombo.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag?.ToString() == "Check") { MethodCombo.SelectedItem = item; break; }
            }
            CheckNumberText.Text = check.CheckNumber;
            CheckAmountText.Text = check.AmountRial.ToString("N0");
            CheckIssueDateText.Text = FormatJalali(check.InstrumentDate);
            CheckDueDateText.Text = FormatJalali(check.DueDate);
            SayadIdentifierText.Text = check.SayadIdentifier ?? "";
            BankNameText.Text = check.BankName ?? "";
            BranchNameText.Text = check.BranchName ?? "";
            AccountHolderText.Text = check.AccountHolder ?? "";
            DescriptionText.Clear();
            SaveButton.Content = "ذخیره ویرایش چک";
            CancelEditButton.Visibility = Visibility.Visible;
            StatusText.Text = "ویرایش چک فعال است؛ فقط چک‌های هنوز وصول‌نشده قابل اصلاح هستند.";
            CheckNumberText.Focus();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "ویرایش چک ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void CheckHistory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { Tag: Guid checkId })
                throw new InvalidOperationException("چک انتخاب‌شده معتبر نیست.");
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var events = await db.FinancialTransactionEvents.AsNoTracking()
                .Where(x => x.CheckInstrumentId == checkId).ToListAsync();
            var lines = events.OrderBy(x => x.CreatedAtUtc).Select(x =>
                $"{x.CreatedAtUtc.ToLocalTime():yyyy/MM/dd HH:mm} | {EventText(x.EventType)} | {x.AmountRial:N0} ریال" +
                (x.EffectiveDate.HasValue ? $" | تاریخ اثر: {FormatJalali(x.EffectiveDate.Value)}" : "") +
                (string.IsNullOrWhiteSpace(x.Notes) ? "" : $" | {x.Notes}"));
            MessageBox.Show(Window.GetWindow(this), string.Join(Environment.NewLine, lines),
                "سابقه چک", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "نمایش سابقه چک ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string EventText(FinancialEventType type) => type switch
    {
        FinancialEventType.Created => "ثبت اولیه",
        FinancialEventType.Updated => "ویرایش",
        FinancialEventType.Cleared => "وصول",
        FinancialEventType.Bounced => "برگشت",
        FinancialEventType.Reversed => "معکوس‌سازی / ابطال",
        FinancialEventType.AllocationCreated => "ایجاد تخصیص",
        FinancialEventType.AllocationReversed => "برگشت اثر تخصیص",
        FinancialEventType.AllocationStatusChanged => "تغییر وضعیت تخصیص",
        _ => "رویداد مالی"
    };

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
            MessageBox.Show(Window.GetWindow(this), "وضعیت چک به‌روزرسانی شد و سابقه آن حفظ شد.",
                "ثبت وضعیت چک", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "تغییر وضعیت چک ناموفق بود",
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
            Id = transaction.Id,
            CanEdit = transaction.Method != FinancialTransactionMethod.Check,
            DateLabel = FormatJalali(transaction.TransactionDate),
            PersonName = transaction.Person.DisplayName,
            MethodLabel = MethodLabel(transaction.Method),
            AmountLabel = transaction.AmountRial.ToString("N0"),
            AllocatedLabel = transaction.Allocations.Sum(allocation => allocation.AmountRial).ToString("N0")
        }).ToList();
    }

    private async void EditTransaction_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button { Tag: Guid transactionId })
                throw new InvalidOperationException("عملیات انتخاب‌شده معتبر نیست.");
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transaction = await db.FinancialTransactions.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == transactionId)
                ?? throw new InvalidOperationException("عملیات مالی موردنظر پیدا نشد.");
            if (transaction.Method == FinancialTransactionMethod.Check)
                throw new InvalidOperationException("ویرایش چک از طریق چرخه مدیریت چک انجام می‌شود.");

            _editingTransactionId = transaction.Id;
            PersonCombo.SelectedValue = transaction.PersonId;
            AmountText.Text = transaction.AmountRial.ToString("N0");
            DateText.Text = FormatJalali(transaction.TransactionDate);
            DescriptionText.Text = transaction.Description ?? string.Empty;
            foreach (var item in MethodCombo.Items.OfType<ComboBoxItem>())
            {
                if (Enum.TryParse<FinancialTransactionMethod>(item.Tag?.ToString(), out var method) &&
                    method == transaction.Method)
                {
                    MethodCombo.SelectedItem = item;
                    break;
                }
            }
            SaveButton.Content = "ذخیره ویرایش";
            CancelEditButton.Visibility = Visibility.Visible;
            StatusText.Text = "حالت ویرایش فعال است؛ پس از ذخیره، سابقه اصلاح در تاریخچه ثبت می‌شود.";
            AmountText.Focus();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "ویرایش عملیات ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void CancelEdit_Click(object sender, RoutedEventArgs e) => ResetEditForm();

    private void ResetEditForm()
    {
        _editingTransactionId = null;
        _editingCheckId = null;
        AmountText.Text = "0";
        DateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        DescriptionText.Clear();
        CheckNumberText.Clear(); CheckAmountText.Text = "0";
        CheckIssueDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        CheckDueDateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        SayadIdentifierText.Clear(); BankNameText.Clear(); BranchNameText.Clear(); AccountHolderText.Clear();
        MethodCombo.SelectedIndex = 0;
        SaveButton.Content = "ثبت عملیات";
        CancelEditButton.Visibility = Visibility.Collapsed;
        StatusText.Text = "عملیات مالی جدید را وارد کنید.";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PersonCombo.SelectedValue is not Guid personId)
                throw new InvalidOperationException("ابتدا شخص یا شرکت را انتخاب کنید.");
            if (MethodCombo.SelectedItem is not ComboBoxItem methodItem ||
                !Enum.TryParse<FinancialTransactionMethod>(methodItem.Tag?.ToString(), out var method))
                throw new InvalidOperationException("روش پرداخت یا دریافت را انتخاب کنید.");
            if (_editingTransactionId.HasValue && method == FinancialTransactionMethod.Check)
                throw new InvalidOperationException("تبدیل عملیات عادی به چک از فرم ویرایش مجاز نیست؛ چک باید در دفتر چک ثبت شود.");
            if (_editingCheckId.HasValue && method != FinancialTransactionMethod.Check)
                throw new InvalidOperationException("در حالت ویرایش چک، روش عملیات را نمی‌توان به پرداخت یا دریافت عادی تغییر داد.");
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
                if (_editingCheckId.HasValue)
                {
                    await checkService.UpdateCheckAsync(_editingCheckId.Value, new UpdateCheckInput(
                        personId, SelectedDirection, CheckNumberText.Text, checkAmount, issueDate, dueDate,
                        SayadIdentifierText.Text, BankNameText.Text, BranchNameText.Text,
                        AccountHolderText.Text, DescriptionText.Text));
                    ResetEditForm();
                    MessageBox.Show(Window.GetWindow(this), "مشخصات چک اصلاح شد و سابقه ویرایش ثبت گردید.",
                        "ویرایش موفق", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    await checkService.CreateCheckAsync(personId, SelectedDirection, CheckNumberText.Text,
                        checkAmount, issueDate, dueDate, SayadIdentifierText.Text, BankNameText.Text,
                        BranchNameText.Text, AccountHolderText.Text, DescriptionText.Text);
                    CheckNumberText.Clear();
                    CheckAmountText.Text = "0";
                    SayadIdentifierText.Clear(); BankNameText.Clear(); BranchNameText.Clear(); AccountHolderText.Clear();
                    DescriptionText.Clear();
                    StatusText.Text = "چک ذخیره شد؛ فرم برای ثبت عملیات بعدی باز است.";
                    MessageBox.Show(Window.GetWindow(this), "اطلاعات چک با موفقیت ذخیره شد.",
                        "ذخیره موفق", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                await LoadChecksAsync();
                return;
            }

            var input = new CreateFinancialTransactionInput(
                personId, SelectedDirection, method, amount, transactionDate,
                DescriptionText.Text, []);
            await using var db = MoadianDatabase.CreateContext();
            var service = new FinancialTransactionService(db);
            if (_editingTransactionId.HasValue)
            {
                await service.UpdateAsync(_editingTransactionId.Value, new UpdateFinancialTransactionInput(
                    personId, SelectedDirection, method, amount, transactionDate, DescriptionText.Text));
                ResetEditForm();
                MessageBox.Show(Window.GetWindow(this), "ویرایش عملیات با موفقیت ذخیره شد و سابقه آن ثبت گردید.",
                    "ویرایش موفق", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                await service.CreateUnallocatedAsync(input);
                AmountText.Text = "0";
                DescriptionText.Clear();
                MessageBox.Show(Window.GetWindow(this), "عملیات با موفقیت ذخیره شد.",
                    "ذخیره موفق", MessageBoxButton.OK, MessageBoxImage.Information);
                StatusText.Text = "عملیات ذخیره شد؛ فرم برای ثبت مورد بعدی باز است.";
            }
            await LoadRecentTransactionsAsync();
        }
        catch (Exception exception)
        {
            MessageBox.Show(Window.GetWindow(this), exception.Message, "ثبت عملیات ناموفق بود",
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

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();

    private sealed class PersonChoice
    {
        public Guid Id { get; init; }
        public string DisplayName { get; init; } = string.Empty;
    }

    private sealed class CheckRow
    {
        public Guid Id { get; init; }
        public string CheckNumber { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public long AmountRial { get; init; }
        public string AmountLabel { get; init; } = string.Empty;
        public string IssueDateLabel { get; init; } = string.Empty;
        public string DueDateLabel { get; init; } = string.Empty;
        public string StatusLabel { get; init; } = string.Empty;
        public string SayadIdentifier { get; init; } = string.Empty;
        public string BankName { get; init; } = string.Empty;
        public string BranchName { get; init; } = string.Empty;
        public string AccountHolder { get; init; } = string.Empty;
        public bool CanEdit { get; init; }
    }

    private sealed class RecentTransactionRow
    {
        public Guid Id { get; init; }
        public bool CanEdit { get; init; }
        public string DateLabel { get; init; } = string.Empty;
        public string DirectionLabel { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public string MethodLabel { get; init; } = string.Empty;
        public string AmountLabel { get; init; } = string.Empty;
        public string AllocatedLabel { get; init; } = string.Empty;
    }
}
