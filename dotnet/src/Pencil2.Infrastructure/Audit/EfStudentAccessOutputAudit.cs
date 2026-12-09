using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Audit;

/// <summary>
/// Persists accepted student-access output events on the existing audit log.
/// Each row groups one year/cycle scope, including partially known scopes. The JSON contains only:
/// year, cycle, count, and format. Names, access codes, document text, and paths
/// are not accepted by <see cref="StudentAccessOutputEvent.ToAuditJson"/>.
/// </summary>
public sealed class EfStudentAccessOutputAudit : IStudentAccessOutputAudit
{
    public const string EntityTypeName = "StudentAccessOutput";
    public const string ReasonText = "student-access-output";

    private readonly AmbientDbScope _db;

    public EfStudentAccessOutputAudit(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? db = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = db ?? new AmbientDbScope(factory);
    }

    public async Task RecordAcceptedAsync(
        IReadOnlyList<StudentAccessOutputEvent> events,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return;
        }

        var rows = new List<AuditLogEntry>(events.Count);
        foreach (StudentAccessOutputEvent evt in events)
        {
            string afterJson = evt.ToAuditJson();
            rows.Add(new AuditLogEntry
            {
                UtcAt = DateTime.SpecifyKind(evt.OccurredAtUtc, DateTimeKind.Utc),
                ActorUserId = evt.ActorUserId,
                Action = AuditAction.Output,
                EntityType = EntityTypeName,
                EntityId = (evt.SchoolYear ?? "unknown") + "|" + (evt.CycleCode ?? "unknown"),
                CycleCode = evt.CycleCode,
                BeforeJson = null,
                AfterJson = afterJson,
                Reason = ReasonText,
            });
        }

        await using DbContextLease lease = _db.Lease();
        lease.Context.AuditLog.AddRange(rows);
        await lease.Context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
