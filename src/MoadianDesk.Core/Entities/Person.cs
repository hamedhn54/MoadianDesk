namespace MoadianDesk.Core.Entities;

public sealed class Person
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public PersonKind Kind { get; set; } = PersonKind.Unknown;
    public string DisplayName { get; set; } = string.Empty;
    public string? LegalName { get; set; }
    public string? EconomicName { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Address { get; set; }
    public string? PostalCode { get; set; }
    public string? Description { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<PersonIdentifier> Identifiers { get; set; } = new List<PersonIdentifier>();
    public ICollection<PersonRole> Roles { get; set; } = new List<PersonRole>();
    public ICollection<Invoice> Invoices { get; set; } = new List<Invoice>();
}

public sealed class PersonIdentifier
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PersonId { get; set; }
    public PersonIdentifierType Type { get; set; }
    public string Value { get; set; } = string.Empty;
    public string NormalizedValue { get; set; } = string.Empty;
    public bool IsVerified { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Person Person { get; set; } = null!;
}

public sealed class PersonRole
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PersonId { get; set; }
    public PersonRoleType Role { get; set; }
    public DateTimeOffset AssignedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public Person Person { get; set; } = null!;
}
