// Pencil2 — persistence port for NotesCC grade-import provenance (design §6.1/§9).
// The committer and the undo service share it; every call joins the caller's
// ambient unit of work so grades, ledger, audit and undo are one transaction.
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter;

/// <summary>One stored cell value restored by an undo.</summary>
public sealed record GradeRestoreRow(int GradeId, double? Grade, string? Absence);

/// <summary>Persistence port for grade-import batches, their change ledger, and undo writes.</summary>
public interface IGradeImportStore
{
    /// <summary>
    /// Ensures every suffixed dual-written subject label has an
    /// <c>education_subjects</c> row (the grades FK targets that natural key).
    /// Existing rows are left untouched.
    /// </summary>
    Task EnsureSubjectsAsync(
        IReadOnlyCollection<string> subjectLabels, CancellationToken ct = default);

    /// <summary>Inserts the batch and returns its generated id.</summary>
    Task<int> CreateBatchAsync(GradeImportBatch batch, CancellationToken ct = default);

    /// <summary>Stores the inserted/updated cell counts once the save succeeded.</summary>
    Task CompleteBatchAsync(
        int batchId, int inserted, int updated, CancellationToken ct = default);

    Task AddChangesAsync(
        IReadOnlyList<GradeImportChange> changes, CancellationToken ct = default);

    Task<GradeImportBatch?> GetBatchAsync(int batchId, CancellationToken ct = default);

    /// <summary>Batches by id, for the recent-import undo affordance (design §9).</summary>
    Task<IReadOnlyList<GradeImportBatch>> ListBatchesAsync(
        IReadOnlyCollection<int> batchIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GradeImportBatch>>([]);

    /// <summary>
    /// Latest non-undone batch for the exact destination (year, cycle, section,
    /// subject, semester). Null when none exists.
    /// </summary>
    Task<GradeImportBatch?> GetLatestOpenBatchAsync(
        string schoolYear,
        string cycleCode,
        string? section,
        string subjectCode,
        string? semester,
        CancellationToken ct = default);

    Task<IReadOnlyList<GradeImportChange>> ListChangesAsync(
        int batchId, CancellationToken ct = default);

    Task<IReadOnlyList<GradeRecord>> ListGradesAsync(
        IReadOnlyCollection<int> gradeIds, CancellationToken ct = default);

    Task DeleteGradesAsync(
        IReadOnlyCollection<int> gradeIds, CancellationToken ct = default);

    Task RestoreGradesAsync(
        IReadOnlyList<GradeRestoreRow> rows, CancellationToken ct = default);

    Task MarkBatchUndoneAsync(
        int batchId, DateTime undoneAtUtc, CancellationToken ct = default);
}
