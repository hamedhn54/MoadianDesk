using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public enum DataBrowserMode
{
    Persons,
    Invoices,
    Suppliers,
    Customers,
    PurchaseInvoices,
    SalesInvoices
}

public partial class DataBrowserWindow : WorkspacePage
{
    public event Action<Guid, string>? InvoiceOpenRequested;
    public event Action<Guid, PersonRoleType>? PersonOpenRequested;
    private readonly DataBrowserMode _mode;
    private readonly ObservableCollection<object> _records = [];
    private readonly ObservableCollection<DetailItem> _details = [];
    private ICollectionView? _view;
    private bool _showCards;

    private bool IsPersonMode => _mode is DataBrowserMode.Persons or DataBrowserMode.Suppliers or DataBrowserMode.Customers;
    private bool IsInvoiceMode => !IsPersonMode;
    private InvoiceDirection? FixedInvoiceDirection => _mode switch
    {
        DataBrowserMode.PurchaseInvoices => InvoiceDirection.Purchase,
        DataBrowserMode.SalesInvoices => InvoiceDirection.Sales,
        _ => null
    };
    private PersonRoleType? FixedPersonRole => _mode switch
    {
        DataBrowserMode.Suppliers => PersonRoleType.Supplier,
        DataBrowserMode.Customers => PersonRoleType.Customer,
        _ => null
    };

    public DataBrowserWindow(DataBrowserMode mode)
    {
        InitializeComponent();
        _mode = mode;
        ConfigurePage();
        RecordsGrid.ItemsSource = _records;
        DetailsItems.ItemsSource = _details;
        PersonCardsList.ItemsSource = _records;
        _view = CollectionViewSource.GetDefaultView(_records);
        _view.Filter = MatchesFilters;
        DirectionFilter.SelectedIndex = 0;
        QuarterFilter.SelectedIndex = 0;
        ApprovalFilter.SelectedIndex = 0;
        CompanyRoleFilter.SelectedIndex = 0;
    }

    private void ConfigurePage()
    {
        RecordsGrid.Columns.Clear();
        InvoiceFilters.Visibility = IsInvoiceMode ? Visibility.Visible : Visibility.Collapsed;
        CompanyFilters.Visibility = IsPersonMode ? Visibility.Visible : Visibility.Collapsed;
        DirectionFilter.Visibility = FixedInvoiceDirection.HasValue ? Visibility.Collapsed : Visibility.Visible;
        DirectionFilterLabel.Visibility = FixedInvoiceDirection.HasValue ? Visibility.Collapsed : Visibility.Visible;
        CompanyRoleFilter.Visibility = Visibility.Collapsed;
        CompanyRoleFilterLabel.Visibility = Visibility.Collapsed;
        TableViewButton.Visibility = IsPersonMode ? Visibility.Visible : Visibility.Collapsed;
        CardViewButton.Visibility = IsPersonMode ? Visibility.Visible : Visibility.Collapsed;
        if (IsPersonMode)
        {
            PageTitle.Text = _mode switch
            {
                DataBrowserMode.Suppliers => "تأمین‌کنندگان | MoadianDesk",
                DataBrowserMode.Customers => "مشتریان | MoadianDesk",
                _ => "اشخاص | MoadianDesk"
            };
            PageSubtitle.Text = FixedPersonRole == PersonRoleType.Supplier
                ? "فهرست تأمین‌کنندگان و مانده صورتحساب‌های خرید"
                : FixedPersonRole == PersonRoleType.Customer
                    ? "فهرست مشتریان و مانده صورتحساب‌های فروش"
                    : "مانده‌گیری تا سال انتخابی؛ مانده باز صورتحساب‌های سال‌های قبل نیز به سال جدید منتقل و محاسبه می‌شود.";
            AddOpenRecordColumn();
            AddTextColumn("نام شخص / شرکت", "DisplayName", 220);
            AddTextColumn("شناسه ملی / اقتصادی", "PrimaryIdentifier", 170);
            AddTextColumn("تعداد صورتحساب", "InvoiceCount", 110);
            AddTextColumn("مانده تسویه (ریال)", "SystemBalanceLabel", 175);
            AddTextColumn("آخرین بروزرسانی", "UpdatedAt", 145);
        }
        else
        {
            PageTitle.Text = FixedInvoiceDirection == InvoiceDirection.Purchase
                ? "صورتحساب‌های خرید | MoadianDesk"
                : FixedInvoiceDirection == InvoiceDirection.Sales
                    ? "صورتحساب‌های فروش | MoadianDesk"
                    : "فهرست صورتحساب‌ها | MoadianDesk";
            PageSubtitle.Text = "مانده تسویه بر اساس مانده خالص اکسل و سهم متناسب مالیات بر ارزش افزوده محاسبه می‌شود و با فایل سامانه مودیان یکسان است.";
            AddOpenRecordColumn();
            AddTextColumn("شماره مالیاتی", "TaxInvoiceNumber", 235, handCursor: true);
            if (!FixedInvoiceDirection.HasValue)
                AddTextColumn("نوع صورتحساب", "DirectionLabel", 95);
            AddTextColumn("سال مالی", "JalaliYearLabel", 85);
            AddTextColumn("فصل مالی", "FiscalQuarterLabel", 125);
            AddTextColumn("طرف مقابل", "PersonName", 165);
            AddTextColumn("تاریخ صدور", "IssueDateLabel", 115);
            AddTextColumn("مبلغ ارزش افزوده (ریال)", "VatAmountLabel", 145);
            AddTextColumn("مبلغ کل (ریال)", "TotalAmountLabel", 125);
            AddTextColumn("مانده تسویه (ریال)", "SystemBalanceLabel", 165);
            AddTextColumn("وضعیت سامانه", "SystemStatus", 125);
        }
    }

    private void AddOpenRecordColumn()
    {
        var buttonFactory = new FrameworkElementFactory(typeof(Button));
        buttonFactory.SetValue(Button.ContentProperty, "↗");
        buttonFactory.SetValue(Button.WidthProperty, 25d);
        buttonFactory.SetValue(Button.HeightProperty, 24d);
        buttonFactory.SetValue(Button.PaddingProperty, new Thickness(0));
        buttonFactory.SetValue(Button.ToolTipProperty, IsInvoiceMode ? "باز کردن پرونده صورتحساب" : "باز کردن پرونده شخص");
        buttonFactory.SetValue(Button.TagProperty, new Binding());
        buttonFactory.AddHandler(Button.ClickEvent, new RoutedEventHandler(OpenRecordIcon_Click));
        var template = new DataTemplate { VisualTree = buttonFactory };
        var column = new DataGridTemplateColumn
        {
            Header = "پرونده",
            Width = new DataGridLength(58),
            CellTemplate = template,
            IsReadOnly = true
        };
        RecordsGrid.Columns.Add(column);
    }

    private void OpenRecordIcon_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is null) return;
        if (button.Tag is InvoiceListRow invoice)
            InvoiceOpenRequested?.Invoke(invoice.Id, invoice.TaxInvoiceNumber);
        else if (button.Tag is PersonListRow person && FixedPersonRole.HasValue)
            PersonOpenRequested?.Invoke(person.Id, FixedPersonRole.Value);
        e.Handled = true;
    }

    private void AddTextColumn(string header, string path, double width, bool handCursor = false)
    {
        var column = new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path),
            Width = new DataGridLength(width),
            IsReadOnly = true
        };
        if (handCursor)
        {
            var elementStyle = new Style(typeof(TextBlock));
            elementStyle.Setters.Add(new Setter(TextBlock.CursorProperty, Cursors.Hand));
            column.ElementStyle = elementStyle;
        }
        RecordsGrid.Columns.Add(column);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;
        WorkspacePage.FinancialDataChanged += OnFinancialDataChanged;
        await LoadRecordsAsync();
    }

    private void Window_Unloaded(object sender, RoutedEventArgs e) =>
        WorkspacePage.FinancialDataChanged -= OnFinancialDataChanged;

    private async void OnFinancialDataChanged(object? sender, EventArgs e)
    {
        if (IsLoaded) await LoadRecordsAsync();
    }

    private async Task LoadRecordsAsync()
    {
        try
        {
            StatusText.Text = "در حال خواندن اطلاعات از پایگاه داده محلی...";
            RecordsGrid.IsEnabled = false;
            _records.Clear();

            await using var db = MoadianDatabase.CreateContext();
            await MoadianDatabase.InitializeAsync(db);
            PopulateFiscalYearFilters();

            if (IsPersonMode)
            {
                var people = await db.Persons.AsNoTracking()
                    .Include(x => x.Identifiers)
                    .Include(x => x.Roles)
                    .Include(x => x.Invoices)
                    .OrderBy(x => x.DisplayName)
                    .ToListAsync();

                foreach (var person in people)
                {
                    if (FixedPersonRole == PersonRoleType.Supplier && !person.Roles.Any(role => role.Role == PersonRoleType.Supplier)) continue;
                    if (FixedPersonRole == PersonRoleType.Customer && !person.Roles.Any(role => role.Role == PersonRoleType.Customer)) continue;
                    _records.Add(new PersonListRow
                    {
                        Id = person.Id,
                        DisplayName = person.DisplayName,
                        KindLabel = person.Kind switch
                        {
                            PersonKind.Individual => "حقیقی",
                            PersonKind.LegalEntity => "حقوقی",
                            _ => "نامشخص"
                        },
                        RolesLabel = string.Join("، ", person.Roles.Select(role =>
                            role.Role == PersonRoleType.Customer ? "مشتری" : "تأمین‌کننده")),
                        IsCustomer = person.Roles.Any(role => role.Role == PersonRoleType.Customer),
                        IsSupplier = person.Roles.Any(role => role.Role == PersonRoleType.Supplier),
                        PrimaryIdentifier = SelectPrimaryIdentifier(person.Identifiers),
                        InvoiceCount = person.Invoices.Count(invoice =>
                            FixedPersonRole is null || invoice.Direction ==
                                (FixedPersonRole == PersonRoleType.Customer ? InvoiceDirection.Sales : InvoiceDirection.Purchase)),
                        Invoices = person.Invoices.Where(invoice =>
                            FixedPersonRole is null || invoice.Direction ==
                                (FixedPersonRole == PersonRoleType.Customer ? InvoiceDirection.Sales : InvoiceDirection.Purchase)).ToList(),
                        UpdatedAt = PersianDateFormatter.Format(person.UpdatedAtUtc),
                        SearchText = string.Join(" ", person.DisplayName, person.LegalName, person.EconomicName,
                            SelectPrimaryIdentifier(person.Identifiers))
                    });
                }
            }
            else
            {
                // The invoice list needs only display fields. Avoid materializing full
                // Invoice and ImportBatch entities for every row when opening this workspace.
                var invoiceQuery = db.Invoices.AsNoTracking().AsQueryable();
                if (FixedInvoiceDirection.HasValue)
                    invoiceQuery = invoiceQuery.Where(invoice => invoice.Direction == FixedInvoiceDirection.Value);
                var invoices = await invoiceQuery
                    .OrderByDescending(x => x.IssueDate)
                    .ThenBy(x => x.TaxInvoiceNumber)
                    .Select(x => new
                    {
                        x.Id,
                        x.Direction,
                        x.TaxInvoiceNumber,
                        x.FiscalYearJalaliYear,
                        x.FiscalQuarter,
                        PersonName = x.Person.DisplayName,
                        x.IssueDate,
                        x.TotalAmountRial,
                        x.VatAmountRial,
                        x.SystemSettlementBalanceRial,
                        x.BaseAmountRial,
                        x.SystemStatus,
                        x.IsVoided,
                        x.IsRejected,
                        x.IsAwaitingResponse,
                        x.IsEligibleForDefinitiveBalance
                    })
                    .ToListAsync();

                foreach (var invoice in invoices)
                {
                    var quarter = invoice.FiscalQuarter;
                    var directionLabel = invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش";
                    var quarterLabel = quarter switch
                    {
                        1 => "فصل اول — بهار",
                        2 => "فصل دوم — تابستان",
                        3 => "فصل سوم — پاییز",
                        4 => "فصل چهارم — زمستان",
                        _ => "نامشخص"
                    };
                    _records.Add(new InvoiceListRow
                    {
                        Id = invoice.Id,
                        Direction = invoice.Direction,
                        TaxInvoiceNumber = invoice.TaxInvoiceNumber,
                        DirectionLabel = directionLabel,
                        JalaliYear = invoice.FiscalYearJalaliYear,
                        JalaliYearLabel = invoice.FiscalYearJalaliYear?.ToString() ?? "نامشخص",
                        FiscalQuarter = quarter,
                        FiscalQuarterLabel = quarterLabel,
                        PersonName = invoice.PersonName,
                        IssueDateLabel = PersianDateFormatter.Format(invoice.IssueDate),
                        TotalAmountLabel = invoice.TotalAmountRial.ToString("N0"),
                        VatAmountLabel = invoice.VatAmountRial.ToString("N0"),
                        SystemBalanceLabel = TaxAmountCalculator.AddProportionalVat(invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial).ToString("N0"),
                        SystemStatus = invoice.SystemStatus,
                        IsApproved = invoice.IsEligibleForDefinitiveBalance,
                        StateLabel = invoice.IsVoided ? "باطل‌شده؛ خارج از عملیات" :
                            invoice.IsRejected ? "ردشده؛ خارج از عملیات" :
                            invoice.SystemSettlementBalanceRial == 0 ? "مانده نسیه صفر" :
                            invoice.IsAwaitingResponse ? "در انتظار واکنش" :
                            invoice.IsEligibleForDefinitiveBalance ? "تأییدشده" : "غیرقطعی",
                        SearchText = string.Join(" ", invoice.TaxInvoiceNumber, invoice.PersonName,
                            invoice.SystemStatus, directionLabel, invoice.FiscalYearJalaliYear, quarterLabel)
                    });
                }
            }

            RefreshCompanyBalances();
            CountText.Text = _records.Count.ToString("N0");
            _view?.Refresh();
            UpdateVisibleCount();
            _details.Clear();
            DetailsItems.Visibility = Visibility.Collapsed;
            PersonCardsList.ItemsSource = _records;
            var cardMode = _showCards && IsPersonMode;
            PersonCardsBorder.Visibility = cardMode ? Visibility.Visible : Visibility.Collapsed;
            RecordsGrid.Visibility = cardMode ? Visibility.Collapsed : Visibility.Visible;
            PersonDetailsBorder.Visibility = cardMode ? Visibility.Collapsed : Visibility.Visible;
            RecordsContentGrid.RowDefinitions[0].Height = cardMode ? new GridLength(1, GridUnitType.Star) : new GridLength(1.85, GridUnitType.Star);
            RecordsContentGrid.RowDefinitions[1].Height = cardMode ? new GridLength(0) : new GridLength(1.25, GridUnitType.Star);
            DetailsPlaceholder.Text = _records.Count == 0
                ? (IsPersonMode
                    ? "هنوز شخصی در پایگاه داده ثبت نشده است. پس از ورود اکسل نسیه معتبر، اشخاص شناسایی‌شده در این بخش نمایش داده می‌شوند."
                    : "هنوز صورتحساب نسیه‌ای در پایگاه داده ثبت نشده است. صورتحساب‌های نقدی و ردیف‌های نادیده‌گرفته‌شده در این فهرست نمایش داده نمی‌شوند.")
                : "برای مشاهده جزئیات، یک ردیف از فهرست را انتخاب کنید.";
            DetailsPlaceholder.Visibility = Visibility.Visible;
            StatusText.Text = "اطلاعات از پایگاه داده محلی خوانده شد.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "خواندن اطلاعات با خطا مواجه شد.";
            MessageBox.Show(Window.GetWindow(this), exception.Message, "خطا در خواندن اطلاعات", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RecordsGrid.IsEnabled = true;
        }
    }

    private bool MatchesFilters(object item)
    {
        var query = SearchBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var searchText = item switch
            {
                PersonListRow person => person.SearchText,
                InvoiceListRow invoice => invoice.SearchText,
                _ => string.Empty
            };
            if (!searchText.Contains(query, StringComparison.CurrentCultureIgnoreCase)) return false;
        }

        if (item is PersonListRow company)
        {
            if (FixedPersonRole == PersonRoleType.Supplier && !company.IsSupplier) return false;
            if (FixedPersonRole == PersonRoleType.Customer && !company.IsCustomer) return false;
            var companyRole = (CompanyRoleFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            if (companyRole == "Customer" && !company.IsCustomer) return false;
            if (companyRole == "Supplier" && !company.IsSupplier) return false;

            var balanceStatus = (CompanyBalanceFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
            if (balanceStatus == "HasBalance" && !company.HasBalance) return false;
            if (balanceStatus == "NoBalance" && company.HasBalance) return false;
            return true;
        }

        if (item is not InvoiceListRow row) return true;
        if (FixedInvoiceDirection == InvoiceDirection.Purchase && row.DirectionLabel != "خرید") return false;
        if (FixedInvoiceDirection == InvoiceDirection.Sales && row.DirectionLabel != "فروش") return false;
        var direction = (DirectionFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (direction == "Purchase" && row.DirectionLabel != "خرید") return false;
        if (direction == "Sales" && row.DirectionLabel != "فروش") return false;

        var fiscalYear = (FiscalYearFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (int.TryParse(fiscalYear, out var selectedYear) && row.JalaliYear != selectedYear) return false;

        var quarter = (QuarterFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (quarter == "Unknown" && row.FiscalQuarter.HasValue) return false;
        if (int.TryParse(quarter, out var selectedQuarter) && row.FiscalQuarter != selectedQuarter) return false;

        var approval = (ApprovalFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (approval == "Approved" && !row.IsApproved) return false;
        if (approval == "NotApproved" && row.IsApproved) return false;
        return true;
    }

    private void PopulateFiscalYearFilters()
    {
        var currentYear = JalaliFiscalCalendar.GetPeriod(DateOnly.FromDateTime(DateTime.Today)).Year;
        var options = Enumerable.Range(1402, 9).ToList();
        FiscalYearFilter.Items.Clear();
        FiscalYearFilter.Items.Add(new ComboBoxItem { Content = "همه سال‌ها", Tag = "All" });
        CompanyBalanceYearFilter.Items.Clear();
        CompanyBalanceYearFilter.Items.Add(new ComboBoxItem { Content = "همه سال‌ها", Tag = "All" });
        foreach (var year in options)
        {
            FiscalYearFilter.Items.Add(new ComboBoxItem { Content = year.ToString(), Tag = year.ToString() });
            CompanyBalanceYearFilter.Items.Add(new ComboBoxItem { Content = year.ToString(), Tag = year.ToString() });
        }
        FiscalYearFilter.SelectedIndex = 0;
        CompanyBalanceYearFilter.SelectedItem = CompanyBalanceYearFilter.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag?.ToString() == currentYear.ToString());
    }

    private void RefreshCompanyBalances()
    {
        if (!IsPersonMode) return;
        var selected = (CompanyBalanceYearFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        int? year = int.TryParse(selected, out var parsed) ? parsed : null;
        foreach (var company in _records.OfType<PersonListRow>())
        {
            var eligible = company.Invoices.Where(invoice =>
                invoice.IsEligibleForDefinitiveBalance && !invoice.IsRejected &&
                !invoice.IsVoided && !invoice.IsAwaitingResponse &&
                (!year.HasValue || invoice.FiscalYearJalaliYear <= year.Value)).ToList();
            company.InternalBalance = eligible.Sum(invoice => invoice.InternalBalanceRial);
            company.SystemBalance = eligible.Sum(invoice =>
                MoadianDesk.Core.Formatting.TaxAmountCalculator.AddProportionalVat(
                    invoice.SystemSettlementBalanceRial, invoice.BaseAmountRial, invoice.VatAmountRial));
            company.CreditBalance = company.InternalBalance;
        }
        _view?.Refresh();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _view?.Refresh();
        UpdateVisibleCount();
    }
    private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshCompanyBalances();
        _view?.Refresh();
        UpdateVisibleCount();
    }

    private void UpdateVisibleCount() => CountText.Text = (_view?.Cast<object>().Count() ?? _records.Count).ToString("N0");

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadRecordsAsync();

    private void RecordsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _details.Clear();
        switch (RecordsGrid.SelectedItem)
        {
            case PersonListRow person:
                AddDetail("نام شرکت", person.DisplayName);
                AddDetail("شناسه ملی / کد اقتصادی", person.PrimaryIdentifier);
                AddDetail("تعداد صورتحساب", person.InvoiceCount.ToString("N0"));
                AddDetail("مانده تسویه", $"{person.SystemBalanceLabel} ریال");
                AddDetail("آخرین بروزرسانی", person.UpdatedAt);
                break;
            case InvoiceListRow invoice:
                AddDetail("شماره مالیاتی صورتحساب", invoice.TaxInvoiceNumber);
                AddDetail("طرف مقابل", invoice.PersonName);
                AddDetail("نوع صورتحساب", invoice.DirectionLabel);
                AddDetail("سال مالی", invoice.JalaliYearLabel);
                AddDetail("فصل مالی", invoice.FiscalQuarterLabel);
                AddDetail("تاریخ صدور", invoice.IssueDateLabel);
                AddDetail("مبلغ کل", $"{invoice.TotalAmountLabel} ریال");
                AddDetail("مبلغ ارزش افزوده", $"{invoice.VatAmountLabel} ریال");
                AddDetail("مانده تسویه", $"{invoice.SystemBalanceLabel} ریال");
                                AddDetail("وضعیت سامانه", invoice.SystemStatus);
                AddDetail("وضعیت بررسی", invoice.StateLabel);
                break;
        }

        var hasDetails = _details.Count > 0;
        DetailsItems.Visibility = hasDetails ? Visibility.Visible : Visibility.Collapsed;
        DetailsPlaceholder.Visibility = hasDetails ? Visibility.Collapsed : Visibility.Visible;
        if (!hasDetails && _records.Count > 0)
            DetailsPlaceholder.Text = "برای مشاهده جزئیات، یک ردیف از فهرست را انتخاب کنید.";
    }

    private void TableView_Click(object sender, RoutedEventArgs e)
    {
        _showCards = false;
        RecordsGrid.Visibility = Visibility.Visible;
        PersonCardsBorder.Visibility = Visibility.Collapsed;
        PersonDetailsBorder.Visibility = Visibility.Visible;
        RecordsContentGrid.RowDefinitions[0].Height = new GridLength(1.85, GridUnitType.Star);
        RecordsContentGrid.RowDefinitions[1].Height = new GridLength(1.25, GridUnitType.Star);
        TableViewButton.Background = new SolidColorBrush(Color.FromRgb(220, 239, 235));
        CardViewButton.Background = Brushes.White;
    }

    private void CardView_Click(object sender, RoutedEventArgs e)
    {
        if (!IsPersonMode) return;
        _showCards = true;
        RecordsGrid.Visibility = Visibility.Collapsed;
        PersonCardsBorder.Visibility = Visibility.Visible;
        PersonDetailsBorder.Visibility = Visibility.Collapsed;
        RecordsContentGrid.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        RecordsContentGrid.RowDefinitions[1].Height = new GridLength(0);
        TableViewButton.Background = Brushes.White;
        CardViewButton.Background = new SolidColorBrush(Color.FromRgb(220, 239, 235));
    }

    private void PersonCardsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PersonCardsList.SelectedItem is PersonListRow person && FixedPersonRole.HasValue)
            PersonOpenRequested?.Invoke(person.Id, FixedPersonRole.Value);
    }

    private void RecordsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Invoice records are opened only through the dedicated folder icon.
        // Keep the existing double-click behavior for person records.
        if (RecordsGrid.SelectedItem is PersonListRow person && FixedPersonRole.HasValue)
            PersonOpenRequested?.Invoke(person.Id, FixedPersonRole.Value);
    }

    private void AddDetail(string label, string value)
    {
        _details.Add(new DetailItem(label, string.IsNullOrWhiteSpace(value) ? "—" : value));
    }

    private void RecordsGrid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || !IsInvoiceMode || RecordsGrid.SelectedItem is not InvoiceListRow invoice) return;
        var cell = FindVisualParent<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell?.Column.DisplayIndex != 0) return;
        Clipboard.SetText(invoice.TaxInvoiceNumber);
        StatusText.Text = $"شماره مالیاتی کپی شد: {invoice.TaxInvoiceNumber}";
    }

    private static T? FindVisualParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T parent) return parent;
            child = child is Visual or Visual3D
                ? VisualTreeHelper.GetParent(child)
                : LogicalTreeHelper.GetParent(child);
        }
        return null;
    }

    private static string SelectPrimaryIdentifier(IEnumerable<PersonIdentifier> identifiers)
    {
        var values = identifiers
            .Select(identifier => (identifier.Type, identifier.NormalizedValue, identifier.Value))
            .Where(identifier => identifier.NormalizedValue.All(char.IsDigit))
            .ToList();
        var preferred = values.FirstOrDefault(identifier =>
            identifier.Type == PersonIdentifierType.LegalNationalId &&
            identifier.NormalizedValue.Length == 11);
        if (preferred.NormalizedValue is not null) return preferred.Value;

        preferred = values.FirstOrDefault(identifier =>
            identifier.Type == PersonIdentifierType.NationalId &&
            identifier.NormalizedValue.Length == 10);
        return preferred.Value ?? string.Empty;
    }

    private static int? ParseFiscalQuarter(string? notes)
    {
        const string prefix = "FiscalQuarter=";
        if (notes is null || !notes.StartsWith(prefix, StringComparison.Ordinal)) return null;
        return int.TryParse(notes[prefix.Length..], out var quarter) && quarter is >= 1 and <= 4
            ? quarter : null;
    }

    private sealed record DetailItem(string Label, string Value);

    private sealed class PersonListRow
    {
        public Guid Id { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public string KindLabel { get; init; } = string.Empty;
        public string RolesLabel { get; init; } = string.Empty;
        public string PrimaryIdentifier { get; init; } = string.Empty;
        public bool IsCustomer { get; init; }
        public bool IsSupplier { get; init; }
        public int InvoiceCount { get; init; }
        public List<Invoice> Invoices { get; init; } = [];
        public long InternalBalance { get; set; }
        public long SystemBalance { get; set; }
        public long CreditBalance { get; set; }
        public bool HasBalance => InternalBalance != 0 || SystemBalance != 0;
        public string InternalBalanceLabel => InternalBalance.ToString("N0");
        public string SystemBalanceLabel => SystemBalance.ToString("N0");
        public string SummaryLabel => $"{InvoiceCount:N0} صورتحساب  ·  آخرین بروزرسانی: {UpdatedAt}";
        public string UpdatedAt { get; init; } = string.Empty;
        public string SearchText { get; init; } = string.Empty;
    }

    private sealed class InvoiceListRow
    {
        public Guid Id { get; init; }
        public InvoiceDirection Direction { get; init; }
        public string TaxInvoiceNumber { get; init; } = string.Empty;
        public string DirectionLabel { get; init; } = string.Empty;
        public int? JalaliYear { get; init; }
        public string JalaliYearLabel { get; init; } = string.Empty;
        public int? FiscalQuarter { get; init; }
        public string FiscalQuarterLabel { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public string IssueDateLabel { get; init; } = string.Empty;
        public string TotalAmountLabel { get; init; } = string.Empty;
        public string VatAmountLabel { get; init; } = string.Empty;
        public string SystemBalanceLabel { get; init; } = string.Empty;
        public string InternalBalanceLabel { get; init; } = string.Empty;
        public string SystemStatus { get; init; } = string.Empty;
        public bool IsApproved { get; init; }
        public string StateLabel { get; init; } = string.Empty;
        public string SearchText { get; init; } = string.Empty;
    }
}