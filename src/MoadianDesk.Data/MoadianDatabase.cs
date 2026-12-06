using Microsoft.EntityFrameworkCore;

namespace MoadianDesk.Data;

public static class MoadianDatabase
{
    public const string DatabaseFileName = "moadian-desk.db";
    private const int CurrentSchemaVersion = 1;

    public static string GetDefaultDatabasePath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "MoadianDesk", DatabaseFileName);
    }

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
    /// Creates a new database when absent and applies additive, versioned schema upgrades
    /// to existing databases. Existing user tables and rows are never dropped or rebuilt.
    /// </summary>
    public static async Task InitializeAsync(MoadianDbContext db, CancellationToken cancellationToken = default)
    {
        await db.Database.EnsureCreatedAsync(cancellationToken);

        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "SchemaVersions" (
                "Version" INTEGER NOT NULL PRIMARY KEY,
                "AppliedAtUtc" TEXT NOT NULL
            );
            """, cancellationToken);

        var applied = await db.Database.SqlQueryRaw<int>(
            """SELECT "Version" AS "Value" FROM "SchemaVersions" ORDER BY "Version" DESC LIMIT 1""")
            .ToListAsync(cancellationToken);
        var current = applied.FirstOrDefault();

        if (current < 1)
        {
            await db.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TABLE IF NOT EXISTS "FinancialTransactions" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_FinancialTransactions" PRIMARY KEY,
                        "PersonId" TEXT NOT NULL,
                        "Direction" INTEGER NOT NULL,
                        "Method" INTEGER NOT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" > 0),
                        "TransactionDate" TEXT NOT NULL,
                        "Description" TEXT NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "CK_FinancialTransactions_LetterOfCredit_PaymentOnly" CHECK ("Direction" <> 2 OR "Method" <> 4),
                        CONSTRAINT "FK_FinancialTransactions_Persons_PersonId"
                            FOREIGN KEY ("PersonId") REFERENCES "Persons" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_FinancialTransactions_PersonId_TransactionDate"
                        ON "FinancialTransactions" ("PersonId", "TransactionDate");

                    CREATE TABLE IF NOT EXISTS "PaymentAllocations" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_PaymentAllocations" PRIMARY KEY,
                        "FinancialTransactionId" TEXT NOT NULL,
                        "InvoiceId" TEXT NOT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" > 0),
                        "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_PaymentAllocations_FinancialTransactions_FinancialTransactionId"
                            FOREIGN KEY ("FinancialTransactionId") REFERENCES "FinancialTransactions" ("Id") ON DELETE RESTRICT,
                        CONSTRAINT "FK_PaymentAllocations_Invoices_InvoiceId"
                            FOREIGN KEY ("InvoiceId") REFERENCES "Invoices" ("Id") ON DELETE RESTRICT
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS "IX_PaymentAllocations_FinancialTransactionId_InvoiceId"
                        ON "PaymentAllocations" ("FinancialTransactionId", "InvoiceId");

                    CREATE TABLE IF NOT EXISTS "CheckInstruments" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_CheckInstruments" PRIMARY KEY,
                        "PersonId" TEXT NOT NULL,
                        "Direction" INTEGER NOT NULL,
                        "CheckNumber" TEXT NOT NULL,
                        "BankName" TEXT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" > 0),
                        "InstrumentDate" TEXT NOT NULL,
                        "DueDate" TEXT NOT NULL,
                        "ClearedDate" TEXT NULL,
                        "Status" INTEGER NOT NULL,
                        "FinancialTransactionId" TEXT NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
                        CONSTRAINT "FK_CheckInstruments_Persons_PersonId"
                            FOREIGN KEY ("PersonId") REFERENCES "Persons" ("Id") ON DELETE RESTRICT,
                        CONSTRAINT "FK_CheckInstruments_FinancialTransactions_FinancialTransactionId"
                            FOREIGN KEY ("FinancialTransactionId") REFERENCES "FinancialTransactions" ("Id") ON DELETE RESTRICT
                    );
                    CREATE INDEX IF NOT EXISTS "IX_CheckInstruments_PersonId_DueDate_Status"
                        ON "CheckInstruments" ("PersonId", "DueDate", "Status");

                    CREATE TABLE IF NOT EXISTS "FinancialTransactionEvents" (
                        "Id" TEXT NOT NULL CONSTRAINT "PK_FinancialTransactionEvents" PRIMARY KEY,
                        "FinancialTransactionId" TEXT NULL,
                        "CheckInstrumentId" TEXT NULL,
                        "RelatedEventId" TEXT NULL,
                        "EventType" INTEGER NOT NULL,
                        "AmountRial" INTEGER NOT NULL CHECK ("AmountRial" >= 0),
                        "EffectiveDate" TEXT NULL,
                        "Notes" TEXT NULL,
                        "CreatedAtUtc" TEXT NOT NULL,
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
                            SELECT 1
                            FROM "FinancialTransactions" t
                            JOIN "Invoices" i ON i."Id" = NEW."InvoiceId"
                            WHERE t."Id" = NEW."FinancialTransactionId"
                              AND t."PersonId" = i."PersonId"
                              AND ((t."Direction" = 1 AND i."Direction" = 1)
                                OR (t."Direction" = 2 AND i."Direction" = 2))
                        ) THEN RAISE(ABORT, 'Allocation party or direction mismatch') END;

                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "FinancialTransactionId" = NEW."FinancialTransactionId"), 0)
                            + NEW."AmountRial"
                        ) > (SELECT "AmountRial" FROM "FinancialTransactions"
                             WHERE "Id" = NEW."FinancialTransactionId")
                        THEN RAISE(ABORT, 'Allocation exceeds transaction amount') END;

                        SELECT CASE WHEN (
                            COALESCE((SELECT SUM("AmountRial") FROM "PaymentAllocations"
                                      WHERE "InvoiceId" = NEW."InvoiceId"), 0)
                            + NEW."AmountRial"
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
    }
}
