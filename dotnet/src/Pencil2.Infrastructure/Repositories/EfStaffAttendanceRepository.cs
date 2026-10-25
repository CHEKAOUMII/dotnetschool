// Staff-section rebuild plan §4.2: EF adapter for the staff-attendance port.
// staff_attendance has no unique key (legacy-faithful): SaveBatchAsync applies the
// application-level conflict check (repos/staff-attendance.js findConflict — same
// teacher identity + date + type, plus absence_period for absences) inside one
// SaveChanges, so the batch is atomic and duplicates are skipped and reported.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfStaffAttendanceRepository : IStaffAttendanceRepository
{
    private readonly AmbientDbScope _db;

    public EfStaffAttendanceRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<StaffAttendanceBatchOutcome> SaveBatchAsync(
        IReadOnlyList<StaffAttendanceRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return new StaffAttendanceBatchOutcome(0, [], []);
        }

        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        string schoolYear = records[0].SchoolYear;
        List<DateOnly> dates = [.. records.Select(r => r.AttendanceDate).Distinct()];

        // Candidates for the conflict check: live rows of the same year on any batch date.
        List<StaffAttendanceRecord> existing = await context.StaffAttendanceRecords
            .Where(r => r.SchoolYear == schoolYear && dates.Contains(r.AttendanceDate))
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

        // Report after the save so batch-internal conflicts carry the stored row id.
        List<StaffAttendanceDuplicate> duplicates = conflicts
            .Select(c => new StaffAttendanceDuplicate(
                c.Record.AttendanceDate, c.Record.Type, c.Record.AbsencePeriod, c.Conflict.Id))
            .ToList();
        return new StaffAttendanceBatchOutcome(toInsert.Count, savedDates, duplicates);
    }

    /// <summary>Legacy findConflict: identity (id, else name) + date + type (+ period for absences).</summary>
    private static StaffAttendanceRecord? FindConflict(
        IEnumerable<StaffAttendanceRecord> existing, StaffAttendanceRecord record)
    {
        foreach (StaffAttendanceRecord candidate in existing)
        {
            if (candidate.AttendanceDate != record.AttendanceDate
                || candidate.Type != record.Type)
            {
                continue;
            }

            bool sameIdentity = record.TeacherId is > 0
                ? candidate.TeacherId == record.TeacherId
                : string.Equals(candidate.TeacherName?.Trim(), record.TeacherName?.Trim(), StringComparison.Ordinal);
            if (!sameIdentity)
            {
                continue;
            }

            if (record.Type == AttendanceType.Absence && candidate.AbsencePeriod != record.AbsencePeriod)
            {
                continue;
            }

            return candidate;
        }

        return null;
    }

    public async Task UpdateAsync(StaffAttendanceRecord record, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        StaffAttendanceRecord? stored = await context.StaffAttendanceRecords
            .FirstOrDefaultAsync(r => r.Id == record.Id, ct).ConfigureAwait(false);
        if (stored is null)
        {
            return;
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
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        StaffAttendanceRecord? stored = await context.StaffAttendanceRecords
            .FirstOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        if (stored is null)
        {
            return;
        }

        context.StaffAttendanceRecords.Remove(stored);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StaffAttendanceRecord>> QueryAsync(
        StaffAttendanceEntryFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        using DbContextLease lease = _db.Lease();
        var rows = lease.Context.StaffAttendanceRecords.AsNoTracking()
            .Where(r => r.SchoolYear == filter.SchoolYear);
        if (filter.From.HasValue)
        {
            rows = rows.Where(r => r.AttendanceDate >= filter.From.Value);
        }

        if (filter.To.HasValue)
        {
            rows = rows.Where(r => r.AttendanceDate <= filter.To.Value);
        }

        if (filter.Type.HasValue)
        {
            rows = rows.Where(r => r.Type == filter.Type.Value);
        }

        List<StaffAttendanceRecord> list = await rows
            .OrderByDescending(r => r.AttendanceDate).ThenByDescending(r => r.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        return list;
    }

    public Task<int> CountAsync(string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        return lease.Context.StaffAttendanceRecords.AsNoTracking()
            .CountAsync(r => r.SchoolYear == schoolYear, ct);
    }

    public async Task<StaffAttendanceMonthStats> GetStatsAsync(
        string schoolYear, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        var rows = lease.Context.StaffAttendanceRecords.AsNoTracking()
            .Where(r => r.SchoolYear == schoolYear);
        int yearTotal = await rows.CountAsync(ct).ConfigureAwait(false);
        int monthAbsences = await rows
            .Where(r => r.AttendanceDate.Year == today.Year
                && r.AttendanceDate.Month == today.Month
                && r.Type == AttendanceType.Absence)
            .CountAsync(ct).ConfigureAwait(false);
        int monthLates = await rows
            .Where(r => r.AttendanceDate.Year == today.Year
                && r.AttendanceDate.Month == today.Month
                && r.Type == AttendanceType.Late)
            .CountAsync(ct).ConfigureAwait(false);
        return new StaffAttendanceMonthStats(monthAbsences, monthLates, yearTotal);
    }
}
