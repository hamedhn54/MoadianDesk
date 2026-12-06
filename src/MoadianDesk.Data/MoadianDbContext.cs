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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Person>(e => { e.ToTable("Persons"); e.HasKey(x => x.Id); e.Property(x => x.DisplayName).HasMaxLength(300).IsRequired(); e.Property(x => x.LegalName).HasMaxLength(300); e.Property(x => x.EconomicName).HasMaxLength(300); e.Property(x => x.PhoneNumber).HasMaxLength(40); e.Property(x => x.PostalCode).HasMaxLength(20); e.Property(x => x.Address).HasMaxLength(1000); e.Property(x => x.Description).HasMaxLength(2000); e.HasIndex(x => x.DisplayName); });
        modelBuilder.Entity<PersonIdentifier>(e => { e.ToTable("PersonIdentifiers"); e.HasKey(x => x.Id); e.Property(x => x.Value).HasMaxLength(100).IsRequired(); e.Property(x => x.NormalizedValue).HasMaxLength(100).IsRequired(); e.HasIndex(x => new { x.Type, x.NormalizedValue }).IsUnique(); e.HasOne(x => x.Person).WithMany(x => x.Identifiers).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade); });
        modelBuilder.Entity<PersonRole>(e => { e.ToTable("PersonRoles"); e.HasKey(x => x.Id); e.HasIndex(x => new { x.PersonId, x.Role }).IsUnique(); e.HasOne(x => x.Person).WithMany(x => x.Roles).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade); });
        modelBuilder.Entity<Invoice>(e => { e.ToTable("Invoices"); e.HasKey(x => x.Id); e.Property(x => x.TaxInvoiceNumber).HasMaxLength(100).IsRequired(); e.Property(x => x.SettlementMethod).HasMaxLength(40).IsRequired(); e.Property(x => x.SystemStatus).HasMaxLength(100).IsRequired(); e.Property(x => x.SubjectType).HasMaxLength(100); e.HasIndex(x => new { x.TaxInvoiceNumber, x.Direction }).IsUnique(); e.HasIndex(x => new { x.PersonId, x.Direction, x.IssueDate }); e.HasIndex(x => new { x.Direction, x.IsAwaitingResponse, x.IsEligibleForDefinitiveBalance }); e.HasOne(x => x.Person).WithMany(x => x.Invoices).HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict); e.HasOne(x => x.ImportBatch).WithMany(x => x.Invoices).HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.SetNull); });
        modelBuilder.Entity<InvoiceReference>(e => { e.ToTable("InvoiceReferences"); e.HasKey(x => x.Id); e.Property(x => x.ReferencedTaxInvoiceNumber).HasMaxLength(100).IsRequired(); e.Property(x => x.ReferenceType).HasMaxLength(100); e.HasOne(x => x.Invoice).WithMany(x => x.References).HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Cascade); e.HasOne(x => x.ReferencedInvoice).WithMany().HasForeignKey(x => x.ReferencedInvoiceId).OnDelete(DeleteBehavior.Restrict); e.HasIndex(x => new { x.InvoiceId, x.ReferencedTaxInvoiceNumber, x.ReferencedDirection }); });
        modelBuilder.Entity<InvoiceChangeHistory>(e => { e.ToTable("InvoiceChangeHistory"); e.HasKey(x => x.Id); e.Property(x => x.ChangeType).HasMaxLength(50).IsRequired(); e.HasIndex(x => new { x.InvoiceId, x.ObservedAtUtc }); e.HasOne(x => x.Invoice).WithMany(x => x.ChangeHistory).HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Cascade); e.HasOne(x => x.ImportBatch).WithMany(x => x.InvoiceChanges).HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.SetNull); });
        modelBuilder.Entity<ImportBatch>(e => { e.ToTable("ImportBatches"); e.HasKey(x => x.Id); e.Property(x => x.SourceFileName).HasMaxLength(260).IsRequired(); e.Property(x => x.FileSha256).HasMaxLength(64); e.Property(x => x.Notes).HasMaxLength(2000); e.HasIndex(x => x.StartedAtUtc); });
    }
}
