using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class CompanySelectionWindow : Window
{
    private readonly CentralDatabase _central;
    private LocalUserSession _user;
    private readonly TextBlock _userLabel = new() { Margin = new Thickness(0, 7, 0, 15), Foreground = System.Windows.Media.Brushes.DimGray };
    private readonly ListBox _companies = new() { MinHeight = 180, DisplayMemberPath = nameof(LocalCompany.Name) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray };

    public LocalUserSession? SelectedSession { get; private set; }

    public CompanySelectionWindow(CentralDatabase central, LocalUserSession user)
    {
        _central = central;
        _user = user;
        Title = "انتخاب شرکت";
        Width = 560;
        Height = 470;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        var root = new StackPanel { Margin = new Thickness(28) };
        root.Children.Add(new TextBlock { Text = "انتخاب محیط شرکت", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.DarkSlateBlue });
        _userLabel.Text = $"کاربر: {_user.Username}";
        root.Children.Add(_userLabel);
        root.Children.Add(_companies);
        var actions = new WrapPanel { Margin = new Thickness(0, 16, 0, 10) };
        var open = new Button { Content = "ورود به شرکت انتخاب‌شده", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0) };
        open.Click += Open_Click;
        actions.Children.Add(open);
        var changePassword = new Button { Content = "تغییر رمز عبور", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0) };
        changePassword.Click += ChangePassword_Click;
        actions.Children.Add(changePassword);
        var changeUsername = new Button { Content = "تغییر نام کاربری", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 8, 0) };
        changeUsername.Click += ChangeUsername_Click;
        actions.Children.Add(changeUsername);
        if (_user.IsSuperAdmin)
        {
            var manage = new Button { Content = "مدیریت شرکت‌ها و کاربران", Padding = new Thickness(14, 8, 14, 8) };
            manage.Click += Manage_Click;
            actions.Children.Add(manage);
        }
        root.Children.Add(actions);
        root.Children.Add(_status);
        Content = root;
        Loaded += async (_, _) => await LoadCompaniesAsync();
        _companies.MouseDoubleClick += (_, _) => Open_Click(this, new RoutedEventArgs());
    }

    private async Task LoadCompaniesAsync()
    {
        try
        {
            _companies.ItemsSource = await _central.GetCompaniesAsync(_user);
            if (_companies.Items.Count > 0) _companies.SelectedIndex = 0;
            _status.Text = _companies.Items.Count == 0
                ? "برای این حساب شرکتی تعریف نشده است. مدیر اصلی می‌تواند از بخش مدیریت، شرکت جدید ایجاد کند."
                : "فقط شرکت‌هایی که مجوز دسترسی آن‌ها صادر شده است نمایش داده می‌شوند.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_companies.SelectedItem is not LocalCompany company)
        {
            _status.Text = "ابتدا یک شرکت را انتخاب کنید.";
            return;
        }
        try
        {
            SelectedSession = await _central.SelectCompanyAsync(_user, company);
            DialogResult = true;
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        new ChangeOwnPasswordWindow(_central, _user) { Owner = this }.ShowDialog();
    }

    private void ChangeUsername_Click(object sender, RoutedEventArgs e)
    {
        var window = new ChangeOwnUsernameWindow(_central, _user) { Owner = this };
        if (window.ShowDialog() == true && window.UpdatedSession is not null)
        {
            _user = window.UpdatedSession;
            _userLabel.Text = $"کاربر: {_user.Username}";
            _status.Text = "نام کاربری حساب با موفقیت به‌روزرسانی شد.";
        }
    }

    private async void Manage_Click(object sender, RoutedEventArgs e)
    {
        var window = new CompanyManagementWindow(_central, _user) { Owner = this };
        window.ShowDialog();
        await LoadCompaniesAsync();
    }
}
