using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;

namespace Pencil2.Application.Absences;

/// <summary>Student ownership lookup so absence writes resolve codes like the Electron repos.</summary>
public sealed record AbsenceStudentOwner(long Id, string Code, string CycleCode, bool ForeignCycle);

/// <summary>Async student ownership lookup used by absence and correspondence writes.</summary>
public interface IAbsenceStudentResolver
{
    /// <returns>Owner when the code exists; null when unknown.</returns>
    Task<AbsenceStudentOwner?> ResolveAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <returns>Owner when the id exists; null when unknown.</returns>
    Task<AbsenceStudentOwner?> FindByIdAsync(
        long id, string cycleCode, CancellationToken ct = default);
}

/// <summary>
/// Absence application service. Ports validation + bulk/replace semantics from
/// <c>main/ipc/absences.js</c> + <c>main/repos/absences.js</c>:
/// required fields, date/month rule, hours 0–24, days 0–31, 5000-row batch cap,
/// SCHOOL_YEAR_MISMATCH / CYCLE_SCOPE_MISMATCH / INCOMPLETE_COVERAGE.
/// The cycle always comes from the session actor and every write is
/// viewer-forbidden, matching Electron <c>handleWrite</c>.
/// </summary>
public sealed class AbsenceService
{
    public const int MaxBatchSize = 5000;

    private readonly IAbsenceRepository _repo;
    private readonly IAbsenceStudentResolver _students;
    private readonly IUnitOfWork _unit;
    private readonly IActorProvider _actor;

    public AbsenceService(
        IAbsenceRepository repo,
        IAbsenceStudentResolver students,
        IUnitOfWork unit,
        IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(students);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _students = students;
        _unit = unit;
        _actor = actor;
    }

    public async Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.ListByYearAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
        string studentCode, string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetByStudentCodeAsync(
            studentCode.Trim(), RequireSchoolYear(schoolYear), cycle, ct).ConfigureAwait(false);
    }

    public async Task<AbsenceStatsDto> GetStatsAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetStatsAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.GetSummaryByStudentAsync(RequireSchoolYear(schoolYear), cycle, ct)
            .ConfigureAwait(false);
    }

    public async Task<int> DeleteByIdAsync(long id, CancellationToken ct = default)
    {
        string cycle = RequireWriteCycle();
        return await _unit.ExecuteAsync(
            unitCt => _repo.DeleteByIdAsync(id, cycle, unitCt), ct).ConfigureAwait(false);
    }

    public async Task<int> DeleteByYearAsync(string schoolYear, CancellationToken ct = default)
    {
        string cycle = RequireWriteCycle();
        string year = RequireSchoolYear(schoolYear);
        return await _unit.ExecuteAsync(
            unitCt => _repo.DeleteByYearAsync(year, cycle, unitCt), ct).ConfigureAwait(false);
    }

    public async Task<BulkAbsenceResultDto> SaveOneAsync(
        Absence row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        string cycle = RequireWriteCycle();
        RequireFields(row);
        RequireSchoolYear(row.SchoolYear);
        if (row.AbsenceDate is null)
        {
            throw new AbsenceValidationException("absence_date: تاريخ الغياب مطلوب");
        }

        ValidateRow(row);
        return await _unit.ExecuteAsync(async unitCt =>
        {
            Absence resolved = await ResolveOrThrowAsync(row, cycle, unitCt).ConfigureAwait(false);
            int applied = await _repo.UpsertAsync(resolved, unitCt).ConfigureAwait(false);
            return new BulkAbsenceResultDto(true, applied, 0, applied > 0 ? 0 : 1, []);
        }, ct).ConfigureAwait(false);
    }

    public async Task<BulkAbsenceResultDto> SaveBulkAsync(
        IEnumerable<Absence> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string cycle = RequireWriteCycle();
        var items = rows.ToList();
        if (items.Count > MaxBatchSize)
        {
            return new BulkAbsenceResultDto(false, 0, 0, 0, [], Error: "Batch size exceeds maximum of 5000");
        }

        int applied = 0;
        var skipped = new List<SkippedRowDto>();
        await _unit.ExecuteAsync(async unitCt =>
        {
            foreach (var absence in items)
            {
                ValidateRow(absence);
                var owner = await _students.ResolveAsync(
                    absence.StudentCode, absence.SchoolYear, cycle, unitCt).ConfigureAwait(false)
                    ?? throw new AbsenceValidationException(
                        $"لا يوجد تلميذ بالرمز {absence.StudentCode.Trim()} في السنة الدراسية المحددة");
                if (owner.ForeignCycle)
                {
                    skipped.Add(new SkippedRowDto(owner.Code, absence.SchoolYear));
                    continue;
                }

                int changes = await _repo.UpsertAsync(WithOwner(absence, owner), unitCt)
                    .ConfigureAwait(false);
                if (changes == 0)
                {
                    skipped.Add(new SkippedRowDto(owner.Code, absence.SchoolYear));
                    continue;
                }

                applied++;
            }
        }, ct).ConfigureAwait(false);
        return new BulkAbsenceResultDto(true, applied, 0, skipped.Count, skipped);
    }

    /// <summary>
    /// All-or-nothing year replacement. Without <paramref name="confirm"/>, refuses
    /// with INCOMPLETE_COVERAGE when staged keys do not cover stored keys. The
    /// delete and every upsert share one unit, so a mid-replace failure keeps the
    /// stored year intact.
    /// </summary>
    public async Task<BulkAbsenceResultDto> ReplaceByYearAsync(
        string schoolYear, IEnumerable<Absence> rows, bool confirm = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string cycle = RequireWriteCycle();
        string year = RequireSchoolYear(schoolYear);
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
            var guard = await CheckCoverageAsync(year, cycle, items, ct).ConfigureAwait(false);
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

            var owner = await _students.ResolveAsync(
                absence.StudentCode, absence.SchoolYear, cycle, ct).ConfigureAwait(false)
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
        await _unit.ExecuteAsync(async unitCt =>
        {
            deleted = await _repo.DeleteByYearAsync(year, cycle, unitCt).ConfigureAwait(false);
            foreach (var row in prepared)
            {
                if (await _repo.UpsertAsync(row, unitCt).ConfigureAwait(false) == 0)
                {
                    skipped.Add(new SkippedRowDto(row.StudentCode, row.SchoolYear));
                }
                else
                {
                    applied++;
                }
            }
        }, ct).ConfigureAwait(false);
        return new BulkAbsenceResultDto(true, applied, deleted, skipped.Count, skipped);
    }

    private async Task<BulkAbsenceResultDto?> CheckCoverageAsync(
        string year, string cycle, List<Absence> items, CancellationToken ct)
    {
        var existing = await _repo.DistinctKeysByYearAsync(year, cycle, ct).ConfigureAwait(false);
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

    private async Task<Absence> ResolveOrThrowAsync(
        Absence absence, string cycle, CancellationToken ct)
    {
        var owner = await _students.ResolveAsync(
            absence.StudentCode, absence.SchoolYear, cycle, ct).ConfigureAwait(false)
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

    private string RequireWriteCycle()
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Permission.Write);
        return AccessPolicy.RequireCycle(actor);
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
}

/// <summary>Validation failure carrying an optional legacy error code.</summary>
public sealed class AbsenceValidationException : Exception
{
    public string? Code { get; }

    public AbsenceValidationException(string message, string? code = null)
        : base(message) => Code = code;
}
