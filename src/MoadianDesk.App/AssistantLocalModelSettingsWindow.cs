using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MoadianDesk.Services.AccountingAssistant;

namespace MoadianDesk.App;

public sealed class AssistantLocalModelSettingsWindow : Window
{
    private readonly TextBox _endpoint = new() { MinWidth = 390, Padding = new Thickness(8) };
    private readonly TextBox _model = new() { MinWidth = 390, Padding = new Thickness(8) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };

    public AssistantLocalModelSettingsWindow()
    {
        Title = "تنظیم مدل آفلاین";
        Width = 540;
        Height = 330;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = Brushes.White;

        var settings = AssistantModelSettingsStore.Read();
        _endpoint.Text = settings.LocalEndpoint;
        _model.Text = settings.LocalModel;

        var root = new StackPanel { Margin = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = "اتصال به مدل زبانی محلی", FontSize = 20, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock
        {
            Text = "نشانی باید روی همین رایانه باشد. نمونه پیش‌فرض برای LM Studio: http://127.0.0.1:1234/v1/chat/completions",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 8, 0, 16)
        });
        root.Children.Add(new TextBlock { Text = "نشانی API محلی", Margin = new Thickness(0, 0, 0, 5) });
        root.Children.Add(_endpoint);
        root.Children.Add(new TextBlock { Text = "شناسه مدل بارگذاری‌شده", Margin = new Thickness(0, 12, 0, 5) });
        root.Children.Add(_model);
        var save = new Button { Content = "ذخیره تنظیمات مدل محلی", Padding = new Thickness(14, 8, 14, 8), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        save.Click += (_, _) => Save();
        root.Children.Add(save);
        root.Children.Add(_status);
        Content = root;
    }

    private void Save()
    {
        try
        {
            if (!Uri.TryCreate(_endpoint.Text.Trim(), UriKind.Absolute, out var endpoint) ||
                !endpoint.IsLoopback || endpoint.Scheme is not ("http" or "https"))
                throw new ArgumentException("برای حفظ حریم خصوصی، فقط نشانی localhost یا IP محلی مجاز است.");
            AssistantModelSettingsStore.Save(AssistantModelSettingsStore.Read() with
            {
                LocalEndpoint = _endpoint.Text.Trim(),
                LocalModel = _model.Text.Trim()
            });
            _status.Foreground = Brushes.DarkGreen;
            _status.Text = "تنظیمات مدل محلی ذخیره شد.";
        }
        catch (Exception ex)
        {
            _status.Foreground = Brushes.DarkRed;
            _status.Text = "ذخیره تنظیمات انجام نشد: " + ex.Message;
        }
    }
}
