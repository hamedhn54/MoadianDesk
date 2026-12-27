using System.Windows;
using System.Diagnostics;
using System.Windows.Controls;
using Microsoft.Win32;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;
using MoadianDesk.Core.Formatting;
using MoadianDesk.Services.Import;

namespace MoadianDesk.App;

public partial class ImportWindow : WorkspacePage
{
    private readonly ImportDirection _direction;
    private string? _selectedFilePath;
    private ImportPreviewResult? _preview;

    public ImportWindow(ImportDirection direction)
    {
        InitializeComponent();
        _direction = direction;
        PageTitle.Text = direction == ImportDirection.Purchase ? "ورود اطلاعات خرید" : "ورود اطلاعات فروش";
        for (var year = 1402; year <= 1410; year++)
            FiscalYearCombo.Items.Add(new ComboBoxItem { Content = year.ToString(), Tag = year });
        var currentJalaliYear = JalaliFiscalCalendar.GetPeriod(DateOnly.FromDateTime(DateTime.Today)).Year;
        FiscalYearCombo.SelectedItem = FiscalYearCombo.Items
            .OfType<ComboBoxItem>().FirstOrDefault(item => (int)item.Tag == currentJalaliYear)
            ?? FiscalYearCombo.Items.OfType<ComboBoxItem>().First(item => (int)item.Tag == 1405);
        QuarterCombo.SelectedIndex = -1;
    }

    private void SelectFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "انتخاب فایل اکسل سامانه مؤدیان",
            Filter = "فایل‌های Excel (*.xlsx;*.xlsm)|*.xlsx;*.xlsm",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        _selectedFilePath = dialog.FileName;
        FileNameText.Text = System.IO.Path.GetFileName(_selectedFilePath);
        PreviewButton.IsEnabled = FiscalYearCombo.SelectedIndex >= 0 && QuarterCombo.SelectedIndex >= 0;
        ConfirmButton.IsEnabled = false;
        _preview = null;
        StatusText.Text = "برای بررسی ساختار و محتوای فایل، گزینه پیش‌نمایش را انتخاب کنید.";
        ClearSummary();
        PreviewGrid.ItemsSource = null;
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedFilePath)) return;
        try
        {
            PreviewButton.IsEnabled = false;
            ConfirmButton.IsEnabled = false;
            StatusText.Text = "در حال بررسی فایل اکسل و تطبیق با اطلاعات ذخیره‌شده...";
            var stopwatch = Stopwatch.StartNew();
            // Read WPF-bound values on the UI thread before entering the worker.
            // Accessing ComboBox.SelectedItem inside Task.Run throws a DispatcherObject
            // cross-thread exception and aborts Excel preview.
            var selectedFiscalYear = SelectedFiscalYear;
            var selectedFiscalQuarter = SelectedFiscalQuarter;
            var selectedFilePath = _selectedFilePath;
            using var db = MoadianDatabase.CreateContext();
            var service = new ExcelImportService(db);
            _preview = await Task.Run(() => service.PreviewAsync(
                selectedFilePath, _direction, selectedFiscalYear, selectedFiscalQuarter));
            stopwatch.Stop();
            ShowPreview(_preview);
            ConfirmButton.IsEnabled = !_preview.RequiresDecision && _preview.TotalRowsReviewed > 0;
            StatusText.Text = _preview.RequiresDecision
                ? "ثبت نهایی متوقف است؛ نوع فایل یا تاریخ صدور با خرید/فروش و سال/فصل انتخابی تطبیق ندارد."
                : _preview.Warnings.Count == 0
                    ? $"پیش‌نمایش آماده است. زمان بررسی: {stopwatch.Elapsed.TotalSeconds:N1} ثانیه. اطلاعات را بررسی و در صورت صحت تأیید کنید."
                    : $"پیش‌نمایش آماده است؛ هشدارهای شناسایی ستون‌ها را پیش از ثبت بررسی کنید. زمان بررسی: {stopwatch.Elapsed.TotalSeconds:N1} ثانیه.";
        }
        catch (Exception exception)
        {
            MessageBox.Show(Window.GetWindow(this), exception.Message, "خطا در بررسی فایل", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusText.Text = "بررسی فایل با خطا متوقف شد.";
        }
        finally
        {
            PreviewButton.IsEnabled = !string.IsNullOrWhiteSpace(_selectedFilePath) &&
                FiscalYearCombo.SelectedIndex >= 0 && QuarterCombo.SelectedIndex >= 0;
        }
    }

    private async void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (_preview is null) return;
        var answer = MessageBox.Show(
            Window.GetWindow(this),
            $"تعداد {_preview.Rows.Count(row => row.Outcome is ImportRowOutcome.New or ImportRowOutcome.Updated or ImportRowOutcome.Unchanged)} ردیف نسیه معتبر ثبت یا به‌روزرسانی می‌شود. ردیف‌های نقدی و فاقد روش تسویه وارد بانک عملیاتی نمی‌شوند. ادامه می‌دهید؟",
            "تأیید نهایی ورود اطلاعات",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        try
        {
            ConfirmButton.IsEnabled = false;
            PreviewButton.IsEnabled = false;
            StatusText.Text = "در حال ثبت تراکنشی اطلاعات...";
            using var db = MoadianDatabase.CreateContext();
            var service = new ExcelImportService(db);
            var batch = await Task.Run(() => service.ConfirmAsync(_preview));
            WorkspacePage.PublishFinancialDataChanged();
            StatusText.Text = $"ثبت با موفقیت انجام شد. شناسه ورود: {batch.Id}";
            MessageBox.Show(Window.GetWindow(this), "اطلاعات با موفقیت ثبت شد.", "ثبت موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            ConfirmButton.IsEnabled = true;
            PreviewButton.IsEnabled = true;
            StatusText.Text = "ثبت اطلاعات انجام نشد؛ هیچ تغییر ناقصی تأیید نشده است.";
            MessageBox.Show(Window.GetWindow(this), exception.Message, "خطا در ثبت اطلاعات", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ShowPreview(ImportPreviewResult preview)
    {
        TotalRowsText.Text = preview.TotalRowsReviewed.ToString("N0");
        CreditRowsText.Text = preview.CreditRows.ToString("N0");
        CashRowsText.Text = (preview.CashRowsIgnored + preview.ZeroBalanceRowsIgnored + preview.RejectedRowsIgnored).ToString("N0");
        MissingMethodRowsText.Text = preview.RowsWithoutSettlementMethod.ToString("N0");
        NewRowsText.Text = preview.NewInvoices.ToString("N0");
        UpdatedRowsText.Text = preview.UpdatedInvoices.ToString("N0");
        UnchangedRowsText.Text = preview.UnchangedInvoices.ToString("N0");
        InvalidRowsText.Text = preview.InvalidRows.ToString("N0");
        NewPersonsText.Text = preview.NewPersons.ToString("N0");
        ExistingPersonsText.Text = preview.ExistingPersons.ToString("N0");
        UpdatedPersonsText.Text = preview.UpdatedPersons.ToString("N0");
        InvalidPersonIdsText.Text = preview.InvalidPersonIdentifiers.ToString("N0");
        WarningsText.Text = string.Join(Environment.NewLine, preview.Warnings);
        PreviewGrid.ItemsSource = preview.Rows;
    }

    private void ClearSummary()
    {
        TotalRowsText.Text = CreditRowsText.Text = CashRowsText.Text = MissingMethodRowsText.Text = NewRowsText.Text =
            UpdatedRowsText.Text = UnchangedRowsText.Text = InvalidRowsText.Text = "—";
        NewPersonsText.Text = ExistingPersonsText.Text = UpdatedPersonsText.Text = InvalidPersonIdsText.Text = "—";
        WarningsText.Text = string.Empty;
    }

    private int SelectedFiscalYear => FiscalYearCombo.SelectedItem is ComboBoxItem yearItem &&
        int.TryParse(yearItem.Tag?.ToString(), out var year) ? year : 0;

    private int SelectedFiscalQuarter => QuarterCombo.SelectedItem is ComboBoxItem quarterItem &&
        int.TryParse(quarterItem.Tag?.ToString(), out var quarter) ? quarter : 0;

    private void QuarterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PreviewButton is not null)
            PreviewButton.IsEnabled = !string.IsNullOrWhiteSpace(_selectedFilePath) &&
                SelectedFiscalYear is >= 1300 and <= 1600 && SelectedFiscalQuarter is >= 1 and <= 4;
        ConfirmButton.IsEnabled = false;
        _preview = null;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();
}