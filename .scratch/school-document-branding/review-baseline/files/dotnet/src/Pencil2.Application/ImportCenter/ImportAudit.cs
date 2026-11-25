// Task 7: one audit event per committed import run. The pipeline owns the
// "commit succeeded" decision; the sink owns persistence (Infrastructure).
namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Structured summary of applied and cleared absence items, transported from the
/// committer to the pipeline and audit sink without exposing reader/layout details to UI.
/// </summary>
public sealed record AbsenceImportSummary(
    int Applied,
    int Cleared,
    int Skipped,
    IReadOnlyList<string> Months,
    string? Section = null,
    string? Layout = null);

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

    Task RecordFetSectionMappingsSavedAsync(
        int mappingCount,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        CancellationToken ct = default) =>
        Task.CompletedTask;

    Task RecordFetTeacherMappingCorrectionAsync(
        string schoolYear,
        string cycleCode,
        long actorUserId,
        string reason,
        string beforeJson,
        string afterJson,
        CancellationToken ct = default) =>
        Task.CompletedTask;

    Task RecordFetSectionMappingCorrectionAsync(
        string schoolYear,
        string cycleCode,
        long actorUserId,
        string reason,
        string beforeJson,
        string afterJson,
        CancellationToken ct = default) =>
        Task.CompletedTask;
}
