using System.Windows;
using System.Threading;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class App : Application
{
    private void TextBlock_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.TextBlock textBlock)
            SelectableTextBlockBehavior.Enable(textBlock);
    }

    private Mutex? _instanceMutex;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DataGridScrollBehavior.Register();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _instanceMutex = new Mutex(initiallyOwned: true, name: "Local\\MoadianDesk.SingleInstance", createdNew: out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("یک نمونه از MoadianDesk در حال اجراست. برای جلوگیری از تداخل پایگاه داده‌ها، همان پنجره را ادامه دهید.",
                "MoadianDesk در حال اجراست", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        try
        {
            var central = new CentralDatabase();
            await central.InitializeAsync();

            if (!await central.HasAnyUserAsync())
            {
                var setup = new FirstRunSetupWindow(central);
                if (setup.ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }
            }

            LocalUserSession? authenticatedUser = null;
            while (true)
            {
                if (authenticatedUser is null)
                {
                    var login = new LoginWindow(central);
                    if (login.ShowDialog() != true || login.Session is null)
                        break;
                    authenticatedUser = login.Session;
                }

                var companyPicker = new CompanySelectionWindow(central, authenticatedUser);
                if (companyPicker.ShowDialog() != true || companyPicker.SelectedSession?.Company is null)
                    break;

                var activeSession = companyPicker.SelectedSession!;
                MoadianDatabase.SetActiveDatabasePath(activeSession.Company.DatabasePath);
                AccessControlContext.SetSession(activeSession);

                await using (var db = MoadianDatabase.CreateContext())
                    await MoadianDatabase.InitializeAsync(db);

                var main = new MainWindow(activeSession);
                MainWindow = main;
                main.ShowDialog();

                if (!main.RequestCompanySwitch)
                    break;

                AccessControlContext.Clear();
                MoadianDatabase.ClearActiveDatabasePath();
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }
        }
        catch (Exception exception)
        {
            MessageBox.Show(
                $"راه‌اندازی برنامه انجام نشد. اطلاعات موجود حفظ شده‌اند.\n\nجزئیات خطا:\n{exception.Message}",
                "خطا در راه‌اندازی MoadianDesk", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _instanceMutex?.ReleaseMutex(); } catch (ApplicationException) { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
