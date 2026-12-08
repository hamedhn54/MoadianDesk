using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class BackupRestoreWindow : WorkspacePage
{
    private const int CurrentSchemaVersion = 6;
    private static readonly string[] RequiredTables =
    [
        "SchemaVersions",
        "Persons",
        "PersonIdentifiers",
        "PersonRoles",
        "Invoices",
        "InvoiceReferences",
        "InvoiceChangeHistory",
        "ImportBatches",
        "FiscalYears",
        "FinancialTransactions",
        "PaymentAllocations",
        "PaymentAllocationStatusHistory",
        "CheckInstruments",
        "FinancialTransactionEvents"
    ];

    private bool _isRunning;

    public BackupRestoreWindow()
    {
        InitializeComponent();
        DatabasePathText.Text = MoadianDatabase.GetDefaultDatabasePath();
    }

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        var dialog = new SaveFileDialog
        {
            Title = "ذخیره نسخه پشتیبان",
            Filter = "پایگاه داده SQLite (*.db)|*.db",
            DefaultExt = ".db",
            AddExtension = true,
            FileName = $"moadian-desk-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        var databasePath = MoadianDatabase.GetDefaultDatabasePath();
        if (PathsEqual(databasePath, dialog.FileName))
        {
            MessageBox.Show(Window.GetWindow(this), "مسیر فایل پشتیبان نمی‌تواند با مسیر پایگاه داده اصلی یکسان باشد.",
                "مسیر نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "در حال تهیه نسخه پشتیبان و بررسی سلامت فایل...");
        try
        {
            await Task.Run(() => CreateVerifiedBackup(databasePath, dialog.FileName));
            StatusText.Text = $"نسخه پشتیبان با موفقیت تهیه و اعتبارسنجی شد:\n{dialog.FileName}";
            MessageBox.Show(Window.GetWindow(this), $"نسخه پشتیبان با موفقیت ذخیره شد:\n{dialog.FileName}",
                "پشتیبان‌گیری موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception exception)
        {
            StatusText.Text = "تهیه نسخه پشتیبان ناموفق بود.";
            MessageBox.Show(Window.GetWindow(this), $"نسخه پشتیبان ایجاد نشد:\n{exception.Message}",
                "خطا در پشتیبان‌گیری", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;

        var dialog = new OpenFileDialog
        {
            Title = "انتخاب نسخه پشتیبان برای بازیابی",
            Filter = "پایگاه داده SQLite (*.db)|*.db|همه فایل‌ها (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

        var databasePath = MoadianDatabase.GetDefaultDatabasePath();
        if (PathsEqual(databasePath, dialog.FileName))
        {
            MessageBox.Show(Window.GetWindow(this), "فایل انتخاب‌شده همان پایگاه داده فعال برنامه است.",
                "فایل نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        SetBusy(true, "در حال بررسی سلامت و ساختار فایل پشتیبان...");
        try
        {
            var validation = await Task.Run(() => ValidateBackup(dialog.FileName));
            SetBusy(false, $"فایل معتبر است؛ نسخه ساختار پایگاه داده: {validation.SchemaVersion}");

            var answer = MessageBox.Show(Window.GetWindow(this),
                "با ادامه بازیابی، تمام اطلاعات فعلی با اطلاعات فایل پشتیبان جایگزین می‌شود.\n\n" +
                "پیش از جایگزینی، یک نسخه ایمنی از اطلاعات فعلی در پوشه Backups ساخته خواهد شد.\n\n" +
                "آیا بازیابی انجام شود؟",
                "تأیید نهایی بازیابی", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            SetBusy(true, "در حال تهیه نسخه ایمنی و بازیابی اطلاعات...");
            var safetyBackup = await Task.Run(() => RestoreDatabase(databasePath, dialog.FileName));
            StatusText.Text = $"بازیابی با موفقیت انجام شد.\nنسخه ایمنی اطلاعات قبلی: {safetyBackup}";
            MessageBox.Show(Window.GetWindow(this),
                "اطلاعات با موفقیت بازیابی شد. برای بارگذاری کامل اطلاعات جدید، برنامه را ببندید و دوباره اجرا کنید.\n\n" +
                $"نسخه ایمنی اطلاعات قبلی:\n{safetyBackup}",
                "بازیابی موفق", MessageBoxButton.OK, MessageBoxImage.Information);
            RequestClose();
        }
        catch (Exception exception)
        {
            StatusText.Text = "بازیابی انجام نشد؛ اطلاعات فعلی حفظ شده است.";
            MessageBox.Show(Window.GetWindow(this), $"بازیابی انجام نشد:\n{exception.Message}",
                "خطا در بازیابی", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, StatusText.Text);
        }
    }

    private static string CreateVerifiedBackup(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("پایگاه داده اصلی برنامه پیدا نشد.", sourcePath);

        var destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
            Directory.CreateDirectory(destinationDirectory);

        if (File.Exists(destinationPath))
            File.Delete(destinationPath);

        CopyDatabase(sourcePath, destinationPath);
        try
        {
            _ = ValidateBackup(destinationPath);
            return destinationPath;
        }
        catch
        {
            TryDelete(destinationPath);
            throw;
        }
    }

    private static string RestoreDatabase(string databasePath, string backupPath)
    {
        if (!File.Exists(databasePath))
            throw new FileNotFoundException("پایگاه داده فعلی برنامه پیدا نشد؛ بازیابی متوقف شد.", databasePath);

        _ = ValidateBackup(backupPath);

        var backupDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MoadianDesk", "Backups");
        Directory.CreateDirectory(backupDirectory);
        var safetyBackup = Path.Combine(backupDirectory,
            $"moadian-desk-before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        CreateVerifiedBackup(databasePath, safetyBackup);

        var temporaryPath = Path.Combine(
            Path.GetDirectoryName(databasePath)!,
            $"moadian-desk-restore-{Guid.NewGuid():N}.tmp");

        try
        {
            CopyDatabase(backupPath, temporaryPath);
            _ = ValidateBackup(temporaryPath);

            SqliteConnection.ClearAllPools();
            TryDelete(databasePath + "-wal");
            TryDelete(databasePath + "-shm");
            ReplaceDatabaseFile(temporaryPath, databasePath);

            try
            {
                _ = ValidateBackup(databasePath);
            }
            catch
            {
                var rollbackPath = temporaryPath + ".rollback";
                CopyDatabase(safetyBackup, rollbackPath);
                SqliteConnection.ClearAllPools();
                ReplaceDatabaseFile(rollbackPath, databasePath);
                TryDelete(rollbackPath);
                throw new InvalidDataException(
                    $"اعتبارسنجی پس از جایگزینی ناموفق بود؛ نسخه قبلی از نسخه ایمنی بازگردانی شد. مسیر نسخه ایمنی: {safetyBackup}");
            }

            return safetyBackup;
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private static void CopyDatabase(string sourcePath, string destinationPath)
    {
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());

        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
    }

    private static (int SchemaVersion, string Integrity) ValidateBackup(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("فایل پشتیبان پیدا نشد.", path);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        connection.Open();

        using (var integrityCommand = connection.CreateCommand())
        {
            integrityCommand.CommandText = "PRAGMA integrity_check;";
            var integrity = Convert.ToString(integrityCommand.ExecuteScalar());
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"سلامت فایل SQLite تأیید نشد: {integrity}");
        }

        using (var tablesCommand = connection.CreateCommand())
        {
            tablesCommand.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table' AND name IN (
                    'SchemaVersions', 'Persons', 'PersonIdentifiers', 'PersonRoles',
                    'Invoices', 'InvoiceReferences', 'InvoiceChangeHistory', 'ImportBatches',
                    'FiscalYears', 'FinancialTransactions', 'PaymentAllocations',
                    'PaymentAllocationStatusHistory', 'CheckInstruments', 'FinancialTransactionEvents'
                );
                """;
            var tableCount = Convert.ToInt32(tablesCommand.ExecuteScalar());
            if (tableCount != RequiredTables.Length)
                throw new InvalidDataException("ساختار فایل با پایگاه داده MoadianDesk مطابقت ندارد یا ناقص است.");
        }

        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = """SELECT COALESCE(MAX("Version"), 0) FROM "SchemaVersions";""";
        var schemaVersion = Convert.ToInt32(versionCommand.ExecuteScalar());
        if (schemaVersion < 1 || schemaVersion > CurrentSchemaVersion)
            throw new InvalidDataException(
                $"نسخه ساختار پایگاه داده ({schemaVersion}) پشتیبانی نمی‌شود. نسخه قابل پشتیبانی: 1 تا {CurrentSchemaVersion}.");

        return (schemaVersion, "ok");
    }

    private static void ReplaceDatabaseFile(string sourcePath, string destinationPath)
    {
        if (File.Exists(destinationPath))
            File.Replace(sourcePath, destinationPath, null, ignoreMetadataErrors: true);
        else
            File.Move(sourcePath, destinationPath);
    }

    private static bool PathsEqual(string first, string second) =>
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Temporary cleanup is best-effort; the original database remains protected by the safety backup.
        }
    }

    private void SetBusy(bool busy, string status)
    {
        _isRunning = busy;
        RestoreButton.IsEnabled = !busy;
        StatusText.Text = status;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => RequestClose();
}
