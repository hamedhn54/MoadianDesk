using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using MoadianDesk.Data;

namespace MoadianDesk.App;

public partial class BackupRestoreWindow : WorkspacePage
{
    private const int CurrentSchemaVersion = 7;
    private readonly LocalUserSession? _session;

    private sealed record CompanyBackupManifest(int FormatVersion, Guid CompanyId, string CompanyName, int SchemaVersion, DateTime CreatedAtUtc);
    private sealed record ExtractedCompanyBackup(string DirectoryPath, string DatabasePath, int SchemaVersion);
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
            await Task.Run(() => CreateCompanyBackup(databasePath, dialog.FileName, company));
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
        string? extractedDirectory = null;
        try
        {
            if (_session?.Company is not { } company)
                throw new InvalidOperationException("شرکت مقصد برای بازیابی مشخص نیست.");
            var payload = await Task.Run(() => ExtractCompanyBackup(dialog.FileName, company.Id));
            extractedDirectory = payload.DirectoryPath;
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
            if (extractedDirectory is not null) TryDeleteDirectory(extractedDirectory);
            SetBusy(false, StatusText.Text);
        }
    }

    private static string CreateCompanyBackup(string sourcePath, string destinationPath, LocalCompany company)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"moadian-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var snapshotPath = Path.Combine(tempRoot, "company.db");
        try
        {
            _ = CreateVerifiedBackup(sourcePath, snapshotPath);
            var schemaVersion = ValidateBackup(snapshotPath).SchemaVersion;
            var manifest = new CompanyBackupManifest(1, company.Id, company.Name, schemaVersion, DateTime.UtcNow);
            File.WriteAllText(Path.Combine(tempRoot, "manifest.json"), JsonSerializer.Serialize(manifest));
            if (File.Exists(destinationPath)) File.Delete(destinationPath);
            ZipFile.CreateFromDirectory(tempRoot, destinationPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return destinationPath;
        }
        catch
        {
            TryDelete(destinationPath);
            throw;
        }
        finally { TryDeleteDirectory(tempRoot); }
    }

    private static ExtractedCompanyBackup ExtractCompanyBackup(string archivePath, Guid expectedCompanyId)
    {
        if (!File.Exists(archivePath)) throw new FileNotFoundException("فایل پشتیبان پیدا نشد.", archivePath);
        var directory = Path.Combine(Path.GetTempPath(), $"moadian-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var archive = ZipFile.OpenRead(archivePath);
            if (archive.Entries.Count != 2 || archive.GetEntry("company.db") is null || archive.GetEntry("manifest.json") is null)
                throw new InvalidDataException("ساختار بسته پشتیبان معتبر نیست.");
            foreach (var entry in archive.Entries)
            {
                var target = entry.FullName == "company.db" ? Path.Combine(directory, "company.db")
                    : entry.FullName == "manifest.json" ? Path.Combine(directory, "manifest.json")
                    : throw new InvalidDataException("فایل اضافی در بسته پشتیبان وجود دارد.");
                entry.ExtractToFile(target, overwrite: false);
            }
            var manifest = JsonSerializer.Deserialize<CompanyBackupManifest>(File.ReadAllText(Path.Combine(directory, "manifest.json")))
                ?? throw new InvalidDataException("اطلاعات شناسنامه پشتیبان قابل خواندن نیست.");
            if (manifest.FormatVersion != 1 || manifest.CompanyId != expectedCompanyId)
                throw new InvalidDataException("این نسخه پشتیبان متعلق به شرکت فعال نیست یا نسخه بسته پشتیبان پشتیبانی نمی‌شود.");
            var validation = ValidateBackup(Path.Combine(directory, "company.db"));
            if (validation.SchemaVersion != manifest.SchemaVersion)
                throw new InvalidDataException("نسخه ساختار پایگاه داده با شناسنامه فایل پشتیبان مطابقت ندارد.");
            return new ExtractedCompanyBackup(directory, Path.Combine(directory, "company.db"), validation.SchemaVersion);
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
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

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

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
