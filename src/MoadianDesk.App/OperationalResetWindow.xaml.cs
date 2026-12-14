using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class OperationalResetWindow : WorkspacePage
{
    private const string RequiredConfirmation = "ریست کامل";
    private bool _isRunning;

    public OperationalResetWindow()
    {
        if (AccessControlContext.IsEnforced && AccessControlContext.Current?.IsSuperAdmin != true)
            throw new UnauthorizedAccessException("بازنشانی اطلاعات فقط برای مدیر اصلی مجاز است.");
        InitializeComponent();
        ConfirmationText.TextChanged += (_, _) =>
            ResetButton.IsEnabled = !_isRunning &&
                string.Equals(ConfirmationText.Text.Trim(), RequiredConfirmation, StringComparison.Ordinal);
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (AccessControlContext.IsEnforced && AccessControlContext.Current?.IsSuperAdmin != true)
            throw new UnauthorizedAccessException("بازنشانی اطلاعات فقط برای مدیر اصلی مجاز است.");
        if (_isRunning || !string.Equals(ConfirmationText.Text.Trim(), RequiredConfirmation, StringComparison.Ordinal))
            return;

        var answer = MessageBox.Show(Window.GetWindow(this),
            "تمام اطلاعات عملیاتی شامل اشخاص، صورتحساب‌ها، پرداخت‌ها، دریافت‌ها، تخصیص‌ها و سوابق چک حذف می‌شوند.\n\nابتدا نسخه پشتیبان ساخته می‌شود. آیا مطمئن هستید؟",
            "تأیید نهایی ریست", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        _isRunning = true;
        ResetButton.IsEnabled = false;
        ConfirmationText.IsEnabled = false;
        StatusText.Text = "در حال تهیه نسخه پشتیبان و پاک‌سازی اطلاعات...";
        try
        {
            var backupPath = await Task.Run(CreateBackupAndReset);
            StatusText.Text = $"ریست با موفقیت انجام شد.\nنسخه پشتیبان: {backupPath}";
            MessageBox.Show(Window.GetWindow(this),
                $"اطلاعات عملیاتی پاک‌سازی شد.\n\nنسخه پشتیبان در مسیر زیر ذخیره شده است:\n{backupPath}",
                "ریست موفق", MessageBoxButton.OK, MessageBoxImage.Information);
            RequestClose();
        }
        catch (Exception exception)
        {
            StatusText.Text = "عملیات ریست انجام نشد. نسخه پشتیبان را بررسی کنید.";
            MessageBox.Show(Window.GetWindow(this), $"ریست انجام نشد و خطا رخ داد:\n{exception.Message}",
                "خطا در ریست", MessageBoxButton.OK, MessageBoxImage.Error);
            _isRunning = false;
            ConfirmationText.IsEnabled = true;
            ResetButton.IsEnabled = string.Equals(ConfirmationText.Text.Trim(), RequiredConfirmation, StringComparison.Ordinal);
        }
    }

    private static string CreateBackupAndReset()
    {
        var databasePath = MoadianDatabase.GetDefaultDatabasePath();
        if (!File.Exists(databasePath))
            throw new FileNotFoundException("فایل پایگاه داده برنامه پیدا نشد؛ هیچ اطلاعاتی حذف نشد.", databasePath);

        var backupDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MoadianDesk", "Backups");
        Directory.CreateDirectory(backupDirectory);
        var backupPath = Path.Combine(backupDirectory,
            $"moadian-desk-before-reset-{DateTime.Now:yyyyMMdd-HHmmss}.db");

        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            Mode = SqliteOpenMode.ReadWrite
        }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }

        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                ForeignKeys = true,
                Mode = SqliteOpenMode.ReadWrite
            }.ToString());
            connection.Open();
            using var transaction = connection.BeginTransaction();
            var deleteStatements = new[]
            {
                "DELETE FROM \"FinancialTransactionEvents\";",
                "DELETE FROM \"PaymentAllocationStatusHistory\";",
                "DELETE FROM \"PaymentAllocations\";",
                "DELETE FROM \"CheckInstruments\";",
                "DELETE FROM \"FinancialTransactions\";",
                "DELETE FROM \"InvoiceReferences\";",
                "DELETE FROM \"InvoiceChangeHistory\";",
                "DELETE FROM \"Invoices\";",
                "DELETE FROM \"ImportBatches\";",
                "DELETE FROM \"Persons\";"
            };
            foreach (var sql in deleteStatements)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            return backupPath;
        }
        catch
        {
            // The pre-reset backup remains available even if the transaction fails.
            throw;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();
}