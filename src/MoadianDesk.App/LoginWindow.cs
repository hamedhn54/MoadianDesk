using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public sealed class LoginWindow : Window
{
    private readonly CentralDatabase _central;
    private readonly TextBox _username = new() { MinWidth = 260 };
    private readonly PasswordBox _password = new() { MinWidth = 260 };
    private readonly CheckBox _rememberMe = new() { Content = "مرا به خاطر بسپار", Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
    private readonly Button _login = new() { Content = "ورود", MinWidth = 120, Padding = new Thickness(12, 8, 12, 8) };

    public LocalUserSession? Session { get; private set; }

    public LoginWindow(CentralDatabase central)
    {
        _central = central;
        Title = "ورود به MoadianDesk";
        Width = 430;
        Height = 420;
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
        root.Children.Add(_rememberMe);

        try
        {
            var saved = WindowsCredentialStore.Read();
            if (saved is not null)
            {
                _username.Text = saved.Username;
                _password.Password = saved.Password;
                _rememberMe.IsChecked = true;
            }
        }
        catch
        {
            // A missing or unreadable Windows credential must not block manual sign-in.
        }

        _login.HorizontalAlignment = HorizontalAlignment.Left;
        _login.Margin = new Thickness(0, 18, 0, 10);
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
            {
                _status.Text = "اطلاعات ورود معتبر نیست یا حساب موقتاً مسدود شده است.";
                return;
            }

            try
            {
                if (_rememberMe.IsChecked == true)
                    WindowsCredentialStore.Write(_username.Text.Trim(), _password.Password);
                else
                    WindowsCredentialStore.Delete();
            }
            catch
            {
                _status.Text = "ورود موفق بود، اما ذخیره اطلاعات برای دفعات بعد انجام نشد.";
            }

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

internal static class WindowsCredentialStore
{
    private const string Target = "MoadianDesk.LocalLogin";
    private const uint Generic = 1;
    private const uint LocalMachine = 2;

    internal sealed record SavedCredentials(string Username, string Password);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref NativeCredential userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);

    internal static SavedCredentials? Read()
    {
        if (!CredRead(Target, Generic, 0, out var pointer))
            return null;

        try
        {
            var native = Marshal.PtrToStructure<NativeCredential>(pointer);
            if (native.CredentialBlob == IntPtr.Zero || native.CredentialBlobSize == 0)
                return null;

            var bytes = new byte[native.CredentialBlobSize];
            Marshal.Copy(native.CredentialBlob, bytes, 0, bytes.Length);
            var json = Encoding.Unicode.GetString(bytes);
            return JsonSerializer.Deserialize<SavedCredentials>(json);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    internal static void Write(string username, string password)
    {
        var bytes = Encoding.Unicode.GetBytes(JsonSerializer.Serialize(new SavedCredentials(username, password)));
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeCredential
            {
                Type = Generic,
                TargetName = Target,
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = LocalMachine,
                UserName = username
            };
            if (!CredWrite(ref credential, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
        }
    }

    internal static void Delete()
    {
        if (!CredDelete(Target, Generic, 0))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != 1168) // ERROR_NOT_FOUND
                throw new System.ComponentModel.Win32Exception(error);
        }
    }
}
