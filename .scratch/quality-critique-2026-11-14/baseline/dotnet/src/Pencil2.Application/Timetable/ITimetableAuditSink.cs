using Pencil2.Application.Auth;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Port for recording timetable audit log entries.
/// Runs inside the save transaction; any failure forces transaction rollback.
/// </summary>
public interface ITimetableAuditSink
{
    Task RecordAsync(
        ActorContext actor,
        string schoolYear,
        string cycleCode,
        int? previousRevision,
        int newRevision,
        string generationId,
        string? changedLessonsSummary,
        TimetableDocument document,
        bool isNew,
        CancellationToken ct = default);
}
