using System.Security.Cryptography;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MoadianDesk.Core.Entities;

namespace MoadianDesk.Data;

public sealed class CentralDatabase
{
    private sealed record CentralBackupManifest(int FormatVersion, int SchemaVersion, DateTime CreatedAtUtc, IReadOnlyList<string> CompanyFiles);
    
    private const int PasswordIterations = 600_000;
    private const int MaximumFailedLogins = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

    private readonly string _rootDirectory;

    public string RootDirectory => _rootDirectory;
    public string CentralDatabasePath => Path.Combine(RootDirectory, "central.db");
    public string CompaniesDirectory => Path.Combine(RootDirectory, "Companies");
    public string BackupsDirectory => Path.Combine(RootDirectory, "Backups");

    private string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = CentralDatabasePath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        ForeignKeys = true,
        Pooling = false
    }.ToString();

    public CentralDatabase(string? rootDirectory = null)
    {
        _rootDirectory = Path.GetFullPath(rootDirectory ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MoadianDesk"));
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(CompaniesDirectory);
        Directory.CreateDirectory(BackupsDirectory);

        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;
            CREATE TABLE IF NOT EXISTS CentralSchemaVersions (
                Version INTEGER NOT NULL PRIMARY KEY,
                AppliedAtUtc TEXT NOT NULL
            );
            INSERT OR IGNORE INTO CentralSchemaVersions (Version, AppliedAtUtc)
            VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            CREATE TABLE IF NOT EXISTS LocalUsers (
                Id TEXT NOT NULL PRIMARY KEY,
                Username TEXT NOT NULL,
                NormalizedUsername TEXT NOT NULL UNIQUE,
                DisplayName TEXT NOT NULL,
                PasswordHash TEXT NOT NULL,
                PasswordSalt TEXT NOT NULL,
                PasswordIterations INTEGER NOT NULL,
                IsSuperAdmin INTEGER NOT NULL DEFAULT 0,
                IsActive INTEGER NOT NULL DEFAULT 1,
                FailedLoginCount INTEGER NOT NULL DEFAULT 0,
                LockedUntilUtc TEXT NULL,
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Companies (
                Id TEXT NOT NULL PRIMARY KEY,
                Name TEXT NOT NULL,
                DatabaseFileName TEXT NOT NULL UNIQUE,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS UserCompanyAccess (
                UserId TEXT NOT NULL,
                CompanyId TEXT NOT NULL,
                AccessLevel TEXT NOT NULL,
                IsActive INTEGER NOT NULL DEFAULT 1,
                CreatedAtUtc TEXT NOT NULL,
                PRIMARY KEY (UserId, CompanyId),
                FOREIGN KEY (UserId) REFERENCES LocalUsers(Id) ON DELETE RESTRICT,
                FOREIGN KEY (CompanyId) REFERENCES Companies(Id) ON DELETE RESTRICT
            );
            CREATE TABLE IF NOT EXISTS UserCompanyPermissions (
                UserId TEXT NOT NULL,
                CompanyId TEXT NOT NULL,
                PermissionCode TEXT NOT NULL,
                PRIMARY KEY (UserId, CompanyId, PermissionCode),
                FOREIGN KEY (UserId, CompanyId) REFERENCES UserCompanyAccess(UserId, CompanyId) ON DELETE RESTRICT
            );
            CREATE TABLE IF NOT EXISTS SecurityAuditEvents (
                Id TEXT NOT NULL PRIMARY KEY,
                ActorUserId TEXT NULL,
                EventType TEXT NOT NULL,
                Details TEXT NULL,
                CreatedAtUtc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_UserCompanyAccess_CompanyId ON UserCompanyAccess(CompanyId, IsActive);
            CREATE INDEX IF NOT EXISTS IX_SecurityAuditEvents_CreatedAtUtc ON SecurityAuditEvents(CreatedAtUtc);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> HasAnyUserAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM LocalUsers);";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken)) == 1;
    }

    public async Task BootstrapAsync(
        string username, string displayName, string password, string companyName,
        string? legacyDatabasePath = null, CancellationToken cancellationToken = default)
    {
        username = NormalizeRequired(username, "نام کاربری");
        displayName = NormalizeRequired(displayName, "نام نمایشی");
        companyName = NormalizeRequired(companyName, "نام شرکت");
        ValidatePassword(password);

        if (await HasAnyUserAsync(cancellationToken))
            throw new InvalidOperationException("حساب مدیر اصلی قبلاً ایجاد شده است.");

        var companyId = Guid.NewGuid();
        var databaseFileName = $"company-{companyId:N}.db";
        var companyPath = Path.Combine(CompaniesDirectory, databaseFileName);
        var legacyPath = legacyDatabasePath ?? MoadianDatabase.GetLegacyDatabasePath();
        var legacyExists = File.Exists(legacyPath);

        if (legacyExists)
        {
            var migrationBackup = Path.Combine(BackupsDirectory,
                $"pre-multicompany-migration-{DateTime.UtcNow:yyyyMMdd-HHmmss}.db");
            CopySqliteDatabase(legacyPath, migrationBackup);
            CopySqliteDatabase(legacyPath, companyPath);
        }

        try
        {
            await using (var companyDb = MoadianDatabase.CreateContext(companyPath))
                await MoadianDatabase.InitializeAsync(companyDb, cancellationToken);
            ValidateCompanyDatabase(companyPath);

            var (hash, salt) = HashPassword(password);
            var userId = Guid.NewGuid();
            await using var connection = await OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            await using (var userCommand = connection.CreateCommand())
            {
                userCommand.Transaction = (SqliteTransaction)transaction;
                userCommand.CommandText = """
                    INSERT INTO LocalUsers
                    (Id, Username, NormalizedUsername, DisplayName, PasswordHash, PasswordSalt,
                     PasswordIterations, IsSuperAdmin, IsActive, CreatedAtUtc)
                    VALUES ($id, $username, $normalized, $display, $hash, $salt, $iterations, 1, 1, $created);
                    """;
                userCommand.Parameters.AddWithValue("$id", userId.ToString("D"));
                userCommand.Parameters.AddWithValue("$username", username);
                userCommand.Parameters.AddWithValue("$normalized", username.ToUpperInvariant());
                userCommand.Parameters.AddWithValue("$display", displayName);
                userCommand.Parameters.AddWithValue("$hash", hash);
                userCommand.Parameters.AddWithValue("$salt", salt);
                userCommand.Parameters.AddWithValue("$iterations", PasswordIterations);
                userCommand.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
                await userCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await InsertCompanyAsync(connection, (SqliteTransaction)transaction, companyId, companyName, databaseFileName, cancellationToken);
            await InsertAuditAsync(connection, (SqliteTransaction)transaction, userId, "InitialAdministratorCreated",
                legacyExists ? "Existing local database copied to the first company; source file retained." : "Initial local administrator and company created.", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            TryDelete(companyPath);
            throw;
        }
    }

    public async Task<LocalUserSession?> AuthenticateAsync(
        string username, string password, CancellationToken cancellationToken = default)
    {
        var normalized = (username ?? string.Empty).Trim().ToUpperInvariant();
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Username, PasswordHash, PasswordSalt, PasswordIterations, IsSuperAdmin,
                   IsActive, FailedLoginCount, LockedUntilUtc
            FROM LocalUsers WHERE NormalizedUsername = $username LIMIT 1;
            """;
        command.Parameters.AddWithValue("$username", normalized);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            await reader.CloseAsync();
            await InsertAuditAsync(connection, null, null, "LoginFailed", "نام کاربری ناشناخته", cancellationToken);
            return null;
        }

        var id = Guid.Parse(reader.GetString(0));
        var storedUsername = reader.GetString(1);
        var hash = reader.GetString(2);
        var salt = reader.GetString(3);
        var iterations = reader.GetInt32(4);
        var isAdmin = reader.GetInt32(5) == 1;
        var isActive = reader.GetInt32(6) == 1;
        var lockedUntil = reader.IsDBNull(8) ? (DateTime?)null : DateTime.Parse(reader.GetString(8)).ToUniversalTime();
        await reader.CloseAsync();

        if (!isActive || (lockedUntil.HasValue && lockedUntil.Value > DateTime.UtcNow))
        {
            await InsertAuditAsync(connection, null, id, "LoginRejected", isActive ? "حساب موقتاً قفل شده است." : "حساب مسدود است.", cancellationToken);
            return null;
        }

        if (!VerifyPassword(password, salt, hash, iterations))
        {
            await using var failCommand = connection.CreateCommand();
            failCommand.CommandText = """
                UPDATE LocalUsers
                SET FailedLoginCount = FailedLoginCount + 1,
                    LockedUntilUtc = CASE WHEN FailedLoginCount + 1 >= $limit THEN $locked ELSE LockedUntilUtc END
                WHERE Id = $id;
                """;
            failCommand.Parameters.AddWithValue("$limit", MaximumFailedLogins);
            failCommand.Parameters.AddWithValue("$locked", DateTime.UtcNow.Add(LockoutDuration).ToString("O"));
            failCommand.Parameters.AddWithValue("$id", id.ToString("D"));
            await failCommand.ExecuteNonQueryAsync(cancellationToken);
            await InsertAuditAsync(connection, null, id, "LoginFailed", "رمز عبور نادرست", cancellationToken);
            return null;
        }

        await using (var resetCommand = connection.CreateCommand())
        {
            resetCommand.CommandText = "UPDATE LocalUsers SET FailedLoginCount = 0, LockedUntilUtc = NULL WHERE Id = $id;";
            resetCommand.Parameters.AddWithValue("$id", id.ToString("D"));
            await resetCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        await InsertAuditAsync(connection, null, id, "LoginSucceeded", null, cancellationToken);
        return new LocalUserSession
        {
            UserId = id,
            Username = storedUsername,
            IsSuperAdmin = isAdmin,
            IsOperational = isAdmin
        };
    }

    public async Task<IReadOnlyList<LocalCompany>> GetCompanyDirectoryAsync(
        LocalUserSession actor, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, DatabaseFileName, IsActive FROM Companies ORDER BY Name;";
        var companies = new List<LocalCompany>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = Guid.Parse(reader.GetString(0));
            companies.Add(new LocalCompany(id, reader.GetString(1),
                Path.Combine(CompaniesDirectory, reader.GetString(2)), reader.GetInt32(3) == 1));
        }
        return companies;
    }

    public async Task RenameCompanyAsync(
        LocalUserSession actor, Guid companyId, string name, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        name = NormalizeRequired(name, "نام شرکت");
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Companies SET Name = $name WHERE Id = $id;";
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$id", companyId.ToString("D"));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("شرکت انتخاب‌شده پیدا نشد.");
        await InsertAuditAsync(connection, null, actor.UserId, "CompanyRenamed", $"Company={companyId}; Name={name}", cancellationToken);
    }

    public async Task SetCompanyActiveAsync(
        LocalUserSession actor, Guid companyId, bool active, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Companies SET IsActive = $active WHERE Id = $id;";
        command.Parameters.AddWithValue("$active", active ? 1 : 0);
        command.Parameters.AddWithValue("$id", companyId.ToString("D"));
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            throw new InvalidOperationException("شرکت انتخاب‌شده پیدا نشد.");
        await InsertAuditAsync(connection, null, actor.UserId, active ? "CompanyActivated" : "CompanyBlocked", companyId.ToString("D"), cancellationToken);
    }

    public async Task<IReadOnlyList<LocalCompany>> GetCompaniesAsync(
        LocalUserSession session, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = session.IsSuperAdmin
            ? "SELECT Id, Name, DatabaseFileName FROM Companies WHERE IsActive = 1 ORDER BY Name;"
            : """
              SELECT c.Id, c.Name, c.DatabaseFileName
              FROM Companies c
              INNER JOIN UserCompanyAccess a ON a.CompanyId = c.Id
              WHERE a.UserId = $user AND a.IsActive = 1 AND c.IsActive = 1
              ORDER BY c.Name;
              """;
        if (!session.IsSuperAdmin) command.Parameters.AddWithValue("$user", session.UserId.ToString("D"));

        var companies = new List<LocalCompany>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = Guid.Parse(reader.GetString(0));
            companies.Add(new LocalCompany(id, reader.GetString(1), Path.Combine(CompaniesDirectory, reader.GetString(2))));
        }
        return companies;
    }

    public async Task<LocalUserSession> SelectCompanyAsync(
        LocalUserSession session, LocalCompany company, CancellationToken cancellationToken = default)
    {
        LocalUserSession selected;
        if (!session.IsSuperAdmin)
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var access = connection.CreateCommand();
            access.CommandText = """
                SELECT AccessLevel FROM UserCompanyAccess
                WHERE UserId = $user AND CompanyId = $company AND IsActive = 1;
                """;
            access.Parameters.AddWithValue("$user", session.UserId.ToString("D"));
            access.Parameters.AddWithValue("$company", company.Id.ToString("D"));
            var accessLevel = Convert.ToString(await access.ExecuteScalarAsync(cancellationToken));
            if (accessLevel is null) throw new UnauthorizedAccessException("دسترسی به شرکت انتخاب‌شده مجاز نیست.");

            var permissions = new List<string>();
            if (string.Equals(accessLevel, "Limited", StringComparison.Ordinal))
            {
                await using var permissionCommand = connection.CreateCommand();
                permissionCommand.CommandText = """
                    SELECT PermissionCode FROM UserCompanyPermissions
                    WHERE UserId = $user AND CompanyId = $company;
                    """;
                permissionCommand.Parameters.AddWithValue("$user", session.UserId.ToString("D"));
                permissionCommand.Parameters.AddWithValue("$company", company.Id.ToString("D"));
                await using var reader = await permissionCommand.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) permissions.Add(reader.GetString(0));
            }

            selected = session.ForCompany(company, permissions,
                string.Equals(accessLevel, "Operational", StringComparison.Ordinal));
        }
        else
        {
            selected = session.ForCompany(company, CompanyPermission.Catalog.Keys, true);
        }

        await using var auditConnection = await OpenAsync(cancellationToken);
        await InsertAuditAsync(auditConnection, null, session.UserId, "CompanySelected",
            $"Company={company.Id}; Name={company.Name}", cancellationToken);
        return selected;
    }

    public async Task<LocalCompany> CreateCompanyAsync(
        LocalUserSession actor, string name, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        name = NormalizeRequired(name, "نام شرکت");
        var id = Guid.NewGuid();
        var fileName = $"company-{id:N}.db";
        var path = Path.Combine(CompaniesDirectory, fileName);
        await using (var db = MoadianDatabase.CreateContext(path))
            await MoadianDatabase.InitializeAsync(db, cancellationToken);

        try
        {
            await using var connection = await OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await InsertCompanyAsync(connection, (SqliteTransaction)transaction, id, name, fileName, cancellationToken);
            await InsertAuditAsync(connection, (SqliteTransaction)transaction, actor.UserId, "CompanyCreated", name, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
        return new LocalCompany(id, name, path);
    }

    public async Task CreateUserAsync(
        LocalUserSession actor, string username, string displayName, string password,
        bool operational, IReadOnlyCollection<Guid> companyIds, IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        username = NormalizeRequired(username, "نام کاربری");
        displayName = NormalizeRequired(displayName, "نام نمایشی");
        ValidatePassword(password);
        if (companyIds.Count == 0) throw new InvalidOperationException("حداقل یک شرکت باید برای کاربر انتخاب شود.");
        if (!operational && permissions.Count == 0) throw new InvalidOperationException("برای کاربر محدود، حداقل یک مجوز لازم است.");

        var (hash, salt) = HashPassword(password);
        var id = Guid.NewGuid();
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var userCommand = connection.CreateCommand())
        {
            userCommand.Transaction = (SqliteTransaction)transaction;
            userCommand.CommandText = """
                INSERT INTO LocalUsers
                (Id, Username, NormalizedUsername, DisplayName, PasswordHash, PasswordSalt,
                 PasswordIterations, IsSuperAdmin, IsActive, CreatedAtUtc)
                VALUES ($id, $username, $normalized, $display, $hash, $salt, $iterations, 0, 1, $created);
                """;
            userCommand.Parameters.AddWithValue("$id", id.ToString("D"));
            userCommand.Parameters.AddWithValue("$username", username);
            userCommand.Parameters.AddWithValue("$normalized", username.ToUpperInvariant());
            userCommand.Parameters.AddWithValue("$display", displayName);
            userCommand.Parameters.AddWithValue("$hash", hash);
            userCommand.Parameters.AddWithValue("$salt", salt);
            userCommand.Parameters.AddWithValue("$iterations", PasswordIterations);
            userCommand.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
            await userCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var companyId in companyIds.Distinct())
        {
            await using var accessCommand = connection.CreateCommand();
            accessCommand.Transaction = (SqliteTransaction)transaction;
            accessCommand.CommandText = """
                INSERT INTO UserCompanyAccess (UserId, CompanyId, AccessLevel, IsActive, CreatedAtUtc)
                VALUES ($user, $company, $level, 1, $created);
                """;
            accessCommand.Parameters.AddWithValue("$user", id.ToString("D"));
            accessCommand.Parameters.AddWithValue("$company", companyId.ToString("D"));
            accessCommand.Parameters.AddWithValue("$level", operational ? "Operational" : "Limited");
            accessCommand.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
            await accessCommand.ExecuteNonQueryAsync(cancellationToken);

            if (!operational)
            {
                foreach (var permission in permissions.Distinct().Where(CompanyPermission.Catalog.ContainsKey))
                {
                    await using var permissionCommand = connection.CreateCommand();
                    permissionCommand.Transaction = (SqliteTransaction)transaction;
                    permissionCommand.CommandText = """
                        INSERT INTO UserCompanyPermissions (UserId, CompanyId, PermissionCode)
                        VALUES ($user, $company, $permission);
                        """;
                    permissionCommand.Parameters.AddWithValue("$user", id.ToString("D"));
                    permissionCommand.Parameters.AddWithValue("$company", companyId.ToString("D"));
                    permissionCommand.Parameters.AddWithValue("$permission", permission);
                    await permissionCommand.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }

        await InsertAuditAsync(connection, (SqliteTransaction)transaction, actor.UserId, "UserCreated",
            $"User={username}; Level={(operational ? "Operational" : "Limited")}; Companies={companyIds.Count}", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<LocalUserAccessProfile> GetUserAccessProfileAsync(
        LocalUserSession actor, Guid userId, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        await using var connection = await OpenAsync(cancellationToken);
        await using var access = connection.CreateCommand();
        access.CommandText = """
            SELECT CompanyId, AccessLevel FROM UserCompanyAccess
            WHERE UserId = $user AND IsActive = 1;
            """;
        access.Parameters.AddWithValue("$user", userId.ToString("D"));
        var companyIds = new List<Guid>();
        var levels = new List<string>();
        await using (var reader = await access.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                companyIds.Add(Guid.Parse(reader.GetString(0)));
                levels.Add(reader.GetString(1));
            }
        }

        var permissions = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT PermissionCode FROM UserCompanyPermissions WHERE UserId = $user;";
            command.Parameters.AddWithValue("$user", userId.ToString("D"));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) permissions.Add(reader.GetString(0));
        }

        return new LocalUserAccessProfile(levels.Count > 0 && levels.All(x => x == "Operational"),
            companyIds, permissions);
    }

    public async Task<IReadOnlyList<LocalUserSummary>> GetUsersAsync(
        LocalUserSession actor, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Username, DisplayName, IsSuperAdmin, IsActive
            FROM LocalUsers ORDER BY IsSuperAdmin DESC, Username;
            """;
        var users = new List<LocalUserSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            users.Add(new LocalUserSummary(Guid.Parse(reader.GetString(0)), reader.GetString(1),
                reader.GetString(2), reader.GetInt32(3) == 1, reader.GetInt32(4) == 1));
        return users;
    }

    public async Task SetUserActiveAsync(
        LocalUserSession actor, Guid userId, bool active, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        if (userId == actor.UserId && !active)
            throw new InvalidOperationException("مدیر اصلی نمی‌تواند حساب جاری خود را مسدود کند.");
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE LocalUsers SET IsActive = $active, FailedLoginCount = 0, LockedUntilUtc = NULL WHERE Id = $id AND IsSuperAdmin = 0;";
        command.Parameters.AddWithValue("$active", active ? 1 : 0);
        command.Parameters.AddWithValue("$id", userId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await InsertAuditAsync(connection, null, actor.UserId, active ? "UserActivated" : "UserBlocked", userId.ToString("D"), cancellationToken);
    }

    public async Task ChangeOwnPasswordAsync(
        LocalUserSession actor, string currentPassword, string newPassword,
        CancellationToken cancellationToken = default)
    {
        ValidatePassword(newPassword);
        await using var connection = await OpenAsync(cancellationToken);
        string storedHash;
        string storedSalt;
        int iterations;
        await using (var read = connection.CreateCommand())
        {
            read.CommandText = """
                SELECT PasswordHash, PasswordSalt, PasswordIterations
                FROM LocalUsers WHERE Id = $id AND IsActive = 1;
                """;
            read.Parameters.AddWithValue("$id", actor.UserId.ToString("D"));
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
                throw new UnauthorizedAccessException("حساب کاربری فعال پیدا نشد.");
            storedHash = reader.GetString(0);
            storedSalt = reader.GetString(1);
            iterations = reader.GetInt32(2);
        }

        if (!VerifyPassword(currentPassword, storedSalt, storedHash, iterations))
        {
            await InsertAuditAsync(connection, null, actor.UserId, "PasswordChangeFailed", null, cancellationToken);
            throw new UnauthorizedAccessException("رمز عبور فعلی صحیح نیست.");
        }

        var (hash, salt) = HashPassword(newPassword);
        await using (var update = connection.CreateCommand())
        {
            update.CommandText = """
                UPDATE LocalUsers
                SET PasswordHash = $hash, PasswordSalt = $salt, PasswordIterations = $iterations,
                    FailedLoginCount = 0, LockedUntilUtc = NULL
                WHERE Id = $id AND IsActive = 1;
                """;
            update.Parameters.AddWithValue("$hash", hash);
            update.Parameters.AddWithValue("$salt", salt);
            update.Parameters.AddWithValue("$iterations", PasswordIterations);
            update.Parameters.AddWithValue("$id", actor.UserId.ToString("D"));
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("تغییر رمز عبور انجام نشد.");
        }
        await InsertAuditAsync(connection, null, actor.UserId, "PasswordChangedByUser", null, cancellationToken);
    }

    public async Task<LocalUserSession> RenameOwnUsernameAsync(LocalUserSession actor, string currentPassword, string newUsername, CancellationToken cancellationToken = default)
    {
        newUsername = NormalizeRequired(newUsername, "نام کاربری");
        if (newUsername.Length is < 3 or > 32 || newUsername.Any(c => !char.IsLetterOrDigit(c) && c is not '_' and not '-' and not '.'))
            throw new InvalidOperationException("نام کاربری باید ۳ تا ۳۲ نویسه و فقط شامل حروف، اعداد، نقطه، خط تیره یا زیرخط باشد.");

        await using var connection = await OpenAsync(cancellationToken);
        string storedHash, storedSalt;
        int iterations;
        await using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT PasswordHash, PasswordSalt, PasswordIterations FROM LocalUsers WHERE Id = $id AND IsActive = 1;";
            read.Parameters.AddWithValue("$id", actor.UserId.ToString("D"));
            await using var reader = await read.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken)) throw new UnauthorizedAccessException("حساب کاربری فعال پیدا نشد.");
            storedHash = reader.GetString(0); storedSalt = reader.GetString(1); iterations = reader.GetInt32(2);
        }
        if (!VerifyPassword(currentPassword, storedSalt, storedHash, iterations))
        {
            await InsertAuditAsync(connection, null, actor.UserId, "UsernameChangeFailed", "رمز عبور فعلی نادرست است.", cancellationToken);
            throw new UnauthorizedAccessException("رمز عبور فعلی صحیح نیست.");
        }
        var normalized = newUsername.ToUpperInvariant();
        await using (var exists = connection.CreateCommand())
        {
            exists.CommandText = "SELECT EXISTS(SELECT 1 FROM LocalUsers WHERE NormalizedUsername = $username AND Id <> $id);";
            exists.Parameters.AddWithValue("$username", normalized); exists.Parameters.AddWithValue("$id", actor.UserId.ToString("D"));
            if (Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken)) == 1)
                throw new InvalidOperationException("این نام کاربری قبلاً استفاده شده است.");
        }
        await using (var update = connection.CreateCommand())
        {
            update.CommandText = "UPDATE LocalUsers SET Username = $username, NormalizedUsername = $normalized WHERE Id = $id AND IsActive = 1;";
            update.Parameters.AddWithValue("$username", newUsername); update.Parameters.AddWithValue("$normalized", normalized);
            update.Parameters.AddWithValue("$id", actor.UserId.ToString("D"));
            if (await update.ExecuteNonQueryAsync(cancellationToken) != 1) throw new InvalidOperationException("تغییر نام کاربری انجام نشد.");
        }
        await InsertAuditAsync(connection, null, actor.UserId, "UsernameChangedByUser", $"نام کاربری جدید: {newUsername}", cancellationToken);
        return new LocalUserSession
        {
            UserId = actor.UserId, Username = newUsername, IsSuperAdmin = actor.IsSuperAdmin,
            IsOperational = actor.IsOperational, Permissions = actor.Permissions.ToHashSet(StringComparer.Ordinal), Company = actor.Company
        };
    }

    public async Task ChangePasswordAsync(
        LocalUserSession actor, Guid userId, string newPassword, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        ValidatePassword(newPassword);
        var (hash, salt) = HashPassword(newPassword);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE LocalUsers SET PasswordHash = $hash, PasswordSalt = $salt,
                PasswordIterations = $iterations, FailedLoginCount = 0, LockedUntilUtc = NULL
            WHERE Id = $id AND IsSuperAdmin = 0;
            """;
        command.Parameters.AddWithValue("$hash", hash);
        command.Parameters.AddWithValue("$salt", salt);
        command.Parameters.AddWithValue("$iterations", PasswordIterations);
        command.Parameters.AddWithValue("$id", userId.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken);
        await InsertAuditAsync(connection, null, actor.UserId, "UserPasswordChanged", userId.ToString("D"), cancellationToken);
    }

    public async Task UpdateUserMembershipsAsync(
        LocalUserSession actor, Guid userId, IReadOnlyCollection<Guid> companyIds,
        bool operational, IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        if (companyIds.Count == 0) throw new InvalidOperationException("حداقل یک شرکت باید انتخاب شود.");
        if (!operational && permissions.Count == 0) throw new InvalidOperationException("برای کاربر محدود حداقل یک مجوز لازم است.");

        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var deletePermissions = connection.CreateCommand())
        {
            deletePermissions.Transaction = (SqliteTransaction)transaction;
            deletePermissions.CommandText = "DELETE FROM UserCompanyPermissions WHERE UserId = $user;";
            deletePermissions.Parameters.AddWithValue("$user", userId.ToString("D"));
            await deletePermissions.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = (SqliteTransaction)transaction;
            delete.CommandText = "DELETE FROM UserCompanyAccess WHERE UserId = $user AND UserId IN (SELECT Id FROM LocalUsers WHERE IsSuperAdmin = 0);";
            delete.Parameters.AddWithValue("$user", userId.ToString("D"));
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var companyId in companyIds.Distinct())
        {
            await using var access = connection.CreateCommand();
            access.Transaction = (SqliteTransaction)transaction;
            access.CommandText = """
                INSERT INTO UserCompanyAccess (UserId, CompanyId, AccessLevel, IsActive, CreatedAtUtc)
                VALUES ($user, $company, $level, 1, $created);
                """;
            access.Parameters.AddWithValue("$user", userId.ToString("D"));
            access.Parameters.AddWithValue("$company", companyId.ToString("D"));
            access.Parameters.AddWithValue("$level", operational ? "Operational" : "Limited");
            access.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
            await access.ExecuteNonQueryAsync(cancellationToken);
            if (!operational)
            {
                foreach (var permission in permissions.Distinct().Where(CompanyPermission.Catalog.ContainsKey))
                {
                    await using var p = connection.CreateCommand();
                    p.Transaction = (SqliteTransaction)transaction;
                    p.CommandText = "INSERT INTO UserCompanyPermissions (UserId, CompanyId, PermissionCode) VALUES ($user, $company, $permission);";
                    p.Parameters.AddWithValue("$user", userId.ToString("D"));
                    p.Parameters.AddWithValue("$company", companyId.ToString("D"));
                    p.Parameters.AddWithValue("$permission", permission);
                    await p.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }
        await InsertAuditAsync(connection, (SqliteTransaction)transaction, actor.UserId, "UserMembershipsChanged", userId.ToString("D"), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<string> CreateCentralBackupAsync(
        LocalUserSession actor, string destinationPath, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        if (!File.Exists(CentralDatabasePath)) throw new FileNotFoundException("پایگاه مرکزی پیدا نشد.", CentralDatabasePath);
        var tempRoot = Path.Combine(Path.GetTempPath(), $"moadian-central-backup-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var snapshot = Path.Combine(tempRoot, "central.db");
            CopySqliteDatabase(CentralDatabasePath, snapshot);
            ValidateCentralDatabase(snapshot, validateCompanyFiles: false);

            var companyFiles = new List<string>();
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = snapshot, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT DatabaseFileName FROM Companies ORDER BY DatabaseFileName;";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var fileName = reader.GetString(0);
                    if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                        throw new InvalidDataException("نام فایل پایگاه یکی از شرکت‌ها معتبر نیست.");
                    var sourcePath = Path.Combine(CompaniesDirectory, fileName);
                    if (!File.Exists(sourcePath))
                        throw new FileNotFoundException($"پایگاه داده شرکت «{fileName}» پیدا نشد.", sourcePath);
                    var companyDirectory = Path.Combine(tempRoot, "companies");
                    Directory.CreateDirectory(companyDirectory);
                    var companySnapshot = Path.Combine(companyDirectory, fileName);
                    CopySqliteDatabase(sourcePath, companySnapshot);
                    await UpgradeCompanyDatabaseAsync(companySnapshot, cancellationToken);
                    ValidateCompanyDatabase(companySnapshot);
                    companyFiles.Add(fileName);
                }
            }

            File.WriteAllText(Path.Combine(tempRoot, "manifest.json"),
                JsonSerializer.Serialize(new CentralBackupManifest(2, 1, DateTime.UtcNow, companyFiles)));
            var fullDestination = Path.GetFullPath(destinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
            if (File.Exists(fullDestination)) File.Delete(fullDestination);
            ZipFile.CreateFromDirectory(tempRoot, fullDestination, CompressionLevel.Optimal, includeBaseDirectory: false);
            await using var auditConnection = await OpenAsync(cancellationToken);
            await InsertAuditAsync(auditConnection, null, actor.UserId, "CentralBackupCreated",
                Path.GetFileName(fullDestination), cancellationToken);
            return fullDestination;
        }
        finally { TryDeleteDirectory(tempRoot); }
    }

    public async Task<string> RestoreCentralBackupAsync(
        LocalUserSession actor, string archivePath, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        var tempRoot = Path.Combine(Path.GetTempPath(), $"moadian-central-restore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        var safetyRoot = Path.Combine(BackupsDirectory, $"central-before-restore-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}");
        Directory.CreateDirectory(safetyRoot);
        var safetyCentral = Path.Combine(safetyRoot, "central.db");
        var replacedCompanyFiles = new List<string>();
        var replacedCentral = false;
        try
        {
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                var manifestEntry = archive.GetEntry("manifest.json")
                    ?? throw new InvalidDataException("شناسنامه پشتیبان مرکزی وجود ندارد.");
                if (manifestEntry.Length <= 0 || manifestEntry.Length > 256 * 1024)
                    throw new InvalidDataException("حجم شناسنامه پشتیبان مرکزی معتبر نیست.");
                manifestEntry.ExtractToFile(Path.Combine(tempRoot, "manifest.json"), overwrite: false);
                var centralEntry = archive.GetEntry("central.db")
                    ?? throw new InvalidDataException("پایگاه مرکزی در بسته پشتیبان وجود ندارد.");
                if (centralEntry.Length <= 0 || centralEntry.Length > 2L * 1024 * 1024 * 1024)
                    throw new InvalidDataException("حجم پایگاه مرکزی در بسته پشتیبان معتبر نیست.");
                centralEntry.ExtractToFile(Path.Combine(tempRoot, "central.db"), overwrite: false);

                var manifest = JsonSerializer.Deserialize<CentralBackupManifest>(
                    File.ReadAllText(Path.Combine(tempRoot, "manifest.json")))
                    ?? throw new InvalidDataException("شناسنامه پشتیبان مرکزی قابل خواندن نیست.");
                if (manifest.SchemaVersion != 1 ||
                    manifest.FormatVersion is not (1 or 2) ||
                    (manifest.FormatVersion == 2 && (manifest.CompanyFiles is null || manifest.CompanyFiles.Count > 1000)))
                    throw new InvalidDataException("نسخه یا ساختار بسته پشتیبان مرکزی پشتیبانی نمی‌شود.");

                var manifestCompanyFiles = manifest.CompanyFiles ?? Array.Empty<string>();
                var expectedEntries = new HashSet<string>(StringComparer.Ordinal)
                {
                    "manifest.json", "central.db"
                };
                foreach (var fileName in manifestCompanyFiles)
                {
                    if (string.IsNullOrWhiteSpace(fileName) ||
                        !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                        !expectedEntries.Add($"companies/{fileName}"))
                        throw new InvalidDataException("فهرست فایل‌های شرکت‌ها در شناسنامه پشتیبان معتبر نیست.");
                    var entry = archive.GetEntry($"companies/{fileName}")
                        ?? throw new InvalidDataException($"فایل پشتیبان شرکت «{fileName}» موجود نیست.");
                    if (entry.Length <= 0 || entry.Length > 4L * 1024 * 1024 * 1024)
                        throw new InvalidDataException($"حجم فایل پشتیبان شرکت «{fileName}» معتبر نیست.");
                    var companyDirectory = Path.Combine(tempRoot, "companies");
                    Directory.CreateDirectory(companyDirectory);
                    entry.ExtractToFile(Path.Combine(companyDirectory, fileName), overwrite: false);
                }

                if (archive.Entries.Count != expectedEntries.Count ||
                    archive.Entries.Any(entry => !expectedEntries.Contains(entry.FullName)))
                    throw new InvalidDataException("بسته پشتیبان شامل فایل اضافی یا ناشناخته است.");
            }

            var restoredCentral = Path.Combine(tempRoot, "central.db");
            var restoredManifest = JsonSerializer.Deserialize<CentralBackupManifest>(
                File.ReadAllText(Path.Combine(tempRoot, "manifest.json")))!;
            ValidateCentralDatabase(restoredCentral, validateCompanyFiles: restoredManifest.FormatVersion == 1);
            var expectedCompanyFiles = new List<string>();
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = restoredCentral, Mode = SqliteOpenMode.ReadOnly, Pooling = false
            }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT DatabaseFileName FROM Companies ORDER BY DatabaseFileName;";
                using var reader = command.ExecuteReader();
                while (reader.Read()) expectedCompanyFiles.Add(reader.GetString(0));
            }

            var restoredManifestCompanyFiles = restoredManifest.CompanyFiles ?? Array.Empty<string>();
            if (restoredManifest.FormatVersion == 2)
            {
                if (!expectedCompanyFiles.OrderBy(x => x, StringComparer.Ordinal)
                        .SequenceEqual(restoredManifestCompanyFiles.OrderBy(x => x, StringComparer.Ordinal), StringComparer.Ordinal))
                    throw new InvalidDataException("فهرست شرکت‌های پایگاه مرکزی با فایل‌های همراه پشتیبان مطابقت ندارد.");

                foreach (var fileName in expectedCompanyFiles)
                {
                    var companySnapshot = Path.Combine(tempRoot, "companies", fileName);
                    // Apply supported additive migrations to the extracted working copy before
                    // validating/replacing it. The archive itself remains untouched.
                    await UpgradeCompanyDatabaseAsync(companySnapshot, cancellationToken);
                    ValidateCompanyDatabase(companySnapshot);
                }
            }
            else
            {
                expectedCompanyFiles.Clear(); // Legacy format 1 only backed up central.db; company files remain in place.
            }

            Directory.CreateDirectory(BackupsDirectory);
            if (File.Exists(CentralDatabasePath))
                CopySqliteDatabase(CentralDatabasePath, safetyCentral);
            var safetyCompanies = Path.Combine(safetyRoot, "companies");
            Directory.CreateDirectory(safetyCompanies);
            foreach (var fileName in expectedCompanyFiles)
            {
                var currentPath = Path.Combine(CompaniesDirectory, fileName);
                if (File.Exists(currentPath))
                    CopySqliteDatabase(currentPath, Path.Combine(safetyCompanies, fileName));
            }

            // Stage and replace company databases before switching the central catalog.
            foreach (var fileName in expectedCompanyFiles)
            {
                var target = Path.Combine(CompaniesDirectory, fileName);
                var staged = Path.Combine(CompaniesDirectory, $"restore-{Guid.NewGuid():N}.tmp");
                CopySqliteDatabase(Path.Combine(tempRoot, "companies", fileName), staged);
                SqliteConnection.ClearAllPools();
                if (File.Exists(target)) File.Replace(staged, target, null, ignoreMetadataErrors: true);
                else File.Move(staged, target);
                replacedCompanyFiles.Add(fileName);
            }

            var stagedCentral = Path.Combine(RootDirectory, $"central-restore-{Guid.NewGuid():N}.db");
            CopySqliteDatabase(restoredCentral, stagedCentral);
            try
            {
                PrepareCentralDatabaseForReplacement();
                if (File.Exists(CentralDatabasePath))
                    File.Replace(stagedCentral, CentralDatabasePath, null, ignoreMetadataErrors: true);
                else
                    File.Move(stagedCentral, CentralDatabasePath);
                replacedCentral = true;
                await InitializeAsync(cancellationToken);
                ValidateCentralDatabase(CentralDatabasePath, validateCompanyFiles: true);
            }
            finally { TryDelete(stagedCentral); }

            await using var auditConnection = await OpenAsync(cancellationToken);
            await InsertAuditAsync(auditConnection, null, actor.UserId, "CentralBackupRestored",
                Path.GetFileName(archivePath), cancellationToken);
            return safetyCentral;
        }
        catch
        {
            // Restore the previous company files and central catalog if any replacement failed.
            foreach (var fileName in replacedCompanyFiles)
            {
                var safetyCompany = Path.Combine(safetyRoot, "companies", fileName);
                var target = Path.Combine(CompaniesDirectory, fileName);
                if (!File.Exists(safetyCompany))
                {
                    TryDelete(target);
                    continue;
                }
                var rollback = Path.Combine(CompaniesDirectory, $"rollback-{Guid.NewGuid():N}.db");
                CopySqliteDatabase(safetyCompany, rollback);
                SqliteConnection.ClearAllPools();
                if (File.Exists(target)) File.Replace(rollback, target, null, ignoreMetadataErrors: true);
                else File.Move(rollback, target);
            }
            if (replacedCentral && File.Exists(safetyCentral))
            {
                var rollback = Path.Combine(RootDirectory, $"central-rollback-{Guid.NewGuid():N}.db");
                CopySqliteDatabase(safetyCentral, rollback);
                PrepareCentralDatabaseForReplacement();
                if (File.Exists(CentralDatabasePath)) File.Replace(rollback, CentralDatabasePath, null, ignoreMetadataErrors: true);
                else File.Move(rollback, CentralDatabasePath);
                await InitializeAsync(cancellationToken);
            }
            throw;
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
            // Keep the safety snapshot only when it contains a valid central database.
            if (!File.Exists(safetyCentral)) TryDeleteDirectory(safetyRoot);
        }
    }

    private void ValidateCentralDatabase(string path, bool validateCompanyFiles)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("فایل پایگاه مرکزی پیدا نشد.", path);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, ForeignKeys = true, Pooling = false
        }.ToString());
        connection.Open();
        using (var integrity = connection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            if (!string.Equals(Convert.ToString(integrity.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("بررسی سلامت پایگاه مرکزی ناموفق بود.");
        }
        using (var schema = connection.CreateCommand())
        {
            schema.CommandText = """
                SELECT COUNT(*) FROM sqlite_master WHERE type = 'table'
                AND name IN ('CentralSchemaVersions','LocalUsers','Companies','UserCompanyAccess','UserCompanyPermissions','SecurityAuditEvents');
                """;
            if (Convert.ToInt32(schema.ExecuteScalar()) != 6)
                throw new InvalidDataException("ساختار پایگاه مرکزی ناقص است.");
        }
        using (var foreignKeys = connection.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var violations = foreignKeys.ExecuteReader();
            if (violations.Read())
                throw new InvalidDataException("رابطه‌های پایگاه مرکزی دارای ناسازگاری هستند.");
        }
        using (var version = connection.CreateCommand())
        {
            version.CommandText = "SELECT COALESCE(MAX(Version), 0) FROM CentralSchemaVersions;";
            if (Convert.ToInt32(version.ExecuteScalar()) != 1)
                throw new InvalidDataException("نسخه ساختار پایگاه مرکزی پشتیبانی نمی‌شود.");
        }
        if (!validateCompanyFiles) return;
        using var companies = connection.CreateCommand();
        companies.CommandText = "SELECT DatabaseFileName FROM Companies;";
        using var reader = companies.ExecuteReader();
        while (reader.Read())
        {
            var fileName = reader.GetString(0);
            if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                throw new InvalidDataException("مسیر یکی از پایگاه‌های شرکت در پشتیبان مرکزی معتبر نیست.");
            var companyPath = Path.Combine(CompaniesDirectory, fileName);
            if (!File.Exists(companyPath))
                throw new InvalidDataException("پایگاه داده یکی از شرکت‌های ثبت‌شده در بسته مرکزی موجود نیست؛ بازیابی متوقف شد.");
            ValidateCompanyDatabase(companyPath);
        }
    }

    public async Task<IReadOnlyList<SecurityAuditEventSummary>> GetSecurityAuditEventsAsync(
        LocalUserSession actor, int take = 200, CancellationToken cancellationToken = default)
    {
        DemandAdministrator(actor);
        take = Math.Clamp(take, 1, 1000);
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT e.CreatedAtUtc, u.Username, e.EventType, e.Details
            FROM SecurityAuditEvents e
            LEFT JOIN LocalUsers u ON u.Id = e.ActorUserId
            ORDER BY e.CreatedAtUtc DESC LIMIT $take;
            """;
        command.Parameters.AddWithValue("$take", take);
        var events = new List<SecurityAuditEventSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            events.Add(new SecurityAuditEventSummary(DateTime.Parse(reader.GetString(0)).ToLocalTime(),
                reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));
        return events;
    }

    public async Task<(int Users, int Companies)> GetCentralCountsAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT COUNT(*) FROM LocalUsers), (SELECT COUNT(*) FROM Companies WHERE IsActive = 1);";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return (reader.GetInt32(0), reader.GetInt32(1));
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static async Task InsertCompanyAsync(
        SqliteConnection connection, SqliteTransaction transaction, Guid id, string name,
        string fileName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Companies (Id, Name, DatabaseFileName, IsActive, CreatedAtUtc)
            VALUES ($id, $name, $file, 1, $created);
            """;
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$file", fileName);
        command.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task InsertAuditAsync(
        SqliteConnection connection, SqliteTransaction? transaction, Guid? actorId,
        string eventType, string? details, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO SecurityAuditEvents (Id, ActorUserId, EventType, Details, CreatedAtUtc)
            VALUES ($id, $actor, $type, $details, $created);
            """;
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
        object actorValue = actorId.HasValue ? actorId.Value.ToString("D") : DBNull.Value;
        command.Parameters.AddWithValue("$actor", actorValue);
        command.Parameters.AddWithValue("$type", eventType);
        object detailsValue = details is null ? DBNull.Value : details;
        command.Parameters.AddWithValue("$details", detailsValue);
        command.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private void PrepareCentralDatabaseForReplacement()
    {
        if (File.Exists(CentralDatabasePath))
        {
            try
            {
                using var connection = new SqliteConnection(ConnectionString);
                connection.Open();
                using var checkpoint = connection.CreateCommand();
                checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                checkpoint.ExecuteNonQuery();
            }
            catch { }
        }
        SqliteConnection.ClearAllPools();
        TryDelete(CentralDatabasePath + "-wal");
        TryDelete(CentralDatabasePath + "-shm");
    }

    private static async Task UpgradeCompanyDatabaseAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("فایل پایگاه شرکت برای ارتقا پیدا نشد.", path);

        await using var db = MoadianDatabase.CreateContext(path);
        await MoadianDatabase.InitializeAsync(db, cancellationToken);
    }

    private static void ValidateCompanyDatabase(string path)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, ForeignKeys = true, Pooling = false
        }.ToString());
        connection.Open();
        using (var integrity = connection.CreateCommand())
        {
            integrity.CommandText = "PRAGMA integrity_check;";
            if (!string.Equals(Convert.ToString(integrity.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("بررسی سلامت پایگاه شرکت پس از انتقال ناموفق بود.");
        }
        using (var foreignKeys = connection.CreateCommand())
        {
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            using var violations = foreignKeys.ExecuteReader();
            if (violations.Read())
                throw new InvalidDataException("روابط داده‌ای پایگاه شرکت پس از انتقال ناسازگار است.");
        }
        using var version = connection.CreateCommand();
        version.CommandText = "SELECT COALESCE(MAX(\"Version\"), 0) FROM \"SchemaVersions\";";
        if (Convert.ToInt32(version.ExecuteScalar()) != 8)
            throw new InvalidDataException("نسخه ساختار پایگاه شرکت پس از انتقال با نسخه برنامه سازگار نیست.");
    }

    private static void CopySqliteDatabase(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("پایگاه داده مبدأ پیدا نشد.", sourcePath);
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
        NormalizeSqliteSnapshot(destinationPath);
    }

    private static void NormalizeSqliteSnapshot(string path)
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

    private static (string Hash, string Salt) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, PasswordIterations, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    private static bool VerifyPassword(string password, string salt, string expectedHash, int iterations)
    {
        try
        {
            var saltBytes = Convert.FromBase64String(salt);
            var expected = Convert.FromBase64String(expectedHash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password ?? string.Empty, saltBytes, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException) { return false; }
    }

    private static void ValidatePassword(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 10)
            throw new ArgumentException("رمز عبور باید حداقل ۱۰ نویسه داشته باشد.");
    }

    private static string NormalizeRequired(string value, string label)
    {
        var normalized = (value ?? string.Empty).Trim();
        if (normalized.Length == 0) throw new ArgumentException($"{label} الزامی است.");
        if (normalized.Length > 200) throw new ArgumentException($"{label} بیش از حد طولانی است.");
        return normalized;
    }

    private static void DemandAdministrator(LocalUserSession actor)
    {
        if (!actor.IsSuperAdmin) throw new UnauthorizedAccessException("فقط مدیر اصلی می‌تواند این عملیات مدیریتی را انجام دهد.");
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
