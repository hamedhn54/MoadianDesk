using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class CompanyManagementWindow : Window
{
    private readonly CentralDatabase _central;
    private readonly LocalUserSession _actor;
    private readonly TextBox _companyName = new() { MinWidth = 250 };
    private readonly ListBox _companyDirectory = new() { MinHeight = 150, DisplayMemberPath = nameof(CompanyListItem.Label) };
    private readonly TextBox _renameCompanyName = new() { MinWidth = 250 };
    private readonly Button _renameCompany = new() { Content = "تغییر نام شرکت انتخاب‌شده", Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _toggleCompany = new() { Content = "مسدود / فعال‌سازی شرکت", Padding = new Thickness(12, 7, 12, 7) };
    private readonly StackPanel _companyChecks = new();
    private readonly StackPanel _permissionChecks = new();
    private readonly ListBox _users = new() { MinHeight = 170, DisplayMemberPath = nameof(UserListItem.Label) };
    private readonly TextBox _newUsername = new() { MinWidth = 220 };
    private readonly TextBox _newDisplayName = new() { MinWidth = 220 };
    private readonly PasswordBox _newPassword = new() { MinWidth = 220 };
    private readonly PasswordBox _resetPassword = new() { MinWidth = 220 };
    private readonly ComboBox _accessLevel = new() { MinWidth = 220 };
    private readonly TextBlock _companyStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray };
    private readonly TextBlock _userStatus = new() { TextWrapping = TextWrapping.Wrap, Foreground = System.Windows.Media.Brushes.DimGray };
    private readonly Button _createCompany = new() { Content = "ایجاد شرکت", Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _createUser = new() { Content = "ایجاد کاربر", Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _saveAccess = new() { Content = "ذخیره دسترسی‌های کاربر انتخاب‌شده", Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _toggleUser = new() { Content = "مسدود / فعال‌سازی کاربر", Padding = new Thickness(12, 7, 12, 7) };
    private readonly Button _changePassword = new() { Content = "تغییر رمز کاربر انتخاب‌شده", Padding = new Thickness(12, 7, 12, 7) };
    private List<LocalCompany> _companyItems = [];
    private LocalUserSummary? _selectedUser;
    private LocalCompany? _selectedCompany;

    private sealed record UserListItem(LocalUserSummary User, string Label);
    private sealed record CompanyListItem(LocalCompany Company, string Label);

    public CompanyManagementWindow(CentralDatabase central, LocalUserSession actor)
    {
        _central = central;
        _actor = actor;
        Title = "مدیریت شرکت‌ها و کاربران";
        Width = 900;
        Height = 760;
        MinWidth = 760;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = FlowDirection.RightToLeft;
        Background = System.Windows.Media.Brushes.White;

        var tabs = new TabControl { Margin = new Thickness(18) };
        tabs.Items.Add(BuildCompaniesTab());
        tabs.Items.Add(BuildUsersTab());
        Content = tabs;

        _createCompany.Click += CreateCompany_Click;
        _renameCompany.Click += RenameCompany_Click;
        _toggleCompany.Click += ToggleCompany_Click;
        _companyDirectory.SelectionChanged += CompanyDirectory_SelectionChanged;
        _createUser.Click += CreateUser_Click;
        _saveAccess.Click += SaveAccess_Click;
        _toggleUser.Click += ToggleUser_Click;
        _changePassword.Click += ChangePassword_Click;
        _users.SelectionChanged += Users_SelectionChanged;
        Loaded += async (_, _) => await RefreshAsync();
    }

    private TabItem BuildCompaniesTab()
    {
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "ثبت شرکت جدید", FontSize = 19, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = "برای هر شرکت یک پایگاه داده مستقل با شناسه پایدار ساخته می‌شود.", Margin = new Thickness(0, 7, 0, 16), Foreground = System.Windows.Media.Brushes.DimGray });
        root.Children.Add(new TextBlock { Text = "نام شرکت", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 5) });
        root.Children.Add(_companyName);
        _createCompany.HorizontalAlignment = HorizontalAlignment.Left;
        _createCompany.Margin = new Thickness(0, 12, 0, 20);
        root.Children.Add(_createCompany);
        root.Children.Add(new TextBlock { Text = "شرکت‌های ثبت‌شده", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 8) });
        root.Children.Add(_companyDirectory);
        root.Children.Add(new TextBlock { Text = "نام جدید شرکت", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) });
        root.Children.Add(_renameCompanyName);
        var companyActions = new WrapPanel { Margin = new Thickness(0, 10, 0, 12) };
        companyActions.Children.Add(_renameCompany);
        companyActions.Children.Add(_toggleCompany);
        root.Children.Add(companyActions);
        root.Children.Add(_companyStatus);
        return new TabItem { Header = "شرکت‌ها", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root } };
    }

    private TabItem BuildUsersTab()
    {
        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock { Text = "ایجاد و مدیریت کاربران اختصاصی", FontSize = 19, FontWeight = FontWeights.Bold });
        root.Children.Add(new TextBlock { Text = "سطح دسترسی هنگام ساخت کاربر انتخاب می‌شود؛ کاربر عملیاتی به امکانات شرکت‌های مجاز دسترسی کامل دارد و کاربر محدود فقط مجوزهای انتخاب‌شده را خواهد داشت.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 16), Foreground = System.Windows.Media.Brushes.DimGray });
        AddField(root, "نام کاربری", _newUsername);
        AddField(root, "نام نمایشی", _newDisplayName);
        AddField(root, "رمز عبور اولیه (حداقل ۱۰ نویسه)", _newPassword);
        _accessLevel.Items.Add(new ComboBoxItem { Content = "کاربر عملیاتی", Tag = "Operational" });
        _accessLevel.Items.Add(new ComboBoxItem { Content = "کاربر محدود", Tag = "Limited" });
        _accessLevel.SelectedIndex = 0;
        AddField(root, "سطح دسترسی", _accessLevel);
        root.Children.Add(new TextBlock { Text = "شرکت‌های مجاز", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 6) });
        root.Children.Add(_companyChecks);
        root.Children.Add(new TextBlock { Text = "مجوزهای کاربر محدود", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 6) });
        root.Children.Add(_permissionChecks);
        _createUser.HorizontalAlignment = HorizontalAlignment.Left;
        _createUser.Margin = new Thickness(0, 12, 0, 18);
        root.Children.Add(_createUser);
        root.Children.Add(new TextBlock { Text = "کاربران موجود", FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 8) });
        root.Children.Add(_users);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 6) };
        actions.Children.Add(_saveAccess);
        actions.Children.Add(_toggleUser);
        actions.Children.Add(_changePassword);
        root.Children.Add(actions);
        root.Children.Add(_resetPassword);
        root.Children.Add(_userStatus);
        return new TabItem { Header = "کاربران و مجوزها", Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root } };
    }

    private static void AddField(Panel panel, string label, Control control)
    {
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 7, 0, 4) });
        panel.Children.Add(control);
    }

    private async Task RefreshAsync()
    {
        try
        {
            _companyItems = (await _central.GetCompaniesAsync(_actor)).ToList();
            var directory = await _central.GetCompanyDirectoryAsync(_actor);
            _companyDirectory.ItemsSource = directory.Select(x => new CompanyListItem(x,
                $"{x.Name}  |  {(x.IsActive ? "فعال" : "مسدود")}")).ToList();
            _companyChecks.Children.Clear();
            _permissionChecks.Children.Clear();
            foreach (var company in _companyItems)
                _companyChecks.Children.Add(new CheckBox { Content = company.Name, Tag = company.Id, IsChecked = false, Margin = new Thickness(0, 3, 0, 3) });
            foreach (var permission in CompanyPermission.Catalog)
                _permissionChecks.Children.Add(new CheckBox { Content = permission.Value, Tag = permission.Key, IsChecked = true, Margin = new Thickness(0, 3, 0, 3) });

            var users = await _central.GetUsersAsync(_actor);
            _users.ItemsSource = users.Select(x => new UserListItem(x,
                $"{x.DisplayName}  |  {x.Username}  |  {(x.IsSuperAdmin ? "مدیر اصلی" : x.IsActive ? "فعال" : "مسدود")}")).ToList();
            _companyStatus.Text = $"تعداد شرکت‌ها: {_companyItems.Count} | تعداد حساب‌ها: {users.Count}";
        }
        catch (Exception ex) { _companyStatus.Text = ex.Message; }
    }

    private void CompanyDirectory_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_companyDirectory.SelectedItem is not CompanyListItem item) return;
        _selectedCompany = item.Company;
        _renameCompanyName.Text = item.Company.Name;
        _toggleCompany.Content = item.Company.IsActive ? "مسدود کردن شرکت" : "فعال‌سازی شرکت";
    }

    private async void RenameCompany_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedCompany is null) { _companyStatus.Text = "ابتدا یک شرکت را انتخاب کنید."; return; }
        try
        {
            await _central.RenameCompanyAsync(_actor, _selectedCompany.Id, _renameCompanyName.Text);
            _companyStatus.Text = "نام شرکت به‌روزرسانی شد؛ مسیر پایگاه داده و شناسه شرکت تغییر نکرد.";
            await RefreshAsync();
        }
        catch (Exception ex) { _companyStatus.Text = ex.Message; }
    }

    private async void ToggleCompany_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedCompany is null) { _companyStatus.Text = "ابتدا یک شرکت را انتخاب کنید."; return; }
        try
        {
            await _central.SetCompanyActiveAsync(_actor, _selectedCompany.Id, !_selectedCompany.IsActive);
            _companyStatus.Text = _selectedCompany.IsActive ? "دسترسی به شرکت مسدود شد؛ اطلاعات آن حفظ شده است." : "شرکت دوباره فعال شد.";
            await RefreshAsync();
        }
        catch (Exception ex) { _companyStatus.Text = ex.Message; }
    }

    private async void CreateCompany_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _createCompany.IsEnabled = false;
            var company = await _central.CreateCompanyAsync(_actor, _companyName.Text);
            _companyName.Clear();
            _companyStatus.Text = $"شرکت «{company.Name}» ایجاد شد و پایگاه داده مستقل آن آماده است.";
            await RefreshAsync();
        }
        catch (Exception ex) { _companyStatus.Text = ex.Message; }
        finally { _createCompany.IsEnabled = true; }
    }

    private async void CreateUser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _createUser.IsEnabled = false;
            var companies = SelectedCompanyIds();
            var operational = SelectedAccessLevel() == "Operational";
            await _central.CreateUserAsync(_actor, _newUsername.Text, _newDisplayName.Text, _newPassword.Password,
                operational, companies, SelectedPermissions());
            _newUsername.Clear();
            _newDisplayName.Clear();
            _newPassword.Clear();
            _userStatus.Text = "کاربر و عضویت‌های انتخاب‌شده با موفقیت ایجاد شدند.";
            await RefreshAsync();
        }
        catch (Exception ex) { _userStatus.Text = ex.Message; }
        finally { _createUser.IsEnabled = true; }
    }

    private async void SaveAccess_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedUser is null || _selectedUser.IsSuperAdmin)
        {
            _userStatus.Text = "ابتدا یک کاربر اختصاصی را انتخاب کنید.";
            return;
        }
        try
        {
            await _central.UpdateUserMembershipsAsync(_actor, _selectedUser.Id, SelectedCompanyIds(),
                SelectedAccessLevel() == "Operational", SelectedPermissions());
            _userStatus.Text = "عضویت‌ها و مجوزهای کاربر به‌روزرسانی شد.";
            await RefreshAsync();
        }
        catch (Exception ex) { _userStatus.Text = ex.Message; }
    }

    private async void ToggleUser_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedUser is null || _selectedUser.IsSuperAdmin) return;
        try
        {
            await _central.SetUserActiveAsync(_actor, _selectedUser.Id, !_selectedUser.IsActive);
            _userStatus.Text = _selectedUser.IsActive ? "حساب کاربر مسدود شد." : "حساب کاربر فعال شد.";
            await RefreshAsync();
        }
        catch (Exception ex) { _userStatus.Text = ex.Message; }
    }

    private async void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedUser is null || _selectedUser.IsSuperAdmin)
        {
            _userStatus.Text = "ابتدا یک کاربر اختصاصی را انتخاب کنید.";
            return;
        }
        try
        {
            await _central.ChangePasswordAsync(_actor, _selectedUser.Id, _resetPassword.Password);
            _resetPassword.Clear();
            _userStatus.Text = "رمز عبور کاربر تغییر کرد.";
        }
        catch (Exception ex) { _userStatus.Text = ex.Message; }
    }

    private async void Users_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_users.SelectedItem is not UserListItem item) return;
        _selectedUser = item.User;
        if (_selectedUser.IsSuperAdmin) return;
        try
        {
            var profile = await _central.GetUserAccessProfileAsync(_actor, _selectedUser.Id);
            var companies = profile.CompanyIds.ToHashSet();
            foreach (var check in _companyChecks.Children.OfType<CheckBox>())
                check.IsChecked = check.Tag is Guid id && companies.Contains(id);
            _accessLevel.SelectedIndex = profile.IsOperational ? 0 : 1;
            var permissions = profile.Permissions.ToHashSet(StringComparer.Ordinal);
            foreach (var check in _permissionChecks.Children.OfType<CheckBox>())
                check.IsChecked = check.Tag is string code && permissions.Contains(code);
        }
        catch (Exception ex) { _userStatus.Text = ex.Message; }
    }

    private Guid[] SelectedCompanyIds() => _companyChecks.Children.OfType<CheckBox>()
        .Where(x => x.IsChecked == true && x.Tag is Guid).Select(x => (Guid)x.Tag).ToArray();

    private string[] SelectedPermissions() => _permissionChecks.Children.OfType<CheckBox>()
        .Where(x => x.IsChecked == true && x.Tag is string).Select(x => (string)x.Tag).ToArray();

    private string SelectedAccessLevel() =>
        (_accessLevel.SelectedItem as ComboBoxItem)?.Tag as string ?? "Operational";
}
