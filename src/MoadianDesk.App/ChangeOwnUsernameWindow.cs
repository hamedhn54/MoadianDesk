using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class ChangeOwnUsernameWindow : Window
{
    private readonly CentralDatabase _central;
    private readonly LocalUserSession _user;
    private readonly TextBox _username = new() { MinWidth = 280, Height = 34, Padding = new Thickness(8, 5, 8, 5) };
    private readonly PasswordBox _password = new() { MinWidth = 280, Height = 34, Padding = new Thickness(8, 5, 8, 5) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray };
    public LocalUserSession? UpdatedSession { get; private set; }

    public ChangeOwnUsernameWindow(CentralDatabase central, LocalUserSession user)
    {
        _central = central; _user = user;
        Title = "تغییر نام کاربری"; Width = 470; Height = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft; Background = System.Windows.Media.Brushes.White;
        var root = new StackPanel { Margin = new Thickness(28) };
        root.Children.Add(new TextBlock { Text = "تنظیم نام کاربری حساب", FontSize = 21, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = "نام کاربری جدید باید ۳ تا ۳۲ نویسه باشد و فقط از حروف، اعداد، نقطه، خط تیره یا زیرخط تشکیل شود. برای تأیید تغییر، رمز عبور فعلی لازم است.", Margin = new Thickness(0, 7, 0, 16), Foreground = System.Windows.Media.Brushes.DimGray, TextWrapping = TextWrapping.Wrap });
        _username.Text = user.Username;
        AddField(root, "نام کاربری جدید", _username);
        AddField(root, "رمز عبور فعلی برای تأیید", _password);
        var save = new Button { Content = "ذخیره نام کاربری", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 18, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += Save_Click; root.Children.Add(save); root.Children.Add(_status); Content = root;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 5) });
        panel.Children.Add(control);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            UpdatedSession = await _central.RenameOwnUsernameAsync(_user, _password.Password, _username.Text);
            DialogResult = true;
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
}
