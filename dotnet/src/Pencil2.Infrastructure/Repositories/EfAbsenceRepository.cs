using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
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

        row.StudentId = owner.Id;
        row.StudentCode = owner.Code;
        row.CycleCode = owner.CycleCode;
        Absence? existing = await context.Absences.FirstOrDefaultAsync(a =>
            a.StudentCode == row.StudentCode && a.Month == row.Month &&
            a.SchoolYear == row.SchoolYear && a.AbsenceType == row.AbsenceType, ct).ConfigureAwait(false);
        if (existing != null)
        {
            if (!string.Equals(existing.CycleCode, row.CycleCode, StringComparison.Ordinal))
            {
                return 0;
            }

            existing.StudentId = row.StudentId;
            existing.AbsenceDate = row.AbsenceDate;
            existing.Hours = row.Hours;
            existing.Days = row.Days;
            existing.Reason = row.Reason;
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

        Dictionary<AbsenceKey, Absence> existingByKey = new();
        foreach (string[] chunk in codes.Chunk(500))
        {
            List<Absence> existing = await context.Absences
                .Where(a => years.Contains(a.SchoolYear) && chunk.Contains(a.StudentCode))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (Absence row in existing)
            {
                existingByKey[KeyOf(row)] = row;
            }
        }

        for (int i = 0; i < rows.Count; i++)
        {
            Absence row = rows[i];
            string code = (row.StudentCode ?? string.Empty).Trim();
            if (!owners.TryGetValue((code, row.SchoolYear), out Student? owner))
            {
                throw new AbsenceValidationException(
                    $"No student with code {code} exists in this school year.");
            }

            if (!string.Equals(owner.CycleCode, row.CycleCode, StringComparison.Ordinal))
            {
                applied[i] = false;
                continue;
            }

            row.StudentId = owner.Id;
            row.StudentCode = owner.Code;
            row.CycleCode = owner.CycleCode;
            AbsenceKey key = KeyOf(row);
            if (existingByKey.TryGetValue(key, out Absence? existing))
            {
                if (!string.Equals(existing.CycleCode, row.CycleCode, StringComparison.Ordinal))
                {
                    applied[i] = false;
                    continue;
                }

                existing.StudentId = row.StudentId;
                existing.AbsenceDate = row.AbsenceDate;
                existing.Hours = row.Hours;
                existing.Days = row.Days;
                existing.Reason = row.Reason;
            }
            else
            {
                context.Absences.Add(row);
                existingByKey[key] = row;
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
        new(row.StudentCode, row.Month, row.SchoolYear, row.AbsenceType);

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

        context.Absences.Remove(row);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<int> DeleteByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = await context.Absences
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode)
            .OrderBy(a => a.StudentCode).ThenBy(a => a.Month)
            .ToListAsync(ct).ConfigureAwait(false);
        context.Absences.RemoveRange(rows);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return rows.Count;
    }

    public async Task<AbsenceStatsDto> GetStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = await Base(context, schoolYear, cycleCode).ToListAsync(ct)
            .ConfigureAwait(false);
        List<Student> students = await StudentsAsync(context, schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        Dictionary<int, Student> byId = students.ToDictionary(s => s.Id);
        Dictionary<string, Student> byCode = students.ToDictionary(s => s.Code, StringComparer.Ordinal);
        List<SectionAbsenceDto> bySection = rows
            .GroupBy(a => OwnerOf(a, byId, byCode)?.Section, StringComparer.Ordinal)
            .Select(g => new SectionAbsenceDto(
                g.Key,
                g.Sum(a => a.Hours),
                g.Select(a => a.StudentCode).Distinct(StringComparer.Ordinal).Count()))
            .OrderBy(s => s.Section, StringComparer.Ordinal)
            .ToList();
        List<MonthAbsenceDto> byMonth = rows
            .GroupBy(a => a.Month, StringComparer.Ordinal)
            .Select(g => new MonthAbsenceDto(g.Key, g.Sum(a => a.Hours)))
            .OrderBy(m => m.Month, StringComparer.Ordinal)
            .ToList();
        List<TopAbsenteeDto> top = rows
            .GroupBy(a => a.StudentCode, StringComparer.Ordinal)
            .Select(g => new
            {
                Code = g.Key,
                StudentId = g.FirstOrDefault(a => a.StudentId.HasValue)?.StudentId,
                Hours = g.Sum(a => a.Hours),
            })
            .OrderByDescending(x => x.Hours)
            .Take(10)
            .Select(x =>
            {
                byCode.TryGetValue(x.Code, out Student? s);
                return new TopAbsenteeDto(x.StudentId, x.Code, s?.FullName, s?.Section, x.Hours);
            })
            .ToList();
        return new AbsenceStatsDto(rows.Sum(a => a.Hours), bySection, byMonth, top);
    }

    public async Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Absence> rows = await Base(context, schoolYear, cycleCode).ToListAsync(ct)
            .ConfigureAwait(false);
        List<Student> students = await StudentsAsync(context, schoolYear, cycleCode, ct)
            .ConfigureAwait(false);
        Dictionary<int, Student> byId = students.ToDictionary(s => s.Id);
        Dictionary<string, Student> byCode = students.ToDictionary(s => s.Code, StringComparer.Ordinal);
        return rows
            .GroupBy(a => a.StudentCode, StringComparer.Ordinal)
            .Select(g =>
            {
                Student? s = g.Select(a => OwnerOf(a, byId, byCode)).FirstOrDefault(o => o != null);
                return new StudentAbsenceSummaryDto(
                    g.FirstOrDefault(a => a.StudentId.HasValue)?.StudentId,
                    g.Key,
                    s?.FullName,
                    s?.FamilyName,
                    s?.Section,
                    g.Sum(a => a.Hours),
                    g.Where(a => a.AbsenceType == AbsenceType.Justified).Sum(a => a.Hours),
                    g.Where(a => a.AbsenceType == AbsenceType.Unjustified).Sum(a => a.Hours));
            })
            .OrderBy(s => s.StudentCode, StringComparer.Ordinal)
            .ToList();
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

    private static IQueryable<Absence> Base(
        Pencil2DbContext context, string schoolYear, string cycleCode) =>
        context.Absences
            .AsNoTracking()
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode)
            .OrderBy(a => a.StudentCode).ThenBy(a => a.Month);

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
