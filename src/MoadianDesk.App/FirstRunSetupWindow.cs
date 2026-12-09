using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class FirstRunSetupWindow : Window
{
    private readonly CentralDatabase _central;
    private readonly TextBox _username = new() { MinWidth = 260, Text = "admin" };
    private readonly TextBox _displayName = new() { MinWidth = 260, Text = "مدیر اصلی" };
    private readonly TextBox _companyName = new() { MinWidth = 260 };
    private readonly PasswordBox _password = new() { MinWidth = 260 };
    private readonly PasswordBox _confirm = new() { MinWidth = 260 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.Firebrick };
    private readonly Button _create = new() { Content = "ایجاد مدیر اصلی و شروع برنامه", Padding = new Thickness(14, 9, 14, 9), MinWidth = 230 };

    public FirstRunSetupWindow(CentralDatabase central)
    {
        _central = central;
        Title = "راه‌اندازی اولیه MoadianDesk";
        Width = 560;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        var root = new StackPanel { Margin = new Thickness(34), VerticalAlignment = VerticalAlignment.Center };
        root.Children.Add(new TextBlock { Text = "راه‌اندازی محیط چندشرکتی", FontSize = 23, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.DarkSlateBlue });
        root.Children.Add(new TextBlock { Text = "برای اولین اجرا، حساب مدیر اصلی و نخستین شرکت را تعریف کنید. رمز عبور فقط به‌صورت هش امن ذخیره می‌شود.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 22), Foreground = System.Windows.Media.Brushes.DimGray });
        AddField(root, "نام کاربری مدیر اصلی", _username);
        AddField(root, "نام نمایشی", _displayName);
        AddField(root, "نام نخستین شرکت", _companyName);
        AddField(root, "رمز عبور (حداقل ۱۰ نویسه)", _password);
        AddField(root, "تکرار رمز عبور", _confirm);
        root.Children.Add(new TextBlock
        {
            Text = "اگر اطلاعات نسخه تک‌شرکتی قبلی روی این کامپیوتر موجود باشد، یک نسخه پشتیبان تهیه و اطلاعات آن بدون حذف فایل مبدأ به پایگاه شرکت نخست منتقل می‌شود.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 16), Foreground = System.Windows.Media.Brushes.SlateGray
        });
        _create.HorizontalAlignment = HorizontalAlignment.Left;
        _create.Click += Create_Click;
        root.Children.Add(_create);
        root.Children.Add(_status);
        Content = root;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 5), FontWeight = FontWeights.SemiBold });
        panel.Children.Add(control);
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        _create.IsEnabled = false;
        try
        {
            if (_password.Password != _confirm.Password)
                throw new InvalidOperationException("تکرار رمز عبور با رمز اصلی یکسان نیست.");
            await _central.BootstrapAsync(_username.Text, _displayName.Text, _password.Password, _companyName.Text);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
        finally
        {
            _create.IsEnabled = true;
        }
    }
}
