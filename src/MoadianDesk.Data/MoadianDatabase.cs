using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MoadianDesk.Core.Entities;
using MoadianDesk.Core.Formatting;

namespace MoadianDesk.Data;

public static class MoadianDatabase
{
    public const string DatabaseFileName = "moadian-desk.db";
    private static string? _activeDatabasePath;

    public static string GetLegacyDatabasePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "MoadianDesk", DatabaseFileName);
    }

    public static string GetDefaultDatabasePath() =>
        Volatile.Read(ref _activeDatabasePath) ?? GetLegacyDatabasePath();

    public static void SetActiveDatabasePath(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        Volatile.Write(ref _activeDatabasePath, fullPath);
    }

    public static void ClearActiveDatabasePath() =>
        Volatile.Write(ref _activeDatabasePath, null);

    public static MoadianDbContext CreateContext(string? databasePath = null)
    {
        var path = databasePath ?? GetDefaultDatabasePath();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var connectionString = "Data Source=" + path + ";Foreign Keys=True";
        var options = new DbContextOptionsBuilder<MoadianDbContext>().UseSqlite(connectionString).Options;
        return new MoadianDbContext(options);
    }

    /// <summary>
    /// Creates a new database when absent and applies additive, versioned schema upgrades.
    /// Existing business records are retained and assigned to their Jalali issue year.
    /// </summary>
    public static async Task InitializeAsync(MoadianDbContext db, CancellationToken cancellationToken = default)
    {
        using var accessScope = AccessControlContext.Suspend();
        await db.Database.EnsureCreatedAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "SchemaVersions" (
                "Version" INTEGER NOT NULL PRIMARY KEY,
                "AppliedAtUtc" TEXT NOT NULL
            );
            """, cancellationToken);

        var versions = await db.Database.SqlQueryRaw<int>(
            """SELECT "Version" AS "Value" FROM "SchemaVersions" ORDER BY "Version" DESC LIMIT 1""")
            .ToListAsync(cancellationToken);
        var current = versions.FirstOrDefault();

        if (current < 1)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "FinancialTransactions" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_FinancialTransactions" PRIMARY KEY,
                        "PersonId" TEXT NOT NULL, "Direction" INTEGER NOT NULL, "Method" INTEGER NOT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" > 0),
                        "TransactionDate" TEXT NOT NULL, "Description" TEXT NULL, "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "CK_FinancialTransactions_LetterOfCredit_PaymentOnly" CHECK ("Direction" <> 2 OR "Method" <> 4),
                        CONSTRAINT "FK_FinancialTransactions_Persons_PersonId"
                            FOREIGN KEY ("PersonId") REFERENCES "Persons" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_FinancialTransactions_PersonId_TransactionDate"
                        ON "FinancialTransactions" ("PersonId", "TransactionDate");
                    CREATE TABLE IF NOT EXISTS "PaymentAllocations" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_PaymentAllocations" PRIMARY KEY,
                        "FinancialTransactionId" TEXT NOT NULL, "InvoiceId" TEXT NOT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" > 0), "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_PaymentAllocations_FinancialTransactions_FinancialTransactionId"
                            FOREIGN KEY ("FinancialTransactionId") REFERENCES "FinancialTransactions" ("Id") ON DELETE RESTRICT,
                        CONSTRAINT "FK_PaymentAllocations_Invoices_InvoiceId"
                            FOREIGN KEY ("InvoiceId") REFERENCES "Invoices" ("Id") ON DELETE RESTRICT
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_PaymentAllocations_FinancialTransactionId_InvoiceId"
                        ON "PaymentAllocations" ("FinancialTransactionId", "InvoiceId");
                    CREATE TABLE IF NOT EXISTS "CheckInstruments" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_CheckInstruments" PRIMARY KEY,
                        "PersonId" TEXT NOT NULL, "Direction" INTEGER NOT NULL, "CheckNumber" TEXT NOT NULL,
                        "BankName" TEXT NULL, "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" > 0),
                        "InstrumentDate" TEXT NOT NULL, "DueDate" TEXT NOT NULL, "ClearedDate" TEXT NULL,
                        "Status" INTEGER NOT NULL, "FinancialTransactionId" TEXT NULL, "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_CheckInstruments_Persons_PersonId"
                            FOREIGN KEY ("PersonId") REFERENCES "Persons" ("Id") ON DELETE RESTRICT,
                        CONSTRAINT "FK_CheckInstruments_FinancialTransactions_FinancialTransactionId"
                            FOREIGN KEY ("FinancialTransactionId") REFERENCES "FinancialTransactions" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_CheckInstruments_PersonId_DueDate_Status"
                        ON "CheckInstruments" ("PersonId", "DueDate", "Status");
                    CREATE TABLE IF NOT EXISTS "FinancialTransactionEvents" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_FinancialTransactionEvents" PRIMARY KEY,
                        "FinancialTransactionId" TEXT NULL, "CheckInstrumentId" TEXT NULL,
                        "RelatedEventId" TEXT NULL, "EventType" INTEGER NOT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" >= 0),
                        "EffectiveDate" TEXT NULL, "Notes" TEXT NULL, "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_FinancialTransactionEvents_FinancialTransactions_FinancialTransactionId"
                            FOREIGN KEY ("FinancialTransactionId") REFERENCES "FinancialTransactions" ("Id") ON DELETE RESTRICT,
                        CONSTRAINT "FK_FinancialTransactionEvents_CheckInstruments_CheckInstrumentId"
                            FOREIGN KEY ("CheckInstrumentId") REFERENCES "CheckInstruments" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_FinancialTransactionEvents_FinancialTransactionId_CreatedAtUtc"
                        ON "FinancialTransactionEvents" ("FinancialTransactionId", "CreatedAtUtc");
                    CREATE INDEX IF NOT EXISTS "IX_FinancialTransactionEvents_CheckInstrumentId_CreatedAtUtc"
                        ON "FinancialTransactionEvents" ("CheckInstrumentId", "CreatedAtUtc");
                    CREATE TRIGGER IF NOT EXISTS "TR_PaymentAllocations_Validate"
                    BEFORE INSERT ON "PaymentAllocations"
                    BEGIN
                        SELECT CASE WHEN NOT EXISTS (
                            SELECT 1 FROM "FinancialTransactions" t JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId" AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1) OR (t."Direction" = 2 AND i."Direction" = 2))
                        ) THEN RAISE(ABORT, 'Allocation party or direction mismatch') END;
                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId"), 0) + NEW."AmountRial"
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions" WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;
                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "InvoiceId" = NEW."InvoiceId"), 0) + NEW."AmountRial"
                        ) > (SELECT "InternalBalanceRial" FROM "Invoices" WHERE "Id" = NEW."InvoiceId")
                        THEN RAISE(ABORT, 'Allocation exceeds invoice internal balance') END;
                    END;
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 2)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "FiscalYears" (
                        "JalaliYear" INTEGER NOT NULL CONSTRAINT "PK_FiscalYears" PRIMARY KEY,
                        "Title" TEXT NOT NULL,
                        "StartDate" TEXT NOT NULL,
                        "EndDate" TEXT NOT NULL
                    );
                    """, cancellationToken);

                if (!await HasColumnAsync(db, "Invoices", "FiscalYearJalaliYear", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""
                        ALTER TABLE "Invoices" ADD COLUMN "FiscalYearJalaliYear" INTEGER NULL
                        REFERENCES "FiscalYears" ("JalaliYear") ON DELETE RESTRICT;
                        """, cancellationToken);
                if (!await HasColumnAsync(db, "Invoices", "FiscalQuarter", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync(
                        """ALTER TABLE "Invoices" ADD COLUMN "FiscalQuarter" INTEGER NULL;""", cancellationToken);
                if (!await HasColumnAsync(db, "ImportBatches", "FiscalYearJalaliYear", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""
                        ALTER TABLE "ImportBatches" ADD COLUMN "FiscalYearJalaliYear" INTEGER NULL
                        REFERENCES "FiscalYears" ("JalaliYear") ON DELETE RESTRICT;
                        """, cancellationToken);
                if (!await HasColumnAsync(db, "ImportBatches", "FiscalQuarter", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync(
                        """ALTER TABLE "ImportBatches" ADD COLUMN "FiscalQuarter" INTEGER NULL;""", cancellationToken);

                await BackfillFiscalYearsAsync(db, cancellationToken);
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE INDEX IF NOT EXISTS "IX_Invoices_FiscalYearJalaliYear_FiscalQuarter"
                    ON "Invoices" ("FiscalYearJalaliYear", "FiscalQuarter");
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (2, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 3)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    DROP TRIGGER IF EXISTS "TR_PaymentAllocations_Validate";
                    CREATE TRIGGER "TR_PaymentAllocations_Validate"
                    BEFORE INSERT ON "PaymentAllocations"
                    BEGIN
                        SELECT CASE WHEN NOT EXISTS (
                            SELECT 1 FROM "FinancialTransactions" t JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId" AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1) OR (t."Direction" = 2 AND i."Direction" = 2))
                              AND i."IsEligibleForDefinitiveBalance" = 1 AND i."IsRejected" = 0
                              AND i."IsVoided" = 0 AND i."IsAwaitingResponse" = 0
                        ) THEN RAISE(ABORT, 'Allocation party, direction, or invoice status mismatch') END;
                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId"), 0) + NEW."AmountRial"
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions" WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;
                        SELECT CASE WHEN NEW."AmountRial" >
                            (SELECT "InternalBalanceRial" FROM "Invoices" WHERE "Id" = NEW."InvoiceId")
                        THEN RAISE(ABORT, 'Allocation exceeds remaining invoice balance') END;
                    END;

                    CREATE TRIGGER "TR_PaymentAllocations_ValidateUpdate"
                    BEFORE UPDATE ON "PaymentAllocations"
                    BEGIN
                        SELECT CASE WHEN NOT EXISTS (
                            SELECT 1 FROM "FinancialTransactions" t JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId" AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1) OR (t."Direction" = 2 AND i."Direction" = 2))
                              AND i."IsEligibleForDefinitiveBalance" = 1 AND i."IsRejected" = 0
                              AND i."IsVoided" = 0 AND i."IsAwaitingResponse" = 0
                        ) THEN RAISE(ABORT, 'Allocation party, direction, or invoice status mismatch') END;
                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId" AND "Id" <> NEW."Id"), 0) + NEW."AmountRial"
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions" WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;
                        SELECT CASE WHEN NEW."AmountRial" >
                            (SELECT "InternalBalanceRial" FROM "Invoices" WHERE "Id" = NEW."InvoiceId")
                        THEN RAISE(ABORT, 'Allocation exceeds remaining invoice balance') END;
                    END;

                    CREATE INDEX IF NOT EXISTS "IX_PaymentAllocations_InvoiceId"
                        ON "PaymentAllocations" ("InvoiceId");
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (3, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 4)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                if (!await HasColumnAsync(db, "CheckInstruments", "SayadIdentifier", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CheckInstruments" ADD COLUMN "SayadIdentifier" TEXT NULL;""", cancellationToken);
                if (!await HasColumnAsync(db, "CheckInstruments", "BranchName", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CheckInstruments" ADD COLUMN "BranchName" TEXT NULL;""", cancellationToken);
                if (!await HasColumnAsync(db, "CheckInstruments", "AccountHolder", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "CheckInstruments" ADD COLUMN "AccountHolder" TEXT NULL;""", cancellationToken);
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (4, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 5)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await ReverseLegacyBouncedCheckAllocationsAsync(db, cancellationToken);
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (5, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 6)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                if (!await HasColumnAsync(db, "PaymentAllocations", "SystemStatus", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "PaymentAllocations" ADD COLUMN "SystemStatus" INTEGER NOT NULL DEFAULT 1;""", cancellationToken);
                if (!await HasColumnAsync(db, "PaymentAllocations", "StatusChangedAtUtc", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "PaymentAllocations" ADD COLUMN "StatusChangedAtUtc" TEXT NOT NULL DEFAULT '2000-01-01T00:00:00Z';""", cancellationToken);
                if (!await HasColumnAsync(db, "PaymentAllocations", "IsFinanciallyReversed", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "PaymentAllocations" ADD COLUMN "IsFinanciallyReversed" INTEGER NOT NULL DEFAULT 0;""", cancellationToken);
                await db.Database.ExecuteSqlRawAsync("""
                    -- Historical allocations have no recorded system response. Restore their former
                    -- balance deductions and move them to Pending so users can classify each one.
                    UPDATE "Invoices"
                    SET "InternalBalanceRial" = "InternalBalanceRial" + COALESCE((
                        SELECT SUM(a."AmountRial") FROM "PaymentAllocations" a
                        WHERE a."InvoiceId" = "Invoices"."Id" AND a."IsFinanciallyReversed" = 0
                    ), 0)
                    WHERE EXISTS (
                        SELECT 1 FROM "PaymentAllocations" a
                        WHERE a."InvoiceId" = "Invoices"."Id" AND a."IsFinanciallyReversed" = 0
                    );
                    UPDATE "PaymentAllocations"
                    SET "StatusChangedAtUtc" = "CreatedAtUtc", "SystemStatus" = 1;

                    DROP INDEX IF EXISTS "IX_PaymentAllocations_FinancialTransactionId_InvoiceId";
                    CREATE INDEX IF NOT EXISTS "IX_PaymentAllocations_FinancialTransactionId_InvoiceId"
                        ON "PaymentAllocations" ("FinancialTransactionId", "InvoiceId");
                    CREATE INDEX IF NOT EXISTS "IX_PaymentAllocations_InvoiceId_SystemStatus_IsFinanciallyReversed"
                        ON "PaymentAllocations" ("InvoiceId", "SystemStatus", "IsFinanciallyReversed");
                    CREATE TABLE IF NOT EXISTS "PaymentAllocationStatusHistory" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_PaymentAllocationStatusHistory" PRIMARY KEY,
                        "PaymentAllocationId" TEXT NOT NULL,
                        "PreviousStatus" INTEGER NULL,
                        "NewStatus" INTEGER NOT NULL,
                        "Notes" TEXT NULL,
                        "ChangedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_PaymentAllocationStatusHistory_PaymentAllocations_PaymentAllocationId"
                            FOREIGN KEY ("PaymentAllocationId") REFERENCES "PaymentAllocations" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_PaymentAllocationStatusHistory_PaymentAllocationId_ChangedAtUtc"
                        ON "PaymentAllocationStatusHistory" ("PaymentAllocationId", "ChangedAtUtc");
                    DROP TRIGGER IF EXISTS "TR_PaymentAllocations_ValidateUpdate";
                    CREATE TRIGGER "TR_PaymentAllocations_ValidateUpdate"
                    BEFORE UPDATE ON "PaymentAllocations"
                    BEGIN
                        SELECT CASE WHEN NOT EXISTS (
                            SELECT 1 FROM "FinancialTransactions" t JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId" AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1) OR (t."Direction" = 2 AND i."Direction" = 2))
                        ) THEN RAISE(ABORT, 'Allocation party or direction mismatch') END;
                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId" AND "Id" <> NEW."Id"), 0) + NEW."AmountRial"
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions" WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;
                    END;
                    INSERT INTO "PaymentAllocationStatusHistory" ("Id", "PaymentAllocationId", "PreviousStatus", "NewStatus", "Notes", "ChangedAtUtc")
                    SELECT lower(hex(randomblob(16))), "Id", NULL, 1,
                        'وضعیت واکنش این تخصیص از سوابق قبلی مشخص نیست؛ برای تعیین وضعیت توسط کاربر در انتظار واکنش قرار گرفت.', "StatusChangedAtUtc"
                    FROM "PaymentAllocations"
                    WHERE NOT EXISTS (SELECT 1 FROM "PaymentAllocationStatusHistory" h WHERE h."PaymentAllocationId" = "PaymentAllocations"."Id");
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (6, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 7)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    DROP TRIGGER IF EXISTS "TR_PaymentAllocations_Validate";
                    CREATE TRIGGER "TR_PaymentAllocations_Validate"
                    BEFORE INSERT ON "PaymentAllocations"
                    BEGIN
                        SELECT CASE WHEN NOT EXISTS (
                            SELECT 1 FROM "FinancialTransactions" t JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId" AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1) OR (t."Direction" = 2 AND i."Direction" = 2))
                              AND i."IsEligibleForDefinitiveBalance" = 1 AND i."IsRejected" = 0
                              AND i."IsVoided" = 0 AND i."IsAwaitingResponse" = 0
                        ) THEN RAISE(ABORT, 'Allocation party, direction, or invoice status mismatch') END;

                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId"
                                        AND "SystemStatus" <> 3 AND "IsFinanciallyReversed" = 0), 0)
                            + CASE WHEN NEW."SystemStatus" <> 3 AND NEW."IsFinanciallyReversed" = 0
                                   THEN NEW."AmountRial" ELSE 0 END
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions" WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;

                        SELECT CASE WHEN NEW."SystemStatus" = 1 AND NEW."IsFinanciallyReversed" = 0 AND
                            NEW."AmountRial" > (
                                (SELECT "InternalBalanceRial" FROM "Invoices" WHERE "Id" = NEW."InvoiceId") -
                                COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                          WHERE "InvoiceId" = NEW."InvoiceId" AND "SystemStatus" = 1
                                            AND "IsFinanciallyReversed" = 0), 0)
                            )
                        THEN RAISE(ABORT, 'Allocation exceeds remaining invoice balance') END;
                    END;

                    DROP TRIGGER IF EXISTS "TR_PaymentAllocations_ValidateUpdate";
                    CREATE TRIGGER "TR_PaymentAllocations_ValidateUpdate"
                    BEFORE UPDATE ON "PaymentAllocations"
                    BEGIN
                        SELECT CASE WHEN NOT EXISTS (
                            SELECT 1 FROM "FinancialTransactions" t JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId" AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1) OR (t."Direction" = 2 AND i."Direction" = 2))
                        ) THEN RAISE(ABORT, 'Allocation party or direction mismatch') END;

                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId"
                                        AND "Id" <> NEW."Id" AND "SystemStatus" <> 3
                                        AND "IsFinanciallyReversed" = 0), 0)
                            + CASE WHEN NEW."SystemStatus" <> 3 AND NEW."IsFinanciallyReversed" = 0
                                   THEN NEW."AmountRial" ELSE 0 END
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions" WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;

                        SELECT CASE WHEN NEW."SystemStatus" = 1 AND NEW."IsFinanciallyReversed" = 0 AND
                            NEW."AmountRial" > (
                                (SELECT "InternalBalanceRial" FROM "Invoices" WHERE "Id" = NEW."InvoiceId") -
                                COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                          WHERE "InvoiceId" = NEW."InvoiceId" AND "Id" <> NEW."Id"
                                            AND "SystemStatus" = 1 AND "IsFinanciallyReversed" = 0), 0)
                            )
                        THEN RAISE(ABORT, 'Allocation exceeds remaining invoice balance') END;
                    END;

                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (7, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }

        if (current < 8)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                if (!await HasColumnAsync(db, "Invoices", "BaseAmountRial", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync(
                        """ALTER TABLE "Invoices" ADD COLUMN "BaseAmountRial" INTEGER NOT NULL DEFAULT 0;""", cancellationToken);
                if (!await HasColumnAsync(db, "Invoices", "VatAmountRial", cancellationToken))
                    await db.Database.ExecuteSqlRawAsync(
                        """ALTER TABLE "Invoices" ADD COLUMN "VatAmountRial" INTEGER NOT NULL DEFAULT 0;""", cancellationToken);

                var legacyInvoices = await db.Invoices
                    .Where(x => x.BaseAmountRial == 0 && x.TotalAmountRial > 0)
                    .ToListAsync(cancellationToken);
                foreach (var invoice in legacyInvoices)
                {
                    var (baseAmount, vatAmount) = ReadLegacyTaxAmounts(invoice.RawRowJson);
                    if (baseAmount.HasValue && vatAmount.HasValue &&
                        (decimal)baseAmount.Value + vatAmount.Value == invoice.TotalAmountRial)
                    {
                        invoice.BaseAmountRial = baseAmount.Value;
                        invoice.VatAmountRial = vatAmount.Value;
                    }
                    else
                    {
                        // No source columns were retained for this legacy invoice.
                        // Preserve its total without inventing a VAT rate.
                        invoice.BaseAmountRial = invoice.TotalAmountRial;
                        invoice.VatAmountRial = 0;
                    }
                }
                await db.SaveChangesAsync(cancellationToken);
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT INTO "SchemaVersions" ("Version", "AppliedAtUtc")
                    VALUES (8, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """, cancellationToken);
                await db.Database.CommitTransactionAsync(cancellationToken);
            }
            catch
            {
                await db.Database.RollbackTransactionAsync(cancellationToken);
                throw;
            }
        }
    }

    private static (long? BaseAmount, long? VatAmount) ReadLegacyTaxAmounts(string? rawRowJson)
    {
        if (string.IsNullOrWhiteSpace(rawRowJson)) return (null, null);
        try
        {
            using var document = JsonDocument.Parse(rawRowJson);
            long? baseAmount = null;
            long? vatAmount = null;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var separator = property.Name.IndexOf(':');
                var header = separator >= 0 ? property.Name[(separator + 1)..] : property.Name;
                if (property.Value.ValueKind != JsonValueKind.String) continue;
                var rawValue = property.Value.GetString();
                if (header.Contains("مجموع بهای کالا و خدمات", StringComparison.Ordinal) &&
                    header.Contains("بدون مالیات", StringComparison.Ordinal) &&
                    TryParseStoredRial(rawValue, out var parsedBase))
                    baseAmount = parsedBase;
                else if (header.Contains("مالیات بر ارزش افزوده", StringComparison.Ordinal) &&
                         TryParseStoredRial(rawValue, out var parsedVat))
                    vatAmount = parsedVat;
            }
            return (baseAmount, vatAmount);
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }

    private static bool TryParseStoredRial(string? value, out long amount)
    {
        amount = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var digits = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character is >= '۰' and <= '۹') digits.Append((char)('0' + character - '۰'));
            else if (character is >= '٠' and <= '٩') digits.Append((char)('0' + character - '٠'));
            else if (character is >= '0' and <= '9' || character == '-') digits.Append(character);
        }
        return long.TryParse(digits.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out amount);
    }

    private static async Task ReverseLegacyBouncedCheckAllocationsAsync(
        MoadianDbContext db, CancellationToken cancellationToken)
    {
        var bouncedChecks = await db.CheckInstruments
            .Where(x => x.Status == CheckStatus.Bounced && x.FinancialTransactionId.HasValue)
            .ToListAsync(cancellationToken);

        foreach (var check in bouncedChecks)
        {
            var financialTransactionId = check.FinancialTransactionId!.Value;
            var allocations = await db.PaymentAllocations
                .Include(x => x.Invoice)
                .Where(x => x.FinancialTransactionId == financialTransactionId)
                .ToListAsync(cancellationToken);

            foreach (var allocation in allocations)
            {
                allocation.Invoice.InternalBalanceRial += allocation.AmountRial;
                db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
                {
                    FinancialTransactionId = financialTransactionId,
                    CheckInstrumentId = check.Id,
                    EventType = FinancialEventType.AllocationReversed,
                    AmountRial = allocation.AmountRial,
                    EffectiveDate = check.ClearedDate,
                    Notes = $"اصلاح خودکار تخصیص صورتحساب {allocation.Invoice.TaxInvoiceNumber} برای چک برگشتی"
                });
            }

            if (allocations.Count > 0)
                db.PaymentAllocations.RemoveRange(allocations);

            var hasReversalEvent = await db.FinancialTransactionEvents.AnyAsync(x =>
                x.CheckInstrumentId == check.Id && x.EventType == FinancialEventType.Reversed,
                cancellationToken);
            if (!hasReversalEvent)
            {
                db.FinancialTransactionEvents.Add(new FinancialTransactionEvent
                {
                    FinancialTransactionId = financialTransactionId,
                    CheckInstrumentId = check.Id,
                    EventType = FinancialEventType.Reversed,
                    AmountRial = check.AmountRial,
                    EffectiveDate = check.ClearedDate,
                    Notes = "اصلاح خودکار اثر مالی چک برگشتی"
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<bool> HasColumnAsync(
        MoadianDbContext db, string table, string column, CancellationToken cancellationToken)
    {
        var sql = (table, column) switch
        {
            ("Invoices", "FiscalYearJalaliYear") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('Invoices') WHERE name = 'FiscalYearJalaliYear'""",
            ("Invoices", "FiscalQuarter") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('Invoices') WHERE name = 'FiscalQuarter'""",
            ("Invoices", "BaseAmountRial") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('Invoices') WHERE name = 'BaseAmountRial'""",
            ("Invoices", "VatAmountRial") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('Invoices') WHERE name = 'VatAmountRial'""",
            ("ImportBatches", "FiscalYearJalaliYear") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('ImportBatches') WHERE name = 'FiscalYearJalaliYear'""",
            ("ImportBatches", "FiscalQuarter") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('ImportBatches') WHERE name = 'FiscalQuarter'""",
            ("CheckInstruments", "SayadIdentifier") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('CheckInstruments') WHERE name = 'SayadIdentifier'""",
            ("CheckInstruments", "BranchName") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('CheckInstruments') WHERE name = 'BranchName'""",
            ("CheckInstruments", "AccountHolder") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('CheckInstruments') WHERE name = 'AccountHolder'""",
            ("PaymentAllocations", "SystemStatus") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('PaymentAllocations') WHERE name = 'SystemStatus'""",
            ("PaymentAllocations", "StatusChangedAtUtc") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('PaymentAllocations') WHERE name = 'StatusChangedAtUtc'""",
            ("PaymentAllocations", "IsFinanciallyReversed") =>
                """SELECT COUNT(*) AS "Value" FROM pragma_table_info('PaymentAllocations') WHERE name = 'IsFinanciallyReversed'""",
            _ => throw new ArgumentOutOfRangeException(nameof(column))
        };
        var rows = await db.Database.SqlQueryRaw<int>(sql).ToListAsync(cancellationToken);
        return rows.FirstOrDefault() > 0;
    }

    private static async Task BackfillFiscalYearsAsync(
        MoadianDbContext db, CancellationToken cancellationToken)
    {
        var invoices = await db.Invoices.Where(x => x.IssueDate != null).ToListAsync(cancellationToken);
        var knownYears = await db.FiscalYears.Select(x => x.JalaliYear).ToListAsync(cancellationToken);
        var yearSet = knownYears.ToHashSet();

        foreach (var invoice in invoices)
        {
            var (year, quarter) = JalaliFiscalCalendar.GetPeriod(invoice.IssueDate!.Value);
            if (invoice.FiscalYearJalaliYear != year || invoice.FiscalQuarter != quarter)
            {
                invoice.FiscalYearJalaliYear = year;
                invoice.FiscalQuarter = quarter;
            }
            if (yearSet.Add(year))
            {
                var range = JalaliFiscalCalendar.GetRange(year);
                db.FiscalYears.Add(new FiscalYear
                {
                    JalaliYear = year,
                    Title = JalaliFiscalCalendar.GetTitle(year),
                    StartDate = range.Start,
                    EndDate = range.End
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var batches = await db.ImportBatches.Include(x => x.Invoices).ToListAsync(cancellationToken);
        foreach (var batch in batches)
        {
            var periods = batch.Invoices
                .Where(x => x.FiscalYearJalaliYear.HasValue && x.FiscalQuarter.HasValue)
                .Select(x => (Year: x.FiscalYearJalaliYear!.Value, Quarter: x.FiscalQuarter!.Value))
                .Distinct().ToList();
            if (periods.Count == 1)
            {
                batch.FiscalYearJalaliYear = periods[0].Year;
                batch.FiscalQuarter = periods[0].Quarter;
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
