using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="ICorrespondenceRepository"/>. Short-lived
/// contexts per operation; soft-deleted rows are excluded by the global filter.
/// There is no database FK to students (the legacy <c>student_id</c> is long
/// while <c>Student.Id</c> is int), so <see cref="Insert"/> resolves the owner
/// (code first, id fallback) and stamps the authoritative id, code and cycle
/// onto every letter it writes.
/// </summary>
public sealed class EfCorrespondenceRepository : ICorrespondenceRepository
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfCorrespondenceRepository(IDbContextFactory<Pencil2DbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    public IReadOnlyList<CorrespondenceLetterDto> ListByYear(string schoolYear, string cycleCode)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<CorrespondenceLetter> rows = context.CorrespondenceLetters
            .Where(l => l.SchoolYear == schoolYear && l.CycleCode == cycleCode)
            .OrderBy(l => l.StudentCode).ThenBy(l => l.LetterDate)
            .ToList();
        StudentMaps maps = LoadMaps(context, rows, cycleCode);
        return rows.Select(l => ToDto(l, maps)).ToList();
    }

    public IReadOnlyList<CorrespondenceLetterDto> ListByStudent(long studentId, string cycleCode)
    {
        if (studentId <= 0)
        {
            return [];
        }

        using Pencil2DbContext context = _factory.CreateDbContext();
        List<CorrespondenceLetter> rows = context.CorrespondenceLetters
            .Where(l => l.StudentId == studentId && l.CycleCode == cycleCode)
            .OrderBy(l => l.LetterDate)
            .ToList();
        StudentMaps maps = LoadMaps(context, rows, cycleCode);
        return rows.Select(l => ToDto(l, maps)).ToList();
    }

    public long Insert(Domain.Absences.CorrespondenceLetter letter)
    {
        ArgumentNullException.ThrowIfNull(letter);
        using Pencil2DbContext context = _factory.CreateDbContext();
        Student owner = ResolveOwner(context, letter);
        letter.StudentId = owner.Id;
        letter.StudentCode = owner.Code;
        letter.CycleCode = owner.CycleCode;
        context.CorrespondenceLetters.Add(letter);
        context.SaveChanges();
        return letter.Id;
    }

    public void MarkPrinted(long id, string cycleCode)
    {
        if (id <= 0)
        {
            return;
        }

        using Pencil2DbContext context = _factory.CreateDbContext();
        CorrespondenceLetter? letter = context.CorrespondenceLetters
            .FirstOrDefault(l => l.Id == id && l.CycleCode == cycleCode);
        if (letter != null)
        {
            letter.Printed = true;
            context.SaveChanges();
        }
    }

    /// <summary>
    /// Strict owner lookup for a single-row write: student_code first, student_id
    /// fallback. Unknown or foreign-cycle owners throw; the long id fallback only
    /// resolves inside the int student-key range.
    /// </summary>
    private static Student ResolveOwner(Pencil2DbContext context, CorrespondenceLetter letter)
    {
        string code = (letter.StudentCode ?? string.Empty).Trim();
        if (code.Length > 0)
        {
            Student? byCode = context.Students.FirstOrDefault(
                s => s.Code == code && s.SchoolYear == letter.SchoolYear);
            if (byCode == null)
            {
                throw new AbsenceValidationException(
                    $"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
            }

            if (!string.Equals(byCode.CycleCode, letter.CycleCode, StringComparison.Ordinal))
            {
                throw new AbsenceValidationException(
                    $"التلميذ بالرمز {code} لا ينتمي إلى السلك التعليمي النشط");
            }

            return byCode;
        }

        long id = letter.StudentId ?? 0;
        Student? byId = id > 0 && id <= int.MaxValue
            ? context.Students.FirstOrDefault(s => s.Id == (int)id && s.SchoolYear == letter.SchoolYear)
            : null;
        if (byId == null)
        {
            throw new AbsenceValidationException(
                $"لا يوجد تلميذ بالرقم {letter.StudentId} في السنة الدراسية المحددة");
        }

        if (!string.Equals(byId.CycleCode, letter.CycleCode, StringComparison.Ordinal))
        {
            throw new AbsenceValidationException(
                $"التلميذ بالرقم {letter.StudentId} لا ينتمي إلى السلك التعليمي النشط");
        }

        return byId;
    }

    private static StudentMaps LoadMaps(
        Pencil2DbContext context, List<CorrespondenceLetter> rows, string cycleCode)
    {
        List<string> codes = rows
            .Select(l => l.StudentCode)
            .Where(c => c != null)
            .Distinct(StringComparer.Ordinal)
            .ToList()!;
        List<Student> students = context.Students
            .Where(s => s.CycleCode == cycleCode && codes.Contains(s.Code))
            .ToList();
        return new StudentMaps(
            students.ToDictionary(s => s.Id),
            students
                .GroupBy(s => new CodeYear(s.Code, s.SchoolYear))
                .ToDictionary(g => g.Key, g => g.First()));
    }

    private static CorrespondenceLetterDto ToDto(CorrespondenceLetter letter, StudentMaps maps)
    {
        Student? s = OwnerOf(letter, maps);
        return new CorrespondenceLetterDto(
            letter.Id, letter.StudentId, letter.StudentCode, s?.FullName, s?.Section,
            letter.LetterType, letter.LetterDate, letter.TotalHours,
            letter.SchoolYear, letter.CycleCode ?? string.Empty, letter.Printed);
    }

    /// <summary>
    /// Joins the display owner id-first with a (code, school_year) fallback. The
    /// long <c>StudentId</c> is only dereferenced inside the int student-key range.
    /// </summary>
    private static Student? OwnerOf(CorrespondenceLetter letter, StudentMaps maps)
    {
        if (letter.StudentId.HasValue && letter.StudentId.Value > 0 &&
            letter.StudentId.Value <= int.MaxValue &&
            maps.ById.TryGetValue((int)letter.StudentId.Value, out Student? byId))
        {
            return byId;
        }

        if (letter.StudentCode != null &&
            maps.ByCodeYear.TryGetValue(new CodeYear(letter.StudentCode, letter.SchoolYear), out Student? byCode))
        {
            return byCode;
        }

        return null;
    }

    private sealed record CodeYear(string Code, string SchoolYear);

    private sealed record StudentMaps(
        Dictionary<int, Student> ById, Dictionary<CodeYear, Student> ByCodeYear);
}
