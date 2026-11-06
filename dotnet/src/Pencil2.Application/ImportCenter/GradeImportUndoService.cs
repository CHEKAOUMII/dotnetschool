// Pencil2 — undo for the latest NotesCC grade-import batch (design §9, R10.4).
// Undo is allowed only for the latest non-undone batch of its destination. Every
// changed cell is checked against the value the batch wrote; a single drift refuses
// the whole undo and lists the grade ids. Inserts are deleted, updates restored and
// the batch is marked undone in one transaction. The change ledger itself is kept.
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Outcome of an undo attempt. A refusal is a normal result (so the UI can list the
/// drifted cells); <see cref="ErrorCode"/> is one of the <c>GRADE_UNDO_*</c> codes.
/// </summary>
public sealed record GradeUndoResult(
    bool Undone,
    int BatchId,
    int InsertedDeleted,
    int UpdatedRestored,
    string? ErrorCode = null,
    IReadOnlyList<int>? ConflictingGradeIds = null)
{
    public IReadOnlyList<int> Conflicts => ConflictingGradeIds ?? Array.Empty<int>();
}

/// <summary>Seam used by the Import Center to offer undo on recent grade imports.</summary>
public interface IGradeImportUndo
{
    /// <summary>Undoes the batch when it is still the latest open batch of its destination.</summary>
    Task<GradeUndoResult> UndoLatestAsync(
        string schoolYear, int batchId, CancellationToken ct = default);

    /// <summary>
    /// Of <paramref name="batchIds"/>, returns those that are the latest non-undone
    /// batch of their (year, cycle, section, subject, semester) destination.
    /// </summary>
    Task<IReadOnlySet<int>> ListUndoableAsync(
        string schoolYear, IReadOnlyCollection<int> batchIds, CancellationToken ct = default);
}

public sealed class GradeImportUndoService : IGradeImportUndo
{
    private readonly IGradeImportStore _store;
    private readonly IActorProvider _actor;
    private readonly IUnitOfWork _unitOfWork;
    private readonly TimeProvider _clock;
    private readonly IAcademicWriteGuard _guard;

    public GradeImportUndoService(
        IGradeImportStore store,
        IActorProvider actor,
        IUnitOfWork unitOfWork,
        TimeProvider? clock = null,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _store = store;
        _actor = actor;
        _unitOfWork = unitOfWork;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveUndoCalendarSnapshot(), _clock);
    }

    /// <summary>
    /// Undoes <paramref name="batchId"/> when it is still the latest open batch for
    /// the session year/cycle and every cell still equals the value that batch wrote.
    /// </summary>
    public async Task<GradeUndoResult> UndoLatestAsync(
        string schoolYear, int batchId, CancellationToken ct = default)
    {
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.GradesWrite, schoolYear));

        return await _unitOfWork.ExecuteAsync(
            token => UndoCoreAsync(schoolYear, batchId, cycle, token), ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlySet<int>> ListUndoableAsync(
        string schoolYear, IReadOnlyCollection<int> batchIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batchIds);
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (batchIds.Count == 0)
        {
            return new HashSet<int>();
        }

        string year = (schoolYear ?? string.Empty).Trim();
        List<int> ids = [.. batchIds.Distinct()];
        IReadOnlyList<GradeImportBatch> batches =
            await _store.ListBatchesAsync(ids, ct).ConfigureAwait(false);
        IEnumerable<int> latest = batches
            .Where(batch => string.Equals(batch.SchoolYear, year, StringComparison.Ordinal)
                && string.Equals(batch.CycleCode, cycle, StringComparison.OrdinalIgnoreCase)
                && batch.UndoneAt is null)
            .GroupBy(batch => (batch.Section, batch.SubjectCode, batch.Semester))
            .Select(group => group.OrderByDescending(batch => batch.Id).First().Id);
        return new HashSet<int>(latest);
    }

    private async Task<GradeUndoResult> UndoCoreAsync(
        string schoolYear, int batchId, string cycle, CancellationToken ct)
    {
        GradeImportBatch? batch = await _store.GetBatchAsync(batchId, ct).ConfigureAwait(false);
        if (batch is null
            || !string.Equals(batch.SchoolYear, (schoolYear ?? string.Empty).Trim(), StringComparison.Ordinal)
            || !string.Equals(batch.CycleCode, cycle, StringComparison.OrdinalIgnoreCase))
        {
            // A batch outside the caller's year/cycle is indistinguishable from a
            // missing one: never reveal or mutate another destination's history.
            return Refused(ImportErrorCodes.GradeUndoNotFound, batchId);
        }

        if (batch.UndoneAt is not null)
        {
            return Refused(ImportErrorCodes.GradeUndoAlreadyDone, batchId);
        }

        GradeImportBatch? latest = await _store.GetLatestOpenBatchAsync(
            batch.SchoolYear,
            batch.CycleCode,
            batch.Section,
            batch.SubjectCode,
            batch.Semester,
            ct).ConfigureAwait(false);
        if (latest is null || latest.Id != batch.Id)
        {
            return Refused(ImportErrorCodes.GradeUndoNotLatest, batchId);
        }

        IReadOnlyList<GradeImportChange> changes =
            await _store.ListChangesAsync(batch.Id, ct).ConfigureAwait(false);
        var gradeIds = changes
            .Select(change => change.GradeId)
            .Distinct()
            .ToList();
        IReadOnlyList<GradeRecord> grades =
            await _store.ListGradesAsync(gradeIds, ct).ConfigureAwait(false);
        Dictionary<int, GradeRecord> byId = grades.ToDictionary(grade => grade.Id);

        var conflicts = new SortedSet<int>();
        var deletes = new List<int>();
        var restores = new List<GradeRestoreRow>();
        var seen = new HashSet<int>();
        foreach (GradeImportChange change in changes)
        {
            if (!seen.Add(change.GradeId)
                || !byId.TryGetValue(change.GradeId, out GradeRecord? row)
                || !string.Equals(row.SchoolYear, batch.SchoolYear, StringComparison.Ordinal)
                || !string.Equals(row.CycleCode, batch.CycleCode, StringComparison.Ordinal)
                || row.Grade != change.NewGrade
                || !string.Equals(row.Absence, change.NewAbsence, StringComparison.Ordinal))
            {
                conflicts.Add(change.GradeId);
                continue;
            }

            if (string.Equals(change.Action, GradeImportChangeActions.Insert, StringComparison.Ordinal))
            {
                deletes.Add(change.GradeId);
            }
            else if (string.Equals(change.Action, GradeImportChangeActions.Update, StringComparison.Ordinal))
            {
                restores.Add(new GradeRestoreRow(change.GradeId, change.OldGrade, change.OldAbsence));
            }
            else
            {
                conflicts.Add(change.GradeId);
            }
        }

        if (conflicts.Count > 0)
        {
            // List every drifted cell; the caller must never receive a partial undo.
            return Refused(ImportErrorCodes.GradeUndoConflict, batch.Id, [.. conflicts]);
        }

        if (deletes.Count > 0)
        {
            await _store.DeleteGradesAsync(deletes, ct).ConfigureAwait(false);
        }

        if (restores.Count > 0)
        {
            await _store.RestoreGradesAsync(restores, ct).ConfigureAwait(false);
        }

        await _store.MarkBatchUndoneAsync(
            batch.Id, _clock.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false);

        return new GradeUndoResult(
            Undone: true,
            BatchId: batch.Id,
            InsertedDeleted: deletes.Count,
            UpdatedRestored: restores.Count);
    }

    private static GradeUndoResult Refused(
        string code, int batchId, IReadOnlyList<int>? conflicts = null) =>
        new(
            Undone: false,
            BatchId: batchId,
            InsertedDeleted: 0,
            UpdatedRestored: 0,
            ErrorCode: code,
            ConflictingGradeIds: conflicts);
}

file sealed class PermissiveUndoCalendarSnapshot : Pencil2.Application.Calendar.ISchoolYearCalendarSnapshot
{
    public bool IsClosed(string schoolYear) => false;
}
