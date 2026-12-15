// Staff-section rebuild plan §4.2: EF adapter for the staff-attendance port.
// staff_attendance has no unique key (legacy-faithful): SaveBatchAsync applies the
// application-level conflict check (repos/staff-attendance.js findConflict — same
// teacher identity + date + type, plus absence_period for absences) inside one
// SaveChanges, so the batch is atomic and duplicates are skipped and reported.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfStaffAttendanceRepository : IStaffAttendanceRepository
{
    private const int DefaultPageSize = 20;

    private readonly AmbientDbScope _db;
    private readonly TimeProvider _clock;

    public EfStaffAttendanceRepository(
        IDbContextFactory<Pencil2DbContext> factory,
        AmbientDbScope? ambient = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<StaffAttendanceRecord?> FindByIdAsync(int id, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.StaffAttendanceRecords.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id && !r.DeletedAt.HasValue, ct)
            .ConfigureAwait(false);
    }

    public async Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
        IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return new StaffAttendanceBatchOutcome(0, [], []);
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        string schoolYear = records[0].SchoolYear;
        List<DateOnly> dates = [.. records.Select(r => r.AttendanceDate).Distinct()];

        await using var transaction = _db.HasActiveUnit
            ? null
            : await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Candidates for the conflict check: live rows of the same year on any batch date.
        List<StaffAttendanceRecord> existing = await context.StaffAttendanceRecords.AsNoTracking()
            .Where(r => r.SchoolYear == schoolYear && dates.Contains(r.AttendanceDate) && !r.DeletedAt.HasValue)
            .ToListAsync(ct).ConfigureAwait(false);

        List<DateOnly> savedDates = [];
        List<StaffAttendanceRecord> toInsert = [];
        List<(StaffAttendanceRecord Record, StaffAttendanceRecord Conflict)> conflicts = [];
        foreach (StaffAttendanceRecord record in records)
        {
            if (FindConflict(existing, record) is { } conflict)
            {
                conflicts.Add((record, conflict));
                continue;
            }

            toInsert.Add(record);
            existing.Add(record); // batch-internal duplicates also conflict (legacy saveBatch loop)
            savedDates.Add(record.AttendanceDate);
        }

        if (toInsert.Count > 0)
        {
            context.StaffAttendanceRecords.AddRange(toInsert);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        // Report after the save so batch-internal conflicts carry the stored row id.
        List<StaffAttendanceDuplicate> duplicates = conflicts
            .Select(c => new StaffAttendanceDuplicate(
                c.Record.AttendanceDate, c.Record.Type, c.Record.AbsencePeriod, c.Conflict.Id))
            .ToList();
        return new StaffAttendanceBatchOutcome(toInsert.Count, savedDates, duplicates);
    }

    /// <summary>
    /// Checks conflict: same teacher identity + date.
    /// Both Late -> conflict.
    /// Both Absence -> FullDay conflicts with FullDay, Morning, and Afternoon;
    /// Morning conflicts with Morning; Afternoon conflicts with Afternoon.
    /// Morning and Afternoon do NOT conflict.
    /// Soft-deleted records and the record itself (if updating) are excluded.
    /// </summary>
    internal static StaffAttendanceRecord? FindConflict(
        IEnumerable<StaffAttendanceRecord> existing, StaffAttendanceRecord record)
    {
        foreach (StaffAttendanceRecord candidate in existing)
        {
            if (candidate.DeletedAt.HasValue)
            {
                continue;
            }

            if (candidate.Id != 0 && record.Id != 0 && candidate.Id == record.Id)
            {
                continue;
            }

            if (candidate.AttendanceDate != record.AttendanceDate)
            {
                continue;
            }

            bool sameIdentity = record.TeacherId is > 0 && candidate.TeacherId is > 0
                ? candidate.TeacherId == record.TeacherId
                : string.Equals(candidate.TeacherName?.Trim(), record.TeacherName?.Trim(), StringComparison.Ordinal);
            if (!sameIdentity)
            {
                continue;
            }

            if (record.Type == AttendanceType.Late && candidate.Type == AttendanceType.Late)
            {
                return candidate;
            }

            if (record.Type == AttendanceType.Absence && candidate.Type == AttendanceType.Absence)
            {
                if (record.AbsencePeriod == AbsencePeriod.FullDay || candidate.AbsencePeriod == AbsencePeriod.FullDay)
                {
                    return candidate;
                }

                if (record.AbsencePeriod == candidate.AbsencePeriod)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public async Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        await using var transaction = _db.HasActiveUnit
            ? null
            : await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        StaffAttendanceRecord? stored = await context.StaffAttendanceRecords
            .FirstOrDefaultAsync(r => r.Id == record.Id && !r.DeletedAt.HasValue, ct)
            .ConfigureAwait(false);
        if (stored is null)
        {
            throw new BusinessRuleException("لم يتم العثور على السجل");
        }

        if (!string.Equals(stored.SchoolYear, record.SchoolYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("السجل غير تابع للسنة الدراسية المحددة");
        }

        List<StaffAttendanceRecord> existing = await context.StaffAttendanceRecords.AsNoTracking()
            .Where(r => r.SchoolYear == stored.SchoolYear
                && r.AttendanceDate == record.AttendanceDate
                && r.Id != record.Id
                && !r.DeletedAt.HasValue)
            .ToListAsync(ct).ConfigureAwait(false);

        if (FindConflict(existing, record) is not null)
        {
            throw new BusinessRuleException("يوجد تعارض مع سجل غياب أو تأخر آخر لنفس اليوم");
        }

        stored.TeacherId = record.TeacherId;
        stored.TeacherName = record.TeacherName;
        stored.Subject = record.Subject;
        stored.AttendanceDate = record.AttendanceDate;
        stored.Type = record.Type;
        stored.AbsencePeriod = record.AbsencePeriod;
        stored.ArrivalTime = record.ArrivalTime;
        stored.LateDuration = record.LateDuration;
        stored.Reason = record.Reason;
        stored.Notes = record.Notes;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        await using var transaction = _db.HasActiveUnit
            ? null
            : await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        StaffAttendanceRecord? stored = await context.StaffAttendanceRecords
            .FirstOrDefaultAsync(r => r.Id == id && !r.DeletedAt.HasValue, ct)
            .ConfigureAwait(false);
        if (stored is null)
        {
            return;
        }

        stored.DeletedAt = _clock.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
        StaffAttendanceEntryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<StaffAttendanceRecord> rows = ApplyFilter(
            context.StaffAttendanceRecords.AsNoTracking(), filter, context.Database.IsNpgsql());

        return await rows
            .OrderByDescending(r => r.AttendanceDate).ThenByDescending(r => r.Id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<StaffAttendanceRecordPage> QueryPageAsync(
        StaffAttendanceEntryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<StaffAttendanceRecord> rows = ApplyFilter(
            context.StaffAttendanceRecords.AsNoTracking(), filter, context.Database.IsNpgsql());

        int total = await rows.CountAsync(ct).ConfigureAwait(false);
        if (total == 0)
        {
            return new StaffAttendanceRecordPage(0, []);
        }

        int pageSize = filter.PageSize > 0 ? filter.PageSize : DefaultPageSize;
        int totalPages = Pagination.TotalPages(total, pageSize);
        int page = Pagination.ClampPage(filter.Page, totalPages);
        int start = (page - 1) * pageSize;

        List<StaffAttendanceRecord> records = await rows
            .OrderByDescending(r => r.AttendanceDate).ThenByDescending(r => r.Id)
            .Skip(start)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
        return new StaffAttendanceRecordPage(total, records);
    }

    public async Task<int> CountAsync(string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.StaffAttendanceRecords.AsNoTracking()
            .CountAsync(r => r.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);
    }

    public async Task<StaffAttendanceMonthStats> GetStatsAsync(
        string schoolYear, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        DateOnly monthStart = new(today.Year, today.Month, 1);
        DateOnly nextMonthStart = monthStart.AddMonths(1);

        await using DbContextLease lease = _db.Lease();
        var summary = await lease.Context.StaffAttendanceRecords.AsNoTracking()
            .Where(r => r.SchoolYear == schoolYear)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                YearTotal = g.Count(),
                MonthAbsences = g.Count(r =>
                    r.AttendanceDate >= monthStart
                    && r.AttendanceDate < nextMonthStart
                    && r.Type == AttendanceType.Absence),
                MonthLates = g.Count(r =>
                    r.AttendanceDate >= monthStart
                    && r.AttendanceDate < nextMonthStart
                    && r.Type == AttendanceType.Late),
            })
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        return summary is null
            ? new StaffAttendanceMonthStats(0, 0, 0)
            : new StaffAttendanceMonthStats(summary.MonthAbsences, summary.MonthLates, summary.YearTotal);
    }

    private static IQueryable<StaffAttendanceRecord> ApplyFilter(
        IQueryable<StaffAttendanceRecord> query,
        StaffAttendanceEntryFilter filter,
        bool isNpgsql)
    {
        query = query.Where(r => r.SchoolYear == filter.SchoolYear);
        if (filter.From.HasValue)
        {
            query = query.Where(r => r.AttendanceDate >= filter.From.Value);
        }

        if (filter.To.HasValue)
        {
            query = query.Where(r => r.AttendanceDate <= filter.To.Value);
        }

        if (filter.Type.HasValue)
        {
            query = query.Where(r => r.Type == filter.Type.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.TeacherQuery))
        {
            string folded = FoldArabicForLike(filter.TeacherQuery.Trim());
            string pattern = "%" + EscapeLike(folded) + "%";
            query = isNpgsql
                ? query.Where(r => r.TeacherName != null
                    && EF.Functions.ILike(
                        r.TeacherName
                            .Replace("أ", "ا")
                            .Replace("إ", "ا")
                            .Replace("آ", "ا")
                            .Replace("ٱ", "ا")
                            .Replace("ة", "ه")
                            .Replace("ى", "ي"),
                        pattern,
                        "\\"))
                : query.Where(r => r.TeacherName != null
                    && EF.Functions.Like(
                        r.TeacherName
                            .Replace("أ", "ا")
                            .Replace("إ", "ا")
                            .Replace("آ", "ا")
                            .Replace("ٱ", "ا")
                            .Replace("ة", "ه")
                            .Replace("ى", "ي"),
                        pattern,
                        "\\"));
        }

        return query;
    }

    private static string FoldArabicForLike(string value) =>
        value.Replace("أ", "ا", StringComparison.Ordinal)
            .Replace("إ", "ا", StringComparison.Ordinal)
            .Replace("آ", "ا", StringComparison.Ordinal)
            .Replace("ٱ", "ا", StringComparison.Ordinal)
            .Replace("ة", "ه", StringComparison.Ordinal)
            .Replace("ى", "ي", StringComparison.Ordinal);

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
