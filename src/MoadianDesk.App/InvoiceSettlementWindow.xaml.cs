using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Core.Entities;
using MoadianDesk.Services.Finance;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class InvoiceSettlementWindow : Window
{
    private readonly Guid _invoiceId;
    private readonly Guid _personId;
    private readonly FinancialTransactionDirection _direction;
    private readonly string _personName;
    private readonly string _invoiceNumber;
    private readonly long _remainingBalance;

    public InvoiceSettlementWindow(Guid invoiceId, Guid personId, FinancialTransactionDirection direction,
        string personName, string invoiceNumber, long remainingBalance)
    {
        _invoiceId = invoiceId;
        _personId = personId;
        _direction = direction;
        _personName = personName;
        _invoiceNumber = invoiceNumber;
        _remainingBalance = remainingBalance;
        InitializeComponent();
        InvoiceLabel.Text = $"شماره مالیاتی: {_invoiceNumber} | {(_direction == FinancialTransactionDirection.Payment ? "پرداخت به تأمین‌کننده" : "دریافت از مشتری")}";
        PersonText.Text = _personName;
        RemainingText.Text = _remainingBalance.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"));
        DateText.Text = FormatJalali(DateOnly.FromDateTime(DateTime.Today));
        MethodCombo.SelectedIndex = 0;
        LetterOfCreditItem.Visibility = _direction == FinancialTransactionDirection.Payment ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryParseRial(AmountText.Text, out var amount) || amount <= 0)
                throw new InvalidOperationException("مبلغ کل عملیات باید عدد صحیح و بیشتر از صفر باشد.");
            if (!TryParseRial(AllocationAmountText.Text, out var allocation) || allocation <= 0)
                throw new InvalidOperationException("مبلغ تخصیص باید عدد صحیح و بیشتر از صفر باشد.");
            if (allocation > amount)
                throw new InvalidOperationException("مبلغ تخصیص نمی‌تواند از مبلغ کل عملیات بیشتر باشد.");
            if (allocation > _remainingBalance)
                throw new InvalidOperationException("مبلغ تخصیص از مانده باز صورتحساب بیشتر است.");
            if (!TryParseJalaliDate(DateText.Text, out var date))
                throw new InvalidOperationException("تاریخ شمسی معتبر وارد کنید.");
            if (MethodCombo.SelectedItem is not ComboBoxItem item ||
                !Enum.TryParse<FinancialTransactionMethod>(item.Tag?.ToString(), out var method))
                throw new InvalidOperationException("روش عملیات را انتخاب کنید.");

            var input = new CreateFinancialTransactionInput(_personId, _direction, method, amount, date,
                DescriptionText.Text, []);
            await using var db = MoadianDatabase.CreateContext();
            var service = new FinancialTransactionService(db);
            await service.CreateAndAllocateAsync(input, _invoiceId, allocation);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "ثبت عملیات ناموفق بود", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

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
            date = DateOnly.FromDateTime(new PersianCalendar().ToDateTime(year, month, day, 0, 0, 0, 0));
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private static string FormatJalali(DateOnly date)
    {
        var calendar = new PersianCalendar();
        var value = date.ToDateTime(TimeOnly.MinValue);
        return $"{calendar.GetYear(value):0000}/{calendar.GetMonth(value):00}/{calendar.GetDayOfMonth(value):00}";
    }
}