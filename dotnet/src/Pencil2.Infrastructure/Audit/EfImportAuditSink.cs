// Task 7: persists the single Imported audit row for a committed import run.
// Counts (not row payloads) go into AfterJson so the audit log never becomes a
// second copy of imported data.

using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Audit;

public sealed class EfImportAuditSink : IImportAuditSink, IImportLifecycleAuditSink
{
    /// <summary>audit_log.reason is capped at 512 characters.</summary>
    private const int ReasonMaxLength = 512;

    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfImportAuditSink(
        IDbContextFactory<Pencil2DbContext> factory,
        TimeProvider clock,
        AmbientDbScope? db = null)
    {
        _db = db ?? new AmbientDbScope(factory);
        _clock = clock;
    }

    public async Task RecordCommittedAsync(
        ImportCommitResult result,
        ImportContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);

        var summary = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["kind"] = result.Kind.ToString(),
            ["fileName"] = result.FileName,
            ["committedRows"] = result.CommittedRows,
            ["skippedRows"] = result.SkippedRows,
            ["rejectCount"] = result.Rejects.Count,
            ["saveState"] = result.SaveState.ToString(),
        };

        if (result.BatchId.HasValue)
        {
            summary["batchId"] = result.BatchId.Value;
        }

        bool isGrade = result.Kind == ImportKind.Grades && result.BatchId.HasValue;
        bool isAbsence = result.Kind == ImportKind.Absences;
        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = context.ActorUserId,
            Action = AuditAction.Imported,
            EntityType = isGrade ? "Grade" : isAbsence ? "Absence" : "ImportRun",
            EntityId = isGrade ? result.BatchId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : result.Kind.ToString(),
            CycleCode = context.CycleCode,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(summary),
            Reason = result.FileName.Length <= ReasonMaxLength
                ? result.FileName
                : result.FileName[..ReasonMaxLength],
        };

        // Join the import's ambient transaction when the pipeline opened one;
        // otherwise this lease owns a standalone context for the audit write.
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordAbsenceImportedAsync(
        ImportCommitResult result,
        ImportContext context,
        IReadOnlyDictionary<string, object?> details,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(details);

        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = context.ActorUserId,
            Action = AuditAction.Imported,
            EntityType = "Absence",
            EntityId = result.Kind.ToString(),
            CycleCode = context.CycleCode,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(details),
            Reason = result.FileName.Length <= ReasonMaxLength
                ? result.FileName
                : result.FileName[..ReasonMaxLength],
        };

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordFetTeacherMappingsSavedAsync(
        int mappingCount,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default)
    {
        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = actorUserId,
            Action = AuditAction.Updated,
            EntityType = "FetTeacherMapping",
            EntityId = schoolYear,
            CycleCode = cycleCode,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(new { mappingCount }),
            Reason = "FET teacher mappings saved",
        };

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordFetSubjectMappingsSavedAsync(
        int mappingCount,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default)
    {
        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = actorUserId,
            Action = AuditAction.Updated,
            EntityType = "FetSubjectMapping",
            EntityId = schoolYear,
            CycleCode = cycleCode,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(new { mappingCount }),
            Reason = "FET subject mappings saved",
        };

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordFetTimetableClearedAsync(
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default)
    {
        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = actorUserId,
            Action = AuditAction.Deleted,
            EntityType = "FetTimetable",
            EntityId = schoolYear,
            CycleCode = cycleCode,
            BeforeJson = null,
            AfterJson = null,
            Reason = "FET timetable cleared",
        };

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
