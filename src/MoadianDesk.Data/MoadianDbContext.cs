using MoadianDesk.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace MoadianDesk.Data;

public sealed class MoadianDbContext(DbContextOptions<MoadianDbContext> options) : DbContext(options)
{
    public DbSet<Person> Persons => Set<Person>();
    public DbSet<PersonIdentifier> PersonIdentifiers => Set<PersonIdentifier>();
    public DbSet<PersonRole> PersonRoles => Set<PersonRole>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceReference> InvoiceReferences => Set<InvoiceReference>();
    public DbSet<InvoiceChangeHistory> InvoiceChangeHistory => Set<InvoiceChangeHistory>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<FiscalYear> FiscalYears => Set<FiscalYear>();
    public DbSet<FinancialTransaction> FinancialTransactions => Set<FinancialTransaction>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<PaymentAllocationStatusHistory> PaymentAllocationStatusHistory => Set<PaymentAllocationStatusHistory>();
    public DbSet<CheckInstrument> CheckInstruments => Set<CheckInstrument>();
    public DbSet<FinancialTransactionEvent> FinancialTransactionEvents => Set<FinancialTransactionEvent>();

    public override int SaveChanges()
    {
        EnforceWritePermissions();
        return base.SaveChanges();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnforceWritePermissions();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        EnforceWritePermissions();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnforceWritePermissions();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void EnforceWritePermissions()
    {
        var changedCheckEntries = ChangeTracker.Entries<CheckInstrument>()
            .Where(x => x.State == EntityState.Modified).ToList();
        var changedCheckIds = changedCheckEntries.Select(x => x.Entity.Id).ToHashSet();
        var checkTransactionIds = changedCheckEntries
            .Where(x => x.Property(c => c.Status).IsModified &&
                        (x.Entity.Status is CheckStatus.Cleared or CheckStatus.Bounced or CheckStatus.Cancelled) &&
                        x.Entity.FinancialTransactionId.HasValue)
            .Select(x => x.Entity.FinancialTransactionId!.Value).ToHashSet();

        var changedAllocations = ChangeTracker.Entries<PaymentAllocation>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
        var allocationIds = changedAllocations.Select(x => x.Entity.Id).ToHashSet();
        var allocationTransactionIds = changedAllocations.Select(x => x.Entity.FinancialTransactionId).ToHashSet();
        var allocationInvoiceIds = changedAllocations.Select(x => x.Entity.InvoiceId).ToHashSet();

        var voidTransactionIds = ChangeTracker.Entries<FinancialTransactionEvent>()
            .Where(x => (x.State is EntityState.Added or EntityState.Modified) &&
                        x.Entity.EventType == FinancialEventType.Reversed &&
                        x.Entity.Notes != null && x.Entity.Notes.StartsWith("ابطال عملیات مالی") &&
                        x.Entity.FinancialTransactionId.HasValue)
            .Select(x => x.Entity.FinancialTransactionId!.Value).ToHashSet();
        var voidInvoiceIds = changedAllocations
            .Where(x => voidTransactionIds.Contains(x.Entity.FinancialTransactionId))
            .Select(x => x.Entity.InvoiceId).ToHashSet();
        var checkInvoiceIds = changedAllocations
            .Where(x => checkTransactionIds.Contains(x.Entity.FinancialTransactionId))
            .Select(x => x.Entity.InvoiceId).ToHashSet();

        foreach (var entry in ChangeTracker.Entries()
                     .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            var isBalanceOnlyInvoiceChange = entry.Entity is Invoice &&
                entry.Properties.Where(x => x.IsModified).All(x => x.Metadata.Name == nameof(Invoice.InternalBalanceRial));

            var isCheckLifecycleMutation = entry.Entity switch
            {
                FinancialTransaction transaction => checkTransactionIds.Contains(transaction.Id),
                PaymentAllocation allocation => checkTransactionIds.Contains(allocation.FinancialTransactionId),
                PaymentAllocationStatusHistory history => ChangeTracker.Entries<PaymentAllocation>()
                    .Any(x => x.Entity.Id == history.PaymentAllocationId &&
                              checkTransactionIds.Contains(x.Entity.FinancialTransactionId)),
                FinancialTransactionEvent transactionEvent =>
                    (transactionEvent.FinancialTransactionId.HasValue &&
                     checkTransactionIds.Contains(transactionEvent.FinancialTransactionId.Value)) ||
                    (transactionEvent.CheckInstrumentId.HasValue &&
                     changedCheckIds.Contains(transactionEvent.CheckInstrumentId.Value)),
                Invoice invoice => isBalanceOnlyInvoiceChange && checkInvoiceIds.Contains(invoice.Id),
                _ => false
            };

            var isVoidLifecycleMutation = entry.Entity switch
            {
                PaymentAllocation allocation => voidTransactionIds.Contains(allocation.FinancialTransactionId),
                PaymentAllocationStatusHistory history => ChangeTracker.Entries<PaymentAllocation>()
                    .Any(x => x.Entity.Id == history.PaymentAllocationId &&
                              voidTransactionIds.Contains(x.Entity.FinancialTransactionId)),
                FinancialTransactionEvent transactionEvent => transactionEvent.FinancialTransactionId.HasValue &&
                    voidTransactionIds.Contains(transactionEvent.FinancialTransactionId.Value),
                Invoice invoice => isBalanceOnlyInvoiceChange && voidInvoiceIds.Contains(invoice.Id),
                _ => false
            };

            var isAllocationMutation = entry.Entity switch
            {
                PaymentAllocation => true,
                PaymentAllocationStatusHistory history => allocationIds.Contains(history.PaymentAllocationId),
                FinancialTransactionEvent transactionEvent => transactionEvent.EventType != FinancialEventType.Created &&
                    transactionEvent.FinancialTransactionId.HasValue &&
                    allocationTransactionIds.Contains(transactionEvent.FinancialTransactionId.Value),
                Invoice invoice => isBalanceOnlyInvoiceChange && allocationInvoiceIds.Contains(invoice.Id),
                _ => false
            };

            AccessControlContext.DemandForEntity(
                entry.Entity, entry.State, isCheckLifecycleMutation, isVoidLifecycleMutation, isAllocationMutation);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<FiscalYear>(e =>
        {
            e.ToTable("FiscalYears");
            e.HasKey(x => x.JalaliYear);
            e.Property(x => x.Title).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.StartDate);
        });
        modelBuilder.Entity<Person>(e => { e.ToTable("Persons"); e.HasKey(x => x.Id); e.Property(x => x.DisplayName).HasMaxLength(300).IsRequired(); e.Property(x => x.LegalName).HasMaxLength(300); e.Property(x => x.EconomicName).HasMaxLength(300); e.Property(x => x.PhoneNumber).HasMaxLength(40); e.Property(x => x.PostalCode).HasMaxLength(20); e.Property(x => x.Address).HasMaxLength(1000); e.Property(x => x.Description).HasMaxLength(2000); e.HasIndex(x => x.DisplayName); });
        modelBuilder.Entity<PersonIdentifier>(e => { e.ToTable("PersonIdentifiers"); e.HasKey(x => x.Id); e.Property(x => x.Value).HasMaxLength(100).IsRequired(); e.Property(x => x.NormalizedValue).HasMaxLength(100).IsRequired(); e.HasIndex(x => new { x.Type, x.NormalizedValue }).IsUnique(); e.HasOne(x => x.Person).WithMany(x => x.Identifiers).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade); });
        modelBuilder.Entity<PersonRole>(e => { e.ToTable("PersonRoles"); e.HasKey(x => x.Id); e.HasIndex(x => new { x.PersonId, x.Role }).IsUnique(); e.HasOne(x => x.Person).WithMany(x => x.Roles).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade); });
        modelBuilder.Entity<Invoice>(e => { e.ToTable("Invoices"); e.HasKey(x => x.Id); e.Property(x => x.TaxInvoiceNumber).HasMaxLength(100).IsRequired(); e.Property(x => x.SettlementMethod).HasMaxLength(40).IsRequired(); e.Property(x => x.SystemStatus).HasMaxLength(100).IsRequired(); e.Property(x => x.SubjectType).HasMaxLength(100); e.HasIndex(x => new { x.TaxInvoiceNumber, x.Direction }).IsUnique(); e.HasIndex(x => new { x.PersonId, x.Direction, x.IssueDate }); e.HasIndex(x => new { x.FiscalYearJalaliYear, x.FiscalQuarter }); e.HasOne(x => x.FiscalYear).WithMany(x => x.Invoices).HasForeignKey(x => x.FiscalYearJalaliYear).OnDelete(DeleteBehavior.Restrict); e.HasIndex(x => new { x.Direction, x.IsAwaitingResponse, x.IsEligibleForDefinitiveBalance }); e.HasOne(x => x.Person).WithMany(x => x.Invoices).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict); e.HasOne(x => x.ImportBatch).WithMany(x => x.Invoices).HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.SetNull); });
        modelBuilder.Entity<InvoiceReference>(e => { e.ToTable("InvoiceReferences"); e.HasKey(x => x.Id); e.Property(x => x.ReferencedTaxInvoiceNumber).HasMaxLength(100).IsRequired(); e.Property(x => x.ReferenceType).HasMaxLength(100); e.HasOne(x => x.Invoice).WithMany(x => x.References).HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Cascade); e.HasOne(x => x.ReferencedInvoice).WithMany().HasForeignKey(x => x.ReferencedInvoiceId).OnDelete(DeleteBehavior.Restrict); e.HasIndex(x => new { x.InvoiceId, x.ReferencedTaxInvoiceNumber, x.ReferencedDirection }); });
        modelBuilder.Entity<InvoiceChangeHistory>(e => { e.ToTable("InvoiceChangeHistory"); e.HasKey(x => x.Id); e.Property(x => x.ChangeType).HasMaxLength(50).IsRequired(); e.HasIndex(x => new { x.InvoiceId, x.ObservedAtUtc }); e.HasOne(x => x.Invoice).WithMany(x => x.ChangeHistory).HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Cascade); e.HasOne(x => x.ImportBatch).WithMany(x => x.InvoiceChanges).HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.SetNull); });
        modelBuilder.Entity<ImportBatch>(e => { e.ToTable("ImportBatches"); e.HasKey(x => x.Id); e.Property(x => x.SourceFileName).HasMaxLength(260).IsRequired(); e.Property(x => x.FileSha256).HasMaxLength(64); e.Property(x => x.Notes).HasMaxLength(2000); e.HasIndex(x => x.StartedAtUtc); e.HasOne(x => x.FiscalYear).WithMany(x => x.ImportBatches).HasForeignKey(x => x.FiscalYearJalaliYear).OnDelete(DeleteBehavior.Restrict); });

        modelBuilder.Entity<FinancialTransaction>(e =>
        {
            e.ToTable("FinancialTransactions", t => { t.HasCheckConstraint("CK_FinancialTransactions_Amount_Positive", "\"AmountRial\" > 0"); t.HasCheckConstraint("CK_FinancialTransactions_LetterOfCredit_PaymentOnly", "\"Direction\" <> 2 OR \"Method\" <> 4"); });
            e.HasKey(x => x.Id);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.HasIndex(x => new { x.PersonId, x.TransactionDate });
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Allocations).WithOne(x => x.FinancialTransaction).HasForeignKey(x => x.FinancialTransactionId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PaymentAllocation>(e =>
        {
            e.ToTable("PaymentAllocations", t => t.HasCheckConstraint("CK_PaymentAllocations_Amount_Positive", "\"AmountRial\" > 0"));
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.FinancialTransactionId, x.InvoiceId });
            e.HasIndex(x => new { x.InvoiceId, x.SystemStatus, x.IsFinanciallyReversed });
            e.HasOne(x => x.Invoice).WithMany().HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.StatusHistory).WithOne(x => x.PaymentAllocation).HasForeignKey(x => x.PaymentAllocationId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PaymentAllocationStatusHistory>(e =>
        {
            e.ToTable("PaymentAllocationStatusHistory");
            e.HasKey(x => x.Id);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.HasIndex(x => new { x.PaymentAllocationId, x.ChangedAtUtc });
        });
        modelBuilder.Entity<CheckInstrument>(e =>
        {
            e.ToTable("CheckInstruments", t => t.HasCheckConstraint("CK_CheckInstruments_Amount_Positive", "\"AmountRial\" > 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.CheckNumber).HasMaxLength(100).IsRequired();
            e.Property(x => x.BankName).HasMaxLength(200);
            e.Property(x => x.SayadIdentifier).HasMaxLength(100);
            e.Property(x => x.BranchName).HasMaxLength(200);
            e.Property(x => x.AccountHolder).HasMaxLength(300);
            e.HasIndex(x => new { x.PersonId, x.DueDate, x.Status });
            e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.FinancialTransaction).WithMany().HasForeignKey(x => x.FinancialTransactionId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<FinancialTransactionEvent>(e =>
        {
            e.ToTable("FinancialTransactionEvents", t => t.HasCheckConstraint("CK_FinancialTransactionEvents_Amount_NonNegative", "\"AmountRial\" >= 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Notes).HasMaxLength(2000);
            e.HasIndex(x => new { x.FinancialTransactionId, x.CreatedAtUtc });
            e.HasIndex(x => new { x.CheckInstrumentId, x.CreatedAtUtc });
            e.HasOne(x => x.FinancialTransaction).WithMany(x => x.Events).HasForeignKey(x => x.FinancialTransactionId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CheckInstrument).WithMany(x => x.Events).HasForeignKey(x => x.CheckInstrumentId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
