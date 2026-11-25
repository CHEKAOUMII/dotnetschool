using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>
/// Correspondence application service. Ports <c>saveCorrespondence</c> /
/// <c>markCorrespondencePrinted</c> owner-resolution semantics: student_code
/// first, student_id fallback; unknown or foreign-cycle students throw in Arabic.
/// The cycle comes from the session actor and writes are viewer-forbidden
/// (Electron <c>handleWrite</c> parity).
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
        string cycle = _guard.Require(AcademicWriteIntent.ForYear(Capability.CorrespondenceWrite, year));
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

    public async Task MarkPrintedAsync(long id, CancellationToken ct = default)
    {
        string cycle = RequireWriteCycle();
        if (id <= 0)
        {
            throw new AbsenceValidationException("معرف المراسلة غير صالح.");
        }

        await _unit.ExecuteAsync(
            unitCt => _repo.MarkPrintedAsync(id, cycle, unitCt), ct).ConfigureAwait(false);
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

    private ActorContext AuthorizeWrite()
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.CorrespondenceWrite);
        return actor;
    }

    private string RequireWriteCycle()
    {
        string cycle = AccessPolicy.RequireCycle(AuthorizeWrite());
        return cycle;
    }

    private static string RequireSchoolYear(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AbsenceValidationException("school_year: مطلوب");
        }

        return value;
    }
}
