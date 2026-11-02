// Task 7: one audit event per committed import run. The pipeline owns the
// "commit succeeded" decision; the sink owns persistence (Infrastructure).
namespace Pencil2.Application.ImportCenter;

public interface IImportAuditSink
{
    /// <summary>
    /// Records a single <c>Imported</c> audit event for a committed run.
    /// Preview/dry-run paths never call this.
    /// </summary>
    Task RecordCommittedAsync(
        ImportCommitResult result,
        ImportContext context,
        CancellationToken ct = default);

    Task RecordAbsenceImportedAsync(
        ImportCommitResult result,
        ImportContext context,
        IReadOnlyDictionary<string, object?> details,
        CancellationToken ct = default) =>
        RecordCommittedAsync(result, context, ct);
}

/// <summary>Import Center audit events outside the staged commit pipeline.</summary>
public interface IImportLifecycleAuditSink
{
    Task RecordFetTeacherMappingsSavedAsync(
        int mappingCount,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default);

    Task RecordFetTimetableClearedAsync(
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default);

    Task RecordFetSubjectMappingsSavedAsync(
        int mappingCount,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default) =>
        Task.CompletedTask;
}
