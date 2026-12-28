using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class AccountSettingsWindow : Window
{
    private readonly CentralDatabase _central = new();
    private LocalUserSession _user;
    private readonly TextBlock _username = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.DarkSlateBlue };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 12, 0, 0) };

    public LocalUserSession UpdatedSession => _user;

    public AccountSettingsWindow(LocalUserSession user)
    {
        _user = user;
        Title = "تنظیمات حساب کاربری";
        Width = 470;
        Height = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        var root = new StackPanel { Margin = new Thickness(28) };
        root.Children.Add(new TextBlock { Text = "حساب کاربری", FontSize = 22, FontWeight = FontWeights.Bold });
        _username.Text = $"نام کاربری فعلی: {_user.Username}";
        _username.Margin = new Thickness(0, 10, 0, 18);
        root.Children.Add(_username);

        var rename = new Button { Content = "تغییر نام کاربری", Padding = new Thickness(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 9) };
        rename.Click += Rename_Click;
        root.Children.Add(rename);
        var password = new Button { Content = "تغییر رمز عبور", Padding = new Thickness(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Left };
        password.Click += (_, _) => new ChangeOwnPasswordWindow(_central, _user) { Owner = this }.ShowDialog();
        root.Children.Add(password);

        var assistant = new Button { Content = "تنظیمات اتصال دستیار هوشمند", Padding = new Thickness(14, 9, 14, 9), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 9, 0, 0) };
        assistant.Click += (_, _) => new KiloGatewaySettingsWindow { Owner = this }.ShowDialog();
        root.Children.Add(assistant);
        root.Children.Add(_status);
        Content = root;
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ChangeOwnUsernameWindow(_central, _user) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.UpdatedSession is null) return;
        _user = dialog.UpdatedSession;
        _username.Text = $"نام کاربری فعلی: {_user.Username}";
        _status.Text = "نام کاربری با موفقیت به‌روزرسانی شد.";
    }
}
