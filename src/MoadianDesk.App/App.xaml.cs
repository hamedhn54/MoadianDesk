using System.Windows;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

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
                ShutdownMode = ShutdownMode.OnMainWindowClose;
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
}
