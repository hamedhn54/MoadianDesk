using System.IO.Compression;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Data;
using Xunit;

namespace MoadianDesk.Tests.MultiCompany;

public sealed class MultiCompanyTests
{
    [Fact]
    public async Task Bootstrap_creates_admin_and_first_company_with_hashed_password()
    {
        var root = NewRoot();
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت نخست");

            var session = await central.AuthenticateAsync("ADMIN", "Strong-Pass-123!");
            Assert.NotNull(session);
            Assert.True(session.IsSuperAdmin);
            Assert.Null(await central.AuthenticateAsync("admin", "wrong-password"));

            var companies = await central.GetCompaniesAsync(session!);
            var company = Assert.Single(companies);
            Assert.Equal("شرکت نخست", company.Name);
            Assert.True(File.Exists(company.DatabasePath));

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = central.CentralDatabasePath,
                Mode = SqliteOpenMode.ReadOnly
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT PasswordHash FROM LocalUsers WHERE Username = 'admin';";
            var storedHash = Convert.ToString(command.ExecuteScalar());
            Assert.NotEqual("Strong-Pass-123!", storedHash);
            Assert.False(string.IsNullOrWhiteSpace(storedHash));
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task User_can_change_own_password_without_storing_plaintext()
    {
        var root = NewRoot();
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت نخست");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;

            await central.ChangeOwnPasswordAsync(admin, "Strong-Pass-123!", "New-Strong-Pass-456!");
            Assert.Null(await central.AuthenticateAsync("admin", "Strong-Pass-123!"));
            var updated = await central.AuthenticateAsync("admin", "New-Strong-Pass-456!");
            Assert.NotNull(updated);
            Assert.True(updated!.IsSuperAdmin);
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task Existing_database_is_copied_to_first_company_and_source_is_retained()
    {
        var root = NewRoot();
        var legacyPath = Path.Combine(root, "legacy", MoadianDatabase.DatabaseFileName);
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        try
        {
            await using (var legacy = MoadianDatabase.CreateContext(legacyPath))
            {
                await MoadianDatabase.InitializeAsync(legacy);
                legacy.Persons.Add(new Person { DisplayName = "شرکت انتقال‌یافته" });
                await legacy.SaveChangesAsync();
            }

            var central = new CentralDatabase(Path.Combine(root, "new-root"));
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت نخست", legacyPath);

            var admin = await central.AuthenticateAsync("admin", "Strong-Pass-123!");
            var company = Assert.Single(await central.GetCompaniesAsync(admin!));
            Assert.True(File.Exists(legacyPath));
            Assert.True(Directory.GetFiles(central.BackupsDirectory, "pre-multicompany-migration-*.db").Length == 1);

            await using var migrated = MoadianDatabase.CreateContext(company.DatabasePath);
            await MoadianDatabase.InitializeAsync(migrated);
            Assert.Equal("شرکت انتقال‌یافته", await migrated.Persons.Select(x => x.DisplayName).SingleAsync());
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task Company_databases_are_independent_and_users_only_see_assigned_companies()
    {
        var root = NewRoot();
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت الف");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;
            var companyA = Assert.Single(await central.GetCompaniesAsync(admin));
            var companyB = await central.CreateCompanyAsync(admin, "شرکت ب");

            await using (var dbA = MoadianDatabase.CreateContext(companyA.DatabasePath))
            {
                await MoadianDatabase.InitializeAsync(dbA);
                dbA.Persons.Add(new Person { DisplayName = "شخص شرکت الف" });
                await dbA.SaveChangesAsync();
            }
            await using (var dbB = MoadianDatabase.CreateContext(companyB.DatabasePath))
            {
                await MoadianDatabase.InitializeAsync(dbB);
                dbB.Persons.Add(new Person { DisplayName = "شخص شرکت ب" });
                await dbB.SaveChangesAsync();
            }

            await central.CreateUserAsync(admin, "limited", "کاربر محدود", "Limited-Pass-123!",
                operational: false, [companyA.Id], [CompanyPermission.ViewInvoices]);

            var limited = (await central.AuthenticateAsync("limited", "Limited-Pass-123!"))!;
            var visibleCompanies = await central.GetCompaniesAsync(limited);
            Assert.Single(visibleCompanies);
            Assert.Equal(companyA.Id, visibleCompanies[0].Id);

            var scoped = await central.SelectCompanyAsync(limited, companyA);
            Assert.True(scoped.HasPermission(CompanyPermission.ViewInvoices));
            Assert.False(scoped.HasPermission(CompanyPermission.ImportExcel));
            Assert.False(scoped.HasPermission(CompanyPermission.ManageAllocations));

            await using var readA = MoadianDatabase.CreateContext(companyA.DatabasePath);
            await using var readB = MoadianDatabase.CreateContext(companyB.DatabasePath);
            Assert.Equal("شخص شرکت الف", await readA.Persons.Select(x => x.DisplayName).SingleAsync());
            Assert.Equal("شخص شرکت ب", await readB.Persons.Select(x => x.DisplayName).SingleAsync());
        }
        finally
        {
            AccessControlContext.Clear();
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Companies_and_users_can_be_blocked_and_reactivated_without_deleting_data()
    {
        var root = NewRoot();
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت اولیه");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;
            var company = Assert.Single(await central.GetCompaniesAsync(admin));
            var originalPath = company.DatabasePath;

            await central.RenameCompanyAsync(admin, company.Id, "نام جدید شرکت");
            await central.SetCompanyActiveAsync(admin, company.Id, false);
            Assert.Empty(await central.GetCompaniesAsync(admin));
            await central.SetCompanyActiveAsync(admin, company.Id, true);
            var renamed = Assert.Single(await central.GetCompaniesAsync(admin));
            Assert.Equal("نام جدید شرکت", renamed.Name);
            Assert.Equal(originalPath, renamed.DatabasePath);

            await central.CreateUserAsync(admin, "blocked-user", "کاربر", "Blocked-Pass-123!",
                operational: true, [company.Id], []);
            var user = Assert.Single(await central.GetUsersAsync(admin), x => x.Username == "blocked-user");
            await central.SetUserActiveAsync(admin, user.Id, false);
            Assert.Null(await central.AuthenticateAsync("blocked-user", "Blocked-Pass-123!"));
            await central.SetUserActiveAsync(admin, user.Id, true);
            Assert.NotNull(await central.AuthenticateAsync("blocked-user", "Blocked-Pass-123!"));
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task Limited_user_cannot_write_invoice_or_person_data_without_import_permission()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            AccessControlContext.SetSession(new LocalUserSession
            {
                UserId = Guid.NewGuid(),
                Username = "limited",
                IsSuperAdmin = false,
                IsOperational = false,
                Permissions = [CompanyPermission.ViewInvoices]
            });

            db.Persons.Add(new Person { DisplayName = "نباید ثبت شود" });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => db.SaveChangesAsync());
            Assert.Empty(await db.Persons.ToListAsync());
        }
        finally
        {
            AccessControlContext.Clear();
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task Payment_creation_permission_does_not_grant_receipt_creation()
    {
        var path = NewDatabasePath();
        try
        {
            await using var db = MoadianDatabase.CreateContext(path);
            await MoadianDatabase.InitializeAsync(db);
            var person = new Person { DisplayName = "طرف حساب" };
            db.Persons.Add(person);
            await db.SaveChangesAsync();

            AccessControlContext.SetSession(new LocalUserSession
            {
                UserId = Guid.NewGuid(),
                Username = "payment-user",
                IsSuperAdmin = false,
                IsOperational = false,
                Permissions = [CompanyPermission.CreatePayment]
            });

            db.FinancialTransactions.Add(new FinancialTransaction
            {
                PersonId = person.Id,
                Direction = FinancialTransactionDirection.Payment,
                Method = FinancialTransactionMethod.BankTransfer,
                AmountRial = 100,
                TransactionDate = new DateOnly(2026, 12, 9)
            });
            await db.SaveChangesAsync();

            db.FinancialTransactions.Add(new FinancialTransaction
            {
                PersonId = person.Id,
                Direction = FinancialTransactionDirection.Receipt,
                Method = FinancialTransactionMethod.BankTransfer,
                AmountRial = 100,
                TransactionDate = new DateOnly(2026, 12, 9)
            });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => db.SaveChangesAsync());
        }
        finally
        {
            AccessControlContext.Clear();
            DeleteDatabase(path);
        }
    }

    [Fact]
    public async Task Central_backup_restore_is_separate_and_keeps_company_files()
    {
        var root = NewRoot();
        var backupPath = Path.Combine(root, "central-backup.mdcentral");
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت نخست");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;
            var firstCompany = Assert.Single(await central.GetCompaniesAsync(admin));
            await central.CreateCentralBackupAsync(admin, backupPath);
            await central.CreateCompanyAsync(admin, "شرکت دوم");

            var safetyBackup = await central.RestoreCentralBackupAsync(admin, backupPath);
            Assert.True(File.Exists(safetyBackup));
            Assert.True(File.Exists(firstCompany.DatabasePath));
            Assert.Single(await central.GetCompaniesAsync(admin));
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task Central_restore_migrates_legacy_company_schema_before_validation()
    {
        var root = NewRoot();
        var backupPath = Path.Combine(root, "legacy-company-schema.mdcentral");
        var extractedCompanyPath = Path.Combine(root, "legacy-company.db");
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت قدیمی");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;
            var company = Assert.Single(await central.GetCompaniesAsync(admin));

            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = company.DatabasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false
            }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM SchemaVersions WHERE Version = 8;";
                await command.ExecuteNonQueryAsync();
            }

            // Creating a full backup upgrades only its snapshot, not the live company database.
            await central.CreateCentralBackupAsync(admin, backupPath);
            await using (var liveDb = MoadianDatabase.CreateContext(company.DatabasePath))
            {
                var liveVersion = await liveDb.Database.SqlQueryRaw<int>(
                    "SELECT COALESCE(MAX(\"Version\"), 0) AS \"Value\" FROM \"SchemaVersions\"").SingleAsync();
                Assert.Equal(7, liveVersion);
            }

            // Simulate a full backup produced by an older app: company database schema v7.
            var companyEntryName = $"companies/{Path.GetFileName(company.DatabasePath)}";
            using (var archive = ZipFile.Open(backupPath, ZipArchiveMode.Update))
            {
                var oldEntry = archive.GetEntry(companyEntryName)!;
                using (var input = oldEntry.Open())
                using (var output = File.Create(extractedCompanyPath))
                    await input.CopyToAsync(output);
                oldEntry.Delete();

                await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = extractedCompanyPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false
                }.ToString()))
                {
                    await connection.OpenAsync();
                    await using var command = connection.CreateCommand();
                    command.CommandText = "DELETE FROM SchemaVersions WHERE Version = 8;";
                    await command.ExecuteNonQueryAsync();
                }

                var newEntry = archive.CreateEntry(companyEntryName, CompressionLevel.Optimal);
                using var inputStream = File.OpenRead(extractedCompanyPath);
                using var outputStream = newEntry.Open();
                await inputStream.CopyToAsync(outputStream);
            }

            await central.RestoreCentralBackupAsync(admin, backupPath);

            await using var restoredDb = MoadianDatabase.CreateContext(company.DatabasePath);
            var restoredVersion = await restoredDb.Database.SqlQueryRaw<int>(
                "SELECT COALESCE(MAX(\"Version\"), 0) AS \"Value\" FROM \"SchemaVersions\"").SingleAsync();
            Assert.Equal(8, restoredVersion);
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task Central_backup_and_restore_round_trip_every_company_database()
    {
        var root = NewRoot();
        var backupPath = Path.Combine(root, "full-system.mdcentral");
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت الف");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;
            var companyA = Assert.Single(await central.GetCompaniesAsync(admin));
            var companyB = await central.CreateCompanyAsync(admin, "شرکت ب");

            await using (var dbA = MoadianDatabase.CreateContext(companyA.DatabasePath))
            {
                await MoadianDatabase.InitializeAsync(dbA);
                dbA.Persons.Add(new Person { DisplayName = "اطلاعات اولیه شرکت الف" });
                await dbA.SaveChangesAsync();
            }
            await using (var dbB = MoadianDatabase.CreateContext(companyB.DatabasePath))
            {
                await MoadianDatabase.InitializeAsync(dbB);
                dbB.Persons.Add(new Person { DisplayName = "اطلاعات اولیه شرکت ب" });
                await dbB.SaveChangesAsync();
            }

            await central.CreateCentralBackupAsync(admin, backupPath);

            await using (var dbA = MoadianDatabase.CreateContext(companyA.DatabasePath))
            {
                dbA.Persons.RemoveRange(dbA.Persons);
                dbA.Persons.Add(new Person { DisplayName = "تغییر بعد از پشتیبان شرکت الف" });
                await dbA.SaveChangesAsync();
            }
            await using (var dbB = MoadianDatabase.CreateContext(companyB.DatabasePath))
            {
                dbB.Persons.RemoveRange(dbB.Persons);
                dbB.Persons.Add(new Person { DisplayName = "تغییر بعد از پشتیبان شرکت ب" });
                await dbB.SaveChangesAsync();
            }

            var safetyPath = await central.RestoreCentralBackupAsync(admin, backupPath);
            Assert.True(File.Exists(safetyPath));

            await using var restoredA = MoadianDatabase.CreateContext(companyA.DatabasePath);
            await using var restoredB = MoadianDatabase.CreateContext(companyB.DatabasePath);
            Assert.Equal("اطلاعات اولیه شرکت الف", await restoredA.Persons.Select(x => x.DisplayName).SingleAsync());
            Assert.Equal("اطلاعات اولیه شرکت ب", await restoredB.Persons.Select(x => x.DisplayName).SingleAsync());
            Assert.Equal(2, (await central.GetCompaniesAsync((await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!)).Count);
        }
        finally { DeleteRoot(root); }
    }

    [Fact]
    public async Task Company_backup_is_integrity_checked_and_cannot_be_restored_to_another_company()
    {
        var databasePath = NewDatabasePath();
        var archivePath = Path.Combine(Path.GetTempPath(), $"moadian-company-{Guid.NewGuid():N}.mdbackup");
        try
        {
            await using (var db = MoadianDatabase.CreateContext(databasePath))
            {
                await MoadianDatabase.InitializeAsync(db);
                db.Persons.Add(new Person { DisplayName = "داده شرکت پشتیبان" });
                await db.SaveChangesAsync();
            }

            var company = new LocalCompany(Guid.NewGuid(), "شرکت آزمایش", databasePath);
            var service = new CompanyBackupService();
            service.CreateBackup(databasePath, archivePath, company);

            using (var payload = service.ExtractAndValidate(archivePath, company.Id))
            {
                await using var restored = MoadianDatabase.CreateContext(payload.DatabasePath);
                await MoadianDatabase.InitializeAsync(restored);
                Assert.Equal("داده شرکت پشتیبان", await restored.Persons.Select(x => x.DisplayName).SingleAsync());
            }

            Assert.Throws<InvalidDataException>(() => service.ExtractAndValidate(archivePath, Guid.NewGuid()));
        }
        finally
        {
            DeleteDatabase(databasePath);
            try { if (File.Exists(archivePath)) File.Delete(archivePath); } catch { }
        }
    }

    [Fact]
    public async Task User_can_change_own_username_after_password_confirmation()
    {
        var root = NewRoot();
        try
        {
            var central = new CentralDatabase(root);
            await central.InitializeAsync();
            await central.BootstrapAsync("admin", "مدیر اصلی", "Strong-Pass-123!", "شرکت نخست");
            var admin = (await central.AuthenticateAsync("admin", "Strong-Pass-123!"))!;
            var renamed = await central.RenameOwnUsernameAsync(admin, "Strong-Pass-123!", "hamedhn");
            Assert.Equal("hamedhn", renamed.Username);
            Assert.Null(await central.AuthenticateAsync("admin", "Strong-Pass-123!"));
            Assert.NotNull(await central.AuthenticateAsync("hamedhn", "Strong-Pass-123!"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                central.RenameOwnUsernameAsync(renamed, "wrong-password", "hamedhn2"));
        }
        finally { DeleteRoot(root); }
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), $"moadian-multicompany-{Guid.NewGuid():N}");
    private static string NewDatabasePath() => Path.Combine(Path.GetTempPath(), $"moadian-multicompany-{Guid.NewGuid():N}.db");

    private static void DeleteRoot(string path)
    {
        SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static void DeleteDatabase(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-shm", path + "-wal" })
            try { if (File.Exists(file)) File.Delete(file); } catch { }
    }
}
