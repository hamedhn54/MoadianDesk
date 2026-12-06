using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public enum DataBrowserMode
{
    Persons,
    Invoices
}

public partial class DataBrowserWindow : Window
{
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
        _view.Filter = MatchesSearch;
    }

    private void ConfigurePage()
    {
        RecordsGrid.Columns.Clear();
        if (_mode == DataBrowserMode.Persons)
        {
            Title = PageTitle.Text = "بانک اشخاص | MoadianDesk";
            PageSubtitle.Text = "پرونده واحد اشخاص، شناسه‌های هویتی و نقش آن‌ها در خرید و فروش";
            AddTextColumn("نام شخص / شرکت", "DisplayName", 190);
            AddTextColumn("نوع شخص", "KindLabel", 105);
            AddTextColumn("نقش", "RolesLabel", 130);
            AddTextColumn("شناسه‌های ثبت‌شده", "IdentifiersLabel", 190);
            AddTextColumn("تعداد صورتحساب", "InvoiceCount", 100);
            AddTextColumn("آخرین بروزرسانی", "UpdatedAt", 145);
        }
        else
        {
            Title = PageTitle.Text = "فهرست صورتحساب‌ها | MoadianDesk";
            PageSubtitle.Text = "صورتحساب‌های نسیه ذخیره‌شده؛ مانده اعلامی سامانه و مانده داخلی جداگانه نمایش داده می‌شوند";
            AddTextColumn("شماره مالیاتی", "TaxInvoiceNumber", 190);
            AddTextColumn("جهت", "DirectionLabel", 75);
            AddTextColumn("طرف معامله", "PersonName", 175);
            AddTextColumn("تاریخ صدور", "IssueDateLabel", 95);
            AddTextColumn("مبلغ کل (ریال)", "TotalAmountLabel", 125);
            AddTextColumn("مانده خام سامانه (ریال)", "RawSystemBalanceLabel", 135);
            AddTextColumn("مانده با ۱۰٪ ارزش افزوده (ریال)", "SystemBalanceLabel", 165);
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
            Binding = new System.Windows.Data.Binding(path),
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
                        UpdatedAt = PersianDateFormatter.Format(person.UpdatedAtUtc),
                        SearchText = string.Join(" ", person.DisplayName, person.LegalName, person.EconomicName,
                            string.Join(" ", person.Identifiers.Select(identifier => identifier.Value)))
                    });
                }
            }
            else
            {
                var invoices = await db.Invoices.AsNoTracking()
                    .Include(x => x.Person)
                    .OrderByDescending(x => x.IssueDate)
                    .ThenBy(x => x.TaxInvoiceNumber)
                    .ToListAsync();

                foreach (var invoice in invoices)
                {
                    _records.Add(new InvoiceListRow
                    {
                        TaxInvoiceNumber = invoice.TaxInvoiceNumber,
                        DirectionLabel = invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش",
                        PersonName = invoice.Person.DisplayName,
                        IssueDateLabel = PersianDateFormatter.Format(invoice.IssueDate),
                        TotalAmountLabel = invoice.TotalAmountRial.ToString("N0"),
                        RawSystemBalanceLabel = invoice.SystemSettlementBalanceRial.ToString("N0"),
                        SystemBalanceLabel = TaxAmountCalculator.AddTenPercentVat(invoice.SystemSettlementBalanceRial).ToString("N0"),
                        InternalBalanceLabel = invoice.InternalBalanceRial.ToString("N0"),
                        SystemStatus = invoice.SystemStatus,
                        StateLabel = invoice.IsVoided ? "باطل‌شده" :
                            invoice.IsRejected ? "ردشده" :
                            invoice.IsAwaitingResponse ? "در انتظار واکنش" :
                            invoice.IsEligibleForDefinitiveBalance ? "قابل احتساب" : "غیرقطعی",
                        SearchText = string.Join(" ", invoice.TaxInvoiceNumber, invoice.Person.DisplayName,
                            invoice.SystemStatus, invoice.Direction == InvoiceDirection.Purchase ? "خرید" : "فروش")
                    });
                }
            }

            CountText.Text = _records.Count.ToString("N0");
            _view?.Refresh();
            DetailsText.Text = _records.Count == 0
                ? (_mode == DataBrowserMode.Persons
                    ? "هنوز شخصی در پایگاه داده ثبت نشده است. پس از ورود اکسل نسیه معتبر، اشخاص شناسایی‌شده در این بخش نمایش داده می‌شوند."
                    : "هنوز صورتحساب نسیه‌ای در پایگاه داده ثبت نشده است. صورتحساب‌های نقدی و ردیف‌های نادیده‌گرفته‌شده در این فهرست نمایش داده نمی‌شوند.")
                : "برای مشاهده جزئیات، یک ردیف از فهرست را انتخاب کنید.";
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

    private bool MatchesSearch(object item)
    {
        var query = SearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query)) return true;
        var searchText = item switch
        {
            PersonListRow person => person.SearchText,
            InvoiceListRow invoice => invoice.SearchText,
            _ => string.Empty
        };
        return searchText.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => _view?.Refresh();

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadRecordsAsync();

    private void RecordsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DetailsText.Text = RecordsGrid.SelectedItem switch
        {
            PersonListRow person => $"نام: {person.DisplayName}\nنوع: {person.KindLabel}    نقش: {person.RolesLabel}\nشناسه‌ها: {person.IdentifiersLabel}\nتعداد صورتحساب‌های مرتبط: {person.InvoiceCount}\nآخرین بروزرسانی: {person.UpdatedAt}",
            InvoiceListRow invoice => $"شماره مالیاتی: {invoice.TaxInvoiceNumber}\nجهت: {invoice.DirectionLabel}    طرف معامله: {invoice.PersonName}\nتاریخ صدور: {invoice.IssueDateLabel}\nمبلغ کل: {invoice.TotalAmountLabel} ریال    مانده خام سامانه: {invoice.RawSystemBalanceLabel} ریال\nمانده با ۱۰٪ ارزش افزوده: {invoice.SystemBalanceLabel} ریال\nمانده داخلی ثبت‌شده: {invoice.InternalBalanceLabel} ریال\nوضعیت سامانه: {invoice.SystemStatus}    وضعیت بررسی: {invoice.StateLabel}",
            _ => _records.Count == 0 ? DetailsText.Text : "برای مشاهده جزئیات، یک ردیف از فهرست را انتخاب کنید."
        };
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
        public string PersonName { get; init; } = string.Empty;
        public string IssueDateLabel { get; init; } = string.Empty;
        public string TotalAmountLabel { get; init; } = string.Empty;
        public string RawSystemBalanceLabel { get; init; } = string.Empty;
        public string SystemBalanceLabel { get; init; } = string.Empty;
        public string InternalBalanceLabel { get; init; } = string.Empty;
        public string SystemStatus { get; init; } = string.Empty;
        public string StateLabel { get; init; } = string.Empty;
        public string SearchText { get; init; } = string.Empty;
    }
}