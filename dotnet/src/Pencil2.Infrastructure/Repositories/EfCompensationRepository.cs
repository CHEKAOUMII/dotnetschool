// Staff-section rebuild plan §4.2: EF adapter for the compensation port. Seeding is
// idempotent on the legacy unique key (absence_date, teacher_name, section,
// period_slot, school_year): rows whose key already exists live are skipped, which
// reproduces INSERT OR IGNORE semantics on the tracked, audited path (the partial
// unique index stays the concurrency backstop). The 60-day cap for completed rows is
// enforced here (§5.5, legacy-faithful), not in the view.
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfCompensationRepository : ICompensationRepository
{
    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfCompensationRepository(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<CompensationSeedOutcome> InsertIgnoreBatchAsync(
        IReadOnlyList<CompensationSession> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return new CompensationSeedOutcome(0, 0);
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<CompensationSession> toInsert = await FilterNewSessionsAsync(context, rows, excludeIds: null, ct)
            .ConfigureAwait(false);

        if (toInsert.Count > 0)
        {
            context.CompensationSessions.AddRange(toInsert);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new CompensationSeedOutcome(toInsert.Count, rows.Count - toInsert.Count);
    }

    public async Task<IReadOnlyList<CompensationSession>> QueryAsync(
        CompensationFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using DbContextLease lease = _db.Lease();
        int page = Math.Max(1, filter.Page);
        int pageSize = Math.Max(1, filter.PageSize);
        return await BuildFilteredQuery(lease.Context, filter)
            .OrderBy(c => c.Compensated).ThenByDescending(c => c.AbsenceDate).ThenBy(c => c.PeriodSlot)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    private static IQueryable<CompensationSession> BuildFilteredQuery(
        Pencil2DbContext context, CompensationFilter filter)
    {
        DateOnly completedFloor = filter.To.AddDays(-60);
        var rows = context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == filter.SchoolYear
                && c.AbsenceDate >= filter.From && c.AbsenceDate <= filter.To);
        if (!string.IsNullOrEmpty(filter.Section))
        {
            rows = rows.Where(c => c.Section == filter.Section);
        }

        if (!string.IsNullOrEmpty(filter.Subject))
        {
            rows = rows.Where(c => c.Subject == filter.Subject);
        }

        if (!string.IsNullOrEmpty(filter.TeacherName))
        {
            rows = rows.Where(c => c.TeacherName == filter.TeacherName);
        }

        if (filter.Done.HasValue)
        {
            bool done = filter.Done.Value;
            rows = rows.Where(c => c.Compensated == done);
        }

        // Pending always (legacy); completed rows carry the 60-day cap.
        return rows.Where(c => !c.Compensated || c.CompensatedDate >= completedFloor);
    }

    public async Task<int> CountFilteredAsync(CompensationFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using DbContextLease lease = _db.Lease();
        return await BuildFilteredQuery(lease.Context, filter).CountAsync(ct).ConfigureAwait(false);
    }

    public async Task SetDoneAsync(IReadOnlyList<int> ids, bool done, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<CompensationSession> rows = await context.CompensationSessions
            .Where(c => ids.Contains(c.Id)).ToListAsync(ct).ConfigureAwait(false);
        foreach (CompensationSession row in rows)
        {
            row.Compensated = done;
            row.CompensatedDate = done ? today : null;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<CompensationStats> GetStatsAsync(
        string schoolYear, DateOnly from, DateOnly through, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        await using DbContextLease lease = _db.Lease();
        DateOnly completedFloor = through.AddDays(-60);
        var summary = await lease.Context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == schoolYear && c.AbsenceDate >= from && c.AbsenceDate <= through
                && (!c.Compensated || c.CompensatedDate >= completedFloor))
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Done = g.Count(c => c.Compensated),
            })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        int total = summary?.Total ?? 0;
        int done = summary?.Done ?? 0;
        return new CompensationStats(total, total - done, done);
    }

    private async Task<IReadOnlyList<CompensationTopItem>> TopPendingAsync(
        string schoolYear, DateOnly from, DateOnly through, int count,
        Expression<Func<CompensationSession, string>> label, CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == schoolYear && c.AbsenceDate >= from && c.AbsenceDate <= through
                && !c.Compensated)
            .GroupBy(label)
            .Select(g => new { Label = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).ThenBy(x => x.Label)
            .Take(count)
            .Select(x => new CompensationTopItem(x.Label, x.Count))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
        string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
        TopPendingAsync(schoolYear, from, through, count, c => c.TeacherName, ct);

    public Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
        string schoolYear, DateOnly from, DateOnly through, int count, CancellationToken ct = default) =>
        TopPendingAsync(schoolYear, from, through, count, c => c.Section, ct);

    public async Task<IReadOnlyList<string>> GetDistinctValuesAsync(
        string schoolYear, CompensationDistinctField field, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        await using DbContextLease lease = _db.Lease();
        var rows = lease.Context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == schoolYear);
        Expression<Func<CompensationSession, string?>> selector = field switch
        {
            CompensationDistinctField.Subject => c => c.Subject,
            CompensationDistinctField.TeacherName => c => c.TeacherName,
            _ => c => c.Section,
        };
        List<string?> values = await rows.Select(selector).Distinct().ToListAsync(ct).ConfigureAwait(false);
        return [.. values.Where(v => !string.IsNullOrEmpty(v)).OrderBy(v => v, StringComparer.Ordinal)
            .Select(v => v!)];
    }

    public async Task<IReadOnlyList<CompensationSession>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == schoolYear)
            .OrderBy(c => c.AbsenceDate).ThenBy(c => c.Id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CompensationSession>> ListCompletedOnDateAsync(
        string schoolYear, DateOnly day, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.CompensationSessions.AsNoTracking()
            .Where(row => row.SchoolYear == schoolYear
                && row.Compensated
                && (row.CompensatedDate == day || (row.CompensatedDate == null && row.AbsenceDate == day)))
            .OrderBy(row => row.AbsenceDate)
            .ThenBy(row => row.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CompensationSession>> GetSessionsForTeacherAndDateAsync(
        string schoolYear, int? teacherId, string teacherName, DateOnly targetDate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        await using DbContextLease lease = _db.Lease();
        var query = lease.Context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == schoolYear && c.AbsenceDate == targetDate && !c.DeletedAt.HasValue);

        string trimmedName = teacherName?.Trim() ?? string.Empty;
        if (teacherId is > 0)
        {
            query = trimmedName.Length > 0
                ? query.Where(c => c.TeacherId == teacherId || (c.TeacherId == null && c.TeacherName == trimmedName))
                : query.Where(c => c.TeacherId == teacherId);
        }
        else
        {
            query = query.Where(c => c.TeacherId == null && c.TeacherName == trimmedName);
        }

        return await query
            .OrderBy(c => c.PeriodSlot)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task ReconcileSessionsAsync(
        IReadOnlyList<int> toDeleteIds, IReadOnlyList<CompensationSession> toAdd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(toDeleteIds);
        ArgumentNullException.ThrowIfNull(toAdd);
        if (toDeleteIds.Count == 0 && toAdd.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        await using var transaction = _db.HasActiveUnit
            ? null
            : await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        if (toDeleteIds.Count > 0)
        {
            List<CompensationSession> sessionsToDelete = await context.CompensationSessions
                .Where(c => toDeleteIds.Contains(c.Id) && !c.DeletedAt.HasValue)
                .ToListAsync(ct).ConfigureAwait(false);

            DateTime now = _clock.GetUtcNow().UtcDateTime;
            foreach (CompensationSession session in sessionsToDelete)
            {
                if (session.Compensated)
                {
                    throw new BusinessRuleException(
                        "لا يمكن تعديل أو حذف الغياب لوجود حصص تعويضية مكتملة مرتبطة به. يرجى التراجع عن إنجاز التعويض أولاً.");
                }
                session.DeletedAt = now;
            }
        }

        if (toAdd.Count > 0)
        {
            List<CompensationSession> reallyToAdd = await FilterNewSessionsAsync(context, toAdd, toDeleteIds, ct)
                .ConfigureAwait(false);
            if (reallyToAdd.Count > 0)
            {
                context.CompensationSessions.AddRange(reallyToAdd);
            }
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<List<CompensationSession>> FilterNewSessionsAsync(
        Pencil2DbContext context,
        IReadOnlyList<CompensationSession> candidates,
        IReadOnlyList<int>? excludeIds,
        CancellationToken ct)
    {
        string schoolYear = candidates[0].SchoolYear;
        DateOnly minDate = candidates.Min(r => r.AbsenceDate);
        DateOnly maxDate = candidates.Max(r => r.AbsenceDate);
        HashSet<string> names = [.. candidates.Select(r => r.TeacherName)];

        // Existing live keys for the batch window (also covers batch-internal duplicates).
        IQueryable<CompensationSession> query = context.CompensationSessions.AsNoTracking()
            .Where(c => c.SchoolYear == schoolYear
                && c.AbsenceDate >= minDate && c.AbsenceDate <= maxDate
                && names.Contains(c.TeacherName)
                && !c.DeletedAt.HasValue);
        if (excludeIds is { Count: > 0 })
        {
            query = query.Where(c => !excludeIds.Contains(c.Id));
        }

        var existing = await query
            .Select(c => new
            {
                c.AbsenceDate,
                c.TeacherName,
                c.Section,
                c.PeriodSlot,
                c.PeriodTime,
                c.SchoolYear,
            })
            .ToListAsync(ct).ConfigureAwait(false);

        HashSet<(DateOnly, string, string, string, string)> keys = [..
            existing.Select(c => (
                c.AbsenceDate,
                c.TeacherName,
                c.Section,
                StaffSessionIdentity.SlotKey(new CompensationSession
                {
                    PeriodSlot = c.PeriodSlot,
                    PeriodTime = c.PeriodTime,
                }),
                c.SchoolYear))];

        List<CompensationSession> toInsert = [];
        foreach (CompensationSession row in candidates)
        {
            var key = (row.AbsenceDate, row.TeacherName, row.Section, StaffSessionIdentity.SlotKey(row), row.SchoolYear);
            if (keys.Add(key))
            {
                toInsert.Add(row);
            }
        }

        return toInsert;
    }
}
