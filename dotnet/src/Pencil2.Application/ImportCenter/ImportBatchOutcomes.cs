// Import-boundary ticket 04: translates a commit result into the terminal batch
// outcome. The mapping is deliberate about what is NOT proof of anything:
// a repeated source hash or the old NoneSaved save state never implies NoOp —
// only an explicit, validated unchanged outcome (result.IsNoOp) does.

using Pencil2.Domain.Importing;

namespace Pencil2.Application.ImportCenter;

/// <summary>
/// Classifies an <see cref="ImportCommitResult"/> into the terminal outcome of the
/// attempt it belongs to. Failures carry their outcome directly (as
/// <see cref="ImportBatchStatus.Failed"/>/<see cref="ImportBatchStatus.Cancelled"/>
/// completions built by the orchestration), so this is the result-side classifier.
/// </summary>
/// <remarks>
/// <para>Outcome mapping (writes = committed rows &gt; 0):</para>
/// <list type="bullet">
/// <item>explicit valid <c>IsNoOp</c> → <see cref="ImportBatchStatus.NoOp"/> (skipped/all-unchanged input may be reported; committed or rejected input is contradictory and refused)</item>
/// <item>writes, with skipped rows, rejected rows or a PartiallySaved state → <see cref="ImportBatchStatus.Partial"/></item>
/// <item>writes otherwise → <see cref="ImportBatchStatus.Succeeded"/></item>
/// <item>zero writes without explicit unchanged proof → <see cref="ImportBatchStatus.Rejected"/>, never NoOp</item>
/// </list>
/// <para>The legacy grade ledger id (<see cref="ImportCommitResult.BatchId"/>) is retained as
/// <see cref="ImportBatchCompletion.GradeBatchId"/>. The general attempt id
/// (<c>ImportCommitResult.ImportBatchId</c>) is not part of the outcome: the
/// orchestration passes it to the store. Save states and counters travel through
/// unchanged — <see cref="ImportSaveState.FullySaved"/> with rejected cells still
/// classifies as Partial; the ledger records what actually happened.</para>
/// <para>CountUnit reflects counted work, not the file kind's label: counts from
/// Massar/status imports are students, grades are cells, absences are records,
/// PPR is teachers and FET is timetable sessions. Orientation is out of scope;
/// classifying one is refused rather than guessed.</para>
/// </remarks>
public static class ImportBatchOutcomes
{
    private const string StudentUnit = "student";
    private const string GradeCellUnit = "grade_cell";
    private const string AbsenceRecordUnit = "absence_record";
    private const string TeacherUnit = "teacher";
    private const string TimetableSessionUnit = "timetable_session";

    /// <summary>
    /// Builds the terminal completion for a committed result. Throws
    /// <see cref="ArgumentNullException"/> for a null result,
    /// <see cref="ArgumentOutOfRangeException"/> for a default finish time or negative
    /// counters, and <see cref="ArgumentException"/> for a no-op outcome that reports
    /// committed work, rejected input or a saved state, and for a kind with no
    /// registered counted-work unit.
    /// </summary>
    public static ImportBatchCompletion FromResult(ImportCommitResult result, DateTime finishedAtUtc)
    {
        ValidateResult(result, finishedAtUtc);

        ImportBatchStatus status = Classify(result);
        return new ImportBatchCompletion(
            status,
            finishedAtUtc,
            CommittedCount: result.CommittedRows,
            SkippedCount: result.SkippedRows,
            RejectedCount: result.Rejects.Count,
            ErrorCode: status == ImportBatchStatus.Rejected ? FirstStableRejectCode(result.Rejects) : null,
            GradeBatchId: result.BatchId,
            CountUnit: CountedUnitFor(result));
    }

    private static void ValidateResult(ImportCommitResult result, DateTime finishedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (finishedAtUtc == default)
        {
            throw new ArgumentOutOfRangeException(
                nameof(finishedAtUtc), finishedAtUtc, "The outcome needs the actual finish time.");
        }

        if (result.CommittedRows < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(result), result.CommittedRows, "Committed count cannot be negative.");
        }

        if (result.SkippedRows < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(result), result.SkippedRows, "Skipped count cannot be negative.");
        }

        if (result.CommittedRows > 0 && result.SaveState == ImportSaveState.NoneSaved)
        {
            throw new ArgumentException(
                "A result cannot report committed work while claiming nothing was saved.", nameof(result));
        }

        if (result.Rejects is null)
        {
            throw new ArgumentException(
                "A commit result must carry its reject list.", nameof(result));
        }
    }

    private static ImportBatchStatus Classify(ImportCommitResult result)
    {
        if (result.IsNoOp)
        {
            if (result.CommittedRows != 0
                || result.Rejects.Count != 0
                || result.SaveState != ImportSaveState.NoneSaved)
            {
                throw new ArgumentException(
                    "An explicit no-op outcome cannot carry committed or rejected work, or a saved state.",
                    nameof(result));
            }

            return ImportBatchStatus.NoOp;
        }

        if (result.CommittedRows == 0)
        {
            // Zero writes with no explicit unchanged proof is a refusal, whatever
            // the reject list holds; skips alone are not evidence of unchanged input.
            return ImportBatchStatus.Rejected;
        }

        bool incomplete = result.SkippedRows > 0
            || result.Rejects.Count > 0
            || result.SaveState == ImportSaveState.PartiallySaved;
        return incomplete ? ImportBatchStatus.Partial : ImportBatchStatus.Succeeded;
    }

    private static string? FirstStableRejectCode(IReadOnlyList<RowReject> rejects) =>
        rejects
            .Select(reject => reject.Code)
            .FirstOrDefault(code => !string.IsNullOrWhiteSpace(code));

    private static string CountedUnitFor(ImportCommitResult result) => result.Kind switch
    {
        ImportKind.MassarStudents or ImportKind.StudentStatus
            or ImportKind.StudentArrivals or ImportKind.StudentDepartures => StudentUnit,
        ImportKind.Grades => GradeCellUnit,
        ImportKind.Absences => AbsenceRecordUnit,
        ImportKind.PprTeachers => TeacherUnit,
        ImportKind.FetTimetable => TimetableSessionUnit,
        _ => throw new ArgumentOutOfRangeException(
            nameof(result), result.Kind, "This import kind has no registered counted-work unit."),
    };
}
