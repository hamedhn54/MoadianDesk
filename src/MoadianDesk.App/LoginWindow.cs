using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class LoginWindow : Window
{
    private readonly CentralDatabase _central;
    private readonly TextBox _username = new() { MinWidth = 260 };
    private readonly PasswordBox _password = new() { MinWidth = 260 };
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly Button _login = new() { Content = "ورود", MinWidth = 120, Padding = new Thickness(12, 8, 12, 8) };

    public LocalUserSession? Session { get; private set; }

    public LoginWindow(CentralDatabase central)
    {
        _central = central;
        Title = "ورود به MoadianDesk";
        Width = 430;
        Height = 390;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        var root = new StackPanel { Margin = new Thickness(34), VerticalAlignment = VerticalAlignment.Center };
        root.Children.Add(new TextBlock { Text = "ورود به محیط کاری", FontSize = 23, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.DarkSlateBlue });
        root.Children.Add(new TextBlock { Text = "نام کاربری و رمز عبور محلی خود را وارد کنید.", Margin = new Thickness(0, 8, 0, 20), Foreground = System.Windows.Media.Brushes.DimGray });
        root.Children.Add(new TextBlock { Text = "نام کاربری", Margin = new Thickness(0, 5, 0, 5), FontWeight = FontWeights.SemiBold });
        root.Children.Add(_username);
        root.Children.Add(new TextBlock { Text = "رمز عبور", Margin = new Thickness(0, 14, 0, 5), FontWeight = FontWeights.SemiBold });
        root.Children.Add(_password);
        _login.HorizontalAlignment = HorizontalAlignment.Left;
        _login.Margin = new Thickness(0, 20, 0, 10);
        _login.Click += Login_Click;
        root.Children.Add(_login);
        root.Children.Add(_status);
        Content = root;
        Loaded += (_, _) => _username.Focus();
        _password.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Login_Click(this, new RoutedEventArgs()); };
    }

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        _login.IsEnabled = false;
        try
        {
            Session = await _central.AuthenticateAsync(_username.Text, _password.Password);
            if (Session is null)
                _status.Text = "اطلاعات ورود معتبر نیست یا حساب موقتاً مسدود شده است.";
            else
                DialogResult = true;
        }
        catch
        {
            _status.Text = "ورود انجام نشد. اطلاعات واردشده را بررسی کنید.";
        }
        finally
        {
            _login.IsEnabled = true;
        }
    }
}
