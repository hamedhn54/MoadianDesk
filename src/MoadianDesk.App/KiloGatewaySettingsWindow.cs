using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoadianDesk.Services.AccountingAssistant;

namespace MoadianDesk.App;

public sealed class KiloGatewaySettingsWindow : Window
{
    private readonly PasswordBox _apiKey = new() { MinWidth = 340, Padding = new Thickness(9), PasswordChar = '●' };
    private readonly TextBlock _storedStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
    private readonly TextBlock _result = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _save = new() { Content = "ذخیره امن کلید", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 14, 0, 0) };
    private readonly Button _test = new() { Content = "آزمایش اتصال", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 14, 0, 0) };
    private readonly Button _remove = new() { Content = "حذف کلید ذخیره‌شده", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(8, 14, 0, 0) };
    private readonly KiloGatewayChatClient _client = new();

    public KiloGatewaySettingsWindow()
    {
        Title = "اتصال دستیار هوشمند";
        Width = 560;
        Height = 390;
        MinWidth = 500;
        MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(26) };
        root.Children.Add(new TextBlock { Text = "اتصال به هوش مصنوعی", FontSize = 21, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock
        {
            Text = "سرویس: Kilo Gateway  |  مدل: Nemotron 3.5 Super VL (رایگان)",
            Margin = new Thickness(0, 8, 0, 18),
            Foreground = Brushes.SlateGray
        });
        root.Children.Add(new TextBlock { Text = "Personal Access Token", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 7) });
        root.Children.Add(_apiKey);
        root.Children.Add(new TextBlock
        {
            Text = "کلید را فقط در همین پنجره وارد کن. کلید با رمزگذاری Windows (DPAPI) برای حساب کاربری فعلی ذخیره می‌شود و به مخزن یا فایل تنظیمات عادی برنامه نوشته نمی‌شود.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 12),
            Foreground = Brushes.DimGray
        });
        root.Children.Add(_storedStatus);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_save);
        buttons.Children.Add(_test);
        buttons.Children.Add(_remove);
        root.Children.Add(buttons);
        root.Children.Add(_result);
        Content = root;

        _save.Click += (_, _) => SaveKey();
        _test.Click += async (_, _) => await TestConnectionAsync();
        _remove.Click += (_, _) => RemoveKey();
        RefreshStatus();
    }

    private void SaveKey()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_apiKey.Password))
            {
                _result.Text = "ابتدا کلید API را وارد کن.";
                return;
            }
            KiloApiKeyStore.Save(_apiKey.Password);
            _apiKey.Clear();
            _result.Foreground = Brushes.DarkGreen;
            _result.Text = "کلید با موفقیت و به‌صورت رمزگذاری‌شده ذخیره شد.";
            RefreshStatus();
        }
        catch (Exception ex)
        {
            _result.Foreground = Brushes.DarkRed;
            _result.Text = "ذخیره کلید انجام نشد: " + ex.Message;
        }
    }

    private async Task TestConnectionAsync()
    {
        var key = _apiKey.Password;
        if (string.IsNullOrWhiteSpace(key))
            key = KiloApiKeyStore.Read();
        if (string.IsNullOrWhiteSpace(key))
        {
            _result.Foreground = Brushes.DarkRed;
            _result.Text = "ابتدا Personal Access Token را وارد و ذخیره کن.";
            return;
        }

        SetBusy(true);
        try
        {
            var answer = await _client.TestConnectionAsync(key);
            _result.Foreground = Brushes.DarkGreen;
            _result.Text = "اتصال موفق است. پاسخ مدل: " + answer;
        }
        catch (Exception ex)
        {
            _result.Foreground = Brushes.DarkRed;
            _result.Text = "اتصال برقرار نشد: " + ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RemoveKey()
    {
        if (MessageBox.Show(this, "کلید ذخیره‌شده از این رایانه حذف شود؟", "حذف کلید",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        KiloApiKeyStore.Delete();
        _apiKey.Clear();
        _result.Text = "کلید ذخیره‌شده حذف شد.";
        RefreshStatus();
    }

    private void RefreshStatus() =>
        _storedStatus.Text = KiloApiKeyStore.HasKey
            ? "وضعیت: یک کلید رمزگذاری‌شده روی این رایانه ذخیره شده است."
            : "وضعیت: هنوز کلیدی ذخیره نشده است.";

    private void SetBusy(bool busy)
    {
        _save.IsEnabled = !busy;
        _test.IsEnabled = !busy;
        _remove.IsEnabled = !busy;
    }
}
