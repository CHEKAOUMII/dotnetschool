// M6 teacher CRUD use cases.
// Spec: main/ipc/staff.js channels teachers:getAll/getScoped/getAssignments,
// add/update/delete/deleteByYear/importBulk. Delete is admin-only in Electron;
// target policy: soft delete + audit for core records (P0.18).

using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

public sealed record TeacherListItem(
    int Id,
    string FullName,
    string? Ppr,
    string? Subject,
    TeacherScopeType Scope,
    bool NeedsReview,
    string? FullNameFr = null,
    string? Cin = null,
    string? Phone = null,
    string? Gender = null,
    string? Cadre = null,
    string? Grade = null,
    int? Echelon = null,
    string? FunctionTitle = null,
    string? Position = null,
    string? Statut = null,
    string? SpecialtySubject = null,
    string? Source = null,
    bool SurplusFlag = false,
    bool IsAssigned = false)
{
    /// <summary>Specialty wins over subject (legacy precomputed `_subjectLabel`).</summary>
    public string? SubjectLabel => TeacherListPredicates.SubjectLabel(SpecialtySubject, Subject);

    public string SourceLabel => TeacherListPredicates.SourceLabel(Source);

    public bool IsSurplus => TeacherListPredicates.IsSurplus(this);

    public bool IsTeachingRole => TeacherListPredicates.IsTeachingRole(FunctionTitle);

    public TeacherGenderKind GenderKind => TeacherListPredicates.ClassifyGender(Gender);

    public bool IsInstitutionWide => Scope == TeacherScopeType.InstitutionWide;
}

public enum TeacherGenderKind
{
    Unknown,
    Male,
    Female
}

public sealed record TeacherUpsert(
    string FullName,
    string SchoolYear,
    string? Ppr,
    string? Subject,
    string? FunctionCode,
    string? Phone,
    string? Email);

public sealed record TeacherFailure(string Code, string Message);

public interface ITeacherRepository
{
    IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default);
    IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
    Teacher? Find(int id, CancellationToken ct = default);
    int Add(Teacher teacher, CancellationToken ct = default);
    void Update(Teacher teacher, CancellationToken ct = default);
    void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    void SoftDelete(int id, CancellationToken ct = default);
    int SoftDeleteByYear(string schoolYear, CancellationToken ct = default);
}

public sealed class TeacherService
{
    private readonly ITeacherRepository _repo;
    private readonly IActorProvider _actor;
    private readonly TimeProvider _clock;
    private readonly IUnitOfWork? _unit;
    private readonly IAcademicWriteGuard _guard;
    private readonly ITeacherCorrectionStore? _correctionStore;

    public TeacherService(
        ITeacherRepository repo, IActorProvider actor,
        TimeProvider? clock = null, IUnitOfWork? unit = null,
        IAcademicWriteGuard? guard = null, ITeacherCorrectionStore? correctionStore = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _clock = clock ?? TimeProvider.System;
        _unit = unit;
        _guard = guard ?? new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance, _clock);
        _correctionStore = correctionStore;
    }

    public IReadOnlyList<TeacherListItem> List(string schoolYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return _repo.List(schoolYear, ct)
            .Where(t => t.DeletedAt is null)
            .Select(t =>
            {
                var scope = MinistryFunctionClassifier.Classify(t.FunctionCode);
                var scopeType = string.Equals(t.ScopeType, "institution_wide", StringComparison.Ordinal)
                    ? TeacherScopeType.InstitutionWide
                    : scope.ScopeType;
                return new TeacherListItem(
                    t.Id, t.FullName, t.Ppr, t.Subject, scopeType, scope.NeedsReview,
                    FullNameFr: t.FullNameFr, Cin: t.Cin, Phone: t.Phone, Gender: t.Gender,
                    Cadre: t.Cadre, Grade: t.Grade, Echelon: t.Echelon,
                    FunctionTitle: t.FunctionTitle, Position: t.Position, Statut: t.Statut,
                    SpecialtySubject: t.SpecialtySubject, Source: t.Source,
                    SurplusFlag: t.IsSurplus, IsAssigned: t.IsAssigned);
            })
            .ToList();
    }

    /// <summary>
    /// Filtered list. Filtering is client-side over the scoped set, legacy-faithful
    /// (teachers-list.js `applyFilters`); there is no server sort or paging.
    /// </summary>
    public IReadOnlyList<TeacherListItem> List(string schoolYear, TeacherQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return TeacherListPredicates.Apply(List(schoolYear, ct), query);
    }

    /// <summary>Header stats over the whole unfiltered scoped set (legacy `updateStats`).</summary>
    [ReadOnlyOperation]
    public TeacherStats Stats(string schoolYear, CancellationToken ct = default) =>
        TeacherListPredicates.ComputeStats(List(schoolYear, ct));

    /// <summary>Review queue: blank function codes that need manual scoping.</summary>
    [ReadOnlyOperation]
    public IReadOnlyList<TeacherListItem> ReviewQueue(string schoolYear, CancellationToken ct = default) =>
        List(schoolYear, ct).Where(t => t.NeedsReview).ToList();

    public TeacherFailure? Add(TeacherUpsert upsert, CancellationToken ct = default)
    {
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, upsert.SchoolYear));
        var failure = Validate(upsert);
        if (failure is not null)
        {
            return failure;
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        _repo.Add(new Teacher
        {
            SchoolYear = upsert.SchoolYear.Trim(),
            FullName = upsert.FullName.Trim(),
            Ppr = BlankToNull(upsert.Ppr),
            Subject = BlankToNull(upsert.Subject),
            FunctionCode = BlankToNull(upsert.FunctionCode),
            Phone = BlankToNull(upsert.Phone),
            Email = BlankToNull(upsert.Email),
            CreatedAt = now,
            UpdatedAt = now
        }, ct);
        return null;
    }

    public TeacherFailure? Update(int id, TeacherUpsert upsert, DateTime? expectedUpdatedAt, CancellationToken ct = default)
    {
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, upsert.SchoolYear));
        var failure = Validate(upsert);
        if (failure is not null)
        {
            return failure;
        }

        var existing = _repo.Find(id, ct);
        if (existing is null || existing.DeletedAt is not null)
        {
            return new TeacherFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        if (!string.Equals(existing.SchoolYear, upsert.SchoolYear.Trim(), StringComparison.Ordinal))
        {
            return new TeacherFailure(AffiliationErrors.SchoolYearMismatch,
                "السنة الدراسية لا تطابق سنة الأستاذ");
        }

        existing.FullName = upsert.FullName.Trim();
        existing.Ppr = BlankToNull(upsert.Ppr);
        existing.Subject = BlankToNull(upsert.Subject);
        existing.FunctionCode = BlankToNull(upsert.FunctionCode);
        existing.Phone = BlankToNull(upsert.Phone);
        existing.Email = BlankToNull(upsert.Email);
        existing.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        _repo.Update(existing, expectedUpdatedAt, ct);
        return null;
    }

    public TeacherFailure? Update(int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        Update(id, upsert, null, ct);

    public TeacherFailure? Delete(int id, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.TeachersDelete);
        var existing = _repo.Find(id, ct);
        if (existing is null || existing.DeletedAt is not null)
        {
            return new TeacherFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersDelete, existing.SchoolYear));

        _repo.SoftDelete(id, ct);
        return null;
    }

    // ── Async, unit-of-work write API (plan §6.1 gap 5) ──
    // The persistence port is still synchronous, so the write runs off the UI thread
    // inside one EfUnitOfWork transaction (repositories lease its ambient context).

    public Task<TeacherFailure?> AddAsync(TeacherUpsert upsert, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Add(upsert, token), ct);

    public Task<TeacherFailure?> UpdateAsync(
        int id, TeacherUpsert upsert, DateTime? expectedUpdatedAt, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Update(id, upsert, expectedUpdatedAt, token), ct);

    public Task<TeacherFailure?> UpdateAsync(
        int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Update(id, upsert, null, token), ct);

    public Task<TeacherFailure?> DeleteAsync(int id, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Delete(id, token), ct);

    public bool SupportsHistoricalCorrection => _correctionStore is not null && _unit is not null;

    public async Task<TeacherCorrectionRequest> CaptureCorrectionAsync(
        int id, TeacherUpsert fields, DateTime expectedUpdatedAt, CancellationToken ct = default)
    {
        TeacherUpsert normalized = NormalizeCorrectionFields(fields);
        TeacherFailure? failure = Validate(normalized);
        if (failure is not null)
        {
            throw new BusinessRuleException(failure.Message, failure.Code);
        }

        ActorContext actor = RequireCorrectionActor(normalized.SchoolYear);
        TeacherCorrectionSnapshot snapshot = await RequireCorrectionSnapshotAsync(id, normalized.SchoolYear, expectedUpdatedAt, actor, ct)
            .ConfigureAwait(false);
        return new TeacherCorrectionRequest(id, normalized, expectedUpdatedAt,
            TeacherCorrection.CycleScope(snapshot.Cycles), string.Empty);
    }

    public async Task<TeacherFailure?> CorrectHistoricalTeacherAsync(
        TeacherCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The teacher correction must run inside a confirmed operation.");
        if (request.Fields != NormalizeCorrectionFields(request.Fields)
            || !correction.Matches(TeacherCorrection.For(request, correction.Operation.CycleCode))
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The teacher correction does not match the confirmed operation.");
        }

        TeacherFailure? failure = Validate(request.Fields);
        if (failure is not null)
        {
            throw new BusinessRuleException(failure.Message, failure.Code);
        }

        ActorContext actor = RequireCorrectionActor(request.Fields.SchoolYear);
        IUnitOfWork unit = _unit ?? throw new InvalidOperationException("Teacher correction requires a unit of work.");
        ITeacherCorrectionStore store = _correctionStore
            ?? throw new InvalidOperationException("Teacher correction persistence is not registered.");
        await unit.ExecuteAsync(async token =>
        {
            TeacherCorrectionSnapshot snapshot = await RequireCorrectionSnapshotAsync(
                request.TeacherId, request.Fields.SchoolYear, request.ExpectedUpdatedAt, actor, token).ConfigureAwait(false);
            if (TeacherCorrection.CycleScope(snapshot.Cycles) != request.CycleScope)
            {
                throw new BusinessRuleException("تغير نطاق أسلاك الأستاذ؛ أعد تأكيد التصحيح.", "CONCURRENT_CHANGE");
            }

            _guard.Require(new AcademicWriteIntent(Capability.TeachersWrite, request.Fields.SchoolYear,
                Operation: TeacherCorrection.Operation, TeacherId: request.TeacherId));
            await store.UpdateAsync(request, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return null;
    }

    private ActorContext RequireCorrectionActor(string year)
    {
        string validatedYear = SchoolYearCalendar.ValidateSchoolYear(year);
        if (string.CompareOrdinal(validatedYear, SchoolYearCalendar.FromTimeProvider(_clock)) >= 0)
        {
            throw new BusinessRuleException("التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        AccessPolicy.RequireCycle(actor);
        return actor;
    }

    private async Task<TeacherCorrectionSnapshot> RequireCorrectionSnapshotAsync(
        int id, string year, DateTime expectedUpdatedAt, ActorContext actor, CancellationToken ct)
    {
        ITeacherCorrectionStore store = _correctionStore
            ?? throw new InvalidOperationException("Teacher correction persistence is not registered.");
        TeacherCorrectionSnapshot? snapshot = await store.ReadAsync(id, ct).ConfigureAwait(false);
        if (snapshot is null || snapshot.SchoolYear != year || !snapshot.Cycles.Contains(actor.CycleCode, StringComparer.Ordinal))
        {
            throw new BusinessRuleException("الأستاذ غير موجود في السنة والسلك المحددين.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        if (snapshot.UpdatedAt != expectedUpdatedAt)
        {
            throw new BusinessRuleException("تم تعديل بيانات الأستاذ في جلسة أخرى", "CONCURRENT_CHANGE");
        }

        foreach (string cycle in snapshot.Cycles)
        {
            CycleAccess.RequireActorCycle(actor, cycle);
        }

        return snapshot;
    }

    private static TeacherUpsert NormalizeCorrectionFields(TeacherUpsert fields) =>
        new(fields.FullName.Trim(), fields.SchoolYear.Trim(), BlankToNull(fields.Ppr), BlankToNull(fields.Subject),
            BlankToNull(fields.FunctionCode), BlankToNull(fields.Phone), BlankToNull(fields.Email));

    private async Task<TeacherFailure?> ExecuteWriteAsync(
        Func<CancellationToken, TeacherFailure?> write, CancellationToken ct)
    {
        TeacherFailure? failure = null;
        await Task.Run(
            async () =>
            {
                if (_unit is null)
                {
                    failure = write(ct);
                    return;
                }

                await _unit.ExecuteAsync(
                    token =>
                    {
                        failure = write(token);
                        return Task.CompletedTask;
                    },
                    ct).ConfigureAwait(false);
            },
            ct).ConfigureAwait(false);
        return failure;
    }

    private static TeacherFailure? Validate(TeacherUpsert upsert)
    {
        if (string.IsNullOrWhiteSpace(upsert.FullName))
        {
            return new TeacherFailure("INVALID_RECORD", "اسم الأستاذ مطلوب");
        }

        if (string.IsNullOrWhiteSpace(upsert.SchoolYear))
        {
            return new TeacherFailure("INVALID_SCHOOL_YEAR", "الموسم الدراسي مطلوب");
        }

        return null;
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Staff-list filter state. Exact-match filters use the raw stored value; empty
/// means "all". Option values mirror the legacy select values.
/// </summary>
public sealed record TeacherQuery(
    string Text = "",
    string Gender = "",
    string Subject = "",
    string Cadre = "",
    string Source = "",
    string Function = "",
    bool SurplusOnly = false)
{
    public const string GenderMale = "ذكور";
    public const string GenderFemale = "إناث";
    public const string FunctionTeaching = "تدريس";
    public const string FunctionNonTeaching = "غير تدريس";
    public const string SourceMinistryFile = "agent_xml";
    public const string SourceFet = "fet";
    public const string SourceManual = "manual";

    /// <summary>Legacy page size; no sorting in the legacy page.</summary>
    public const int DefaultPageSize = 20;
}

/// <summary>Header stat cards, computed over the unfiltered scoped set.</summary>
public sealed record TeacherStats(
    int Total,
    int FromMinistryFile,
    int Male,
    int Female,
    int Surplus);

/// <summary>
/// Pure staff-list predicates ported from teachers-list.js
/// (`isSurplusTeacher`, `isMale`/`isFemale`, `isTeachingRole`, `applyFilters`).
/// </summary>
public static class TeacherListPredicates
{
    public static bool IsSurplus(TeacherListItem teacher)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        if (teacher.SurplusFlag)
        {
            return true;
        }

        string combined = string.Concat(
            teacher.Position ?? string.Empty, " ",
            teacher.Statut ?? string.Empty, " ",
            teacher.FunctionTitle ?? string.Empty).ToLowerInvariant();
        return combined.Contains("surnombre", StringComparison.Ordinal)
            || combined.Contains("excédentaire", StringComparison.Ordinal)
            || combined.Contains("excedentaire", StringComparison.Ordinal)
            || combined.Contains("فائض", StringComparison.Ordinal);
    }

    public static bool IsMale(string? gender) => ClassifyGender(gender) == TeacherGenderKind.Male;

    public static bool IsFemale(string? gender) => ClassifyGender(gender) == TeacherGenderKind.Female;

    public static TeacherGenderKind ClassifyGender(string? gender)
    {
        string g = gender ?? string.Empty;
        // Legacy stores "1"/"2" or Arabic labels; a combined "12" must not
        // satisfy both predicates (M: male/female totals could exceed total).
        if (g.Contains('1') || g.Contains("ذكر", StringComparison.Ordinal))
        {
            return TeacherGenderKind.Male;
        }

        return g.Contains('2') || g.Contains("أنثى", StringComparison.Ordinal)
            ? TeacherGenderKind.Female
            : TeacherGenderKind.Unknown;
    }

    public static bool IsTeachingRole(string? functionTitle)
    {
        string fn = (functionTitle ?? string.Empty).ToLowerInvariant();
        return fn.Contains("مدرس", StringComparison.Ordinal)
            || fn.Contains("enseignant", StringComparison.Ordinal)
            || fn.Contains("surnombre", StringComparison.Ordinal)
            || fn.Contains("فائض", StringComparison.Ordinal);
    }

    public static string? SubjectLabel(string? specialtySubject, string? subject)
    {
        if (!string.IsNullOrWhiteSpace(specialtySubject))
        {
            return specialtySubject;
        }

        return string.IsNullOrWhiteSpace(subject) ? null : subject;
    }

    public static string SourceLabel(string? source) => source switch
    {
        TeacherQuery.SourceMinistryFile => "الوزارة",
        TeacherQuery.SourceFet => "FET",
        _ => "يدوي"
    };

    public static bool MatchesText(TeacherListItem teacher, string query)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ArgumentNullException.ThrowIfNull(query);
        string q = query.Trim().ToLowerInvariant();
        if (q.Length == 0)
        {
            return true;
        }

        string haystack = string.Join(' ', new[]
        {
            teacher.FullName, teacher.FullNameFr, teacher.Ppr, teacher.Subject,
            teacher.SpecialtySubject, teacher.Phone, teacher.Cin
        }.Where(s => !string.IsNullOrEmpty(s))).ToLowerInvariant();
        return haystack.Contains(q, StringComparison.Ordinal);
    }

    public static bool Matches(TeacherListItem teacher, TeacherQuery query)
    {
        ArgumentNullException.ThrowIfNull(teacher);
        ArgumentNullException.ThrowIfNull(query);
        if (!MatchesText(teacher, query.Text))
        {
            return false;
        }

        if (query.Cadre.Length > 0
            && !string.Equals(teacher.Cadre, query.Cadre, StringComparison.Ordinal))
        {
            return false;
        }

        if (query.Source.Length > 0
            && !string.Equals(teacher.Source, query.Source, StringComparison.Ordinal))
        {
            return false;
        }

        if (query.Subject.Length > 0
            && !string.Equals(teacher.SubjectLabel, query.Subject, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.Equals(query.Gender, TeacherQuery.GenderMale, StringComparison.Ordinal)
            && !IsMale(teacher.Gender))
        {
            return false;
        }

        if (string.Equals(query.Gender, TeacherQuery.GenderFemale, StringComparison.Ordinal)
            && !IsFemale(teacher.Gender))
        {
            return false;
        }

        if (string.Equals(query.Function, TeacherQuery.FunctionTeaching, StringComparison.Ordinal)
            && !teacher.IsTeachingRole)
        {
            return false;
        }

        if (string.Equals(query.Function, TeacherQuery.FunctionNonTeaching, StringComparison.Ordinal)
            && teacher.IsTeachingRole)
        {
            return false;
        }

        return !query.SurplusOnly || teacher.IsSurplus;
    }

    public static IReadOnlyList<TeacherListItem> Apply(
        IEnumerable<TeacherListItem> items, TeacherQuery query)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(query);
        return items.Where(t => Matches(t, query)).ToList();
    }

    public static TeacherStats ComputeStats(IEnumerable<TeacherListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int total = 0;
        int agent = 0;
        int male = 0;
        int female = 0;
        int surplus = 0;
        foreach (TeacherListItem t in items)
        {
            total++;
            if (string.Equals(t.Source, TeacherQuery.SourceMinistryFile, StringComparison.Ordinal))
            {
                agent++;
            }

            if (IsMale(t.Gender))
            {
                male++;
            }

            if (IsFemale(t.Gender))
            {
                female++;
            }

            if (t.IsSurplus)
            {
                surplus++;
            }
        }

        return new TeacherStats(total, agent, male, female, surplus);
    }

    public static IReadOnlyList<string> DistinctCadres(IEnumerable<TeacherListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(t => t.Cadre)
            .Where(c => !string.IsNullOrEmpty(c))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList()!;
    }

    public static IReadOnlyList<string> DistinctSubjects(IEnumerable<TeacherListItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(t => t.SubjectLabel)
            .Where(s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList()!;
    }
}

/// <summary>Client-side pager math (legacy `renderTeachersPagination`).</summary>
public static class TeacherListPaging
{
    public static int TotalPages(int count, int pageSize)
    {
        int size = Math.Max(1, pageSize);
        return Math.Max(1, (Math.Max(0, count) + size - 1) / size);
    }

    public static int ClampPage(int page, int totalPages) =>
        Math.Clamp(page, 1, Math.Max(1, totalPages));

    public static IReadOnlyList<T> Slice<T>(IReadOnlyList<T> source, int page, int pageSize)
    {
        ArgumentNullException.ThrowIfNull(source);
        int size = Math.Max(1, pageSize);
        int start = (ClampPage(page, TotalPages(source.Count, size)) - 1) * size;
        return source.Skip(start).Take(size).ToList();
    }
}
