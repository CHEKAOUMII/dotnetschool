// Pencil2 — EF implementation of IGradeImportStore (design §6.1/§9). Every call
// leases the ambient unit's context, so the committer's batch/ledger writes and the
// undo service's delete/restore/mark-undone writes share the import transaction.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfGradeImportStore : IGradeImportStore
{
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfGradeImportStore(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task EnsureSubjectsAsync(
        IReadOnlyCollection<string> subjectLabels, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subjectLabels);
        List<string> labels = [.. subjectLabels
            .Select(label => (label ?? string.Empty).Trim())
            .Where(label => label.Length > 0)
            .Distinct(StringComparer.Ordinal)];
        if (labels.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // Ignore the soft-delete filter: a deleted row still satisfies the grades FK,
        // so recreating it would collide on the natural key.
        HashSet<string> existing = [.. await context.EducationSubjects
            .IgnoreQueryFilters()
            .Where(subject => labels.Contains(subject.SubjectCode))
            .Select(subject => subject.SubjectCode)
            .ToListAsync(ct).ConfigureAwait(false)];

        int sortOrder = 999;
        foreach (string label in labels)
        {
            if (!existing.Add(label))
            {
                continue;
            }

            context.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = label,
                LabelAr = label,
                SortOrder = sortOrder++,
                IsActive = true,
                Source = RuleSource.Custom,
            });
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> CreateBatchAsync(GradeImportBatch batch, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        context.GradeImportBatches.Add(batch);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return batch.Id;
    }

    public async Task CompleteBatchAsync(
        int batchId, int inserted, int updated, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        GradeImportBatch batch = await context.GradeImportBatches
            .FirstOrDefaultAsync(row => row.Id == batchId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Grade import batch {batchId} no longer exists.");
        batch.Inserted = inserted;
        batch.Updated = updated;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task AddChangesAsync(
        IReadOnlyList<GradeImportChange> changes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        context.GradeImportChanges.AddRange(changes);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<GradeImportBatch?> GetBatchAsync(int batchId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.GradeImportBatches
            .AsNoTracking()
            .FirstOrDefaultAsync(batch => batch.Id == batchId, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeImportBatch>> ListBatchesAsync(
        IReadOnlyCollection<int> batchIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(batchIds);
        if (batchIds.Count == 0)
        {
            return Array.Empty<GradeImportBatch>();
        }

        List<int> ids = [.. batchIds.Distinct()];
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.GradeImportBatches
            .AsNoTracking()
            .Where(batch => ids.Contains(batch.Id))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<GradeImportBatch?> GetLatestOpenBatchAsync(
        string schoolYear,
        string cycleCode,
        string? section,
        string subjectCode,
        string? semester,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        IQueryable<GradeImportBatch> query = lease.Context.GradeImportBatches
            .AsNoTracking()
            .Where(batch => batch.SchoolYear == schoolYear
                && batch.CycleCode == cycleCode
                && batch.SubjectCode == subjectCode
                && batch.UndoneAt == null);
        // EF's null semantics need explicit IS NULL predicates for a destination
        // whose section/semester is empty.
        query = section is null
            ? query.Where(batch => batch.Section == null)
            : query.Where(batch => batch.Section == section);
        query = semester is null
            ? query.Where(batch => batch.Semester == null)
            : query.Where(batch => batch.Semester == semester);
        return await query
            .OrderByDescending(batch => batch.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeImportChange>> ListChangesAsync(
        int batchId, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.GradeImportChanges
            .AsNoTracking()
            .Where(change => change.BatchId == batchId)
            .OrderBy(change => change.Id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeRecord>> ListGradesAsync(
        IReadOnlyCollection<int> gradeIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(gradeIds);
        if (gradeIds.Count == 0)
        {
            return Array.Empty<GradeRecord>();
        }

        List<int> ids = [.. gradeIds.Distinct()];
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Grades
            .AsNoTracking()
            .Where(grade => ids.Contains(grade.Id))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteGradesAsync(
        IReadOnlyCollection<int> gradeIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(gradeIds);
        if (gradeIds.Count == 0)
        {
            return;
        }

        List<int> ids = [.. gradeIds.Distinct()];
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        List<GradeRecord> rows = await context.Grades
            .Where(grade => ids.Contains(grade.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (GradeRecord row in rows)
        {
            row.DeletedAt = now;
        }
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RestoreGradesAsync(
        IReadOnlyList<GradeRestoreRow> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return;
        }

        List<int> ids = [.. rows.Select(row => row.GradeId).Distinct()];
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<GradeRecord> stored = await context.Grades
            .Where(grade => ids.Contains(grade.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<int, GradeRecord> byId = stored.ToDictionary(grade => grade.Id);
        foreach (GradeRestoreRow restore in rows)
        {
            if (byId.TryGetValue(restore.GradeId, out GradeRecord? grade))
            {
                grade.Grade = restore.Grade;
                grade.Absence = restore.Absence;
            }
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task MarkBatchUndoneAsync(
        int batchId, DateTime undoneAtUtc, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        GradeImportBatch batch = await context.GradeImportBatches
            .FirstOrDefaultAsync(row => row.Id == batchId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Grade import batch {batchId} no longer exists.");
        batch.UndoneAt = undoneAtUtc;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }
}
