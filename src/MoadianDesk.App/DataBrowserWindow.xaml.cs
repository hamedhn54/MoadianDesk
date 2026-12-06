using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public enum DataBrowserMode
{
    Persons,
    Invoices
}

public partial class DataBrowserWindow : Window
{
    private static readonly PersianCalendar PersianCalendar = new();
    private readonly DataBrowserMode _mode;
    private readonly ObservableCollection<object> _records = [];
    private ICollectionView? _view;

    public DataBrowserWindow(DataBrowserMode mode)
    {
        InitializeComponent();
        _mode = mode;
        ConfigurePage();
        RecordsGrid.ItemsSource = _records;
        _view = CollectionViewSource.GetDefaultView(_records);
        _view.Filter = MatchesFilters;
        DirectionFilter.SelectedIndex = 0;
        QuarterFilter.SelectedIndex = 0;
        ApprovalFilter.SelectedIndex = 0;
    }

    private void ConfigurePage()
    {
        RecordsGrid.Columns.Clear();
        InvoiceFilters.Visibility = _mode == DataBrowserMode.Invoices ? Visibility.Visible : Visibility.Collapsed;
        if (_mode == DataBrowserMode.Persons)
        {
            Title = PageTitle.Text = "بانک اشخاص | MoadianDesk";
            PageSubtitle.Text = "پرونده واحد اشخاص، شناسه‌های هویتی و نقش آن‌ها در خرید و فروش";
            AddTextColumn("نام شخص / شرکت", "DisplayName", 190);
            AddTextColumn("نوع شخص", "KindLabel", 105);
            AddTextColumn("نقش", "RolesLabel", 130);
            AddTextColumn("شناسه‌های ثبت‌شده", "IdentifiersLabel", 190);
            AddTextColumn("تعداد صورتحساب", "InvoiceCount", 100);
            AddTextColumn("آخرین بروزرسانی (شمسی)", "UpdatedAt", 145);
        }
        else
        {
            Title = PageTitle.Text = "فهرست صورتحساب‌ها | MoadianDesk";
            PageSubtitle.Text = "فیلتر بر اساس نوع، دوره مالیاتی و وضعیت تأیید؛ مانده سامانه با ۱۰٪ ارزش افزوده نمایش داده می‌شود";
            var taxColumn = new DataGridTextColumn
            {
                Header = "شماره مالیاتی (برای کپی کلیک کنید)",
                Binding = new Binding("TaxInvoiceNumber"),
                Width = new DataGridLength(235),
                IsReadOnly = true
            };
            RecordsGrid.Columns.Add(taxColumn);
            AddTextColumn("نوع صورتحساب", "DirectionLabel", 95);
            AddTextColumn("دوره مالیاتی", "FiscalQuarterLabel", 125);
            AddTextColumn("طرف معامله", "PersonName", 165);
            AddTextColumn("تاریخ صدور (شمسی)", "IssueDateLabel", 105);
            AddTextColumn("مبلغ کل (ریال)", "TotalAmountLabel", 125);
            AddTextColumn("مانده سامانه با ارزش افزوده (ریال)", "SystemBalanceWithVatLabel", 175);
            AddTextColumn("مانده داخلی (ریال)", "InternalBalanceLabel", 135);
            AddTextColumn("وضعیت سامانه", "SystemStatus", 125);
            AddTextColumn("وضعیت بررسی", "StateLabel", 110);
        }
    }

    private void AddTextColumn(string header, string path, double width)
    {
        RecordsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = header,
            Binding = new Binding(path),
            Width = new DataGridLength(width),
            IsReadOnly = true
        });
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await LoadRecordsAsync();

    private async Task LoadRecordsAsync()
    {
        try
        {
            StatusText.Text = "در حال خواندن اطلاعات از پایگاه داده محلی...";
            RecordsGrid.IsEnabled = false;
            _records.Clear();

            await using var db = MoadianDatabase.CreateContext();
            await db.Database.EnsureCreatedAsync();

            if (_mode == DataBrowserMode.Persons)
            {
                var people = await db.Persons.AsNoTracking()
                    .Include(x => x.Identifiers)
                    .Include(x => x.Roles)
                    .Include(x => x.Invoices)
                    .OrderBy(x => x.DisplayName)
                    .ToListAsync();

                foreach (var person in people)
                {
                    _records.Add(new PersonListRow
                    {
                        DisplayName = person.DisplayName,
                        KindLabel = person.Kind switch
                        {
                            PersonKind.Individual => "حقیقی",
                            PersonKind.LegalEntity => "حقوقی",
                            _ => "نامشخص"
                        },
                        RolesLabel = string.Join("، ", person.Roles.Select(role =>
                            role.Role == PersonRoleType.Customer ? "مشتری" : "تأمین‌کننده")),
                        IdentifiersLabel = string.Join("، ", person.Identifiers
                            .Select(identifier => identifier.Value).Distinct()),
                        InvoiceCount = person.Invoices.Count,
                        UpdatedAt = FormatPersianDateTime(person.UpdatedAtUtc),
                        SearchText = string.Join(" ", person.DisplayName, person.LegalName, person.EconomicName,
                            string.Join(" ", person.Identifiers.Select(identifier => identifier.Value)))
                    });
                }
            }
            else
            {
                var invoices = await db.Invoices.AsNoTracking()
                    .Include(x => x.Person)
                    .Include(x => x.ImportBatch)
                    .OrderByDescending(x => x.IssueDate)
                    .ThenBy(x => x.TaxInvoiceNumber)
                    .ToListAsync();

                foreach (var invoice in invoices)
                {
                    var quarter = ParseFiscalQuarter(invoice.ImportBatch?.Notes);
                    var directionLabel = invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش";
                    var quarterLabel = quarter switch
                    {
                        1 => "فصل اول — بهار",
                        2 => "فصل دوم — تابستان",
                        3 => "فصل سوم — پاییز",
                        4 => "فصل چهارم — زمستان",
                        _ => "نامشخص"
                    };
                    var rawBalance = invoice.SystemSettlementBalanceRial;
                    var adjustedBalance = invoice.SystemSettlementBalanceWithVatRial;
                    _records.Add(new InvoiceListRow
                    {
                        TaxInvoiceNumber = invoice.TaxInvoiceNumber,
                        DirectionLabel = directionLabel,
                        FiscalQuarter = quarter,
                        FiscalQuarterLabel = quarterLabel,
                        PersonName = invoice.Person.DisplayName,
                        IssueDateLabel = FormatPersianDate(invoice.IssueDate),
                        TotalAmountLabel = invoice.TotalAmountRial.ToString("N0"),
                        SystemBalanceRawLabel = rawBalance.ToString("N0"),
                        SystemBalanceWithVatLabel = adjustedBalance.ToString("N0"),
                        InternalBalanceLabel = invoice.InternalBalanceRial.ToString("N0"),
                        SystemStatus = invoice.SystemStatus,
                        IsApproved = invoice.IsEligibleForDefinitiveBalance,
                        StateLabel = invoice.IsVoided ? "باطل‌شده" :
                            invoice.IsRejected ? "ردشده" :
                            invoice.IsAwaitingResponse ? "در انتظار واکنش" :
                            invoice.IsEligibleForDefinitiveBalance ? "تأییدشده" : "غیرقطعی",
                        SearchText = string.Join(" ", invoice.TaxInvoiceNumber, invoice.Person.DisplayName,
                            invoice.SystemStatus, directionLabel, quarterLabel)
                    });
                }
            }

            CountText.Text = _records.Count.ToString("N0");
            _view?.Refresh();
            DetailsText.Text = _records.Count == 0
                ? (_mode == DataBrowserMode.Persons
                    ? "هنوز شخصی در پایگاه داده ثبت نشده است. پس از ورود اکسل نسیه معتبر، اشخاص شناسایی‌شده در این بخش نمایش داده می‌شوند."
                    : "هنوز صورتحساب نسیه‌ای در پایگاه داده ثبت نشده است. صورتحساب‌های نقدی و ردیف‌های نادیده‌گرفته‌شده در این فهرست نمایش داده نمی‌شوند.")
                : "برای مشاهده جزئیات، یک ردیف از فهرست را انتخاب کنید. برای کپی متن جدول از Ctrl+C استفاده کنید.";
            StatusText.Text = "اطلاعات از پایگاه داده محلی خوانده شد.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "خواندن اطلاعات با خطا مواجه شد.";
            MessageBox.Show(this, exception.Message, "خطا در خواندن اطلاعات", MessageBoxButton.OK, MessageBoxImage.Error);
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

        if (item is not InvoiceListRow row) return true;
        var direction = (DirectionFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (direction == "Purchase" && row.DirectionLabel != "خرید") return false;
        if (direction == "Sales" && row.DirectionLabel != "فروش") return false;

        var quarter = (QuarterFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (quarter == "Unknown" && row.FiscalQuarter.HasValue) return false;
        if (int.TryParse(quarter, out var selectedQuarter) && row.FiscalQuarter != selectedQuarter) return false;

        var approval = (ApprovalFilter.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "All";
        if (approval == "Approved" && !row.IsApproved) return false;
        if (approval == "NotApproved" && row.IsApproved) return false;
        return true;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => _view?.Refresh();
    private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e) => _view?.Refresh();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadRecordsAsync();

    private void RecordsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DetailsText.Text = RecordsGrid.SelectedItem switch
        {
            PersonListRow person => $"نام: {person.DisplayName}\nنوع: {person.KindLabel}    نقش: {person.RolesLabel}\nشناسه‌ها: {person.IdentifiersLabel}\nتعداد صورتحساب‌های مرتبط: {person.InvoiceCount}\nآخرین بروزرسانی: {person.UpdatedAt}",
            InvoiceListRow invoice => $"شماره مالیاتی: {invoice.TaxInvoiceNumber}\nنوع صورتحساب: {invoice.DirectionLabel}    دوره مالیاتی: {invoice.FiscalQuarterLabel}\nطرف معامله: {invoice.PersonName}\nتاریخ صدور: {invoice.IssueDateLabel}\nمبلغ کل: {invoice.TotalAmountLabel} ریال\nمانده خام اعلامی سامانه (بدون ارزش افزوده): {invoice.SystemBalanceRawLabel} ریال\nمانده سامانه با ۱۰٪ ارزش افزوده: {invoice.SystemBalanceWithVatLabel} ریال\nمانده داخلی ثبت‌شده: {invoice.InternalBalanceLabel} ریال\nوضعیت سامانه: {invoice.SystemStatus}    وضعیت بررسی: {invoice.StateLabel}",
            _ => _records.Count == 0 ? DetailsText.Text : "برای مشاهده جزئیات، یک ردیف از فهرست را انتخاب کنید."
        };
    }

    private void RecordsGrid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_mode != DataBrowserMode.Invoices || RecordsGrid.SelectedItem is not InvoiceListRow invoice) return;
        var cell = FindVisualParent<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell?.Column.DisplayIndex != 0) return;
        CopyTaxNumber(invoice.TaxInvoiceNumber);
    }

    private void CopyTaxNumber(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        Clipboard.SetText(value);
        StatusText.Text = $"شماره مالیاتی کپی شد: {value}";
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

    private static int? ParseFiscalQuarter(string? notes)
    {
        const string prefix = "FiscalQuarter=";
        if (notes is null || !notes.StartsWith(prefix, StringComparison.Ordinal)) return null;
        return int.TryParse(notes[prefix.Length..], out var quarter) && quarter is >= 1 and <= 4
            ? quarter : null;
    }

    private static string FormatPersianDate(DateOnly? date)
    {
        if (date is null) return "—";
        var value = date.Value.ToDateTime(TimeOnly.MinValue);
        return $"{PersianCalendar.GetYear(value):0000}/{PersianCalendar.GetMonth(value):00}/{PersianCalendar.GetDayOfMonth(value):00}";
    }

    private static string FormatPersianDateTime(DateTimeOffset value)
    {
        var local = value.ToLocalTime();
        var date = local.DateTime;
        return $"{PersianCalendar.GetYear(date):0000}/{PersianCalendar.GetMonth(date):00}/{PersianCalendar.GetDayOfMonth(date):00} {date:HH:mm}";
    }

    private sealed class PersonListRow
    {
        public string DisplayName { get; init; } = string.Empty;
        public string KindLabel { get; init; } = string.Empty;
        public string RolesLabel { get; init; } = string.Empty;
        public string IdentifiersLabel { get; init; } = string.Empty;
        public int InvoiceCount { get; init; }
        public string UpdatedAt { get; init; } = string.Empty;
        public string SearchText { get; init; } = string.Empty;
    }

    private sealed class InvoiceListRow
    {
        public string TaxInvoiceNumber { get; init; } = string.Empty;
        public string DirectionLabel { get; init; } = string.Empty;
        public int? FiscalQuarter { get; init; }
        public string FiscalQuarterLabel { get; init; } = string.Empty;
        public string PersonName { get; init; } = string.Empty;
        public string IssueDateLabel { get; init; } = string.Empty;
        public string TotalAmountLabel { get; init; } = string.Empty;
        public string SystemBalanceRawLabel { get; init; } = string.Empty;
        public string SystemBalanceWithVatLabel { get; init; } = string.Empty;
        public string InternalBalanceLabel { get; init; } = string.Empty;
        public string SystemStatus { get; init; } = string.Empty;
        public bool IsApproved { get; init; }
        public string StateLabel { get; init; } = string.Empty;
        public string SearchText { get; init; } = string.Empty;
    }
}