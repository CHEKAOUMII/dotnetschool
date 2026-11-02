// F7: base entity + data-policy markers.
// Every persistent entity inherits AuditableEntity (Id, CreatedAt, UpdatedAt, DeletedAt).
// Timestamps are UTC and stored as ISO-8601 text via UtcTextValueConverter (Infrastructure/Data).
// Transient tables (hard delete, no audit) must NOT inherit this base; use plain POCOs.

namespace Pencil2.Domain.Common;

/// <summary>Entity participates in soft delete (global query filter on DeletedAt).</summary>
public interface ISoftDeletable
{
    DateTime? DeletedAt { get; set; }
}

/// <summary>Entity is scoped to an education cycle (collegial / qualifiant / primary).</summary>
public interface ICycleScoped
{
    string? CycleCode { get; set; }
}

/// <summary>Marker: changes to this entity are recorded in audit_log (core tables only, §9.2-17).</summary>
public interface IAudited
{
}

public abstract class AuditableEntity : ISoftDeletable
{
    public int Id { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? DeletedAt { get; set; }

    public bool IsDeleted => DeletedAt.HasValue;
}
