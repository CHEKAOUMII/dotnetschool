using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed record SavedAuditSnapshot(
    int Id,
    DateTime UtcAt,
    long? ActorUserId,
    AuditAction Action,
    string EntityType,
    string EntityId,
    string? CycleCode,
    string? Reason,
    string? BeforeJson,
    string? AfterJson)
{
    internal static SavedAuditSnapshot From(AuditLogEntry entry) => new(
        entry.Id,
        entry.UtcAt,
        entry.ActorUserId,
        entry.Action,
        entry.EntityType,
        entry.EntityId,
        entry.CycleCode,
        entry.Reason,
        entry.BeforeJson,
        entry.AfterJson);

    internal bool Matches(AuditLogEntry actual) =>
        actual.Id == Id
        && actual.UtcAt == UtcAt
        && actual.ActorUserId == ActorUserId
        && actual.Action == Action
        && actual.EntityType == EntityType
        && actual.EntityId == EntityId
        && actual.CycleCode == CycleCode
        && actual.Reason == Reason
        && actual.BeforeJson == BeforeJson
        && actual.AfterJson == AfterJson;
}
