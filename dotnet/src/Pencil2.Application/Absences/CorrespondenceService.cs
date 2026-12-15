using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Absences;

/// <summary>
/// Correspondence application service. Ports <c>saveCorrespondence</c> /
/// <c>markCorrespondencePrinted</c> owner-resolution semantics: student_code
/// first, student_id fallback; unknown or foreign-cycle students throw in Arabic.
/// The cycle comes from the session actor, and every write (single, batch and
/// print status) needs <see cref="Capability.AbsenceLettersWrite"/>. School-file
/// correspondence is a separate feature on <see cref="Capability.CorrespondenceWrite"/>.
/// </summary>
public sealed class CorrespondenceService
{
    private readonly ICorrespondenceRepository _repo;
    private readonly IAbsenceStudentResolver _students;
    private readonly IUnitOfWork _unit;
    private readonly IActorProvider _actor;
    private readonly IAcademicWriteGuard _guard;

    public CorrespondenceService(
        ICorrespondenceRepository repo,
        IAbsenceStudentResolver students,
        IUnitOfWork unit,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(students);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _students = students;
        _unit = unit;
        _actor = actor;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance);
    }

    public async Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.ListByYearAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
        long studentId, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        if (studentId <= 0)
        {
            return [];
        }

        return await _repo.ListByStudentAsync(studentId, cycle, ct).ConfigureAwait(false);
    }

    public async Task<long> SaveAsync(
        CorrespondenceLetter letter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(letter);
        string year = RequireSchoolYear(letter.SchoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.AbsenceLettersWrite, year));
        return await _unit.ExecuteAsync(async unitCt =>
        {
            AbsenceStudentOwner owner =
                await ResolveOwnerAsync(letter, year, cycle, unitCt).ConfigureAwait(false);
            CorrespondenceLetter bound = new()
            {
                Id = letter.Id,
                StudentId = owner.Id,
                StudentCode = owner.Code,
                LetterType = letter.LetterType,
                LetterDate = letter.LetterDate,
                TotalHours = letter.TotalHours,
                SchoolYear = letter.SchoolYear,
                CycleCode = owner.CycleCode,
                Printed = letter.Printed,
                DeletedAt = letter.DeletedAt,
                CreatedAt = letter.CreatedAt,
            };
            return await _repo.InsertAsync(bound, unitCt).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves a selected batch of absence letters as one transaction. Re-running
    /// the same student/type/date request reuses the existing draft instead of
    /// creating a duplicate.
    /// </summary>
    public async Task<IReadOnlyList<long>> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(letters);
        if (letters.Count == 0)
        {
            return [];
        }
        foreach (CorrespondenceLetter letter in letters)
        {
            ValidateBatchLetter(letter);
        }

        string year = RequireSchoolYear(letters[0].SchoolYear);
        if (letters.Any(letter => !string.Equals(letter.SchoolYear, year, StringComparison.Ordinal)))
        {
            throw new AbsenceValidationException("لا يمكن توليد مراسلات لعدة سنوات دراسية في عملية واحدة.");
        }

        string cycle = _guard.Require(AcademicWriteIntent.ForYear(
            Capability.AbsenceLettersWrite, year));

        return await _unit.ExecuteAsync(
            unitCt => SaveBatchInTransactionAsync(letters, year, cycle, unitCt),
            ct).ConfigureAwait(false);
    }

    public async Task MarkPrintedBatchAsync(
        IReadOnlyCollection<long> ids,
        string schoolYear,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        long[] validIds = ids.Where(id => id > 0).Distinct().ToArray();
        if (validIds.Length == 0)
        {
            return;
        }

        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(
            Capability.AbsenceLettersWrite, year));
        await _unit.ExecuteAsync(async unitCt =>
        {
            await RequireSelectedYearAsync(validIds, year, cycle, unitCt).ConfigureAwait(false);
            foreach (long id in validIds)
            {
                await _repo.MarkPrintedAsync(id, year, cycle, unitCt).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task MarkPrintedAsync(
        long id, string schoolYear, CancellationToken ct = default)
    {
        if (id <= 0)
        {
            throw new AbsenceValidationException("معرف المراسلة غير صالح.");
        }

        string year = RequireSchoolYear(schoolYear);
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(
            Capability.AbsenceLettersWrite, year));
        await _unit.ExecuteAsync(async unitCt =>
        {
            await RequireSelectedYearAsync([id], year, cycle, unitCt).ConfigureAwait(false);
            await _repo.MarkPrintedAsync(id, year, cycle, unitCt).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private async Task RequireSelectedYearAsync(
        IReadOnlyCollection<long> ids, string schoolYear, string cycleCode, CancellationToken ct)
    {
        IReadOnlyList<CorrespondenceRecordYear> recordYears = await _repo
            .ListRecordYearsByIdsAsync(ids, cycleCode, ct)
            .ConfigureAwait(false);
        if (recordYears.Any(row =>
                !string.Equals(row.SchoolYear, schoolYear, StringComparison.Ordinal)))
        {
            throw new BusinessRuleException(
                "لا يمكن تحديث مراسلات خارج سنة الجلسة المحددة.",
                "SESSION_SCHOOL_YEAR_MISMATCH");
        }
    }

    private async Task<AbsenceStudentOwner> ResolveOwnerAsync(
        CorrespondenceLetter letter, string year, string cycle, CancellationToken ct)
    {
        string code = (letter.StudentCode ?? string.Empty).Trim();
        if (code.Length > 0)
        {
            var byCode = await _students.ResolveAsync(code, year, cycle, ct).ConfigureAwait(false)
                ?? throw new AbsenceValidationException($"لا يوجد تلميذ بالرمز {code} في السنة الدراسية المحددة");
            if (byCode.ForeignCycle)
            {
                throw new AbsenceValidationException($"التلميذ بالرمز {code} لا ينتمي إلى السلك التعليمي النشط");
            }

            return byCode;
        }

        long id = letter.StudentId ?? 0;
        var byId = id > 0
            ? await _students.FindByIdAsync(id, year, cycle, ct).ConfigureAwait(false)
            : null;
        if (byId is null)
        {
            throw new AbsenceValidationException($"لا يوجد تلميذ بالرقم {letter.StudentId} في السنة الدراسية المحددة");
        }

        if (byId.ForeignCycle)
        {
            throw new AbsenceValidationException($"التلميذ بالرقم {letter.StudentId} لا ينتمي إلى السلك التعليمي النشط");
        }

        return byId;
    }

    private async Task<IReadOnlyList<long>> SaveBatchInTransactionAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        string year,
        string cycle,
        CancellationToken ct)
    {
        Dictionary<(string Code, string Type, DateOnly Date, double Hours), long> existingIds =
            await LoadExistingLetterIdsAsync(year, cycle, ct).ConfigureAwait(false);
        List<long> savedLetterIds = new(letters.Count);

        foreach (CorrespondenceLetter letter in letters)
        {
            CorrespondenceLetter bound =
                await BindBatchLetterAsync(letter, year, cycle, ct).ConfigureAwait(false);
            var key = LetterKey(
                bound.StudentCode!,
                bound.LetterType,
                bound.LetterDate!.Value,
                bound.TotalHours);
            if (existingIds.TryGetValue(key, out long existingId))
            {
                savedLetterIds.Add(existingId);
                continue;
            }

            long savedId = await _repo.InsertAsync(bound, ct).ConfigureAwait(false);
            existingIds[key] = savedId;
            savedLetterIds.Add(savedId);
        }

        return savedLetterIds;
    }

    private async Task<Dictionary<(string Code, string Type, DateOnly Date, double Hours), long>>
        LoadExistingLetterIdsAsync(
            string year,
            string cycle,
            CancellationToken ct)
    {
        IReadOnlyList<CorrespondenceLetterDto> existingLetters =
            await _repo.ListByYearAsync(year, cycle, ct).ConfigureAwait(false);
        return existingLetters
            .Where(letter => letter.LetterDate.HasValue
                && !string.IsNullOrWhiteSpace(letter.StudentCode))
            .GroupBy(letter => LetterKey(
                letter.StudentCode!,
                letter.LetterType,
                letter.LetterDate!.Value,
                letter.TotalHours))
            .ToDictionary(group => group.Key, group => group.First().Id);
    }

    private async Task<CorrespondenceLetter> BindBatchLetterAsync(
        CorrespondenceLetter letter,
        string year,
        string cycle,
        CancellationToken ct)
    {
        AbsenceStudentOwner owner =
            await ResolveOwnerAsync(letter, year, cycle, ct).ConfigureAwait(false);
        return new CorrespondenceLetter
        {
            StudentId = owner.Id,
            StudentCode = owner.Code,
            LetterType = letter.LetterType.Trim(),
            LetterDate = letter.LetterDate,
            TotalHours = letter.TotalHours,
            SchoolYear = year,
            CycleCode = owner.CycleCode,
            Printed = false,
        };
    }

    private static string RequireSchoolYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AbsenceValidationException("السنة الدراسية مطلوبة.");
        }

        return value;
    }

    private static void ValidateBatchLetter(CorrespondenceLetter letter)
    {
        ArgumentNullException.ThrowIfNull(letter);
        if (string.IsNullOrWhiteSpace(letter.LetterType))
        {
            throw new AbsenceValidationException("نوع المراسلة مطلوب.");
        }

        if (letter.LetterDate is null)
        {
            throw new AbsenceValidationException("تاريخ المراسلة مطلوب.");
        }

        if (!double.IsFinite(letter.TotalHours) || letter.TotalHours < 0)
        {
            throw new AbsenceValidationException("مجموع ساعات الغياب غير صالح.");
        }
    }

    private static (string Code, string Type, DateOnly Date, double Hours) LetterKey(
        string code,
        string letterType,
        DateOnly date,
        double totalHours) =>
        (code.Trim(), letterType.Trim().ToLowerInvariant(), date, totalHours);
}
