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

        bool isGrade = result.Kind == ImportKind.Grades && result.BatchId.HasValue;
        bool isAbsence = result.Kind == ImportKind.Absences;

        string afterJson;
        if (isAbsence)
        {
            Dictionary<string, object?> details;
            if (result.AbsenceSummary is not null)
            {
                details = new Dictionary<string, object?>
                {
                    ["kind"] = result.Kind.ToString(),
                    ["fileName"] = result.FileName,
                    ["saveState"] = result.SaveState.ToString(),
                    ["rejectCount"] = result.Rejects.Count,
                    ["layout"] = result.AbsenceSummary.Layout,
                    ["section"] = result.AbsenceSummary.Section,
                    ["months"] = result.AbsenceSummary.Months,
                    ["applied"] = result.AbsenceSummary.Applied,
                    ["cleared"] = result.AbsenceSummary.Cleared,
                    ["skipped"] = result.AbsenceSummary.Skipped,
                    ["committedRows"] = result.CommittedRows,
                    ["skippedRows"] = result.SkippedRows,
                };
            }
            else
            {
                details = new Dictionary<string, object?>
                {
                    ["kind"] = result.Kind.ToString(),
                    ["fileName"] = result.FileName,
                    ["saveState"] = result.SaveState.ToString(),
                    ["rejectCount"] = result.Rejects.Count,
                    ["committedRows"] = result.CommittedRows,
                    ["skippedRows"] = result.SkippedRows,
                };
            }

            if (result.ImportBatchId.HasValue)
            {
                details["importBatchId"] = result.ImportBatchId.Value;
            }

            afterJson = JsonSerializer.Serialize(details);
        }
        else
        {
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

            if (result.ImportBatchId.HasValue)
            {
                summary["importBatchId"] = result.ImportBatchId.Value;
            }

            afterJson = JsonSerializer.Serialize(summary);
        }

        var entry = new AuditLogEntry
        {
            UtcAt = _clock.GetUtcNow().UtcDateTime,
            ActorUserId = context.ActorUserId,
            Action = AuditAction.Imported,
            EntityType = isGrade ? "Grade" : isAbsence ? "Absence" : "ImportRun",
            EntityId = isGrade
                ? result.BatchId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : result.Kind.ToString(),
            CycleCode = context.CycleCode,
            BeforeJson = null,
            AfterJson = afterJson,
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

    public async Task RecordFetSectionMappingsSavedAsync(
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
            EntityType = "FetSectionMapping",
            EntityId = schoolYear,
            CycleCode = cycleCode,
            BeforeJson = null,
            AfterJson = JsonSerializer.Serialize(new { mappingCount }),
            Reason = "FET section mappings saved",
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

    public async Task RecordFetTeacherMappingCorrectionAsync(
        string schoolYear,
        string cycleCode,
        long actorUserId,
        string reason,
        string beforeJson,
        string afterJson,
        CancellationToken ct = default)
    {
        var entry = new AuditLogEntry
        {
            UtcAt = GetFetAuditTime(),
            ActorUserId = actorUserId,
            Action = AuditAction.Updated,
            EntityType = "FetTeacherMapping",
            EntityId = schoolYear,
            CycleCode = cycleCode,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            Reason = $"{schoolYear} {cycleCode}: {reason.Trim()}",
        };

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RecordFetSectionMappingCorrectionAsync(
        string schoolYear,
        string cycleCode,
        long actorUserId,
        string reason,
        string beforeJson,
        string afterJson,
        CancellationToken ct = default)
    {
        var entry = new AuditLogEntry
        {
            UtcAt = GetFetAuditTime(),
            ActorUserId = actorUserId,
            Action = AuditAction.Updated,
            EntityType = "FetSectionMapping",
            EntityId = schoolYear,
            CycleCode = cycleCode,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            Reason = $"{schoolYear} {cycleCode}: {reason.Trim()}",
        };

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext db = lease.Context;
        db.AuditLog.Add(entry);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private DateTime GetFetAuditTime()
    {
        DateTime utc = _clock.GetUtcNow().UtcDateTime;
        return new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }
}
