using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Absences;

/// <summary>Student ownership lookup so absence writes resolve codes like the Electron repos.</summary>
public sealed record AbsenceStudentOwner(long Id, string Code, string CycleCode, bool ForeignCycle);

/// <summary>Async student ownership lookup used by absence and correspondence writes.</summary>
public interface IAbsenceStudentResolver
{
    /// <returns>Owner when the code exists; null when unknown.</returns>
    Task<AbsenceStudentOwner?> ResolveAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>Batch form of <see cref="ResolveAsync"/>; results align with input order.</summary>
    Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
        IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
        string cycleCode,
        CancellationToken ct = default);

    /// <returns>Owner when the id exists in the school year; null when unknown.</returns>
    Task<AbsenceStudentOwner?> FindByIdAsync(
        long id, string schoolYear, string cycleCode, CancellationToken ct = default);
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
            List<(string StudentCode, string SchoolYear)> keys = items
                .Select(a => ((a.StudentCode ?? string.Empty).Trim(), a.SchoolYear))
                .ToList();
            IReadOnlyList<AbsenceStudentOwner?> owners = await _students
                .ResolveManyAsync(keys, cycle, unitCt).ConfigureAwait(false);

            List<(int Index, Absence Row)> prepared = new(items.Count);
            bool[] skippedFlags = new bool[items.Count];
            string?[] skippedCodes = new string?[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                ValidateRow(items[i]);
                AbsenceStudentOwner? owner = owners[i];
                if (owner is null)
                {
                    // Reuse the single-row path for its exact validation message;
                    // this only runs for malformed input, not the happy path.
                    await ResolveOrThrowAsync(items[i], cycle, unitCt).ConfigureAwait(false);
                    continue;
                }

                if (owner.ForeignCycle)
                {
                    skippedFlags[i] = true;
                    skippedCodes[i] = owner.Code;
                    continue;
                }

                prepared.Add((i, WithOwner(items[i], owner)));
            }

            IReadOnlyList<bool> results = await _repo.UpsertBatchAsync(
                prepared.Select(p => p.Row).ToList(), unitCt).ConfigureAwait(false);
            for (int i = 0; i < prepared.Count; i++)
            {
                if (!results[i])
                {
                    int index = prepared[i].Index;
                    skippedFlags[index] = true;
                    skippedCodes[index] = prepared[i].Row.StudentCode;
                }
            }

            for (int i = 0; i < items.Count; i++)
            {
                if (skippedFlags[i])
                {
                    skipped.Add(new SkippedRowDto(
                        skippedCodes[i] ?? items[i].StudentCode, items[i].SchoolYear));
                }
                else
                {
                    applied++;
                }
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

        BulkAbsenceResultDto result = new(true, 0, 0, 0, []);
        await _unit.ExecuteAsync(async unitCt =>
        {
            // The coverage snapshot and owner resolution must see the same state as
            // the delete/upsert, so they run inside the unit rather than before it.
            if (!confirm)
            {
                BulkAbsenceResultDto? guard =
                    await CheckCoverageAsync(year, cycle, items, unitCt).ConfigureAwait(false);
                if (guard is not null)
                {
                    result = guard;
                    return;
                }
            }

            List<(string StudentCode, string SchoolYear)> keys = items
                .Select(a => ((a.StudentCode ?? string.Empty).Trim(), a.SchoolYear))
                .ToList();
            IReadOnlyList<AbsenceStudentOwner?> owners = await _students
                .ResolveManyAsync(keys, cycle, unitCt).ConfigureAwait(false);

            var prepared = new List<Absence>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                Absence absence = items[i];
                if (!string.Equals(absence.SchoolYear.Trim(), year.Trim(), StringComparison.Ordinal))
                {
                    throw new AbsenceValidationException(
                        "سنة سجل الغياب لا تطابق سنة الاستبدال", "SCHOOL_YEAR_MISMATCH");
                }

                AbsenceStudentOwner owner = owners[i]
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

            int deleted = await _repo.DeleteByYearAsync(year, cycle, unitCt).ConfigureAwait(false);
            IReadOnlyList<bool> results = await _repo.UpsertBatchAsync(prepared, unitCt)
                .ConfigureAwait(false);
            int applied = 0;
            var skipped = new List<SkippedRowDto>();
            for (int i = 0; i < prepared.Count; i++)
            {
                if (!results[i])
                {
                    skipped.Add(new SkippedRowDto(prepared[i].StudentCode, prepared[i].SchoolYear));
                }
                else
                {
                    applied++;
                }
            }

            result = new BulkAbsenceResultDto(true, applied, deleted, skipped.Count, skipped);
        }, ct).ConfigureAwait(false);
        return result;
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

    private static Absence WithOwner(Absence absence, AbsenceStudentOwner owner) => new()
    {
        Id = absence.Id,
        StudentId = owner.Id,
        StudentCode = owner.Code,
        AbsenceDate = absence.AbsenceDate,
        Month = absence.Month,
        AbsenceType = absence.AbsenceType,
        Hours = absence.Hours,
        Days = absence.Days,
        Reason = absence.Reason,
        SchoolYear = absence.SchoolYear,
        CycleCode = owner.CycleCode,
        DeletedAt = absence.DeletedAt,
        CreatedAt = absence.CreatedAt,
    };

    private string RequireWriteCycle()
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.AbsencesWrite);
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

        if (!AbsenceMonth.IsValid(absence.Month))
        {
            throw new AbsenceValidationException("month: صيغة الشهر غير صحيحة (رقم 1-12 أو YYYY-MM أو «سنوي»)", "INVALID_MONTH");
        }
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
public sealed class AbsenceValidationException : UserFacingException
{
    public override string? Code { get; }

    public AbsenceValidationException(string message, string? code = null)
        : base(message) => Code = code;
}
