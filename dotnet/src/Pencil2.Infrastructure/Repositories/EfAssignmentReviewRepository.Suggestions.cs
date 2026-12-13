using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed partial class EfAssignmentReviewRepository
{
    private const int MaxBatchInsertAttempts = 2;
    private const string UniqueScopeIndexName = "ix_teacher_teaching_assignments_unique_scope";
    private const string SuggestionInsertSavepoint = "assignment_suggestion_insert";

    public async Task<int> AddSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        List<TeacherTeachingAssignment> pending = TeachingAssignmentIdentity.Dedupe(suggestions);
        if (pending.Count == 0)
        {
            return 0;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        await RemoveExistingAsync(context, pending, ct).ConfigureAwait(false);
        // Competing requests can carry the same identities in opposite orders.
        // Acquire unique-index entries consistently after retaining the first suggestion.
        pending = pending.OrderBy(row => row.TeacherId)
            .ThenBy(row => row.SchoolYear, StringComparer.Ordinal)
            .ThenBy(row => row.CycleCode, StringComparer.Ordinal)
            .ThenBy(row => row.LevelCode, StringComparer.Ordinal)
            .ThenBy(row => row.Section, StringComparer.Ordinal)
            .ThenBy(row => row.SubjectCode, StringComparer.Ordinal)
            .ToList();
        return await InsertNewAsync(context, pending, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
        IReadOnlyCollection<int> teacherIds,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(teacherIds);
        ArgumentNullException.ThrowIfNull(schoolYear);
        ArgumentNullException.ThrowIfNull(cycleCode);
        if (teacherIds.Count == 0 || schoolYear.Length == 0 || cycleCode.Length == 0)
        {
            return new HashSet<int>();
        }

        int[] distinctIds = teacherIds.Distinct().OrderBy(id => id).ToArray();
        var matched = new HashSet<int>();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        foreach (int[] chunk in distinctIds.Chunk(TeachingAssignmentIdentity.ReadBatchSize))
        {
            int[] ids = chunk;
            List<int> found = await context.Teachers
                .AsNoTracking()
                .Where(teacher => ids.Contains(teacher.Id)
                    && teacher.SchoolYear == schoolYear
                    && teacher.Active
                    && teacher.ArchivedAt == null
                    && context.TeacherCycleAffiliations.Any(affiliation =>
                        affiliation.TeacherId == teacher.Id
                        && affiliation.SchoolYear == schoolYear
                        && affiliation.CycleCode == cycleCode))
                .Select(teacher => teacher.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            matched.UnionWith(found);
        }

        return matched;
    }

    private static async Task<int> InsertNewAsync(
        Pencil2DbContext context,
        List<TeacherTeachingAssignment> pending,
        CancellationToken ct)
    {
        int inserted = 0;
        for (int attempt = 0; pending.Count > 0 && attempt < MaxBatchInsertAttempts; attempt++)
        {
            int before = pending.Count;
            try
            {
                await InsertAttemptAsync(context, pending, ct).ConfigureAwait(false);
                inserted += pending.Count;
                pending.Clear();
            }
            catch (DbUpdateException ex) when (IsUniqueScopeConflict(ex))
            {
                await RemoveExistingAsync(context, pending, ct).ConfigureAwait(false);
                if (pending.Count == before)
                {
                    break;
                }
            }
        }

        if (pending.Count > 0)
        {
            inserted += await SplitInsertAsync(context, pending, ct).ConfigureAwait(false);
        }

        return inserted;
    }

    private static async Task<int> SplitInsertAsync(
        Pencil2DbContext context,
        List<TeacherTeachingAssignment> rows,
        CancellationToken ct)
    {
        if (rows.Count == 0)
        {
            return 0;
        }

        if (rows.Count == 1)
        {
            try
            {
                await InsertAttemptAsync(context, rows, ct).ConfigureAwait(false);
                return 1;
            }
            catch (DbUpdateException ex) when (IsUniqueScopeConflict(ex))
            {
                return 0;
            }
        }

        try
        {
            await InsertAttemptAsync(context, rows, ct).ConfigureAwait(false);
            return rows.Count;
        }
        catch (DbUpdateException ex) when (IsUniqueScopeConflict(ex))
        {
            List<TeacherTeachingAssignment> remaining = [.. rows];
            await RemoveExistingAsync(context, remaining, ct).ConfigureAwait(false);
            if (remaining.Count == 0)
            {
                return 0;
            }

            if (remaining.Count == rows.Count)
            {
                int mid = remaining.Count / 2;
                int left = await SplitInsertAsync(context, remaining.GetRange(0, mid), ct).ConfigureAwait(false);
                int right = await SplitInsertAsync(
                    context, remaining.GetRange(mid, remaining.Count - mid), ct).ConfigureAwait(false);
                return left + right;
            }

            return await SplitInsertAsync(context, remaining, ct).ConfigureAwait(false);
        }
    }

    private static async Task InsertAttemptAsync(
        Pencil2DbContext context,
        List<TeacherTeachingAssignment> rows,
        CancellationToken ct)
    {
        foreach (TeacherTeachingAssignment row in rows)
        {
            context.Set<TeacherTeachingAssignment>().Add(row);
        }

        try
        {
            await SaveInsertAsync(context, ct).ConfigureAwait(false);
        }
        catch
        {
            DetachAttempt(context, rows);
            throw;
        }
    }

    /// <summary>
    /// A unique violation aborts the surrounding PostgreSQL transaction.
    /// The savepoint keeps the ambient unit usable and leaves earlier work intact.
    /// </summary>
    private static async Task SaveInsertAsync(Pencil2DbContext context, CancellationToken ct)
    {
        IDbContextTransaction? current = context.Database.CurrentTransaction;
        if (current is null)
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        await current.CreateSavepointAsync(SuggestionInsertSavepoint, ct).ConfigureAwait(false);
        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            await current.ReleaseSavepointAsync(SuggestionInsertSavepoint, ct).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            try
            {
                await current.RollbackToSavepointAsync(SuggestionInsertSavepoint, CancellationToken.None)
                    .ConfigureAwait(false);
                await current.ReleaseSavepointAsync(SuggestionInsertSavepoint, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception rollbackFailure)
            {
                throw new AggregateException(
                    "Teaching assignment insert and savepoint rollback both failed.",
                    failure,
                    rollbackFailure);
            }

            throw;
        }
    }

    private static async Task RemoveExistingAsync(
        Pencil2DbContext context,
        List<TeacherTeachingAssignment> pending,
        CancellationToken ct)
    {
        if (pending.Count == 0)
        {
            return;
        }

        HashSet<TeachingAssignmentIdentity> existing = await LoadExistingAsync(context, pending, ct)
            .ConfigureAwait(false);
        if (existing.Count == 0)
        {
            return;
        }

        pending.RemoveAll(row => existing.Contains(TeachingAssignmentIdentity.From(row)));
    }

    private static async Task<HashSet<TeachingAssignmentIdentity>> LoadExistingAsync(
        Pencil2DbContext context,
        List<TeacherTeachingAssignment> pending,
        CancellationToken ct)
    {
        var existing = new HashSet<TeachingAssignmentIdentity>();
        foreach (IGrouping<(string SchoolYear, string CycleCode), TeacherTeachingAssignment> group in pending.GroupBy(
            row => (row.SchoolYear, row.CycleCode)))
        {
            string schoolYear = group.Key.SchoolYear;
            string cycleCode = group.Key.CycleCode;
            int[] teacherIds = group.Select(row => row.TeacherId).Distinct().OrderBy(id => id).ToArray();
            foreach (int[] chunk in teacherIds.Chunk(TeachingAssignmentIdentity.ReadBatchSize))
            {
                int[] ids = chunk;
                var rows = await context.Set<TeacherTeachingAssignment>()
                    .AsNoTracking()
                    .Where(row => row.SchoolYear == schoolYear
                        && row.CycleCode == cycleCode
                        && ids.Contains(row.TeacherId))
                    .Select(row => new
                    {
                        row.TeacherId,
                        row.SchoolYear,
                        row.CycleCode,
                        row.LevelCode,
                        row.Section,
                        row.SubjectCode,
                    })
                    .ToListAsync(ct)
                    .ConfigureAwait(false);
                foreach (var row in rows)
                {
                    existing.Add(new TeachingAssignmentIdentity(
                        row.TeacherId,
                        row.SchoolYear,
                        row.CycleCode,
                        row.LevelCode,
                        row.Section,
                        row.SubjectCode));
                }
            }
        }

        return existing;
    }

    private static void DetachAttempt(
        Pencil2DbContext context, List<TeacherTeachingAssignment> rows)
    {
        foreach (TeacherTeachingAssignment row in rows)
        {
            EntityEntry<TeacherTeachingAssignment> entry = context.Entry(row);
            if (entry.State != EntityState.Detached)
            {
                entry.State = EntityState.Detached;
            }

            row.Id = 0;
        }
    }

    private static bool IsUniqueScopeConflict(DbUpdateException exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException postgres)
            {
                if (postgres.SqlState == PostgresErrorCodes.UniqueViolation
                    && NamesUniqueScopeIndex(postgres.ConstraintName, postgres.MessageText, postgres.Message))
                {
                    return true;
                }

                continue;
            }

            if (current is SqliteException sqlite
                && sqlite.SqliteErrorCode == 19
                && NamesUniqueScopeIndex(sqlite.Message))
            {
                return true;
            }
        }

        return false;
    }

    private static bool NamesUniqueScopeIndex(params string?[] texts)
    {
        foreach (string? text in texts)
        {
            if (text?.Contains(UniqueScopeIndexName, StringComparison.Ordinal) == true)
            {
                return true;
            }
        }

        return false;
    }
}
