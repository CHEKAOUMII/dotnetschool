// F15: audit_log row. Deliberately NOT an AuditableEntity (no self-audit, never soft-deleted).

using Pencil2.Domain.Common;

namespace Pencil2.Infrastructure.Audit;

public sealed class AuditLogEntry
{
    public int Id { get; set; }

    public DateTime UtcAt { get; set; }

    public long? ActorUserId { get; set; }

    public AuditAction Action { get; set; }

    public string EntityType { get; set; } = string.Empty;

    public string EntityId { get; set; } = string.Empty;

    public string? CycleCode { get; set; }

    public string? BeforeJson { get; set; }

    public string? AfterJson { get; set; }

    public string? Reason { get; set; }
}
