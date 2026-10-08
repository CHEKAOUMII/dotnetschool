using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IAbsenceRepository"/>. Holds one context per
/// instance (scoped) so <see cref="RunInTransaction"/> wraps real work. Every
/// query is partitioned by (schoolYear, cycleCode); soft-deleted rows are
/// excluded by the global filter. There is no database FK to students (the
/// legacy <c>student_id</c> is long while <c>Student.Id</c> is int), so
/// <see cref="Upsert"/> resolves the owner by (code, school_year) and stamps
/// the authoritative id, code and cycle onto every row it writes.
/// </summary>
public sealed class EfAbsenceRepository : IAbsenceRepository, IDisposable
{
    private readonly Pencil2DbContext _context;
    private bool _disposed;

    public EfAbsenceRepository(IDbContextFactory<Pencil2DbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _context = factory.CreateDbContext();
    }

    public IReadOnlyList<AbsenceDto> ListByYear(string schoolYear, string cycleCode) =>
        WithStudents(Base(schoolYear, cycleCode), schoolYear, cycleCode);

    public IReadOnlyList<AbsenceDto> GetByStudentId(long studentId, string schoolYear, string cycleCode)
    {
        if (studentId <= 0)
        {
            return [];
        }

        return WithStudents(
            Base(schoolYear, cycleCode).Where(a => a.StudentId == studentId),
            schoolYear,
            cycleCode);
    }

    public IReadOnlyList<AbsenceDto> GetByStudentCode(string studentCode, string schoolYear, string cycleCode) =>
        WithStudents(
            Base(schoolYear, cycleCode).Where(a => a.StudentCode == studentCode),
            schoolYear,
            cycleCode);

    public IReadOnlyList<AbsenceDto> GetBySection(string section, string schoolYear, string cycleCode)
    {
        List<Student> students = Students(schoolYear, cycleCode);
        Dictionary<int, Student> byId = students.ToDictionary(s => s.Id);
        Dictionary<string, Student> byCode = students.ToDictionary(s => s.Code, StringComparer.Ordinal);
        List<Absence> rows = Base(schoolYear, cycleCode)
            .Where(a => string.Equals(OwnerOf(a, byId, byCode)?.Section, section, StringComparison.Ordinal))
            .ToList();
        return rows.Select(a => ToDto(a, byId, byCode)).ToList();
    }

    public int Upsert(Absence row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Student? owner = ResolveOwner(row);
        if (owner == null)
        {
            return 0;
        }

        row.StudentId = owner.Id;
        row.StudentCode = owner.Code;
        row.CycleCode = owner.CycleCode;
        Absence? existing = _context.Absences.FirstOrDefault(a =>
            a.StudentCode == row.StudentCode && a.Month == row.Month &&
            a.SchoolYear == row.SchoolYear && a.AbsenceType == row.AbsenceType);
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
            _context.SaveChanges();
            return 1;
        }

        _context.Absences.Add(row);
        _context.SaveChanges();
        return 1;
    }

    public int DeleteById(long id, string cycleCode)
    {
        if (id <= 0)
        {
            return 0;
        }

        Absence? row = _context.Absences.FirstOrDefault(a => a.Id == id && a.CycleCode == cycleCode);
        if (row == null)
        {
            return 0;
        }

        _context.Absences.Remove(row);
        _context.SaveChanges();
        return 1;
    }

    public int DeleteByYear(string schoolYear, string cycleCode)
    {
        List<Absence> rows = Base(schoolYear, cycleCode);
        _context.Absences.RemoveRange(rows);
        _context.SaveChanges();
        return rows.Count;
    }

    public AbsenceStatsDto GetStats(string schoolYear, string cycleCode)
    {
        List<Absence> rows = Base(schoolYear, cycleCode);
        List<Student> students = Students(schoolYear, cycleCode);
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

    public IReadOnlyList<StudentAbsenceSummaryDto> GetSummaryByStudent(string schoolYear, string cycleCode)
    {
        List<Absence> rows = Base(schoolYear, cycleCode);
        List<Student> students = Students(schoolYear, cycleCode);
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

    public IReadOnlyList<(string StudentCode, string Month, string AbsenceType)> DistinctKeysByYear(
        string schoolYear, string cycleCode) =>
        Base(schoolYear, cycleCode)
            .Select(a => (a.StudentCode, a.Month, AbsenceTypeText.ToText(a.AbsenceType)))
            .Distinct()
            .ToList();

    public void RunInTransaction(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var transaction = _context.Database.BeginTransaction();
        work();
        transaction.Commit();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private List<Absence> Base(string schoolYear, string cycleCode) =>
        _context.Absences
            .Where(a => a.SchoolYear == schoolYear && a.CycleCode == cycleCode)
            .OrderBy(a => a.StudentCode).ThenBy(a => a.Month)
            .ToList();

    /// <summary>
    /// Resolves the authoritative student owner for an absence write. The owner is
    /// looked up by (code, school_year) in any cycle: an unknown code throws
    /// (malformed input, mirroring <c>resolveStudentOwnership</c>), while a
    /// foreign-cycle owner returns null so the caller reports the row as skipped
    /// instead of failing the batch. The caller stamps the resolved id, code and
    /// cycle onto the row — child payloads never determine them.
    /// </summary>
    /// <returns>The owner, or null when the owner studies in another cycle.</returns>
    private Student? ResolveOwner(Absence row)
    {
        string code = (row.StudentCode ?? string.Empty).Trim();
        Student? owner = code.Length == 0
            ? null
            : _context.Students.FirstOrDefault(s => s.Code == code && s.SchoolYear == row.SchoolYear);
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

    private List<Student> Students(string schoolYear, string cycleCode) =>
        _context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToList();

    private List<AbsenceDto> WithStudents(
        IEnumerable<Absence> rows, string schoolYear, string cycleCode)
    {
        List<Student> students = Students(schoolYear, cycleCode);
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

    private void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _context.Dispose();
        }
    }
}
