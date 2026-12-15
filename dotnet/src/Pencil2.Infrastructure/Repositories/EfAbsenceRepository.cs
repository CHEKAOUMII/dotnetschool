using System.Data;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Absences;
using Pencil2.Application.Students;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IAbsenceRepository"/>. Each operation leases
/// a context from the ambient scope: a short-lived context of its own, or the
/// unit-of-work context when one is active, so service writes commit or roll
/// back together. Every query is partitioned by (schoolYear, cycleCode);
/// soft-deleted rows are excluded by the global filter. There is no database FK
/// to students (the legacy <c>student_id</c> is long while <c>Student.Id</c> is
/// int), so <see cref="UpsertAsync"/> resolves the owner by (code, school_year)
/// and stamps the authoritative id, code and cycle onto every row it writes.
/// </summary>
public sealed class EfAbsenceRepository : IAbsenceRepository
{
    private readonly AmbientDbScope _db;

    public EfAbsenceRepository(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = await Base(context, schoolYear, cycleCode).ToListAsync(ct)
            .ConfigureAwait(false);
        return await WithStudentsAsync(context, rows, schoolYear, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
        long studentId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (studentId <= 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = await Base(context, schoolYear, cycleCode)
            .Where(a => a.StudentId == studentId)
            .ToListAsync(ct).ConfigureAwait(false);
        return await WithStudentsAsync(context, rows, schoolYear, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = await Base(context, schoolYear, cycleCode)
            .Where(a => a.StudentCode == studentCode)
            .ToListAsync(ct).ConfigureAwait(false);
        return await WithStudentsAsync(context, rows, schoolYear, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> GetByStudentCodesAsync(
        IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        if (studentCodes.Count == 0)
        {
            return [];
        }

        string[] distinctCodes = studentCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToArray();
        if (distinctCodes.Length == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = [];
        foreach (string[] chunk in distinctCodes.Chunk(500))
        {
            rows.AddRange(await Base(context, schoolYear, cycleCode)
                .Where(a => chunk.Contains(a.StudentCode))
                .ToListAsync(ct).ConfigureAwait(false));
        }

        return await WithStudentsAsync(context, rows, schoolYear, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
        string section, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Student> students = await StudentsAsync(context, schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        Dictionary<int, Student> byId = students.ToDictionary(s => s.Id);
        Dictionary<string, Student> byCode = students.ToDictionary(s => s.Code, StringComparer.Ordinal);
        List<Absence> rows = await Base(context, schoolYear, cycleCode).ToListAsync(ct)
            .ConfigureAwait(false);
        return rows
            .Where(a => string.Equals(OwnerOf(a, byId, byCode)?.Section, section, StringComparison.Ordinal))
            .Select(a => ToDto(a, byId, byCode))
            .ToList();
    }

    /// <summary>Project only dated marks for the current roster and requested week.</summary>
    public async Task<IReadOnlyList<WeeklyLegacyAbsenceMarkDto>> GetWeeklyLegacyMarksAsync(
        string section, string schoolYear, string cycleCode,
        DateOnly weekStart, DateOnly weekEnd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(schoolYear);
        ArgumentNullException.ThrowIfNull(cycleCode);
        if (weekEnd < weekStart)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Absences
            .AsNoTracking()
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode
                && a.AbsenceDate != null
                && a.AbsenceDate.Value >= weekStart && a.AbsenceDate.Value <= weekEnd)
            .Where(a => context.Students.Any(s => s.Code == a.StudentCode
                && s.SchoolYear == schoolYear && s.CycleCode == cycleCode
                && s.Section == section && s.ArchivedAt == null))
            // The code already matches this section. Only an in-scope ID
            // resolving to another section can override that fallback.
            .Where(a => !context.Students.Any(s => (long)s.Id == a.StudentId
                && s.SchoolYear == schoolYear && s.CycleCode == cycleCode
                && s.Section != section))
            .OrderBy(a => a.StudentCode).ThenBy(a => a.Month)
            .ThenBy(a => a.AbsenceDate).ThenBy(a => a.AbsenceType)
            .Select(a => new WeeklyLegacyAbsenceMarkDto(
                a.StudentCode, a.AbsenceDate!.Value, a.AbsenceType))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<int> UpsertAsync(Absence row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? owner = await ResolveOwnerAsync(context, row, ct).ConfigureAwait(false);
        if (owner == null)
        {
            return 0;
        }

        ThrowIfArchived(owner);

        row.StudentId = owner.Id;
        row.StudentCode = owner.Code;
        row.CycleCode = owner.CycleCode;
        string canonicalMonth = AbsenceMonth.Canonicalize(row.Month);
        row.Month = canonicalMonth;

        await AcquireAbsenceMonthLocksAsync(
            context,
            [(row.StudentCode, row.SchoolYear, ResolveLockMonth(row))],
            ct).ConfigureAwait(false);

        List<Absence> matches = await context.Absences.Where(a =>
            a.StudentCode == row.StudentCode &&
            a.SchoolYear == row.SchoolYear &&
            a.AbsenceType == row.AbsenceType).ToListAsync(ct).ConfigureAwait(false);

        var existingMatches = matches.Where(a =>
            string.Equals(AbsenceMonth.Canonicalize(a.Month), canonicalMonth, StringComparison.Ordinal)).ToList();

        if (existingMatches.Count > 0)
        {
            Absence primary = existingMatches.FirstOrDefault(m =>
                string.Equals(m.Month, canonicalMonth, StringComparison.Ordinal)) ?? existingMatches[0];
            if (!string.Equals(primary.CycleCode, row.CycleCode, StringComparison.Ordinal))
            {
                return 0;
            }

            primary.StudentId = row.StudentId;
            primary.Month = canonicalMonth;
            primary.AbsenceDate = row.AbsenceDate;
            primary.Hours = row.Hours;
            primary.Days = row.Days;
            primary.Reason = row.Reason;

            DateTime now = context.UtcNow;
            foreach (Absence other in existingMatches)
            {
                if (!ReferenceEquals(other, primary))
                {
                    other.DeletedAt = now;
                }
            }

            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            return 1;
        }

        context.Absences.Add(row);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<IReadOnlyList<bool>> UpsertBatchAsync(
        IReadOnlyList<Absence> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        bool[] applied = new bool[rows.Count];

        string[] codes = rows.Select(r => (r.StudentCode ?? string.Empty).Trim())
            .Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        string[] years = rows.Select(r => r.SchoolYear).Distinct(StringComparer.Ordinal).ToArray();

        List<Student> students = new(codes.Length);
        foreach (string[] chunk in codes.Chunk(500))
        {
            students.AddRange(await context.Students.AsNoTracking()
                .Where(s => years.Contains(s.SchoolYear) && chunk.Contains(s.Code))
                .ToListAsync(ct).ConfigureAwait(false));
        }

        Dictionary<(string Code, string Year), Student> owners = students
            .GroupBy(s => (s.Code, s.SchoolYear))
            .ToDictionary(g => g.Key, g => g.First());
        if (students.FirstOrDefault(student => student.ArchivedAt != null) is Student archivedBatch)
        {
            ThrowIfArchived(archivedBatch);
        }

        List<(string StudentCode, string SchoolYear, string Month)> lockKeys = [];
        foreach (Absence row in rows)
        {
            string code = (row.StudentCode ?? string.Empty).Trim();
            if (owners.TryGetValue((code, row.SchoolYear), out Student? owner)
                && string.Equals(owner.CycleCode, row.CycleCode, StringComparison.Ordinal))
            {
                lockKeys.Add((owner.Code, row.SchoolYear, ResolveLockMonth(row)));
            }
        }

        await AcquireAbsenceMonthLocksAsync(context, lockKeys, ct).ConfigureAwait(false);

        Dictionary<AbsenceKey, List<Absence>> existingByKey = new();
        foreach (string[] chunk in codes.Chunk(500))
        {
            List<Absence> existing = await context.Absences
                .Where(a => years.Contains(a.SchoolYear) && chunk.Contains(a.StudentCode))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (Absence row in existing)
            {
                AbsenceKey key = KeyOf(row);
                if (!existingByKey.TryGetValue(key, out var list))
                {
                    list = new List<Absence>();
                    existingByKey[key] = list;
                }
                list.Add(row);
            }
        }

        DateTime now = context.UtcNow;

        for (int i = 0; i < rows.Count; i++)
        {
            Absence row = rows[i];
            string code = (row.StudentCode ?? string.Empty).Trim();
            if (!owners.TryGetValue((code, row.SchoolYear), out Student? owner))
            {
                throw new AbsenceValidationException(
                    $"لا يوجد تلميذ بالرمز {code} في هذه السنة الدراسية.");
            }

            if (!string.Equals(owner.CycleCode, row.CycleCode, StringComparison.Ordinal))
            {
                applied[i] = false;
                continue;
            }

            row.StudentId = owner.Id;
            row.StudentCode = owner.Code;
            row.CycleCode = owner.CycleCode;
            string canonicalMonth = AbsenceMonth.Canonicalize(row.Month);
            row.Month = canonicalMonth;
            AbsenceKey key = KeyOf(row);
            if (existingByKey.TryGetValue(key, out List<Absence>? matching) && matching.Count > 0)
            {
                Absence primary = matching.FirstOrDefault(m =>
                    string.Equals(m.Month, canonicalMonth, StringComparison.Ordinal)) ?? matching[0];
                if (!string.Equals(primary.CycleCode, row.CycleCode, StringComparison.Ordinal))
                {
                    applied[i] = false;
                    continue;
                }

                primary.StudentId = row.StudentId;
                primary.Month = canonicalMonth;
                primary.AbsenceDate = row.AbsenceDate;
                primary.Hours = row.Hours;
                primary.Days = row.Days;
                primary.Reason = row.Reason;

                foreach (Absence other in matching)
                {
                    if (!ReferenceEquals(other, primary))
                    {
                        other.DeletedAt = now;
                    }
                }
                matching.Clear();
                matching.Add(primary);
            }
            else
            {
                context.Absences.Add(row);
                existingByKey[key] = [row];
            }

            applied[i] = true;
        }

        if (applied.Any(value => value))
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return applied;
    }

    private readonly record struct AbsenceKey(
        string StudentCode, string Month, string SchoolYear, AbsenceType AbsenceType);

    private static AbsenceKey KeyOf(Absence row) =>
        new(row.StudentCode, AbsenceMonth.Canonicalize(row.Month), row.SchoolYear, row.AbsenceType);

    public async Task<AbsenceDto?> FindByIdAsync(long id, CancellationToken ct = default)
    {
        if (id <= 0)
        {
            return null;
        }

        await using DbContextLease lease = _db.Lease();
        Absence? row = await lease.Context.Absences.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == id, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        return new AbsenceDto(
            row.Id, row.StudentId, row.StudentCode, null, null,
            row.AbsenceDate, row.Month, row.AbsenceType, row.Hours, row.Days, row.Reason,
            row.SchoolYear, row.CycleCode ?? string.Empty);
    }

    public async Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        if (id <= 0)
        {
            return 0;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Absence? row = await context.Absences.FirstOrDefaultAsync(
            a => a.Id == id && a.CycleCode == cycleCode, ct).ConfigureAwait(false);
        if (row == null)
        {
            return 0;
        }

        await AcquireAbsenceMonthLocksAsync(
            context,
            [(row.StudentCode, row.SchoolYear, ResolveLockMonth(row))],
            ct).ConfigureAwait(false);

        context.Absences.Remove(row);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<int> DeleteByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        async Task<int> ExecuteDeleteAsync()
        {
            if (context.Database.IsNpgsql())
            {
                // Acquire exclusive year lock BEFORE enumerating rows so concurrent daily/monthly
                // inserts for the same school year cannot slip in between query and delete.
                await PostgresAdvisoryLocks.AcquireExclusiveYearLockAsync(context, schoolYear, ct)
                    .ConfigureAwait(false);
            }

            List<Absence> rows = await context.Absences
                .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode)
                .OrderBy(a => a.StudentCode).ThenBy(a => a.Month)
                .ToListAsync(ct).ConfigureAwait(false);

            List<AbsenceDay> days = await context.AbsenceDays
                .Where(d => d.SchoolYear == schoolYear && d.CycleCode == cycleCode)
                .ToListAsync(ct).ConfigureAwait(false);

            context.Absences.RemoveRange(rows);
            context.AbsenceDays.RemoveRange(days);

            List<ClassSessionStatus> statuses = await context.ClassSessionStatuses
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
                .ToListAsync(ct).ConfigureAwait(false);
            context.ClassSessionStatuses.RemoveRange(statuses);

            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            return rows.Count;
        }

        if (context.Database.IsNpgsql() && context.Database.CurrentTransaction is null)
        {
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx =
                await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            int deleted = await ExecuteDeleteAsync().ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return deleted;
        }

        return await ExecuteDeleteAsync().ConfigureAwait(false);
    }

    public async Task<AbsenceStatsDto> GetStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        AnalyticsSnapshot snapshot =
            await LoadAnalyticsSnapshotAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        return snapshot.Stats;
    }

    public async Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        AnalyticsSnapshot snapshot =
            await LoadAnalyticsSnapshotAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        return snapshot.Summaries;
    }

    public async Task<AbsenceAnalyticsDto> GetAnalyticsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        AnalyticsSnapshot snapshot =
            await LoadAnalyticsSnapshotAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        return new AbsenceAnalyticsDto(snapshot.Stats, snapshot.StudentAbsenceHours)
        {
            TotalRecords = snapshot.TotalRecords,
            TotalDays = snapshot.TotalDays,
        };
    }

    public async Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
        DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .Select(a => new ValueTuple<string, string, string>(
                a.StudentCode, a.Month, AbsenceTypeText.ToText(a.AbsenceType)))
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<MonthlyAbsenceImportResult> ApplyMonthlyBatchAsync(
        string schoolYear, string cycleCode, IReadOnlyList<MonthlyAbsenceWrite> writes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(writes);
        if (writes.Count == 0)
        {
            return new MonthlyAbsenceImportResult(0, 0, 0);
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        string[] codes = writes.Select(r => (r.StudentCode ?? string.Empty).Trim())
            .Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        List<Student> students = new(codes.Length);
        foreach (string[] chunk in codes.Chunk(500))
        {
            students.AddRange(await context.Students.AsNoTracking()
                .Where(s => s.SchoolYear == schoolYear && chunk.Contains(s.Code))
                .ToListAsync(ct).ConfigureAwait(false));
        }

        Dictionary<string, Student> owners = students
            .GroupBy(s => s.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (students.FirstOrDefault(student => student.ArchivedAt != null) is Student archivedMonth)
        {
            ThrowIfArchived(archivedMonth);
        }

        List<(string StudentCode, string SchoolYear, string Month)> lockKeys = [];
        foreach (MonthlyAbsenceWrite write in writes)
        {
            string code = (write.StudentCode ?? string.Empty).Trim();
            if (owners.TryGetValue(code, out Student? owner)
                && string.Equals(owner.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                lockKeys.Add((owner.Code, schoolYear, AbsenceMonth.Canonicalize(write.Month)));
            }
        }

        await AcquireAbsenceMonthLocksAsync(context, lockKeys, ct).ConfigureAwait(false);

        Dictionary<AbsenceKey, List<Absence>> existingByKey = new();
        foreach (string[] chunk in codes.Chunk(500))
        {
            List<Absence> existing = await context.Absences
                .Where(a => a.SchoolYear == schoolYear && chunk.Contains(a.StudentCode))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (Absence row in existing)
            {
                AbsenceKey key = KeyOf(row);
                if (!existingByKey.TryGetValue(key, out var list))
                {
                    list = new List<Absence>();
                    existingByKey[key] = list;
                }
                list.Add(row);
            }
        }

        int applied = 0;
        int cleared = 0;
        int skipped = 0;

        DateTime now = context.UtcNow;

        foreach (MonthlyAbsenceWrite write in writes)
        {
            string code = (write.StudentCode ?? string.Empty).Trim();
            if (code.Length == 0 || !owners.TryGetValue(code, out Student? owner))
            {
                skipped++;
                continue;
            }

            if (!string.Equals(owner.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                skipped++;
                continue;
            }

            string canonicalMonth = AbsenceMonth.Canonicalize(write.Month);
            AbsenceKey key = new(owner.Code, canonicalMonth, schoolYear, write.AbsenceType);
            existingByKey.TryGetValue(key, out List<Absence>? matching);

            if (matching != null && matching.Count > 0 && !string.Equals(matching[0].CycleCode, cycleCode, StringComparison.Ordinal))
            {
                skipped++;
                continue;
            }

            if (write.IsCleared || (write.Days == 0 && write.Hours == 0))
            {
                if (matching != null && matching.Count > 0)
                {
                    foreach (Absence row in matching)
                    {
                        row.DeletedAt = now;
                    }
                    existingByKey.Remove(key);
                    cleared++;
                }
            }
            else
            {
                if (matching != null && matching.Count > 0)
                {
                    Absence primary = matching.FirstOrDefault(m =>
                        string.Equals(m.Month, canonicalMonth, StringComparison.Ordinal)) ?? matching[0];
                    primary.StudentId = owner.Id;
                    primary.StudentCode = owner.Code;
                    primary.CycleCode = owner.CycleCode;
                    primary.Days = write.Days;
                    primary.Hours = write.Hours;
                    primary.Month = canonicalMonth;
                    primary.AbsenceDate = null;
                    primary.Reason = null;

                    foreach (Absence other in matching)
                    {
                        if (!ReferenceEquals(other, primary))
                        {
                            other.DeletedAt = now;
                        }
                    }
                    matching.Clear();
                    matching.Add(primary);
                }
                else
                {
                    Absence newRow = new()
                    {
                        StudentId = owner.Id,
                        StudentCode = owner.Code,
                        CycleCode = owner.CycleCode,
                        SchoolYear = schoolYear,
                        Month = canonicalMonth,
                        AbsenceType = write.AbsenceType,
                        Days = write.Days,
                        Hours = write.Hours,
                        AbsenceDate = null,
                        Reason = null,
                    };
                    context.Absences.Add(newRow);
                    existingByKey[key] = [newRow];
                }

                applied++;
            }
        }

        if (applied > 0 || cleared > 0)
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return new MonthlyAbsenceImportResult(applied, cleared, skipped);
    }

    public async Task<int> CountAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.Absences
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode)
            .CountAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDay>> ListDaysAsync(
        string schoolYear, string cycleCode, string? section, DateOnly? targetDate, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        IQueryable<AbsenceDay> query = context.AbsenceDays
            .AsNoTracking()
            .Where(d => d.SchoolYear == schoolYear && d.CycleCode == cycleCode);

        if (targetDate.HasValue)
        {
            query = query.Where(d => d.AbsenceDate == targetDate.Value);
        }

        if (!string.IsNullOrWhiteSpace(section))
        {
            var studentCodes = context.Students
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Section == section)
                .Select(s => s.Code);
            query = query.Where(d => studentCodes.Contains(d.StudentCode));
        }

        return await query
            .OrderBy(d => d.AbsenceDate)
            .ThenBy(d => d.StudentCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDay>> ListDaysInRangeAsync(
        string schoolYear,
        string cycleCode,
        string? sectionCode,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        IQueryable<AbsenceDay> query = context.AbsenceDays
            .AsNoTracking()
            .Where(d => d.SchoolYear == schoolYear && d.CycleCode == cycleCode && d.AbsenceDate >= startDate && d.AbsenceDate <= endDate);

        if (!string.IsNullOrWhiteSpace(sectionCode))
        {
            var studentCodes = context.Students
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Section == sectionCode)
                .Select(s => s.Code);
            query = query.Where(d => studentCodes.Contains(d.StudentCode));
        }

        return await query
            .OrderBy(d => d.AbsenceDate)
            .ThenBy(d => d.StudentCode)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodeAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(studentCode))
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        return await lease.Context.AbsenceDays
            .AsNoTracking()
            .Where(d => d.StudentCode == studentCode && d.SchoolYear == schoolYear && d.CycleCode == cycleCode)
            .OrderBy(d => d.AbsenceDate)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDay>> GetDaysByStudentCodesAsync(
        IReadOnlyList<string> studentCodes, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        if (studentCodes.Count == 0)
        {
            return [];
        }

        string[] distinctCodes = studentCodes.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToArray();
        if (distinctCodes.Length == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        List<AbsenceDay> rows = [];
        foreach (string[] chunk in distinctCodes.Chunk(500))
        {
            rows.AddRange(await lease.Context.AbsenceDays
                .AsNoTracking()
                .Where(d => chunk.Contains(d.StudentCode) && d.SchoolYear == schoolYear && d.CycleCode == cycleCode)
                .OrderBy(d => d.AbsenceDate)
                .ToListAsync(ct)
                .ConfigureAwait(false));
        }

        return rows;
    }

    public async Task<int> SaveDailyAbsencesAsync(
        string schoolYear, string cycleCode, string section, DateOnly absenceDate,
        IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dayRows);
        ArgumentNullException.ThrowIfNull(deleteStudentCodes);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        string[] codes = dayRows.Select(r => (r.StudentCode ?? string.Empty).Trim())
            .Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        List<Student> students = new(codes.Length);
        foreach (string[] chunk in codes.Chunk(500))
        {
            students.AddRange(await context.Students.AsNoTracking()
                .Where(s => s.SchoolYear == schoolYear && chunk.Contains(s.Code))
                .ToListAsync(ct).ConfigureAwait(false));
        }

        Dictionary<string, Student> owners = students
            .GroupBy(s => s.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (students.FirstOrDefault(student => student.ArchivedAt != null) is Student archivedDay)
        {
            ThrowIfArchived(archivedDay);
        }

        string dailyLockMonth = absenceDate.Month.ToString(CultureInfo.InvariantCulture);
        await AcquireAbsenceMonthLocksAsync(
            context,
            codes.Select(code => (owners.TryGetValue(code, out Student? owner) ? owner.Code : code, schoolYear, dailyLockMonth))
                .Concat(deleteStudentCodes.Select(code => (code, schoolYear, dailyLockMonth))),
            ct).ConfigureAwait(false);

        int affectedCount = 0;
        DateTime now = context.UtcNow;

        if (deleteStudentCodes.Count > 0)
        {
            var toDelete = await context.AbsenceDays
                .Where(d => d.SchoolYear == schoolYear && d.CycleCode == cycleCode && d.AbsenceDate == absenceDate && deleteStudentCodes.Contains(d.StudentCode))
                .ToListAsync(ct).ConfigureAwait(false);

            foreach (AbsenceDay row in toDelete)
            {
                row.DeletedAt = now;
                affectedCount++;
            }
        }

        List<AbsenceDay> existingDays = new();
        foreach (string[] chunk in codes.Chunk(500))
        {
            existingDays.AddRange(await context.AbsenceDays
                .Where(d => d.SchoolYear == schoolYear && d.AbsenceDate == absenceDate && chunk.Contains(d.StudentCode))
                .ToListAsync(ct).ConfigureAwait(false));
        }

        Dictionary<string, AbsenceDay> existingByCode = existingDays
            .GroupBy(d => d.StudentCode, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (AbsenceDay row in dayRows)
        {
            string code = (row.StudentCode ?? string.Empty).Trim();
            if (code.Length == 0 || !owners.TryGetValue(code, out Student? owner))
            {
                continue;
            }

            if (!string.Equals(owner.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                continue;
            }

            if (existingByCode.TryGetValue(code, out AbsenceDay? existing))
            {
                if (!string.Equals(existing.CycleCode, cycleCode, StringComparison.Ordinal))
                {
                    continue;
                }

                existing.StudentId = owner.Id;
                existing.IsFullDay = row.IsFullDay;
                existing.Slots = row.Slots ?? string.Empty;
                existing.Hours = row.Hours;
                existing.AbsenceType = row.AbsenceType;
                existing.Reason = row.Reason;
                existing.Source = string.IsNullOrEmpty(row.Source) ? "manual" : row.Source;
            }
            else
            {
                row.StudentId = owner.Id;
                row.StudentCode = owner.Code;
                row.CycleCode = owner.CycleCode;
                row.SchoolYear = schoolYear;
                row.AbsenceDate = absenceDate;
                if (string.IsNullOrEmpty(row.Source))
                {
                    row.Source = "manual";
                }

                row.Slots ??= string.Empty;
                context.AbsenceDays.Add(row);
                existingByCode[code] = row;
            }

            affectedCount++;
        }

        if (affectedCount > 0)
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return affectedCount;
    }

    public async Task<IReadOnlyList<ClassSessionStatus>> GetSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await lease.Context.ClassSessionStatuses
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Section == section && s.SessionDate == sessionDate)
            .OrderBy(s => s.Slot)
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    public Task SaveSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate,
        IReadOnlyList<ClassSessionStatus> statuses, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(statuses);

        Dictionary<string, string?> replacement = new(StringComparer.Ordinal);
        foreach (ClassSessionStatus item in statuses)
        {
            if (!string.IsNullOrWhiteSpace(item.Slot) && !string.IsNullOrWhiteSpace(item.Status) && !item.DeletedAt.HasValue)
            {
                replacement[item.Slot.Trim()] = item.Status;
            }
        }

        return WriteSessionStatusesAsync(schoolYear, cycleCode, section, sessionDate, replacement, null, ct);
    }

    public Task SaveSessionStatusChangesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate,
        IReadOnlyList<ClassSessionStatusChange> changes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var edits = changes.Where(change => change.ExpectedStatus != change.Status)
            .ToDictionary(change => change.Slot, StringComparer.Ordinal);
        return edits.Count == 0
            ? Task.CompletedTask
            : WriteSessionStatusesAsync(schoolYear, cycleCode, section, sessionDate, null, edits, ct);
    }

    private async Task WriteSessionStatusesAsync(
        string schoolYear, string cycleCode, string section, DateOnly sessionDate,
        Dictionary<string, string?>? replacement, Dictionary<string, ClassSessionStatusChange>? edits,
        CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        await using IDbContextTransaction? transaction = context.Database.CurrentTransaction is null
            ? await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false)
            : null;

        // Order with bulk year deletion. The section/date lock also covers missing rows
        // and the unbounded slot set of a legacy replacement.
        await PostgresAdvisoryLocks.AcquireSharedYearLockAsync(context, schoolYear, ct).ConfigureAwait(false);
        await PostgresAdvisoryLocks.AcquireClassSessionStatusesLockAsync(
            context, schoolYear, cycleCode, section, sessionDate, ct).ConfigureAwait(false);

        IQueryable<ClassSessionStatus> query = context.ClassSessionStatuses
            .IgnoreQueryFilters()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Section == section && s.SessionDate == sessionDate);
        if (edits is not null)
        {
            string[] slots = edits.Keys.ToArray();
            query = query.Where(status => slots.Contains(status.Slot));
        }

        var rows = await query.OrderBy(s => s.DeletedAt != null).ThenByDescending(s => s.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var existing = rows.GroupBy(s => s.Slot, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        Dictionary<string, string?> desired = replacement ?? new(StringComparer.Ordinal);
        if (edits is not null)
        {
            foreach (ClassSessionStatusChange edit in edits.Values)
            {
                var row = existing.GetValueOrDefault(edit.Slot);
                string? stored = row is { DeletedAt: null } ? row.Status : null;
                if (string.Equals(stored, edit.Status, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.Equals(stored, edit.ExpectedStatus, StringComparison.OrdinalIgnoreCase))
                {
                    throw new BusinessRuleException(
                        "تغيّرت حالة إحدى الحصص في جلسة أخرى. راجع حالة الحصة قبل إعادة الحفظ.",
                        "ABSENCE_SESSION_CONFLICT");
                }

                desired.Add(edit.Slot, edit.Status);
            }
        }
        else
        {
            foreach (string slot in existing.Keys)
            {
                desired.TryAdd(slot, null);
            }
        }

        bool changed = false;
        foreach ((string slot, string? status) in desired)
        {
            var current = existing.GetValueOrDefault(slot);
            if (status is null)
            {
                if (current is { DeletedAt: null })
                {
                    current.DeletedAt = context.UtcNow;
                    changed = true;
                }
            }
            else if (current is not null)
            {
                if (current.DeletedAt.HasValue || current.Status != status)
                {
                    current.DeletedAt = null;
                    current.Status = status;
                    changed = true;
                }
            }
            else
            {
                context.ClassSessionStatuses.Add(new ClassSessionStatus
                {
                    Section = section,
                    SessionDate = sessionDate,
                    Slot = slot,
                    Status = status,
                    SchoolYear = schoolYear,
                    CycleCode = cycleCode,
                });
                changed = true;
            }
        }

        if (changed)
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }


    private static IQueryable<Absence> Base(
        Pencil2DbContext context, string schoolYear, string cycleCode) =>
        context.Absences
            .AsNoTracking()
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode)
            .OrderBy(a => a.StudentCode).ThenBy(a => a.Month);

    private async Task<AnalyticsSnapshot> LoadAnalyticsSnapshotAsync(
        string schoolYear, string cycleCode, CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        var (absences, roster) = await InReadSnapshotAsync(
            context,
            async () =>
            {
                List<AnalyticsAbsenceRow> rows =
                    await Base(context, schoolYear, cycleCode)
                        .Select(absence => new AnalyticsAbsenceRow(
                            absence.StudentId,
                            absence.StudentCode,
                            absence.Month,
                            absence.AbsenceType,
                            absence.Hours,
                            absence.Days))
                        .ToListAsync(ct)
                        .ConfigureAwait(false);
                List<AnalyticsStudentRow> students =
                    await context.Students
                        .AsNoTracking()
                        .Where(student =>
                            student.SchoolYear == schoolYear &&
                            student.CycleCode == cycleCode)
                        .Select(student => new AnalyticsStudentRow(
                            student.Id,
                            student.Code,
                            student.FullName,
                            student.FamilyName,
                            student.Section))
                        .ToListAsync(ct)
                        .ConfigureAwait(false);
                return (rows, students);
            },
            ct).ConfigureAwait(false);
        return AggregateAnalytics(absences, roster);
    }

    /// <summary>
    /// Acquires transaction-scoped PostgreSQL advisory locks for the specified
    /// <c>(studentCode, schoolYear, month)</c> keys in deterministic sorted order.
    /// No-op when not running on PostgreSQL or outside an active transaction.
    /// </summary>
    public async Task AcquireMonthLocksAsync(
        IEnumerable<(string StudentCode, string SchoolYear, string Month)> lockKeys,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lockKeys);

        await using DbContextLease lease = _db.Lease();
        await AcquireAbsenceMonthLocksAsync(lease.Context, lockKeys, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Acquires transaction-scoped PostgreSQL advisory locks for all
    /// <paramref name="studentCodes"/> in the given <paramref name="schoolYear"/>
    /// and <paramref name="month"/> in deterministic sorted order.
    /// </summary>
    public Task AcquireMonthLocksAsync(
        string schoolYear,
        string month,
        IEnumerable<string> studentCodes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        return AcquireMonthLocksAsync(
            studentCodes.Select(code => (code, schoolYear, month)),
            ct);
    }

    private static string ResolveLockMonth(Absence row)
    {
        string canonicalMonth = AbsenceMonth.Canonicalize(row.Month);
        if (canonicalMonth.Length > 0)
        {
            return canonicalMonth;
        }

        return row.AbsenceDate.HasValue
            ? row.AbsenceDate.Value.Month.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
    }

    private static async Task AcquireAbsenceMonthLocksAsync(
        Pencil2DbContext context,
        IEnumerable<(string StudentCode, string SchoolYear, string Month)> keys,
        CancellationToken ct)
    {
        if (!context.Database.IsNpgsql() || context.Database.CurrentTransaction is null)
        {
            return;
        }

        HashSet<(string StudentCode, string SchoolYear, string Month)> unique = new();
        foreach ((string rawCode, string rawYear, string rawMonth) in keys)
        {
            string studentCode = (rawCode ?? string.Empty).Trim();
            string schoolYear = (rawYear ?? string.Empty).Trim();
            string month = AbsenceMonth.Canonicalize(rawMonth);
            if (studentCode.Length == 0 || schoolYear.Length == 0 || month.Length == 0)
            {
                continue;
            }

            unique.Add((studentCode, schoolYear, month));
        }

        if (unique.Count == 0)
        {
            return;
        }

        long[] orderedKeys = unique
            .OrderBy(k => k.StudentCode, StringComparer.Ordinal)
            .ThenBy(k => k.SchoolYear, StringComparer.Ordinal)
            .ThenBy(k => k.Month, StringComparer.Ordinal)
            .Select(k => PostgresAdvisoryLocks.ComputeAbsenceMonthLockKey(k.StudentCode, k.SchoolYear, k.Month))
            .ToArray();

        // One round trip per batch. Keep the same acquisition order as daily saves.
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(k) FROM unnest({orderedKeys}::bigint[]) WITH ORDINALITY AS locks(k, pos) ORDER BY pos",
            ct).ConfigureAwait(false);
    }

    private static async Task<T> InReadSnapshotAsync<T>(
        Pencil2DbContext context, Func<Task<T>> read, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is not null)
        {
            return await read().ConfigureAwait(false);
        }

        if (context.Database.IsNpgsql())
        {
            await using IDbContextTransaction transaction = await context.Database
                .BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
                .ConfigureAwait(false);
            T result = await read().ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }

        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            // Keep both reads on one snapshot without taking a SQLite writer lock.
            await using SqliteTransaction transaction = connection.BeginTransaction(deferred: true);
            await using IDbContextTransaction? enlisted = await context.Database
                .UseTransactionAsync(transaction, ct).ConfigureAwait(false);
            T result = await read().ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static AnalyticsSnapshot AggregateAnalytics(
        IReadOnlyList<AnalyticsAbsenceRow> rows,
        IReadOnlyList<AnalyticsStudentRow> students)
    {
        Dictionary<int, AnalyticsStudentRow> byId = students.ToDictionary(student => student.Id);
        Dictionary<string, AnalyticsStudentRow> byCode =
            students.ToDictionary(student => student.Code, StringComparer.Ordinal);
        List<AnalyticsOwnedAbsence> ownedRows = rows
            .Select(row => new AnalyticsOwnedAbsence(row, OwnerOf(row, byId, byCode)))
            .ToList();
        List<AnalyticsStudentTotal> totals = ownedRows
            .GroupBy(row => row.StudentCode, StringComparer.Ordinal)
            .Select(group =>
            {
                AnalyticsStudentRow? owner = group
                    .Select(row => row.Owner)
                    .FirstOrDefault(student => student is not null);
                long? studentId = owner?.Id ?? group
                    .Select(row => row.Row.StudentId)
                    .FirstOrDefault(id => id.HasValue);
                return new AnalyticsStudentTotal(
                    studentId,
                    group.Key,
                    owner?.FullName,
                    owner?.FamilyName,
                    owner?.Section,
                    group.Sum(row => row.Row.Hours),
                    group
                        .Where(row => row.Row.AbsenceType == AbsenceType.Justified)
                        .Sum(row => row.Row.Hours),
                    group
                        .Where(row => row.Row.AbsenceType == AbsenceType.Unjustified)
                        .Sum(row => row.Row.Hours));
            })
            .OrderBy(total => total.StudentCode, StringComparer.Ordinal)
            .ToList();

        List<SectionAbsenceDto> bySection = ownedRows
            .GroupBy(row => row.Owner?.Section, StringComparer.Ordinal)
            .Select(group => new SectionAbsenceDto(
                group.Key,
                group.Sum(row => row.Row.Hours),
                group
                    .Select(row => row.StudentCode)
                    .Distinct(StringComparer.Ordinal)
                    .Count()))
            .OrderBy(section => section.Section, StringComparer.Ordinal)
            .ToList();
        List<MonthAbsenceDto> byMonth = rows
            .GroupBy(row => row.Month, StringComparer.Ordinal)
            .Select(group => new MonthAbsenceDto(group.Key, group.Sum(row => row.Hours)))
            .OrderBy(month => month.Month, StringComparer.Ordinal)
            .ToList();
        List<TopAbsenteeDto> top = totals
            .OrderByDescending(total => total.TotalHours)
            .ThenBy(total => total.StudentCode, StringComparer.Ordinal)
            .Take(10)
            .Select(total => new TopAbsenteeDto(
                total.StudentId,
                total.StudentCode,
                total.FullName,
                total.Section,
                total.TotalHours))
            .ToList();
        List<StudentAbsenceSummaryDto> summaries = totals
            .Select(total => new StudentAbsenceSummaryDto(
                total.StudentId,
                total.StudentCode,
                total.FullName,
                total.FamilyName,
                total.Section,
                total.TotalHours,
                total.JustifiedHours,
                total.UnjustifiedHours))
            .ToList();
        double[] studentHours = totals
            .Select(total => total.TotalHours)
            .ToArray();

        return new AnalyticsSnapshot(
            new AbsenceStatsDto(
                rows.Sum(row => row.Hours),
                bySection,
                byMonth,
                top),
            summaries,
            studentHours,
            rows.Count,
            rows.Sum(row => row.Days));
    }

    private sealed record AnalyticsAbsenceRow(
        long? StudentId,
        string StudentCode,
        string Month,
        AbsenceType AbsenceType,
        double Hours,
        double Days);

    private sealed record AnalyticsStudentRow(
        int Id,
        string Code,
        string FullName,
        string? FamilyName,
        string? Section);

    private sealed record AnalyticsOwnedAbsence(
        AnalyticsAbsenceRow Row,
        AnalyticsStudentRow? Owner)
    {
        public string StudentCode => Owner?.Code ?? Row.StudentCode;
    }

    private sealed record AnalyticsStudentTotal(
        long? StudentId,
        string StudentCode,
        string? FullName,
        string? FamilyName,
        string? Section,
        double TotalHours,
        double JustifiedHours,
        double UnjustifiedHours);

    private sealed record AnalyticsSnapshot(
        AbsenceStatsDto Stats,
        IReadOnlyList<StudentAbsenceSummaryDto> Summaries,
        IReadOnlyList<double> StudentAbsenceHours,
        int TotalRecords,
        double TotalDays);

    private static AnalyticsStudentRow? OwnerOf(
        AnalyticsAbsenceRow row,
        Dictionary<int, AnalyticsStudentRow> byId,
        Dictionary<string, AnalyticsStudentRow> byCode)
    {
        if (row.StudentId.HasValue &&
            row.StudentId.Value > 0 &&
            row.StudentId.Value <= int.MaxValue &&
            byId.TryGetValue((int)row.StudentId.Value, out AnalyticsStudentRow? byIdStudent))
        {
            return byIdStudent;
        }

        byCode.TryGetValue(row.StudentCode, out AnalyticsStudentRow? byCodeStudent);
        return byCodeStudent;
    }

    /// <summary>
    /// Resolves the authoritative student owner for an absence write. The owner is
    /// looked up by (code, school_year) in any cycle: an unknown code throws
    /// (malformed input, mirroring <c>resolveStudentOwnership</c>), while a
    /// foreign-cycle owner returns null so the caller reports the row as skipped
    /// instead of failing the batch. The caller stamps the resolved id, code and
    /// cycle onto the row — child payloads never determine them.
    /// </summary>
    /// <returns>The owner, or null when the owner studies in another cycle.</returns>
    private static async Task<Student?> ResolveOwnerAsync(
        Pencil2DbContext context, Absence row, CancellationToken ct)
    {
        string code = (row.StudentCode ?? string.Empty).Trim();
        Student? owner = code.Length == 0
            ? null
            : await context.Students.FirstOrDefaultAsync(
                s => s.Code == code && s.SchoolYear == row.SchoolYear, ct).ConfigureAwait(false);
        if (owner == null)
        {
            throw new AbsenceValidationException(
                $"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
        }

        if (!string.Equals(owner.CycleCode, row.CycleCode, StringComparison.Ordinal))
        {
            return null;
        }

        return owner;
    }

    private static void ThrowIfArchived(Student student)
    {
        if (student.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForStudent(student.Id, student.Code, archivedAt);
        }
    }

    private static async Task<List<Student>> StudentsAsync(
        Pencil2DbContext context, string schoolYear, string cycleCode, CancellationToken ct) =>
        await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToListAsync(ct).ConfigureAwait(false);

    private static async Task<List<AbsenceDto>> WithStudentsAsync(
        Pencil2DbContext context, IEnumerable<Absence> rows, string schoolYear, string cycleCode,
        CancellationToken ct)
    {
        List<Student> students = await StudentsAsync(context, schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        Dictionary<int, Student> byId = students.ToDictionary(s => s.Id);
        Dictionary<string, Student> byCode = students.ToDictionary(s => s.Code, StringComparer.Ordinal);
        return rows.Select(a => ToDto(a, byId, byCode)).ToList();
    }

    private static AbsenceDto ToDto(
        Absence row, Dictionary<int, Student> byId, Dictionary<string, Student> byCode)
    {
        Student? s = OwnerOf(row, byId, byCode);
        return new AbsenceDto(
            row.Id, row.StudentId, row.StudentCode, s?.FullName, s?.Section,
            row.AbsenceDate, row.Month, row.AbsenceType, row.Hours, row.Days, row.Reason,
            row.SchoolYear, row.CycleCode ?? string.Empty);
    }

    /// <summary>
    /// Joins the display owner id-first with a code fallback (the
    /// <c>COALESCE(sid, scode)</c> join). The long <c>StudentId</c> is only
    /// dereferenced inside the int student-key range.
    /// </summary>
    private static Student? OwnerOf(
        Absence row, Dictionary<int, Student> byId, Dictionary<string, Student> byCode)
    {
        if (row.StudentId.HasValue && row.StudentId.Value > 0 && row.StudentId.Value <= int.MaxValue &&
            byId.TryGetValue((int)row.StudentId.Value, out Student? byIdStudent))
        {
            return byIdStudent;
        }

        byCode.TryGetValue(row.StudentCode, out Student? byCodeStudent);
        return byCodeStudent;
    }
}
