using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;
using MoadianDesk.Services.Finance;

namespace MoadianDesk.App;

public partial class InvoiceWorkspacePage : WorkspacePage
{
    public event Action<Guid, string>? InvoiceOpenRequested;
    public event Action<Guid, PersonRoleType>? PersonOpenRequested;
    private readonly Guid _invoiceId;
    private List<PaymentAllocation> _allocations = [];
    private Guid _personId;
    private FinancialTransactionDirection _transactionDirection;
    private string _personName = string.Empty;
    private string _invoiceNumber = string.Empty;
    private long _remainingBalance;

    public InvoiceWorkspacePage(Guid invoiceId)
    {
        _invoiceId = invoiceId;
        InitializeComponent();
        ApplyPermissions();
    }


    private void ApplyPermissions()
    {
        var session = AccessControlContext.Current;
        if (session is null) return;
        session.Demand(CompanyPermission.ViewInvoices);
        TransactionsTab.Visibility = session.HasPermission(CompanyPermission.ViewFinancialOperations)
            ? Visibility.Visible : Visibility.Collapsed;
        AllocationsTab.Visibility = session.HasPermission(CompanyPermission.ViewAllocations) ||
                                    session.HasPermission(CompanyPermission.ManageAllocations)
            ? Visibility.Visible : Visibility.Collapsed;
        StatusHistoryTab.Visibility = AllocationsTab.Visibility;
        EventsTab.Visibility = session.HasPermission(CompanyPermission.ViewFinancialOperations) ||
                               session.HasPermission(CompanyPermission.ManageChecks)
            ? Visibility.Visible : Visibility.Collapsed;
        PersonNameText.Visibility = session.HasPermission(CompanyPermission.ViewPeople)
            ? Visibility.Visible : Visibility.Collapsed;
        OpenPersonProfileButton.Visibility = PersonNameText.Visibility;
        CreateAllocatedTransactionButton.Visibility =
            session.HasPermission(CompanyPermission.ManageAllocations) &&
            (session.HasPermission(CompanyPermission.CreatePayment) || session.HasPermission(CompanyPermission.CreateReceipt))
                ? Visibility.Visible : Visibility.Collapsed;
        AllocateExistingTransactionButton.Visibility = session.HasPermission(CompanyPermission.ManageAllocations) &&
            session.HasPermission(CompanyPermission.ViewFinancialOperations) ? Visibility.Visible : Visibility.Collapsed;
        ManageAllocationStatusButton.Visibility = session.HasPermission(CompanyPermission.ManageAllocations)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PersonNameText_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        CopyFeedbackService.Copy(_personName, "نام شرکت کپی شد");
        e.Handled = true;
    }

    private void InvoiceNumberText_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        CopyFeedbackService.Copy(_invoiceNumber, "شماره مالیاتی کپی شد");
        e.Handled = true;
    }

    private void OpenPersonProfile_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ViewPeople);
        if (_personId == Guid.Empty) return;
        var role = _transactionDirection == FinancialTransactionDirection.Payment
            ? PersonRoleType.Supplier : PersonRoleType.Customer;
        PersonOpenRequested?.Invoke(_personId, role);
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
        WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
        await LoadInvoiceAsync();
    }

    private void Page_Unloaded(object sender, RoutedEventArgs e) =>
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (IsLoaded) await LoadInvoiceAsync();
    }

    private async Task LoadInvoiceAsync()
    {
        try
        {
            AccessControlContext.Demand(CompanyPermission.ViewInvoices);
            IsEnabled = false;
            StatusText.Text = "در حال بارگذاری پرونده صورتحساب...";
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);

            var invoice = await db.Invoices.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.ChangeHistory)
                .SingleOrDefaultAsync(x => x.Id == _invoiceId)
                ?? throw new InvalidOperationException("صورتحساب موردنظر در پایگاه داده پیدا نشد.");

            var canViewAllocations = AccessControlContext.Current?.HasPermission(CompanyPermission.ViewAllocations) == true ||
                                     AccessControlContext.Current?.HasPermission(CompanyPermission.ManageAllocations) == true;
            var canViewOperations = AccessControlContext.Current?.HasPermission(CompanyPermission.ViewFinancialOperations) == true;
            _allocations = canViewAllocations ? await db.PaymentAllocations.AsNoTracking()
                .Include(x => x.FinancialTransaction).ThenInclude(x => x.Person)
                .Where(x => x.InvoiceId == _invoiceId)
                .ToListAsync() : [];
            _allocations = _allocations.OrderByDescending(x => x.CreatedAtUtc).ToList();

            var transactionIds = _allocations.Select(x => x.FinancialTransactionId).Distinct().ToList();
            var transactions = canViewOperations ? await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.Allocations).ThenInclude(x => x.Invoice).ThenInclude(x => x.Person)
                .Where(x => transactionIds.Contains(x.Id))
                .ToListAsync() : [];
            transactions = transactions.OrderByDescending(x => x.TransactionDate)
                .ThenByDescending(x => x.CreatedAtUtc).ToList();

            var statusHistory = canViewAllocations ? await db.PaymentAllocationStatusHistory.AsNoTracking()
                .Include(x => x.PaymentAllocation)
                .Where(x => x.PaymentAllocation.InvoiceId == _invoiceId)
                .ToListAsync() : [];
            statusHistory = statusHistory.OrderByDescending(x => x.ChangedAtUtc).ToList();

            List<FinancialTransactionEvent> transactionEvents = !canViewOperations || transactionIds.Count == 0
                ? []
                : await db.FinancialTransactionEvents.AsNoTracking()
                    .Where(x => x.FinancialTransactionId.HasValue && transactionIds.Contains(x.FinancialTransactionId.Value))
                    .ToListAsync();
            var invoiceEvents = invoice.ChangeHistory.Select(x => new EventRow
            {
                DateLabel = PersianDateFormatter.Format(x.ObservedAtUtc),
                EventLabel = InvoiceChangeEventLabel(x.ChangeType),
                AmountLabel = "—",
                Notes = FormatInvoiceChangeNotes(x.ChangedFieldsJson, x.NewValuesJson)
            });
            var financeEvents = transactionEvents.Select(x => new EventRow
            {
                DateLabel = PersianDateFormatter.Format(x.CreatedAtUtc),
                EventLabel = EventLabel(x.EventType),
                AmountLabel = x.AmountRial.ToString("N0"),
                Notes = x.Notes ?? string.Empty
            });

            _personId = invoice.PersonId;
            _transactionDirection = invoice.Direction == InvoiceDirection.Purchase
                ? FinancialTransactionDirection.Payment : FinancialTransactionDirection.Receipt;
            _personName = invoice.Person.DisplayName;
            _invoiceNumber = invoice.TaxInvoiceNumber;
            _remainingBalance = invoice.InternalBalanceRial;
            InvoiceNumberText.Text = invoice.TaxInvoiceNumber;
            InvoiceMetaText.Text = $"{DirectionLabel(invoice.Direction)}  •  تاریخ صدور: {PersianDateFormatter.Format(invoice.IssueDate)}  •  سال مالی: {invoice.FiscalYearJalaliYear?.ToString() ?? "نامشخص"}  •  فصل: {QuarterLabel(invoice.FiscalQuarter)}";
            PersonNameText.Text = invoice.Person.DisplayName;
            SystemStatusText.Text = string.IsNullOrWhiteSpace(invoice.SystemStatus) ? "نامشخص" : invoice.SystemStatus;
            TotalAmountText.Text = $"{FormatRial(invoice.TotalAmountRial)} ریال";
            SystemBalanceText.Text = $"{FormatRial(TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial))} ریال";
            var session = AccessControlContext.Current;
            var canCreateForDirection = session is null ||
                session.HasPermission(_transactionDirection == FinancialTransactionDirection.Payment
                    ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
            CreateAllocatedTransactionButton.Visibility = session is null ||
                (canCreateForDirection && session.HasPermission(CompanyPermission.ManageAllocations))
                    ? Visibility.Visible : Visibility.Collapsed;
            CreateAllocatedTransactionButton.IsEnabled = canCreateForDirection && invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected && !invoice.IsVoided && !invoice.IsAwaitingResponse && invoice.SystemSettlementBalanceRial > 0 && invoice.InternalBalanceRial > 0;
            EligibilityText.Text = invoice.IsVoided ? "این صورتحساب باطل شده و در مانده قطعی عملیاتی لحاظ نمی‌شود."
                : invoice.IsRejected ? "این صورتحساب رد شده و در مانده قطعی عملیاتی لحاظ نمی‌شود."
                : invoice.IsAwaitingResponse ? "وضعیت صورتحساب در انتظار واکنش است؛ مانده داخلی قطعی از آن محاسبه نمی‌شود."
                : !invoice.IsEligibleForDefinitiveBalance ? "وضعیت این صورتحساب هنوز قطعی نیست."
                : invoice.SystemSettlementBalanceRial == 0 ? "مانده سامانه صفر است؛ رکورد صرفاً برای حفظ سابقه نمایش داده می‌شود."
                : "صورتحساب واجد شرایط محاسبه مانده قطعی است.";

            var activeAllocations = _allocations.Where(x => !x.IsFinanciallyReversed).ToList();
            var confirmed = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Confirmed).Sum(x => x.AmountRial);
            var pending = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Pending).Sum(x => x.AmountRial);
            var noResponse = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.NoResponse).Sum(x => x.AmountRial);
            var rejected = activeAllocations.Where(x => x.SystemStatus == AllocationSystemStatus.Rejected).Sum(x => x.AmountRial);
            ConfirmedAmountText.Text = canViewAllocations ? $"{FormatRial(confirmed)} ریال" : "—";
            PendingAmountText.Text = canViewAllocations ? $"{FormatRial(pending)} ریال" : "—";
            NoResponseAmountText.Text = canViewAllocations ? $"{FormatRial(noResponse)} ریال" : "—";
            RejectedAmountText.Text = canViewAllocations ? $"{FormatRial(rejected)} ریال" : "—";
            TransactionCountText.Text = canViewOperations ? transactions.Count.ToString("N0", CultureInfo.GetCultureInfo("fa-IR")) : "—";

            var allocationRows = _allocations.Select(x => new AllocationRow
            {
                DateLabel = PersianDateFormatter.Format(x.FinancialTransaction.TransactionDate),
                PersonName = x.FinancialTransaction.Person.DisplayName,
                AmountLabel = FormatRial(x.AmountRial),
                StatusLabel = AllocationStatusLabel(x),
                StatusChangedLabel = PersianDateFormatter.Format(x.StatusChangedAtUtc),
                Notes = x.IsFinanciallyReversed ? "اثر مالی معکوس شده" : x.FinancialTransaction.Description ?? string.Empty
            }).ToList();
            AllocationsGrid.ItemsSource = allocationRows;
            RecentAllocationsGrid.ItemsSource = allocationRows.Take(8).ToList();
            TransactionsGrid.ItemsSource = transactions.Select(x => new TransactionRow
            {
                Id = x.Id,
                DateLabel = PersianDateFormatter.Format(x.TransactionDate),
                PersonName = x.Person.DisplayName,
                DirectionLabel = x.Direction == FinancialTransactionDirection.Payment ? "پرداخت" : "دریافت",
                MethodLabel = MethodLabel(x.Method),
                AmountLabel = FormatRial(x.AmountRial),
                InvoiceAllocatedLabel = FormatRial(x.Allocations.Where(a => a.InvoiceId == _invoiceId && !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)),
                UnallocatedLabel = FormatRial(Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)))
            }).ToList();

            StatusHistoryGrid.ItemsSource = statusHistory.Select(x => new StatusHistoryRow
            {
                DateLabel = PersianDateFormatter.Format(x.ChangedAtUtc),
                PreviousStatus = x.PreviousStatus.HasValue ? AllocationStatusLabel(x.PreviousStatus.Value) : "—",
                NewStatus = AllocationStatusLabel(x.NewStatus),
                InvoiceNumber = invoice.TaxInvoiceNumber,
                Notes = x.Notes ?? string.Empty
            }).ToList();
            EventsGrid.ItemsSource = invoiceEvents.Concat(financeEvents)
                .OrderByDescending(x => x.DateLabel, StringComparer.Ordinal).ToList();
            StatusText.Text = $"پرونده بارگذاری شد | {_allocations.Count:N0} تخصیص ثبت‌شده";
        }
        catch (Exception ex)
        {
            StatusText.Text = "بارگذاری پرونده با خطا مواجه شد.";
            MessageBox.Show(Window.GetWindow(this), ex.Message, "خطا در پرونده صورتحساب", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    private async void CreateAllocatedTransaction_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(_transactionDirection == FinancialTransactionDirection.Payment ? CompanyPermission.CreatePayment : CompanyPermission.CreateReceipt);
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        if (_remainingBalance <= 0)
        {
            MessageBox.Show(Window.GetWindow(this), "این صورتحساب مانده داخلی قابل تخصیص ندارد.",
                "ثبت عملیات", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new InvoiceSettlementWindow(_invoiceId, _personId, _transactionDirection,
            _personName, _invoiceNumber, _remainingBalance)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() == true)
            await LoadInvoiceAsync();
    }

    private async void AllocateExistingTransaction_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        AccessControlContext.Demand(CompanyPermission.ViewFinancialOperations);
        if (_remainingBalance <= 0) return;
        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transactions = await db.FinancialTransactions.AsNoTracking().Include(x => x.Allocations)
                .Where(x => x.PersonId == _personId && x.Direction == _transactionDirection).ToListAsync();
            var options = transactions.Select(x => new ExistingInvoiceTransactionChoice
            {
                Id = x.Id,
                Label = $"{PersianDateFormatter.Format(x.TransactionDate)} | {x.AmountRial:N0} ریال | مانده آزاد {Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial)):N0} ریال",
                Available = Math.Max(0, x.AmountRial - x.Allocations.Where(a => !a.IsFinanciallyReversed && a.SystemStatus != AllocationSystemStatus.Rejected).Sum(a => a.AmountRial))
            }).Where(x => x.Available > 0).ToList();
            if (options.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "عملیات مالی تخصیص‌نیافته‌ای برای این شخص وجود ندارد.", "تخصیص عملیات موجود", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var combo = new ComboBox { ItemsSource = options, DisplayMemberPath = "Label", SelectedIndex = 0, MinWidth = 480, Margin = new Thickness(0, 0, 0, 10) };
            var amount = new TextBox { Text = Math.Min(options[0].Available, _remainingBalance).ToString("N0"), MinWidth = 220, Margin = new Thickness(0, 0, 0, 10) };
            var save = new Button { Content = "ثبت تخصیص", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Left };
            var layout = new StackPanel { Margin = new Thickness(16) };
            layout.Children.Add(new TextBlock { Text = "عملیات مالی", Margin = new Thickness(0, 0, 0, 5) }); layout.Children.Add(combo);
            layout.Children.Add(new TextBlock { Text = "مبلغ تخصیص (ریال)", Margin = new Thickness(0, 0, 0, 5) }); layout.Children.Add(amount); layout.Children.Add(save);
            var dialog = new Window { Title = "تخصیص عملیات به صورتحساب " + _invoiceNumber, Width = 620, Height = 250, MinWidth = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Content = layout, FlowDirection = FlowDirection.RightToLeft };
            save.Click += async (_, _) =>
            {
                if (combo.SelectedItem is not ExistingInvoiceTransactionChoice selected || !TryParseRial(amount.Text, out var value) || value <= 0)
                {
                    MessageBox.Show(dialog, "عملیات و مبلغ معتبر انتخاب کنید.", "اطلاعات نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (value > selected.Available || value > _remainingBalance)
                {
                    MessageBox.Show(dialog, "مبلغ تخصیص از ظرفیت آزاد عملیات یا مانده صورتحساب بیشتر است.", "کنترل مبلغ", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                try
                {
                    await using var saveDb = MoadianDatabase.CreateContext();
                    await new FinancialTransactionService(saveDb).AllocateAsync(selected.Id, [new FinancialAllocationInput(_invoiceId, value)]);
                    WorkspacePage.PublishFinancialDataChanged();
                    dialog.DialogResult = true; dialog.Close();
                }
                catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "ثبت تخصیص ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
            };
            if (dialog.ShowDialog() == true) await LoadInvoiceAsync();
        }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), ex.Message, "بارگذاری عملیات مالی ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void ManageAllocationStatus_Click(object sender, RoutedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ManageAllocations);
        var rows = _allocations.Select(x => new InvoiceAllocationActionRow
        {
            Id = x.Id,
            DateLabel = PersianDateFormatter.Format(x.FinancialTransaction.TransactionDate),
            AmountLabel = FormatRial(x.AmountRial),
            StatusLabel = AllocationStatusLabel(x)
        }).ToList();
        if (rows.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this), "برای این صورتحساب تخصیصی ثبت نشده است.", "مدیریت تخصیص‌ها", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column, MinHeight = 220, ItemsSource = rows };
        grid.Columns.Add(new DataGridTextColumn { Header = "تاریخ عملیات", Binding = new System.Windows.Data.Binding(nameof(InvoiceAllocationActionRow.DateLabel)), Width = 150 });
        grid.Columns.Add(new DataGridTextColumn { Header = "مبلغ تخصیص", Binding = new System.Windows.Data.Binding(nameof(InvoiceAllocationActionRow.AmountLabel)), Width = 170 });
        grid.Columns.Add(new DataGridTextColumn { Header = "وضعیت", Binding = new System.Windows.Data.Binding(nameof(InvoiceAllocationActionRow.StatusLabel)), Width = 180 });
        var choices = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
        choices.Items.Add(new ComboBoxItem { Content = "در انتظار واکنش", Tag = AllocationSystemStatus.Pending });
        choices.Items.Add(new ComboBoxItem { Content = "تأییدشده", Tag = AllocationSystemStatus.Confirmed });
        choices.Items.Add(new ComboBoxItem { Content = "ردشده", Tag = AllocationSystemStatus.Rejected });
        choices.Items.Add(new ComboBoxItem { Content = "بدون پاسخ", Tag = AllocationSystemStatus.NoResponse });
        choices.SelectedIndex = 0;
        var update = new Button { Content = "ثبت وضعیت", Margin = new Thickness(0, 0, 8, 0) };
        var delete = new Button { Content = "حذف تخصیص" };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(choices); actions.Children.Add(update); actions.Children.Add(delete);
        var layout = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(actions, Dock.Bottom); layout.Children.Add(actions); layout.Children.Add(grid);
        var dialog = new Window { Title = "مدیریت تخصیص‌های صورتحساب " + _invoiceNumber, Width = 660, Height = 400, MinWidth = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), Content = layout, FlowDirection = FlowDirection.RightToLeft };
        update.Click += async (_, _) =>
        {
            if (grid.SelectedItem is not InvoiceAllocationActionRow selected || choices.SelectedItem is not ComboBoxItem choice || choice.Tag is not AllocationSystemStatus status) return;
            try
            {
                await using var updateDb = MoadianDatabase.CreateContext();
                await new FinancialTransactionService(updateDb).ChangeAllocationStatusAsync(selected.Id, status, "تغییر وضعیت از جزئیات صورتحساب");
                WorkspacePage.PublishFinancialDataChanged(); dialog.DialogResult = true; dialog.Close();
            }
            catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "تغییر وضعیت ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        delete.Click += async (_, _) =>
        {
            if (grid.SelectedItem is not InvoiceAllocationActionRow selected) return;
            if (MessageBox.Show(dialog, "تخصیص انتخاب‌شده حذف شود؟", "تأیید حذف", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try
            {
                await using var updateDb = MoadianDatabase.CreateContext();
                await new FinancialTransactionService(updateDb).DeleteAllocationAsync(selected.Id, "حذف از جزئیات صورتحساب");
                WorkspacePage.PublishFinancialDataChanged(); dialog.DialogResult = true; dialog.Close();
            }
            catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "حذف تخصیص ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        if (dialog.ShowDialog() == true) await LoadInvoiceAsync();
    }

    private static bool TryParseRial(string? text, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var normalized = text.Trim().Replace("۰","0").Replace("۱","1").Replace("۲","2").Replace("۳","3")
            .Replace("۴","4").Replace("۵","5").Replace("۶","6").Replace("۷","7").Replace("۸","8").Replace("۹","9")
            .Replace("٬", "").Replace(",", "").Replace("ریال", "").Trim();
        return long.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private sealed class ExistingInvoiceTransactionChoice
    {
        public Guid Id { get; init; }
        public string Label { get; init; } = "";
        public long Available { get; init; }
    }

    private sealed class InvoiceAllocationActionRow
    {
        public Guid Id { get; init; }
        public string DateLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string StatusLabel { get; init; } = "";
    }

    private async void TransactionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ViewFinancialOperations);
        if (TransactionsGrid.SelectedItem is not TransactionRow row) return;
        try
        {
            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            var transaction = await db.FinancialTransactions.AsNoTracking()
                .Include(x => x.Person)
                .Include(x => x.Allocations).ThenInclude(x => x.Invoice).ThenInclude(x => x.Person)
                .SingleOrDefaultAsync(x => x.Id == row.Id)
                ?? throw new InvalidOperationException("عملیات مالی پیدا نشد.");

            TransactionDetailsSummaryText.Text =
                $"{transaction.Person.DisplayName} | {DirectionLabel(transaction.Direction == FinancialTransactionDirection.Payment ? InvoiceDirection.Purchase : InvoiceDirection.Sales)} | {MethodLabel(transaction.Method)} | {transaction.AmountRial:N0} ریال | {PersianDateFormatter.Format(transaction.TransactionDate)}";
            TransactionAllocationsGrid.ItemsSource = transaction.Allocations
                .OrderBy(x => x.Invoice.TaxInvoiceNumber)
                .Select(x => new TransactionAllocationRow
                {
                    InvoiceId = x.InvoiceId,
                    TaxInvoiceNumber = x.Invoice.TaxInvoiceNumber,
                    PersonName = x.Invoice.Person.DisplayName,
                    DirectionLabel = DirectionLabel(x.Invoice.Direction),
                    AmountLabel = FormatRial(x.AmountRial),
                    StatusLabel = AllocationStatusLabel(x)
                }).ToList();
            TransactionDetailsPanel.Visibility = Visibility.Visible;
            TransactionListRow.Height = new GridLength(2, GridUnitType.Star);
            TransactionDetailsRow.Height = new GridLength(1, GridUnitType.Star);
        }
        catch (Exception ex)
        {
            StatusText.Text = $"نمایش جزئیات عملیات ناموفق بود: {ex.Message}";
        }
    }

    private void TransactionAllocationsGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        AccessControlContext.Demand(CompanyPermission.ViewInvoices);
        if (TransactionAllocationsGrid.SelectedItem is TransactionAllocationRow row &&
            row.InvoiceId != _invoiceId)
            InvoiceOpenRequested?.Invoke(row.InvoiceId, row.TaxInvoiceNumber);
    }

    private static string InvoiceChangeEventLabel(string changeType) => changeType switch
    {
        "Created" => "ثبت صورتحساب",
        "Updated" => "به‌روزرسانی صورتحساب",
        "Imported" => "ورود صورتحساب از اکسل",
        "Deleted" => "حذف صورتحساب",
        _ => "تغییر اطلاعات صورتحساب"
    };

    private static string FormatInvoiceChangeNotes(string? changedFieldsJson, string? newValuesJson)
    {
        var json = !string.IsNullOrWhiteSpace(changedFieldsJson) ? changedFieldsJson : newValuesJson;
        if (string.IsNullOrWhiteSpace(json))
            return "تغییرات صورتحساب ثبت شد.";

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return "جزئیات تغییرات صورتحساب ثبت شده است.";

            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SystemStatus"] = "وضعیت سامانه",
                ["SettlementMethod"] = "روش تسویه",
                ["IssueDate"] = "تاریخ صدور",
                ["SubjectType"] = "نوع شخص",
                ["TotalAmountRial"] = "مبلغ کل",
                ["TaxInvoiceNumber"] = "شماره مالیاتی",
                ["SettlementStatus"] = "وضعیت تسویه",
                ["Buyer"] = "خریدار",
                ["Seller"] = "فروشنده",
                ["Description"] = "شرح"
            };

            var parts = document.RootElement.EnumerateObject()
                .Select(property =>
                {
                    if (!labels.TryGetValue(property.Name, out var label))
                        return null;

                    var value = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString(),
                        JsonValueKind.Number => property.Value.ToString(),
                        JsonValueKind.True => "بله",
                        JsonValueKind.False => "خیر",
                        JsonValueKind.Null => "—",
                        _ => null
                    };

                    if (string.IsNullOrWhiteSpace(value))
                        return null;

                    if (property.Name.Equals("TotalAmountRial", StringComparison.OrdinalIgnoreCase) &&
                        long.TryParse(value, out var amount))
                        value = $"{amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} ریال";

                    return $"{label}: {value}";
                })
                .Where(x => x is not null)
                .ToList();

            return parts.Count > 0
                ? string.Join(" | ", parts)
                : "اطلاعات صورتحساب به‌روزرسانی شد.";
        }
        catch (JsonException)
        {
            return "اطلاعات صورتحساب به‌روزرسانی شد.";
        }
    }

    private static string AllocationStatusLabel(PaymentAllocation allocation) =>
        allocation.IsFinanciallyReversed ? "معکوس‌شده" : AllocationStatusLabel(allocation.SystemStatus);

    private static string AllocationStatusLabel(AllocationSystemStatus status) => status switch
    {
        AllocationSystemStatus.Confirmed => "تأییدشده",
        AllocationSystemStatus.Pending => "در انتظار واکنش",
        AllocationSystemStatus.Rejected => "ردشده",
        AllocationSystemStatus.NoResponse => "بدون پاسخ",
        _ => "نامشخص"
    };

    private static string EventLabel(FinancialEventType type) => type switch
    {
        FinancialEventType.Created => "ثبت عملیات",
        FinancialEventType.Updated => "ویرایش عملیات",
        FinancialEventType.Cleared => "وصول چک",
        FinancialEventType.Bounced => "برگشت چک",
        FinancialEventType.Reversed => "معکوس‌سازی",
        FinancialEventType.AllocationCreated => "ایجاد تخصیص",
        FinancialEventType.AllocationReversed => "برگشت اثر تخصیص",
        FinancialEventType.AllocationStatusChanged => "تغییر وضعیت تخصیص",
        _ => "رویداد مالی"
    };

    private static string MethodLabel(FinancialTransactionMethod method) => method switch
    {
        FinancialTransactionMethod.BankTransfer => "حواله / انتقال بانکی",
        FinancialTransactionMethod.Setoff => "تهاتر",
        FinancialTransactionMethod.Check => "چک",
        FinancialTransactionMethod.LetterOfCredit => "اعتبار اسنادی",
        _ => "نامشخص"
    };

    private static string DirectionLabel(InvoiceDirection direction) => direction == InvoiceDirection.Purchase ? "خرید" : "فروش";
    private static string QuarterLabel(int? quarter) => quarter switch { 1 => "بهار", 2 => "تابستان", 3 => "پاییز", 4 => "زمستان", _ => "نامشخص" };
    private static string FormatRial(long amount) => amount.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
    
    private sealed class AllocationRow
    {
        public string DateLabel { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string StatusLabel { get; init; } = "";
        public string StatusChangedLabel { get; init; } = "";
        public string Notes { get; init; } = "";
    }
    private sealed class TransactionRow
    {
        public Guid Id { get; init; }
        public string DateLabel { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string DirectionLabel { get; init; } = "";
        public string MethodLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string InvoiceAllocatedLabel { get; init; } = "";
        public string UnallocatedLabel { get; init; } = "";
    }
    private sealed class TransactionAllocationRow
    {
        public Guid InvoiceId { get; init; }
        public string TaxInvoiceNumber { get; init; } = "";
        public string PersonName { get; init; } = "";
        public string DirectionLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string StatusLabel { get; init; } = "";
    }
    private sealed class StatusHistoryRow
    {
        public string DateLabel { get; init; } = "";
        public string PreviousStatus { get; init; } = "";
        public string NewStatus { get; init; } = "";
        public string InvoiceNumber { get; init; } = "";
        public string Notes { get; init; } = "";
    }
    private sealed class EventRow
    {
        public string DateLabel { get; init; } = "";
        public string EventLabel { get; init; } = "";
        public string AmountLabel { get; init; } = "";
        public string Notes { get; init; } = "";
    }
}