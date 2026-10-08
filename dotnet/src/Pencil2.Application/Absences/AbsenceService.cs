using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>Student ownership lookup so absence writes resolve codes like the Electron repos.</summary>
public sealed record AbsenceStudentOwner(long Id, string Code, string CycleCode, bool ForeignCycle);

public interface IAbsenceStudentResolver
{
    /// <returns>Owner when the code exists for the year; null when unknown.</returns>
    AbsenceStudentOwner? Resolve(string studentCode, string schoolYear, string cycleCode);
}

/// <summary>
/// Absence application service. Ports validation + bulk/replace semantics from
/// <c>main/ipc/absences.js</c> + <c>main/repos/absences.js</c>:
/// required fields, date/month rule, hours 0–24, days 0–31, 5000-row batch cap,
/// SCHOOL_YEAR_MISMATCH / CYCLE_SCOPE_MISMATCH / INCOMPLETE_COVERAGE.
/// </summary>
public sealed class AbsenceService
{
    public const int MaxBatchSize = 5000;

    private readonly IAbsenceRepository _repo;
    private readonly IAbsenceStudentResolver _students;

    public AbsenceService(IAbsenceRepository repo, IAbsenceStudentResolver students)
    {
        _repo = repo;
        _students = students;
    }

    public IReadOnlyList<AbsenceDto> ListByYear(string schoolYear, string cycleCode) =>
        _repo.ListByYear(RequireSchoolYear(schoolYear), RequireCycle(cycleCode));

    public IReadOnlyList<AbsenceDto> GetByStudentCode(string studentCode, string schoolYear, string cycleCode) =>
        _repo.GetByStudentCode(studentCode.Trim(), RequireSchoolYear(schoolYear), RequireCycle(cycleCode));

    public AbsenceStatsDto GetStats(string schoolYear, string cycleCode) =>
        _repo.GetStats(RequireSchoolYear(schoolYear), RequireCycle(cycleCode));

    public IReadOnlyList<StudentAbsenceSummaryDto> GetSummaryByStudent(string schoolYear, string cycleCode) =>
        _repo.GetSummaryByStudent(RequireSchoolYear(schoolYear), RequireCycle(cycleCode));

    public int DeleteById(long id, string cycleCode) => _repo.DeleteById(id, RequireCycle(cycleCode));

    public int DeleteByYear(string schoolYear, string cycleCode) =>
        _repo.DeleteByYear(RequireSchoolYear(schoolYear), RequireCycle(cycleCode));

    public BulkAbsenceResultDto SaveOne(Absence row, string cycleCode)
    {
        string cycle = RequireCycle(cycleCode);
        RequireFields(row);
        RequireSchoolYear(row.SchoolYear);
        if (row.AbsenceDate is null)
        {
            throw new AbsenceValidationException("absence_date: تاريخ الغياب مطلوب");
        }

        ValidateRow(row);
        var resolved = ResolveOrThrow(row, cycle);
        int applied = 0;
        _repo.RunInTransaction(() => applied = _repo.Upsert(resolved));
        return new BulkAbsenceResultDto(true, applied, 0, applied > 0 ? 0 : 1, []);
    }

    public BulkAbsenceResultDto SaveBulk(IEnumerable<Absence> rows, string cycleCode)
    {
        string cycle = RequireCycle(cycleCode);
        var items = rows.ToList();
        if (items.Count > MaxBatchSize)
        {
            return new BulkAbsenceResultDto(false, 0, 0, 0, [], Error: "Batch size exceeds maximum of 5000");
        }

        int applied = 0;
        var skipped = new List<SkippedRowDto>();
        _repo.RunInTransaction(() =>
        {
            foreach (var absence in items)
            {
                ValidateRow(absence);
                var owner = _students.Resolve(absence.StudentCode, absence.SchoolYear, cycle)
                    ?? throw new AbsenceValidationException(
                        $"لا يوجد تلميذ بالرمز {absence.StudentCode.Trim()} في السنة الدراسية المحددة");
                if (owner.ForeignCycle)
                {
                    skipped.Add(new SkippedRowDto(owner.Code, absence.SchoolYear));
                    continue;
                }

                int changes = _repo.Upsert(WithOwner(absence, owner));
                if (changes == 0)
                {
                    skipped.Add(new SkippedRowDto(owner.Code, absence.SchoolYear));
                    continue;
                }

                applied++;
            }
        });
        return new BulkAbsenceResultDto(true, applied, 0, skipped.Count, skipped);
    }

    /// <summary>
    /// All-or-nothing year replacement. Without <paramref name="confirm"/>, refuses
    /// with INCOMPLETE_COVERAGE when staged keys do not cover stored keys.
    /// </summary>
    public BulkAbsenceResultDto ReplaceByYear(
        string schoolYear, IEnumerable<Absence> rows, string cycleCode, bool confirm = false)
    {
        string year = RequireSchoolYear(schoolYear);
        string cycle = RequireCycle(cycleCode);
        var items = rows.ToList();
        if (items.Count > MaxBatchSize)
        {
            return new BulkAbsenceResultDto(false, 0, 0, 0, [], Error: "Batch size exceeds maximum of 5000");
        }

        foreach (var absence in items)
        {
            ValidateRow(absence, year);
        }

        if (!confirm)
        {
            var guard = CheckCoverage(year, cycle, items);
            if (guard is not null)
            {
                return guard;
            }
        }

        var prepared = new List<Absence>(items.Count);
        foreach (var absence in items)
        {
            if (!string.Equals(absence.SchoolYear.Trim(), year.Trim(), StringComparison.Ordinal))
            {
                throw new AbsenceValidationException("سنة سجل الغياب لا تطابق سنة الاستبدال", "SCHOOL_YEAR_MISMATCH");
            }

            var owner = _students.Resolve(absence.StudentCode, absence.SchoolYear, cycle)
                ?? throw new AbsenceValidationException(
                    $"لا يوجد تلميذ بالرمز {absence.StudentCode.Trim()} في السنة الدراسية المحددة");
            if (owner.ForeignCycle)
            {
                throw new AbsenceValidationException(
                    $"سجل الغياب للرمز {absence.StudentCode.Trim()} لا ينتمي إلى السلك النشط",
                    "CYCLE_SCOPE_MISMATCH");
            }

            prepared.Add(WithOwner(absence, owner));
        }

        int deleted = 0;
        int applied = 0;
        var skipped = new List<SkippedRowDto>();
        _repo.RunInTransaction(() =>
        {
            deleted = _repo.DeleteByYear(year, cycle);
            foreach (var row in prepared)
            {
                if (_repo.Upsert(row) == 0)
                {
                    skipped.Add(new SkippedRowDto(row.StudentCode, row.SchoolYear));
                }
                else
                {
                    applied++;
                }
            }
        });
        return new BulkAbsenceResultDto(true, applied, deleted, skipped.Count, skipped);
    }

    private BulkAbsenceResultDto? CheckCoverage(string year, string cycle, List<Absence> items)
    {
        var existing = _repo.DistinctKeysByYear(year, cycle);
        if (existing.Count == 0)
        {
            return null;
        }

        static string Key(string code, string month, string type) =>
            $"{code.Trim().ToUpperInvariant()}|{AbsenceMonth.Canonicalize(month)}|{type.Trim()}";

        var existingKeys = new HashSet<string>(
            existing.Select(r => Key(r.StudentCode, r.Month, r.AbsenceType)).Where(k => k != "||"),
            StringComparer.Ordinal);
        var stagedKeys = new HashSet<string>(
            items.Select(a => Key(a.StudentCode, a.Month, AbsenceTypeText.ToText(a.AbsenceType)))
                .Where(k => k != "||"),
            StringComparer.Ordinal);
        var missing = existingKeys.Where(k => !stagedKeys.Contains(k)).ToList();
        if (missing.Count == 0)
        {
            return null;
        }

        var stagedMonths = new HashSet<string>(
            items.Select(a => AbsenceMonth.Canonicalize(a.Month)).Where(m => m.Length > 0),
            StringComparer.Ordinal);
        var missingMonths = existing
            .Select(r => AbsenceMonth.Canonicalize(r.Month))
            .Where(m => m.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Where(m => !stagedMonths.Contains(m))
            .ToList();

        return new BulkAbsenceResultDto(
            false, 0, 0, 0, [],
            Code: "INCOMPLETE_COVERAGE",
            Error: "الملف لا يغطي كل سجلات الغياب المسجلة سابقاً لهذه السنة والسلك؛ الاستيراد سيحذف السجلات غير المغطاة. أعد تصدير ملف كامل أو أكد الاستبدال صراحة.",
            MissingMonths: missingMonths,
            MissingKeys: missing.Take(20).ToList());
    }

    private Absence ResolveOrThrow(Absence absence, string cycle)
    {
        var owner = _students.Resolve(absence.StudentCode, absence.SchoolYear, cycle)
            ?? throw new AbsenceValidationException(
                $"لا يوجد تلميذ بالرمز {absence.StudentCode.Trim()} في السنة الدراسية المحددة");
        return WithOwner(absence, owner);
    }

    private static Absence WithOwner(Absence absence, AbsenceStudentOwner owner)
    {
        absence.StudentId = owner.Id;
        absence.StudentCode = owner.Code;
        absence.CycleCode = owner.CycleCode;
        return absence;
    }

    /// <summary>Ports <c>validateAbsenceRow</c>: both date and month empty is rejected.</summary>
    public static void ValidateRow(Absence absence, string? expectedYear = null)
    {
        RequireFields(absence);
        string rowYear = RequireSchoolYear(absence.SchoolYear);
        if (expectedYear is not null && !string.Equals(rowYear.Trim(), expectedYear.Trim(), StringComparison.Ordinal))
        {
            throw new AbsenceValidationException("سنة سجل الغياب لا تطابق سنة الاستبدال", "SCHOOL_YEAR_MISMATCH");
        }

        AbsenceMonth.Validate(absence.Month);
        if (absence.AbsenceDate is null && string.IsNullOrWhiteSpace(absence.Month))
        {
            throw new AbsenceValidationException("month: يجب تحديد الشهر (month) أو تاريخ الغياب (absence_date)");
        }

        if (absence.Hours is < 0 or > 24)
        {
            throw new AbsenceValidationException("hours: يجب أن تكون بين 0 و 24");
        }

        if (absence.Days is < 0 or > 31)
        {
            throw new AbsenceValidationException("days: يجب أن تكون بين 0 و 31");
        }
    }

    private static void RequireFields(Absence absence)
    {
        if (string.IsNullOrWhiteSpace(absence.StudentCode))
        {
            throw new AbsenceValidationException("student_code: مطلوب");
        }

        RequireSchoolYear(absence.SchoolYear);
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

/// <summary>Validation failure carrying an optional legacy error code.</summary>
public sealed class AbsenceValidationException : Exception
{
    public string? Code { get; }

    public AbsenceValidationException(string message, string? code = null)
        : base(message) => Code = code;
}
