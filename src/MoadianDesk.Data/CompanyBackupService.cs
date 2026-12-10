using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace MoadianDesk.Data;

public sealed class CompanyBackupPayload : IDisposable
{
    public string DirectoryPath { get; }
    public string DatabasePath { get; }
    public int SchemaVersion { get; }

    internal CompanyBackupPayload(string directoryPath, string databasePath, int schemaVersion)
    {
        DirectoryPath = directoryPath;
        DatabasePath = databasePath;
        SchemaVersion = schemaVersion;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true); }
        catch { }
    }
}

public sealed class CompanyBackupService
{
    private sealed record Manifest(int FormatVersion, Guid CompanyId, string CompanyName, int SchemaVersion, DateTime CreatedAtUtc);
    private const int CurrentSchemaVersion = 7;

    public string CreateBackup(string sourceDatabasePath, string destinationPath, LocalCompany company)
    {
        ArgumentNullException.ThrowIfNull(company);
        if (!File.Exists(sourceDatabasePath))
            throw new FileNotFoundException("پایگاه داده شرکت پیدا نشد.", sourceDatabasePath);

        var tempRoot = Path.Combine(Path.GetTempPath(), $"moadian-company-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var snapshotPath = Path.Combine(tempRoot, "company.db");
        try
        {
            CopyDatabase(sourceDatabasePath, snapshotPath);
            var schemaVersion = ValidateDatabase(snapshotPath);
            File.WriteAllText(Path.Combine(tempRoot, "manifest.json"),
                JsonSerializer.Serialize(new Manifest(1, company.Id, company.Name, schemaVersion, DateTime.UtcNow)));
            var fullDestination = Path.GetFullPath(destinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
            if (File.Exists(fullDestination)) File.Delete(fullDestination);
            ZipFile.CreateFromDirectory(tempRoot, fullDestination, CompressionLevel.Optimal, includeBaseDirectory: false);
            return fullDestination;
        }
        catch
        {
            try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
            throw;
        }
        finally { TryDeleteDirectory(tempRoot); }
    }

    public CompanyBackupPayload ExtractAndValidate(string archivePath, Guid expectedCompanyId)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException("فایل پشتیبان شرکت پیدا نشد.", archivePath);

        var directory = Path.Combine(Path.GetTempPath(), $"moadian-company-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                if (archive.Entries.Count != 2)
                    throw new InvalidDataException("ساختار بسته پشتیبان شرکت معتبر نیست.");

                var databaseEntry = archive.GetEntry("company.db");
                var manifestEntry = archive.GetEntry("manifest.json");
                if (databaseEntry is null || manifestEntry is null ||
                    databaseEntry.Length <= 0 || databaseEntry.Length > 4L * 1024 * 1024 * 1024 ||
                    manifestEntry.Length <= 0 || manifestEntry.Length > 64 * 1024)
                    throw new InvalidDataException("محتوای بسته پشتیبان شرکت معتبر نیست.");

                databaseEntry.ExtractToFile(Path.Combine(directory, "company.db"), overwrite: false);
                manifestEntry.ExtractToFile(Path.Combine(directory, "manifest.json"), overwrite: false);
            }

            var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(directory, "manifest.json")))
                ?? throw new InvalidDataException("شناسنامه پشتیبان شرکت قابل خواندن نیست.");
            if (manifest.FormatVersion != 1 || manifest.CompanyId != expectedCompanyId ||
                string.IsNullOrWhiteSpace(manifest.CompanyName))
                throw new InvalidDataException("این پشتیبان متعلق به شرکت فعال نیست یا نسخه بسته پشتیبان پشتیبانی نمی‌شود.");

            var databasePath = Path.Combine(directory, "company.db");
            var schemaVersion = ValidateDatabase(databasePath);
            if (schemaVersion != manifest.SchemaVersion)
                throw new InvalidDataException("نسخه ساختار پایگاه داده با شناسنامه فایل پشتیبان مطابقت ندارد.");

            return new CompanyBackupPayload(directory, databasePath, schemaVersion);
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
    }

    private static int ValidateDatabase(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            ForeignKeys = true,
            Pooling = false
        }.ToString());
        connection.Open();

        using (var integrity = connection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            if (!string.Equals(Convert.ToString(integrity.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("بررسی سلامت پایگاه داده شرکت ناموفق بود.");
        }

        using (var foreignKeys = connection.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var violations = foreignKeys.ExecuteReader();
            if (violations.Read())
                throw new InvalidDataException("روابط داده‌ای پایگاه شرکت ناسازگار است.");
        }

        using (var requiredTables = connection.CreateCommand())
        {
            requiredTables.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table' AND name IN (
                    'SchemaVersions', 'Persons', 'Invoices',
                    'FinancialTransactions', 'PaymentAllocations', 'CheckInstruments'
                );
                """;
            if (Convert.ToInt32(requiredTables.ExecuteScalar()) != 6)
                throw new InvalidDataException("ساختار فایل با پایگاه داده MoadianDesk مطابقت ندارد یا ناقص است.");
        }

        using var version = connection.CreateCommand();
        version.CommandText = "SELECT COALESCE(MAX(\"Version\"), 0) FROM \"SchemaVersions\";";
        var schemaVersion = Convert.ToInt32(version.ExecuteScalar());
        if (schemaVersion < 1 || schemaVersion > CurrentSchemaVersion)
            throw new InvalidDataException("نسخه ساختار پایگاه شرکت با این نسخه برنامه سازگار نیست.");
        return schemaVersion;
    }

    private static void CopyDatabase(string sourcePath, string destinationPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        using (var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString()))
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false
        }.ToString()))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }
        NormalizeSnapshot(destinationPath);
    }

    private static void NormalizeSnapshot(string path)
    {
        SqliteConnection.ClearAllPools();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false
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

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { }
    }
}
