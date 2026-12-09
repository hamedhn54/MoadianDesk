using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class ChangeOwnPasswordWindow : Window
{
    private readonly CentralDatabase _central;
    private readonly LocalUserSession _user;
    private readonly PasswordBox _current = new() { MinWidth = 280 };
    private readonly PasswordBox _next = new() { MinWidth = 280 };
    private readonly PasswordBox _confirm = new() { MinWidth = 280 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray };

    public ChangeOwnPasswordWindow(CentralDatabase central, LocalUserSession user)
    {
        _central = central;
        _user = user;
        Title = "تغییر رمز عبور";
        Width = 480;
        Height = 410;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        var root = new StackPanel { Margin = new Thickness(28) };
        root.Children.Add(new TextBlock { Text = "تغییر رمز عبور حساب", FontSize = 21, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = "رمز جدید باید حداقل ۱۰ نویسه داشته باشد.", Margin = new Thickness(0, 7, 0, 18), Foreground = System.Windows.Media.Brushes.DimGray });
        AddField(root, "رمز عبور فعلی", _current);
        AddField(root, "رمز عبور جدید", _next);
        AddField(root, "تکرار رمز عبور جدید", _confirm);
        var save = new Button { Content = "ذخیره رمز جدید", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 18, 0, 8), HorizontalAlignment = HorizontalAlignment.Left };
        save.Click += Save_Click;
        root.Children.Add(save);
        root.Children.Add(_status);
        Content = root;
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 5) });
        panel.Children.Add(control);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!string.Equals(_next.Password, _confirm.Password, StringComparison.Ordinal))
        {
            _status.Text = "رمز جدید و تکرار آن یکسان نیستند.";
            return;
        }
        try
        {
            await _central.ChangeOwnPasswordAsync(_user, _current.Password, _next.Password);
            MessageBox.Show(this, "رمز عبور با موفقیت تغییر کرد.", "تغییر رمز عبور", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
}
