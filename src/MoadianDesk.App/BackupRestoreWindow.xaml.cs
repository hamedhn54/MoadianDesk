using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class BackupRestoreWindow : WorkspacePage
{
    private const int CurrentSchemaVersion = 7;
    private readonly LocalUserSession? _session;

    private readonly CompanyBackupService _companyBackupService = new();
    private static readonly string[] RequiredTables =
    [
        "SchemaVersions",
        "Persons",
        "Invoices",
        "FinancialTransactions",
        "PaymentAllocations",
        "CheckInstruments"
    ];

    private bool _isRunning;

    public BackupRestoreWindow() : this(AccessControlContext.Current) { }

    public BackupRestoreWindow(LocalUserSession? session)
    {
        _session = session;
        InitializeComponent();
        DatabasePathText.Text = MoadianDatabase.GetDefaultDatabasePath();
        CreateBackupButton.Visibility = session is null || session.HasPermission(CompanyPermission.BackupCompany)
            ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.Visibility = session is null || session.HasPermission(CompanyPermission.RestoreCompany)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void CreateBackup_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        _session?.Demand(CompanyPermission.BackupCompany);

        var dialog = new SaveFileDialog
        {
            Title = "ذخیره نسخه پشتیبان",
            Filter = "نسخه پشتیبان MoadianDesk (*.mdbackup)|*.mdbackup",
            DefaultExt = ".mdbackup",
            AddExtension = true,
            FileName = $"moadian-desk-backup-{DateTime.Now:yyyyMMdd-HHmmss}.mdbackup",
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
            if (_session?.Company is not { } company)
                throw new InvalidOperationException("شرکت فعال برای تهیه نسخه پشتیبان مشخص نیست.");
            await Task.Run(() => _companyBackupService.CreateBackup(databasePath, dialog.FileName, company));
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
        _session?.Demand(CompanyPermission.RestoreCompany);

        var dialog = new OpenFileDialog
        {
            Title = "انتخاب نسخه پشتیبان برای بازیابی",
            Filter = "نسخه پشتیبان MoadianDesk (*.mdbackup)|*.mdbackup",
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

        SetBusy(true, "در حال بررسی سلامت، شناسه شرکت و ساختار فایل پشتیبان...");
        CompanyBackupPayload? extractedBackup = null;
        try
        {
            if (_session?.Company is not { } company)
                throw new InvalidOperationException("شرکت مقصد برای بازیابی مشخص نیست.");
            extractedBackup = await Task.Run(() => _companyBackupService.ExtractAndValidate(dialog.FileName, company.Id));
            var payload = extractedBackup;
            SetBusy(false, $"فایل معتبر است؛ نسخه ساختار پایگاه داده: {payload.SchemaVersion}");

            var answer = MessageBox.Show(Window.GetWindow(this),
                "با ادامه بازیابی، تمام اطلاعات فعلی با اطلاعات فایل پشتیبان جایگزین می‌شود.\n\n" +
                "پیش از جایگزینی، یک نسخه ایمنی از اطلاعات فعلی در پوشه Backups ساخته خواهد شد.\n\n" +
                "آیا بازیابی انجام شود؟",
                "تأیید نهایی بازیابی", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;

            SetBusy(true, "در حال تهیه نسخه ایمنی و بازیابی اطلاعات...");
            var safetyBackup = await Task.Run(() => RestoreDatabase(databasePath, payload.DatabasePath));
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
            extractedBackup?.Dispose();
            SetBusy(false, StatusText.Text);
        }
    }

    private static string CreateVerifiedBackup(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("پایگاه داده مبدأ پیدا نشد.", sourcePath);

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }
        NormalizeSnapshot(destinationPath);
        _ = ValidateBackup(destinationPath);
        return destinationPath;
    }

    private static void NormalizeSnapshot(string path)
    {
        SqliteConnection.ClearAllPools();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode=DELETE;";
            command.ExecuteNonQuery();
        }
        TryDelete(path + "-wal");
        TryDelete(path + "-shm");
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
            $"moadian-desk-before-restore-{DateTime.Now:yyyyMMdd-HHmmss-fff}.db");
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
                TryDelete(databasePath + "-wal");
                TryDelete(databasePath + "-shm");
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
        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }
        NormalizeSnapshot(destinationPath);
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
                    'SchemaVersions', 'Persons', 'Invoices',
                    'FinancialTransactions', 'PaymentAllocations', 'CheckInstruments'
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
