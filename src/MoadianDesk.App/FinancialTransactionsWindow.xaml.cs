using System.Globalization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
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
    private readonly LocalUserSession? _session;
    private Guid? _editingTransactionId;
    private Guid? _editingCheckId;
    private ICollectionView? _peopleView;
    private int _wizardStep = 1;
    private bool _suppressPersonFilter;
    private readonly Guid? _focusRecordId;
    private readonly bool _focusCheck;
    private readonly ObservableCollection<BatchTransactionRow> _batchRows = [];
    public ObservableCollection<BatchTransactionRow> BatchRows => _batchRows;
    public IReadOnlyList<BatchMethodChoice> BatchMethodChoices { get; }

    public event EventHandler? AllocationRequested;
    public event EventHandler? OverviewRequested;

    public FinancialTransactionsWindow(FinancialTransactionDirection direction) : this(direction, AccessControlContext.Current) { }

    public FinancialTransactionsWindow(FinancialTransactionDirection direction, Guid? focusRecordId, bool focusCheck)
        : this(direction, AccessControlContext.Current)
    {
        _focusRecordId = focusRecordId;
        _focusCheck = focusCheck;
    }

    public FinancialTransactionsWindow(FinancialTransactionDirection direction, LocalUserSession? session)
    {
        _fixedDirection = direction;
        _session = session;
        BatchMethodChoices = BuildBatchMethodChoices(direction);
        InitializeComponent();
        _batchRows.Add(new BatchTransactionRow());
        PersonCombo.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler(PersonCombo_TextChanged));
        UpdateWizardStep(1);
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
        ApplyPermissions();
    }

    private void ApplyPermissions()
    {
        if (_session is null) return;
        var createPermission = _fixedDirection == FinancialTransactionDirection.Payment
            ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt;
        var canCreate = _session.HasPermission(createPermission);
        var canViewOperations = _session.HasPermission(CompanyPermission.ViewFinancialOperations);
        var canManageChecks = _session.HasPermission(CompanyPermission.ManageChecks);
        var canEdit = _session.HasPermission(CompanyPermission.EditFinancialOperations);
        var canVoid = _session.HasPermission(CompanyPermission.VoidFinancialOperations);

        OperationFormCard.Visibility = canCreate || canViewOperations ? Visibility.Visible : Visibility.Collapsed;
        RecentOperationsTab.Visibility = canViewOperations ? Visibility.Visible : Visibility.Collapsed;
        ChecksTab.Visibility = canManageChecks ? Visibility.Visible : Visibility.Collapsed;
        HistoryCard.Visibility = canViewOperations || canManageChecks ? Visibility.Visible : Visibility.Collapsed;
        RecentHistoryTitle.Visibility = canViewOperations ? Visibility.Visible : Visibility.Collapsed;
        RecentHistoryEmptyText.Visibility = canViewOperations ? Visibility.Visible : Visibility.Collapsed;
        if (!canCreate)
        {
            AmountText.IsEnabled = false;
            DateText.IsEnabled = false;
            DescriptionText.IsEnabled = false;
            MethodCombo.IsEnabled = false;
            StepNextButton.Visibility = Visibility.Collapsed;
            StepBackButton.Visibility = Visibility.Collapsed;
            SaveButton.Visibility = Visibility.Collapsed;
            StepTwoPanel.Visibility = Visibility.Collapsed;
            StepThreePanel.Visibility = Visibility.Collapsed;
            PersonCombo.IsEnabled = canViewOperations;
            PageHeading.Text = "سوابق عملیات مالی";
            PageSubtitle.Text = "مشاهده سوابق عملیات این شخص در شرکت فعال.";
        }
        if (!canManageChecks)
        {
            CheckActionsPanel.Visibility = Visibility.Collapsed;
            if (ChecksGrid.Columns.Count > 5) ChecksGrid.Columns[5].Visibility = Visibility.Collapsed;
        }
        if (!canViewOperations && canManageChecks) HistoryTabs.SelectedItem = ChecksTab;
        else if (!canViewOperations) HistoryTabs.SelectedIndex = -1;
        if (!canEdit && !canVoid && RecentTransactionsGrid.Columns.Count > 5)
            RecentTransactionsGrid.Columns[5].Visibility = Visibility.Collapsed;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
        WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
        try
        {
            if (_session is null || _session.HasPermission(_fixedDirection == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt) || _session.HasPermission(CompanyPermission.ViewFinancialOperations) || _session.HasPermission(CompanyPermission.ManageChecks))
                await LoadPeopleAsync();
            if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
                await LoadRecentTransactionsAsync();
            if (_session is null || _session.HasPermission(CompanyPermission.ManageChecks))
                await LoadChecksAsync();
            FocusRequestedRecord();
        }
        catch (Exception exception)
        {
            StatusText.Text = "بارگذاری اطلاعات با خطا مواجه شد.";
            MessageBox.Show(Window.GetWindow(this),
                $"اطلاعات پنجره پرداخت‌ها و دریافت‌ها بارگذاری نشد.\n\n{exception.Message}",
                "خطا در بارگذاری", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }


    private void Window_Unloaded(object sender, RoutedEventArgs e) =>
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (!IsLoaded) return;
        try
        {
            if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
                await LoadRecentTransactionsAsync();
            if (_session is null || _session.HasPermission(CompanyPermission.ManageChecks))
                await LoadChecksAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "به‌روزرسانی خودکار سوابق ناموفق بود: " + ex.Message;
        }
    }

    private void FocusRequestedRecord()
    {
        if (!_focusRecordId.HasValue) return;
        var grid = _focusCheck ? ChecksGrid : RecentTransactionsGrid;
        var tab = _focusCheck ? ChecksTab : RecentOperationsTab;
        var item = grid.Items.Cast<object>().FirstOrDefault(row =>
            row.GetType().GetProperty("Id")?.GetValue(row) is Guid id && id == _focusRecordId.Value);
        if (item is null)
        {
            StatusText.Text = "پرونده در فهرست قابل نمایش این کاربر پیدا نشد یا دسترسی آن محدود است.";
            return;
        }
        HistoryTabs.SelectedItem = tab;
        grid.SelectedItem = item;
        grid.ScrollIntoView(item);
        grid.Focus();
        StatusText.Text = "پرونده رویداد انتخاب‌شده از تقویم باز شد.";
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
        if (PersonCombo.SelectedItem is PersonChoice selected)
        {
            _suppressPersonFilter = true;
            if (_peopleView is not null) _peopleView.Filter = null;
            PersonCombo.Text = selected.DisplayName;
            _suppressPersonFilter = false;
        }
        if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
            await LoadRecentTransactionsAsync();
    }

    private void PersonCombo_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressPersonFilter || _peopleView is null)
            return;
        var search = PersonCombo.Text?.Trim() ?? string.Empty;
        if (PersonCombo.SelectedItem is PersonChoice selected && !string.Equals(search, selected.DisplayName, StringComparison.CurrentCulture))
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

    private void StepNext_Click(object sender, RoutedEventArgs e)
    {
        if (_wizardStep != 1) return;
        if (PersonCombo.SelectedValue is not Guid)
        {
            MessageBox.Show(Window.GetWindow(this), "شخص را از فهرست نتایج انتخاب کنید.", "انتخاب شخص",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            PersonCombo.Focus();
            PersonCombo.IsDropDownOpen = true;
            return;
        }
        UpdateWizardStep(2);
        UpdateReviewSummary();
    }

    private bool ValidateStepTwo()
    {
        if (MethodCombo.SelectedItem is not ComboBoxItem methodItem ||
            !Enum.TryParse<FinancialTransactionMethod>(methodItem.Tag?.ToString(), out var method))
        {
            MessageBox.Show(Window.GetWindow(this), "روش دریافت یا پرداخت را انتخاب کنید.", "روش عملیات",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (method == FinancialTransactionMethod.Check)
        {
            if (string.IsNullOrWhiteSpace(CheckNumberText.Text) ||
                !TryParseJalaliDate(CheckIssueDateText.Text, out var issueDate) ||
                !TryParseJalaliDate(CheckDueDateText.Text, out var dueDate) || dueDate < issueDate ||
                !TryParseRial(CheckAmountText.Text, out var checkAmount) || checkAmount <= 0)
            {
                MessageBox.Show(Window.GetWindow(this),
                    "شماره چک، تاریخ‌های معتبر و مبلغ بیشتر از صفر را وارد کنید؛ سررسید نباید قبل از صدور باشد.",
                    "اطلاعات چک ناقص است", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }
        if (!TryParseRial(AmountText.Text, out var amount) || amount <= 0)
        {
            MessageBox.Show(Window.GetWindow(this), "مبلغ باید عدد صحیح و بیشتر از صفر باشد.",
                "مبلغ عملیات", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!TryParseJalaliDate(DateText.Text, out _))
        {
            MessageBox.Show(Window.GetWindow(this), "تاریخ شمسی عملیات معتبر نیست.",
                "تاریخ عملیات", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return true;
    }

    private void StepBack_Click(object sender, RoutedEventArgs e)
    {
        if (_wizardStep > 1) UpdateWizardStep(_wizardStep - 1);
    }

    private void UpdateWizardStep(int step)
    {
        _wizardStep = Math.Clamp(step, 1, 2);
        StepOnePanel.Visibility = _wizardStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        StepTwoPanel.Visibility = _wizardStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        // The second stage contains method details and the final review together.
        StepThreePanel.Visibility = _wizardStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        PostSavePanel.Visibility = Visibility.Collapsed;
        StepBackButton.Visibility = _wizardStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        StepNextButton.Visibility = _wizardStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        SaveButton.Visibility = _wizardStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        var active = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(234, 240, 248));
        StepOneIndicator.Background = _wizardStep == 1 ? active : System.Windows.Media.Brushes.Transparent;
        StepTwoIndicator.Background = _wizardStep == 2 ? active : System.Windows.Media.Brushes.Transparent;
        StepThreeIndicator.Background = System.Windows.Media.Brushes.Transparent;
        StatusText.Text = _wizardStep == 1
            ? "مرحله اول: اطلاعات پایه شخص، مبلغ، تاریخ و شرح را وارد کنید."
            : "مرحله دوم: روش و جزئیات را تکمیل کنید، بازبینی کنید و ثبت نهایی را بزنید.";
    }

    private void UpdateReviewSummary()
    {
        if (MultiRowModeCheckBox.IsChecked == true)
        {
            var total = _batchRows.Sum(row => TryParseRial(row.AmountText, out var value) ? value : 0L);
            ReviewDirectionText.Text = SelectedDirection == FinancialTransactionDirection.Payment ? "پرداخت به تأمین‌کننده" : "دریافت از مشتری";
            ReviewPersonText.Text = (PersonCombo.SelectedItem as PersonChoice)?.DisplayName ?? PersonCombo.Text;
            ReviewAmountText.Text = $"{total:N0} ریال · {_batchRows.Count:N0} ردیف مستقل";
            ReviewDateText.Text = DateText.Text;
            ReviewMethodText.Text = "چندردیفی؛ روش هر ردیف مستقل است";
            ReviewDescriptionText.Text = string.Join(Environment.NewLine, _batchRows.Select((row, index) =>
                $"{index + 1}. {MethodLabel(row.Method)} · {row.AmountText} ریال" +
                (string.IsNullOrWhiteSpace(row.Description) ? "" : $" · {row.Description.Trim()}")));
            ReviewNoticeText.Text = "هر ردیف به‌صورت یک رکورد مستقل ثبت می‌شود؛ چک‌ها تا زمان وصول اثری بر مانده صورتحساب ندارند.";
            return;
        }

        var person = PersonCombo.SelectedItem as PersonChoice;
        var method = (MethodCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "—";
        var isCheck = MethodCombo.SelectedItem is ComboBoxItem item && item.Tag?.ToString() == "Check";
        ReviewDirectionText.Text = SelectedDirection == FinancialTransactionDirection.Payment ? "پرداخت به تأمین‌کننده" : "دریافت از مشتری";
        ReviewPersonText.Text = person?.DisplayName ?? "—";
        ReviewAmountText.Text = isCheck
            ? (TryParseRial(CheckAmountText.Text, out var checkAmount) ? $"{checkAmount:N0} ریال" : "—")
            : (TryParseRial(AmountText.Text, out var amount) ? $"{amount:N0} ریال" : "—");
        ReviewDateText.Text = isCheck ? $"{CheckIssueDateText.Text} · سررسید {CheckDueDateText.Text}" : DateText.Text;
        ReviewMethodText.Text = isCheck ? $"{method} · شماره {CheckNumberText.Text}" : method;
        ReviewDescriptionText.Text = string.IsNullOrWhiteSpace(DescriptionText.Text) ? "—" : DescriptionText.Text.Trim();
        ReviewNoticeText.Text = isCheck
            ? "چک پس از ثبت در فهرست چک‌ها قرار می‌گیرد؛ اثر عملیات و امکان تخصیص پس از وصول فعال می‌شود."
            : "ثبت عملیات مانده صورتحساب را تغییر نمی‌دهد؛ تخصیص در فضای مستقل مدیریت می‌شود.";
    }

    private void ShowPostSaveChoices(bool canAllocate, string message)
    {
        StepOnePanel.Visibility = StepTwoPanel.Visibility = StepThreePanel.Visibility = Visibility.Collapsed;
        PostSavePanel.Visibility = Visibility.Visible;
        StepBackButton.Visibility = StepNextButton.Visibility = SaveButton.Visibility = Visibility.Collapsed;
        PostSaveAllocationButton.Visibility = canAllocate ? Visibility.Visible : Visibility.Collapsed;
        PostSaveMessageText.Text = message;
        StatusText.Text = "انتخاب کنید گام بعدی چه باشد.";
    }

    private void NewTransaction_Click(object sender, RoutedEventArgs e)
    {
        ResetEditForm();
        PersonCombo.SelectedIndex = -1;
        PersonCombo.Text = string.Empty;
        UpdateWizardStep(1);
    }

    private void GoAllocations_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        AllocationRequested?.Invoke(this, EventArgs.Empty);
    }
    private void BackToOverview_Click(object sender, RoutedEventArgs e) => OverviewRequested?.Invoke(this, EventArgs.Empty);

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
        _peopleView = CollectionViewSource.GetDefaultView(people);
        PersonCombo.ItemsSource = _peopleView;
        PersonCombo.SelectedIndex = -1;
        PersonCombo.Text = string.Empty;
        RecentTransactionsGrid.ItemsSource = null;
        RecentTransactionsGrid.Visibility = Visibility.Collapsed;
        RecentHistoryEmptyText.Visibility = Visibility.Visible;
        RecentHistoryEmptyText.Text = "برای مشاهده سوابق، ابتدا شخص یا شرکت را انتخاب کنید.";
        RecentHistoryTitle.Text = _fixedDirection == FinancialTransactionDirection.Payment ? "سوابق پرداخت" : "سوابق دریافت";
        if (people.Count == 0)
            StatusText.Text = SelectedDirection == FinancialTransactionDirection.Payment
                ? "هنوز تأمین‌کننده‌ای ثبت نشده است؛ ابتدا فایل خرید نسیه را وارد کنید."
                : "هنوز خریداری ثبت نشده است؛ ابتدا فایل فروش نسیه را وارد کنید.";
    }

    private async Task LoadChecksAsync()
    {
        AccessControlContext.Demand(CompanyPermission.ManageChecks);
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
        AccessControlContext.Demand(CompanyPermission.ManageChecks);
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
            MultiRowModeCheckBox.IsChecked = false;
            MultiRowModeCheckBox.IsEnabled = false;
            OperationFormCard.Visibility = Visibility.Visible;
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
            UpdateWizardStep(2);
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
        AccessControlContext.Demand(CompanyPermission.ManageChecks);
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

    private void ChecksGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ChecksGrid.SelectedItem is CheckRow selected &&
            !string.IsNullOrWhiteSpace(selected.DueDateLabel))
        {
            CheckActionDateText.Text = selected.DueDateLabel;
        }
    }

    private async void CheckStatus_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageChecks);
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
            if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
                await LoadRecentTransactionsAsync();
            WorkspacePage.PublishFinancialDataChanged();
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
        AccessControlContext.Demand(CompanyPermission.ViewFinancialOperations);
        if (PersonCombo.SelectedValue is not Guid selectedPersonId)
        {
            RecentTransactionsGrid.ItemsSource = null;
            RecentTransactionsGrid.Visibility = Visibility.Collapsed;
            RecentHistoryEmptyText.Visibility = Visibility.Visible;
            RecentHistoryEmptyText.Text = "برای مشاهده سوابق، ابتدا شخص یا شرکت را انتخاب کنید.";
            return;
        }

        await using var db = MoadianDatabase.CreateContext();
        await MoadianDatabase.InitializeAsync(db);
        var reversedCheckTransactionIds = _session is null || _session.HasPermission(CompanyPermission.ManageChecks)
            ? await db.CheckInstruments.AsNoTracking()
            .Where(check => check.Status == CheckStatus.Bounced && check.FinancialTransactionId.HasValue)
            .Select(check => check.FinancialTransactionId!.Value)
            .ToListAsync() : [];
        var bouncedCheckHistoryIds = await db.FinancialTransactionEvents.AsNoTracking()
            .Where(e => e.EventType == FinancialEventType.Reversed && e.CheckInstrumentId.HasValue && e.FinancialTransactionId.HasValue)
            .Select(e => e.FinancialTransactionId!.Value).Distinct().ToListAsync();
        reversedCheckTransactionIds.AddRange(bouncedCheckHistoryIds);
        var voidedTransactionIds = await db.FinancialTransactionEvents.AsNoTracking()
            .Where(e => e.EventType == FinancialEventType.Reversed && e.Notes != null &&
                e.Notes.StartsWith("ابطال عملیات مالی") && e.FinancialTransactionId.HasValue)
            .Select(e => e.FinancialTransactionId!.Value)
            .ToListAsync();
        var allocatedTransactionIds = await db.PaymentAllocations.AsNoTracking()
            .Select(allocation => allocation.FinancialTransactionId).Distinct().ToListAsync();
        IQueryable<FinancialTransaction> transactionQuery = db.FinancialTransactions.AsNoTracking()
            .Include(transaction => transaction.Person);
        if (_session is null || _session.HasPermission(CompanyPermission.ViewAllocations) || _session.HasPermission(CompanyPermission.ManageAllocations))
            transactionQuery = transactionQuery.Include(transaction => transaction.Allocations);
        var transactions = await transactionQuery
            .Where(transaction => transaction.Direction == _fixedDirection &&
                transaction.PersonId == selectedPersonId &&
                !reversedCheckTransactionIds.Contains(transaction.Id) &&
                !voidedTransactionIds.Contains(transaction.Id))
            .OrderByDescending(transaction => transaction.TransactionDate)
            .ToListAsync();
        // SQLite cannot translate DateTimeOffset ordering. Apply the UTC timestamp
        // tie-breaker after materializing the records, then keep the newest 50.
        transactions = transactions
            .OrderByDescending(transaction => transaction.TransactionDate)
            .ThenByDescending(transaction => transaction.CreatedAtUtc)
            .Take(50)
            .ToList();
        RecentHistoryTitle.Text = _fixedDirection == FinancialTransactionDirection.Payment ? "سوابق پرداخت" : "سوابق دریافت";
        RecentHistoryTitle.Text += " · " + PersonCombo.Text;
        RecentHistoryEmptyText.Visibility = transactions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentHistoryEmptyText.Text = "برای این شخص هنوز عملیاتی ثبت نشده است.";
        RecentTransactionsGrid.Visibility = transactions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RecentTransactionsGrid.ItemsSource = transactions.Select(transaction => new RecentTransactionRow
        {
            Id = transaction.Id,
            CanEdit = transaction.Method != FinancialTransactionMethod.Check && (_session is null || _session.HasPermission(CompanyPermission.EditFinancialOperations)),
            CanDelete = transaction.Method != FinancialTransactionMethod.Check &&
                !allocatedTransactionIds.Contains(transaction.Id) &&
                (_session is null || _session.HasPermission(CompanyPermission.VoidFinancialOperations)),
            DateLabel = FormatJalali(transaction.TransactionDate),
            PersonName = transaction.Person.DisplayName,
            MethodLabel = MethodLabel(transaction.Method),
            AmountLabel = transaction.AmountRial.ToString("N0"),
            AllocatedLabel = _session is null || _session.HasPermission(CompanyPermission.ViewAllocations) || _session.HasPermission(CompanyPermission.ManageAllocations)
                ? transaction.Allocations.Where(allocation => !allocation.IsFinanciallyReversed && allocation.SystemStatus != AllocationSystemStatus.Rejected).Sum(allocation => allocation.AmountRial).ToString("N0") : "—"
        }).ToList();
    }

    private async void EditTransaction_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.EditFinancialOperations);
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
            MultiRowModeCheckBox.IsChecked = false;
            MultiRowModeCheckBox.IsEnabled = false;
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
            UpdateWizardStep(1);
            AmountText.Focus();
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "ویرایش عملیات ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void DeleteTransaction_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.VoidFinancialOperations);
        try
        {
            if (sender is not Button { Tag: Guid transactionId })
                throw new InvalidOperationException("عملیات انتخاب‌شده معتبر نیست.");
            var answer = MessageBox.Show(Window.GetWindow(this),
                "این عملیات فقط در صورتی حذف می‌شود که هیچ تخصیصی نداشته باشد. رکورد عملیات و رویدادهای تاریخچه مرتبط با آن به‌صورت یکپارچه حذف می‌شوند. ادامه می‌دهید؟",
                "تأیید حذف عملیات دریافت/پرداخت", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;

            await using var db = MoadianDatabase.CreateContext();
            var service = new FinancialTransactionService(db);
            await service.DeleteAsync(transactionId, "حذف از سوابق فرم دریافت/پرداخت");
            await LoadRecentTransactionsAsync();
            WorkspacePage.PublishFinancialDataChanged();
            MessageBox.Show(Window.GetWindow(this), "عملیات و تاریخچه مرتبط با آن حذف شد.",
                "حذف عملیات", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "ابطال عملیات ناموفق بود",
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
        MultiRowModeCheckBox.IsChecked = false;
        MultiRowModeCheckBox.IsEnabled = true;
        _batchRows.Clear();
        _batchRows.Add(new BatchTransactionRow());
        SaveButton.Content = "ثبت نهایی";
        CancelEditButton.Visibility = Visibility.Collapsed;
        StatusText.Text = "عملیات مالی جدید را وارد کنید.";
        UpdateWizardStep(1);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_editingCheckId.HasValue) AccessControlContext.Demand(CompanyPermission.ManageChecks);
            else if (_editingTransactionId.HasValue) AccessControlContext.Demand(CompanyPermission.EditFinancialOperations);
            else AccessControlContext.Demand(_fixedDirection == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, "دسترسی ثبت عملیات", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            if (MultiRowModeCheckBox.IsChecked == true)
            {
                if (PersonCombo.SelectedValue is not Guid batchPersonId)
                    throw new InvalidOperationException("ابتدا شخص یا شرکت را انتخاب کنید.");
                await SaveBatchAsync(batchPersonId);
                return;
            }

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
                UpdateReviewSummary();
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
                UpdateReviewSummary();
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
                    ShowPostSaveChoices(false, "اطلاعات چک ثبت شد. تا زمان وصول، اثری بر مانده صورتحساب ندارد.");
                }
                if (_session is null || _session.HasPermission(CompanyPermission.ManageChecks))
                    await LoadChecksAsync();
                WorkspacePage.PublishFinancialDataChanged();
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
                ShowPostSaveChoices(_session is null || _session.HasPermission(CompanyPermission.ManageAllocations), "عملیات با موفقیت ثبت شد. می‌توانید به مدیریت تخصیص بروید، عملیات دیگری ثبت کنید یا به نمای کلی بازگردید.");
            }
            if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
                await LoadRecentTransactionsAsync();
            WorkspacePage.PublishFinancialDataChanged();
        }
        catch (Exception exception)
        {
            MessageBox.Show(Window.GetWindow(this), exception.Message, "ثبت عملیات ناموفق بود",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MultiRowMode_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = MultiRowModeCheckBox.IsChecked == true;
        SingleRowDetailsPanel.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        MultiRowDetailsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (AmountText.Parent is FrameworkElement amountContainer)
            amountContainer.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        UpdateReviewSummary();
    }

    private void AddBatchRow_Click(object sender, RoutedEventArgs e)
    {
        _batchRows.Add(new BatchTransactionRow
        {
            CheckIssueDateText = FormatJalali(DateOnly.FromDateTime(DateTime.Today)),
            CheckDueDateText = FormatJalali(DateOnly.FromDateTime(DateTime.Today))
        });
    }

    private void RemoveBatchRow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is BatchTransactionRow row)
            _batchRows.Remove(row);
        if (_batchRows.Count == 0) _batchRows.Add(new BatchTransactionRow());
        UpdateReviewSummary();
    }

    private async Task SaveBatchAsync(Guid personId)
    {
        if (!TryParseJalaliDate(DateText.Text, out var transactionDate))
            throw new InvalidOperationException("تاریخ مشترک عملیات را به شکل شمسی معتبر وارد کنید.");
        if (_batchRows.Count == 0)
            throw new InvalidOperationException("حداقل یک ردیف برای ثبت لازم است.");

        var inputs = new List<CreateFinancialTransactionBatchRowInput>();
        for (var index = 0; index < _batchRows.Count; index++)
        {
            var row = _batchRows[index];
            if (!TryParseRial(row.AmountText, out var amount) || amount <= 0)
                throw new InvalidOperationException($"مبلغ ردیف {index + 1} باید بیشتر از صفر باشد.");

            DateOnly? issueDate = null;
            DateOnly? dueDate = null;
            if (row.Method == FinancialTransactionMethod.Check)
            {
                if (string.IsNullOrWhiteSpace(row.CheckNumber))
                    throw new InvalidOperationException($"شماره چک ردیف {index + 1} الزامی است.");
                if (!TryParseJalaliDate(row.CheckIssueDateText, out var parsedIssue))
                    throw new InvalidOperationException($"تاریخ صدور چک ردیف {index + 1} معتبر نیست.");
                if (!TryParseJalaliDate(row.CheckDueDateText, out var parsedDue) || parsedDue < parsedIssue)
                    throw new InvalidOperationException($"تاریخ سررسید چک ردیف {index + 1} معتبر نیست یا قبل از تاریخ صدور است.");
                issueDate = parsedIssue;
                dueDate = parsedDue;
            }

            inputs.Add(new CreateFinancialTransactionBatchRowInput(
                row.Method, amount, transactionDate,
                string.IsNullOrWhiteSpace(row.Description) ? DescriptionText.Text : row.Description,
                row.CheckNumber, issueDate, dueDate, row.SayadIdentifier, row.BankName,
                row.BranchName, row.AccountHolder));
        }

        UpdateReviewSummary();
        await using var db = MoadianDatabase.CreateContext();
        var count = await new FinancialTransactionService(db).CreateBatchAsync(
            personId, SelectedDirection, inputs);
        if (_session is null || _session.HasPermission(CompanyPermission.ViewFinancialOperations))
            await LoadRecentTransactionsAsync();
        if (_session is null || _session.HasPermission(CompanyPermission.ManageChecks))
            await LoadChecksAsync();
        WorkspacePage.PublishFinancialDataChanged();
        var canAllocate = inputs.Any(row => row.Method != FinancialTransactionMethod.Check) &&
            (_session is null || _session.HasPermission(CompanyPermission.ManageAllocations));
        ShowPostSaveChoices(canAllocate,
            $"{count:N0} ردیف مستقل با موفقیت ثبت شد. هر پرداخت یا دریافت به‌صورت یک عملیات جداگانه ذخیره شده است؛ چک‌ها پس از وصول وارد فرایند تخصیص می‌شوند.");
    }

    private static IReadOnlyList<BatchMethodChoice> BuildBatchMethodChoices(FinancialTransactionDirection direction)
    {
        var methods = new List<BatchMethodChoice>
        {
            new(FinancialTransactionMethod.BankTransfer, "حواله / انتقال بانکی"),
            new(FinancialTransactionMethod.Setoff, "تهاتر"),
            new(FinancialTransactionMethod.Check, "چک")
        };
        if (direction == FinancialTransactionDirection.Payment)
            methods.Add(new BatchMethodChoice(FinancialTransactionMethod.LetterOfCredit, "اعتبار اسنادی"));
        return methods;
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

    public sealed record BatchMethodChoice(FinancialTransactionMethod Value, string Label);

    public sealed class BatchTransactionRow
    {
        public FinancialTransactionMethod Method { get; set; } = FinancialTransactionMethod.BankTransfer;
        public string AmountText { get; set; } = "0";
        public string Description { get; set; } = string.Empty;
        public string CheckNumber { get; set; } = string.Empty;
        public string CheckIssueDateText { get; set; } = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        public string CheckDueDateText { get; set; } = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        public string SayadIdentifier { get; set; } = string.Empty;
        public string BankName { get; set; } = string.Empty;
        public string BranchName { get; set; } = string.Empty;
        public string AccountHolder { get; set; } = string.Empty;
    }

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
        public bool CanDelete { get; init; }
        public string DateLabel { get; init; } = string.Empty;
        public string DirectionLabel { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public string MethodLabel { get; init; } = string.Empty;
        public string AmountLabel { get; init; } = string.Empty;
        public string AllocatedLabel { get; init; } = string.Empty;
    }
}
