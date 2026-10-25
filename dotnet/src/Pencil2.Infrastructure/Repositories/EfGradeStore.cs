// Pencil2 — EF implementation of IGradeStore (Pencil2.Application.Grades).
// Ports main/repos/grades.js (listByYear, listPaginated, getByStudentCode,
// getZeroStudents, saveOne, saveBulk, deleteByYear): every read is partitioned by
// (school_year, cycle_code) and no-tracked; writes resolve the student owner first
// (main/repos/student-cycle.js resolveStudentForCycle: unknown code → Arabic error,
// foreign cycle → refused) and upsert on the legacy key
// (student_code, subject, semester, school_year) restricted to the owner's cycle.
// Grades carry no soft-delete columns (legacy grades.js deletes hard), so
// DeleteAsync removes the row; `actor`/`reason` are accepted for port parity.
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Grades;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfGradeStore : IGradeStore
{
    private readonly AmbientDbScope _db;

    public EfGradeStore(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // Legacy normalizePagination (main/ipc/validation.js): page ≥ 1,
        // pageSize clamped to 1..500 (default 20).
        int page = Math.Max(1, filter.Page);
        int pageSize = Math.Clamp(filter.PageSize < 1 ? 20 : filter.PageSize, 1, 500);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<GradeRecord> query = Base(context, filter.SchoolYear, filter.CycleCode);
        if (!string.IsNullOrWhiteSpace(filter.ClassName))
        {
            string className = filter.ClassName.Trim();
            query = query.Where(g => g.Section == className);
        }

        if (!string.IsNullOrWhiteSpace(filter.Subject))
        {
            string subject = filter.Subject.Trim();
            query = query.Where(g => g.Subject == subject);
        }

        if (!string.IsNullOrWhiteSpace(filter.Semester))
        {
            // Legacy compares CAST(g.semester AS TEXT) to the trimmed filter text.
            string semester = filter.Semester.Trim();
            query = query.Where(g => g.Semester == semester);
        }

        int total = await query.CountAsync(ct).ConfigureAwait(false);
        List<GradeRecord> rows = await query
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
        return new GradePage { Total = total, Rows = rows };
    }

    public async Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        // Legacy getByStudentCode: trimmed code, ordered by subject, semester.
        string code = (studentCode ?? string.Empty).Trim();
        await using DbContextLease lease = _db.Lease();
        return await Base(lease.Context, schoolYear, cycleCode)
            .Where(g => g.StudentCode == code)
            .OrderBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        // Legacy getZeroStudents page clamp: pageSize 5..200 (default 25), page ≥ 1.
        int page = Math.Max(1, filter.Page);
        int requested = filter.PageSize < 1 ? 25 : filter.PageSize;
        int pageSize = Math.Clamp(Math.Clamp(requested, 5, 200), 1, 200);

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // CAST(g.grade AS REAL) = 0 — NULL grades never match (same in SQL).
        IQueryable<GradeRecord> query = Base(context, filter.SchoolYear, filter.CycleCode)
            .Where(g => g.Grade == 0);
        if (!string.IsNullOrWhiteSpace(filter.ClassName))
        {
            string className = filter.ClassName.Trim();
            query = query.Where(g => g.Section == className);
        }

        if (!string.IsNullOrWhiteSpace(filter.Semester))
        {
            string semester = filter.Semester.Trim();
            query = query.Where(g => g.Semester == semester);
        }

        return await query
            .OrderBy(g => g.Section)
            .ThenBy(g => g.StudentCode)
            .ThenBy(g => g.Subject)
            .ThenBy(g => g.Semester)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return SaveCoreAsync([record], ct);
    }

    /// <summary>
    /// All-or-nothing sheet save: every student owner is resolved before any write,
    /// then all upserts flush through one SaveChanges (a single implicit SQLite
    /// transaction), so an invalid row can never leave a partial sheet. Legacy
    /// saveBulk SKIPS foreign-cycle rows and reports them; this port refuses the
    /// whole batch instead (the IGradeStore contract, and GradeService already
    /// rejects cross-cycle records upstream — D-RF21), so a caller never loses rows
    /// silently.
    /// </summary>
    public Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        return SaveCoreAsync(records, ct);
    }

    public async Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        GradeRecord? row = await context.Set<GradeRecord>()
            .FirstOrDefaultAsync(g => g.Id == id, ct).ConfigureAwait(false);
        if (row is null)
        {
            return;
        }

        // grades has no deleted_at column and legacy deletes hard (deleteByYear /
        // deleteBySemester); GradeRecord is not IAudited, so the interceptor has no
        // audit surface here — `actor`/`reason` exist for port parity only.
        context.Set<GradeRecord>().Remove(row);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task SaveCoreAsync(IReadOnlyList<GradeRecord> records, CancellationToken ct)
    {
        if (records.Count == 0)
        {
            return;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;

        // Phase 1 — resolve every owner before touching any row (all-or-nothing).
        Dictionary<string, (int Id, string Code, string CycleCode)> owners = new(StringComparer.Ordinal);
        foreach (GradeRecord record in records)
        {
            ArgumentNullException.ThrowIfNull(record);
            string code = (record.StudentCode ?? string.Empty).Trim();
            (int Id, string Code, string CycleCode) owner =
                await ResolveOwnerAsync(context, code, record.SchoolYear, record.CycleCode, ct).ConfigureAwait(false);
            owners[code] = owner;
        }

        // Phase 2 — stage upserts on a key map so duplicate sheet rows merge
        // (legacy: the second INSERT .. ON CONFLICT updates the first).
        Dictionary<string, GradeRecord> staged = new(StringComparer.Ordinal);
        foreach (GradeRecord record in records)
        {
            string code = (record.StudentCode ?? string.Empty).Trim();
            (int studentId, string _, string cycleCode) = owners[code];
            record.StudentId = studentId;
            record.StudentCode = code;
            record.CycleCode = cycleCode;
            string key = UpsertKey(code, record.Subject, record.Semester, record.SchoolYear);
            staged[key] = record;
        }

        // Phase 3 — load the existing rows for the staged keys (reads only), then
        // apply insert/update and flush once.
        List<string> codes = [.. owners.Keys];
        List<string> years = [.. records.Select(r => r.SchoolYear).Distinct(StringComparer.Ordinal)];
        List<GradeRecord> existing = await context.Set<GradeRecord>()
            .Where(g => years.Contains(g.SchoolYear) && codes.Contains(g.StudentCode))
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<string, GradeRecord> existingByKey = existing
            .GroupBy(g => UpsertKey(g.StudentCode, g.Subject, g.Semester, g.SchoolYear), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (KeyValuePair<string, GradeRecord> entry in staged)
        {
            GradeRecord record = entry.Value;
            existingByKey.TryGetValue(entry.Key, out GradeRecord? current);
            if (current is null)
            {
                context.Set<GradeRecord>().Add(record);
                existingByKey[entry.Key] = record;
                continue;
            }

            // Legacy upsert guard: WHERE grades.cycle_code = excluded.cycle_code —
            // a stored row whose cycle drifted from its student is left untouched.
            if (!string.Equals(current.CycleCode, record.CycleCode, StringComparison.Ordinal))
            {
                continue;
            }

            current.StudentId = record.StudentId;
            current.TeacherId = record.TeacherId;
            current.Grade = record.Grade;
            current.TeacherName = record.TeacherName;
            // F4: a blank imported section must never blank the stored value.
            if (!string.IsNullOrWhiteSpace(record.Section))
            {
                current.Section = record.Section;
            }
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static IQueryable<GradeRecord> Base(Pencil2DbContext context, string? schoolYear, string? cycleCode) =>
        context.Set<GradeRecord>()
            .AsNoTracking()
            .Where(g => g.SchoolYear == schoolYear && g.CycleCode == cycleCode);

    private static async Task<(int Id, string Code, string CycleCode)> ResolveOwnerAsync(
        Pencil2DbContext context, string code, string schoolYear, string cycleCode, CancellationToken ct)
    {
        // main/repos/student-cycle.js resolveStudentForCycle (strict single-row path):
        // unknown code and foreign cycle both throw, with the legacy Arabic messages.
        Student? student = await context.Students
            .FirstOrDefaultAsync(s => s.Code == code && s.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);
        if (student is null)
        {
            throw new StudentValidationException(
                $"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
        }

        if (!string.Equals(student.CycleCode, cycleCode, StringComparison.Ordinal))
        {
            throw new StudentValidationException(
                $"التلميذ بالرمز {code} لا ينتمي إلى السلك التعليمي النشط");
        }

        return (student.Id, student.Code, student.CycleCode);
    }

    /// <summary>Legacy upsert key: (student_code, subject, semester, school_year),
    /// semester compared as text (CAST(g.semester AS TEXT)).</summary>
    private static string UpsertKey(string studentCode, string? subject, string? semester, string schoolYear) =>
        string.Concat(
            studentCode, "||", subject ?? string.Empty, "||", semester ?? string.Empty, "||", schoolYear ?? string.Empty);
}
