using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>
/// Correspondence application service. Ports <c>saveCorrespondence</c> /
/// <c>markCorrespondencePrinted</c> owner-resolution semantics: student_code
/// first, student_id fallback; unknown or foreign-cycle students throw in Arabic.
/// </summary>
public sealed class CorrespondenceService
{
    private readonly ICorrespondenceRepository _repo;
    private readonly IAbsenceStudentResolver _students;
    private readonly Func<long, string, AbsenceStudentOwner?> _findById;

    public CorrespondenceService(
        ICorrespondenceRepository repo,
        IAbsenceStudentResolver students,
        Func<long, string, AbsenceStudentOwner?> findStudentById)
    {
        _repo = repo;
        _students = students;
        _findById = findStudentById;
    }

    public IReadOnlyList<CorrespondenceLetterDto> ListByYear(string schoolYear, string cycleCode) =>
        _repo.ListByYear(RequireSchoolYear(schoolYear), RequireCycle(cycleCode));

    public IReadOnlyList<CorrespondenceLetterDto> ListByStudent(long studentId, string cycleCode)
    {
        if (studentId <= 0)
        {
            return [];
        }

        return _repo.ListByStudent(studentId, RequireCycle(cycleCode));
    }

    public long Save(CorrespondenceLetter letter, string cycleCode)
    {
        string cycle = RequireCycle(cycleCode);
        string year = RequireSchoolYear(letter.SchoolYear);
        var owner = ResolveOwner(letter, year, cycle);
        letter.StudentId = owner.Id;
        letter.StudentCode = owner.Code;
        letter.CycleCode = owner.CycleCode;
        return _repo.Insert(letter);
    }

    public void MarkPrinted(long id, string cycleCode)
    {
        if (id <= 0)
        {
            throw new AbsenceValidationException("Invalid ID");
        }

        _repo.MarkPrinted(id, RequireCycle(cycleCode));
    }

    private AbsenceStudentOwner ResolveOwner(CorrespondenceLetter letter, string year, string cycle)
    {
        string code = (letter.StudentCode ?? string.Empty).Trim();
        if (code.Length > 0)
        {
            var byCode = _students.Resolve(code, year, cycle)
                ?? throw new AbsenceValidationException($"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
            if (byCode.ForeignCycle)
            {
                throw new AbsenceValidationException($"التلميذ بالرمز {code} لا ينتمي إلى السلك التعليمي النشط");
            }

            return byCode;
        }

        long id = letter.StudentId ?? 0;
        var byId = id > 0 ? _findById(id, year) : null;
        if (byId is null)
        {
            throw new AbsenceValidationException($"لا يوجد تلميذ بالرقم {letter.StudentId} في السنة الدراسية المحددة");
        }

        if (!string.Equals(byId.CycleCode, cycle, StringComparison.Ordinal))
        {
            throw new AbsenceValidationException($"التلميذ بالرقم {letter.StudentId} لا ينتمي إلى السلك التعليمي النشط");
        }

        return byId;
    }

    private static string RequireSchoolYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AbsenceValidationException("school_year: مطلوب");
        }

        return value;
    }

    private static string RequireCycle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AbsenceValidationException("cycle_code: مطلوب");
        }

        return value;
    }
}
