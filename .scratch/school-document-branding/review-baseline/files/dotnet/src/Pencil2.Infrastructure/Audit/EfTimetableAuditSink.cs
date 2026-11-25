using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Audit;

/// <summary>
/// EF-backed sink for recording timetable audit log entries in <see cref="AuditLogEntry"/>.
/// Participates in the active ambient unit of work and transaction.
/// </summary>
public sealed class EfTimetableAuditSink : ITimetableAuditSink
{
    private const int ReasonMaxLength = 512;
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfTimetableAuditSink(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? db = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = db ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task RecordAsync(
        ActorContext actor,
        string schoolYear,
        string cycleCode,
        int? previousRevision,
        int newRevision,
        string generationId,
        string? changedLessonsSummary,
        TimetableDocument document,
        bool isNew,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentNullException.ThrowIfNull(document);

        var summary = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schoolYear"] = schoolYear,
            ["cycleCode"] = cycleCode,
            ["previousRevision"] = previousRevision,
            ["newRevision"] = newRevision,
            ["generationId"] = generationId,
            ["lessonCount"] = document.Activities.Count,
            ["changeSummary"] = changedLessonsSummary,
        };

        string reason = !string.IsNullOrWhiteSpace(changedLessonsSummary)
            ? (changedLessonsSummary.Length <= ReasonMaxLength ? changedLessonsSummary : changedLessonsSummary[..ReasonMaxLength])
            : (isNew ? "Timetable created" : "Timetable updated");

        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = actor.UserId > 0 ? actor.UserId : null,
            Action = isNew ? AuditAction.Created : AuditAction.Updated,
            EntityType = "Timetable",
            EntityId = $"{schoolYear}:{cycleCode}",
            CycleCode = cycleCode,
            BeforeJson = previousRevision.HasValue ? $"{{\"revision\":{previousRevision.Value}}}" : null,
            AfterJson = JsonSerializer.Serialize(summary),
            Reason = reason,
        };

        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        context.AuditLog.Add(entry);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
