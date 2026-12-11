// Pencil2 — one-time backfill of grades.subject_code/assessment (design §6.2).
// Idempotent on subject_code IS NULL and safe to run at every startup: once a row
// carries a canonical key it is never touched again. Collisions are left alone so
// the legacy row keeps working through the legacy key; callers only log the counts.

using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Grades;
using Pencil2.Application.Grading;
using Pencil2.Domain.Grading;

namespace Pencil2.Infrastructure.Data.Grades;

public sealed record GradeAssessmentBackfillResult(int Resolved, int Unresolved, int Collisions);

public static class GradeAssessmentBackfill
{
    public static async Task<GradeAssessmentBackfillResult> RunAsync(
        Pencil2DbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (db.Database.CurrentTransaction is not { } outerTransaction)
        {
            await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            GradeAssessmentBackfillResult result = await BackfillWithinTransactionAsync(db, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }

        string savepoint = "grade_backfill_" + Guid.NewGuid().ToString("N");
        await outerTransaction.CreateSavepointAsync(savepoint, ct).ConfigureAwait(false);
        try
        {
            GradeAssessmentBackfillResult result = await BackfillWithinTransactionAsync(db, ct).ConfigureAwait(false);
            await outerTransaction.ReleaseSavepointAsync(savepoint, ct).ConfigureAwait(false);
            return result;
        }
        catch (Exception failure)
        {
            try
            {
                await outerTransaction.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                await outerTransaction.ReleaseSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException("Grade backfill and rollback both failed.", failure, rollbackFailure);
            }

            throw;
        }
    }

    private static async Task<GradeAssessmentBackfillResult> BackfillWithinTransactionAsync(
        Pencil2DbContext db, CancellationToken ct)
    {
        List<GradeRecord> candidates = await db.Grades
            .AsNoTracking()
            .Where(g => g.SubjectCode == null)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (candidates.Count == 0)
        {
            return new GradeAssessmentBackfillResult(0, 0, 0);
        }

        List<Attempt> attempts = [];
        foreach (GradeRecord row in candidates)
        {
            string? code = MassarSubjectAliases.ResolveCode(SubjectAveraging.BaseSubject(row.Subject));
            attempts.Add(new Attempt(row, code, row.Assessment ?? LegacyAssessmentSuffix.Parse(row.Subject)));
        }

        List<string> years = candidates
            .Select(row => row.SchoolYear)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        List<string> codes = attempts
            .Where(attempt => attempt.Code is not null)
            .Select(attempt => attempt.Code!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        List<StoredKey> stored = codes.Count == 0
            ? []
            : await db.Grades
                .AsNoTracking()
                .Where(g => g.SubjectCode != null
                    && years.Contains(g.SchoolYear)
                    && codes.Contains(g.SubjectCode))
                .Select(g => new StoredKey(
                    g.SchoolYear, g.StudentCode, g.Semester, g.SubjectCode!, g.Assessment))
                .ToListAsync(ct)
                .ConfigureAwait(false);

        // A legacy row without an assessment suffix becomes EXAM_1 only when it is
        // the student's sole row for that subject and semester.
        Dictionary<SubjectRowKey, int> subjectRows = [];
        foreach (StoredKey row in stored)
        {
            SubjectRowKey key = new(row.SchoolYear, row.StudentCode, row.Semester, row.SubjectCode);
            subjectRows[key] = subjectRows.GetValueOrDefault(key) + 1;
        }

        foreach (Attempt attempt in attempts.Where(a => a.Code is not null))
        {
            SubjectRowKey key = new(
                attempt.Row.SchoolYear, attempt.Row.StudentCode, attempt.Row.Semester, attempt.Code!);
            subjectRows[key] = subjectRows.GetValueOrDefault(key) + 1;
        }

        foreach (Attempt attempt in attempts.Where(a => a.Code is not null && a.Assessment is null))
        {
            SubjectRowKey key = new(
                attempt.Row.SchoolYear, attempt.Row.StudentCode, attempt.Row.Semester, attempt.Code!);
            if (subjectRows[key] == 1)
            {
                attempt.Assessment = "EXAM_1";
            }
        }

        HashSet<AssessmentKey> storedKeys = [];
        foreach (StoredKey row in stored)
        {
            if (row.Assessment is not null)
            {
                storedKeys.Add(new AssessmentKey(
                    row.SchoolYear, row.StudentCode, row.SubjectCode, row.Assessment, row.Semester));
            }
        }

        Dictionary<AssessmentKey, List<Attempt>> newKeys = [];
        foreach (Attempt attempt in attempts.Where(a => a.Code is not null && a.Assessment is not null))
        {
            AssessmentKey key = new(
                attempt.Row.SchoolYear, attempt.Row.StudentCode, attempt.Code!, attempt.Assessment!, attempt.Row.Semester);
            if (!newKeys.TryGetValue(key, out List<Attempt>? group))
            {
                newKeys[key] = group = [];
            }

            group.Add(attempt);
        }

        HashSet<Attempt> collisions = [];
        foreach ((AssessmentKey key, List<Attempt> group) in newKeys)
        {
            if (storedKeys.Contains(key) || group.Count > 1)
            {
                collisions.UnionWith(group);
            }
        }

        int resolved = 0;
        List<Attempt> toApply = attempts.Where(attempt => attempt.Code is not null && !collisions.Contains(attempt)).ToList();

        if (toApply.Count > 0)
        {
            await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            command.CommandText = "UPDATE grades SET subject_code = @code, assessment = COALESCE(@assessment, assessment) WHERE id = @id AND subject_code IS NULL AND deleted_at IS NULL;";

            DbParameter subjectCode = command.CreateParameter();
            subjectCode.ParameterName = "@code";
            subjectCode.DbType = DbType.String;
            command.Parameters.Add(subjectCode);
            DbParameter assessment = command.CreateParameter();
            assessment.ParameterName = "@assessment";
            assessment.DbType = DbType.String;
            command.Parameters.Add(assessment);
            DbParameter gradeId = command.CreateParameter();
            gradeId.ParameterName = "@id";
            gradeId.DbType = DbType.Int32;
            command.Parameters.Add(gradeId);

            foreach (Attempt attempt in toApply)
            {
                subjectCode.Value = attempt.Code!;
                assessment.Value = (object?)attempt.Assessment ?? DBNull.Value;
                gradeId.Value = attempt.Row.Id;
                try
                {
                    resolved += await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                catch (DbException exception)
                {
                    throw new DbUpdateException("The legacy grade metadata could not be backfilled.", exception);
                }
            }
        }

        return new GradeAssessmentBackfillResult(
            resolved,
            attempts.Count(attempt => attempt.Code is null),
            collisions.Count);
    }

    private sealed class Attempt(GradeRecord row, string? code, string? assessment)
    {
        public GradeRecord Row { get; } = row;

        public string? Code { get; } = code;

        public string? Assessment { get; set; } = assessment;
    }

    private sealed record StoredKey(
        string SchoolYear, string StudentCode, string? Semester, string SubjectCode, string? Assessment);

    private readonly record struct SubjectRowKey(
        string SchoolYear, string StudentCode, string? Semester, string SubjectCode);

    private readonly record struct AssessmentKey(
        string SchoolYear, string StudentCode, string SubjectCode, string Assessment, string? Semester);
}
