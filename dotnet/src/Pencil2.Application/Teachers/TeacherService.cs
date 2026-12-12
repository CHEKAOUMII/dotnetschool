// M6 teacher CRUD use cases.
// Spec: main/ipc/staff.js channels teachers:getAll/getScoped/getAssignments,
// add/update/delete/deleteByYear/importBulk. Delete is admin-only in Electron;
// target policy: soft delete + audit for core records (P0.18).

using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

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
        _guard = guard ?? new AcademicWriteGuard(actor, () => null, _clock);
        _correctionStore = correctionStore;
    }

    public bool IsRemote => _repo.IsRemote;

    public IReadOnlyList<TeacherListItem> List(string schoolYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return _repo.List(schoolYear, ct)
            .Where(t => t.DeletedAt is null)
            .Select(t =>
            {
                var scope = MinistryFunctionClassifier.Classify(t.FunctionCode);
                var scopeType = string.Equals(t.ScopeType, MinistryFunctionClassifier.ScopeTypes.InstitutionWide, StringComparison.Ordinal)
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

    public Task<TeacherEditorContext> LoadEditorContextAsync(string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        string year = schoolYear.Trim();
        if (year.Length == 0)
        {
            return Task.FromResult(new TeacherEditorContext(null, []));
        }

        return Task.Run(() => new TeacherEditorContext(null, _repo.List(year, ct)), ct);
    }

    public Task<TeacherEditorContext> LoadEditorContextAsync(int teacherId, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            Teacher? found = _repo.Find(teacherId, ct);
            IReadOnlyList<Teacher> roster = found is not null && found.DeletedAt is null && !string.IsNullOrWhiteSpace(found.SchoolYear)
                ? _repo.List(found.SchoolYear, ct)
                : [];
            return new TeacherEditorContext(found, roster);
        }, ct);
    }

    public TeacherFailure? Add(TeacherUpsert upsert, CancellationToken ct = default) =>
        AddWithResult(upsert, ct).Failure;

    public TeacherSaveResult AddWithResult(TeacherUpsert upsert, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(upsert);
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, upsert.SchoolYear));
        var failure = Validate(upsert);
        if (failure is not null)
        {
            return TeacherSaveResult.Fail(failure, upsert);
        }

        TeacherUpsert fields = NormalizeFields(upsert);
        IReadOnlyList<Teacher> roster = ReadWriteRoster(fields, functionChanged: true, ct);
        if (HasDuplicatePpr(roster, fields.Ppr, excludedTeacherId: null))
        {
            return TeacherSaveResult.Fail(TeacherFailure.DuplicatePpr, fields);
        }

        TeacherFunctionMetadata function = DeriveFunctionMetadata(fields.FunctionCode, roster);
        DateTime now = _clock.GetUtcNow().UtcDateTime;
        var teacher = new Teacher
        {
            SchoolYear = fields.SchoolYear,
            FullName = fields.FullName,
            Ppr = fields.Ppr,
            Subject = fields.Subject,
            FunctionCode = fields.FunctionCode,
            FunctionTitle = function.FunctionTitle,
            ScopeType = function.ScopeType,
            Phone = fields.Phone,
            Email = fields.Email,
            Source = TeacherQuery.SourceManual,
            CreatedAt = now,
            UpdatedAt = now
        };
        TeacherFailure? saveFailure = SaveTeacher(() => teacher.Id = _repo.Add(teacher, ct));
        return saveFailure is null
            ? new TeacherSaveResult(teacher.Id, teacher.UpdatedAt, fields, null)
            : TeacherSaveResult.Fail(saveFailure, fields);
    }

    public TeacherFailure? Update(int id, TeacherUpsert upsert, DateTime? expectedUpdatedAt, CancellationToken ct = default) =>
        UpdateWithResult(id, upsert, expectedUpdatedAt, ct).Failure;

    public TeacherSaveResult UpdateWithResult(
        int id, TeacherUpsert upsert, DateTime? expectedUpdatedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(upsert);
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, upsert.SchoolYear));
        var failure = Validate(upsert);
        if (failure is not null)
        {
            return TeacherSaveResult.Fail(failure, upsert);
        }

        var existing = _repo.Find(id, ct);
        if (existing is null || existing.DeletedAt is not null)
        {
            return TeacherSaveResult.Fail(new TeacherFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود"), upsert);
        }

        TeacherUpsert fields = NormalizeFields(upsert);
        if (!string.Equals(existing.SchoolYear, fields.SchoolYear, StringComparison.Ordinal))
        {
            return TeacherSaveResult.Fail(
                new TeacherFailure(AffiliationErrors.SchoolYearMismatch, "السنة الدراسية لا تطابق سنة الأستاذ"),
                fields);
        }

        bool functionChanged = TeacherFunctionCatalog.HasCodeChanged(existing.FunctionCode, fields.FunctionCode);
        IReadOnlyList<Teacher> roster = ReadWriteRoster(fields, functionChanged, ct);
        if (HasDuplicatePpr(roster, fields.Ppr, excludedTeacherId: id))
        {
            return TeacherSaveResult.Fail(TeacherFailure.DuplicatePpr, fields);
        }

        if (functionChanged)
        {
            TeacherFunctionMetadata function = DeriveFunctionMetadata(fields.FunctionCode, roster);
            existing.FunctionTitle = function.FunctionTitle;
            existing.ScopeType = function.ScopeType;
        }

        existing.FullName = fields.FullName;
        existing.Ppr = fields.Ppr;
        existing.Subject = fields.Subject;
        existing.FunctionCode = fields.FunctionCode;
        existing.Phone = fields.Phone;
        existing.Email = fields.Email;
        existing.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        TeacherFailure? saveFailure = SaveTeacher(() => _repo.Update(existing, expectedUpdatedAt, ct));
        return saveFailure is null
            ? new TeacherSaveResult(existing.Id, existing.UpdatedAt, fields, null)
            : TeacherSaveResult.Fail(saveFailure, fields);
    }

    private static TeacherFailure? SaveTeacher(Action save)
    {
        try
        {
            save();
            return null;
        }
        catch (BusinessRuleException error) when (error.Code == TeacherFailure.DuplicatePpr.Code)
        {
            return TeacherFailure.DuplicatePpr;
        }
        catch (RosterArchiveException error)
        {
            return new TeacherFailure(RosterArchiveCodes.IdentityConflict,
                "رقم التأجير مرتبط بسجل أستاذ مؤرشف. افتح السجل المطابق للتحقق منه.", error.MatchId);
        }
    }

    private IReadOnlyList<Teacher> ReadWriteRoster(TeacherUpsert fields, bool functionChanged, CancellationToken ct) =>
        fields.Ppr is not null || (functionChanged && fields.FunctionCode is not null
            && TeacherFunctionCatalog.GetDefaultTitle(fields.FunctionCode) is null)
            ? _repo.List(fields.SchoolYear, ct)
            : [];

    private static TeacherFunctionMetadata DeriveFunctionMetadata(string? functionCode, IReadOnlyList<Teacher> roster) =>
        new(TeacherFunctionCatalog.ResolveTitle(functionCode, roster),
            MinistryFunctionClassifier.ToStoredScopeType(functionCode));

    private static bool HasDuplicatePpr(IEnumerable<Teacher> roster, string? ppr, int? excludedTeacherId) =>
        ppr is not null && roster.Any(t =>
            t.DeletedAt is null
            && t.Id != excludedTeacherId
            && string.Equals(NormalizePpr(t.Ppr), ppr, StringComparison.Ordinal));

    private async Task<TeacherFunctionMetadata?> ReadCorrectionMetadataAsync(
        TeacherCorrectionSnapshot snapshot, TeacherUpsert fields, CancellationToken ct)
    {
        bool functionChanged = TeacherFunctionCatalog.HasCodeChanged(snapshot.FunctionCode, fields.FunctionCode);
        IReadOnlyList<Teacher> roster = await Task.Run(() => ReadWriteRoster(fields, functionChanged, ct), ct)
            .ConfigureAwait(false);
        if (HasDuplicatePpr(roster, fields.Ppr, excludedTeacherId: snapshot.TeacherId))
        {
            TeacherFailure failure = TeacherFailure.DuplicatePpr;
            throw new BusinessRuleException(failure.Message, failure.Code);
        }

        return functionChanged ? DeriveFunctionMetadata(fields.FunctionCode, roster) : null;
    }

    public TeacherFailure? Update(int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        UpdateWithResult(id, upsert, null, ct).Failure;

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

    public Task<TeacherSaveResult> AddWithResultAsync(TeacherUpsert upsert, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => AddWithResult(upsert, token), ct);

    public Task<TeacherFailure?> UpdateAsync(
        int id, TeacherUpsert upsert, DateTime? expectedUpdatedAt, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Update(id, upsert, expectedUpdatedAt, token), ct);

    public Task<TeacherSaveResult> UpdateWithResultAsync(
        int id, TeacherUpsert upsert, DateTime? expectedUpdatedAt, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => UpdateWithResult(id, upsert, expectedUpdatedAt, token), ct);

    public Task<TeacherFailure?> UpdateAsync(
        int id, TeacherUpsert upsert, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Update(id, upsert, null, token), ct);

    public Task<TeacherFailure?> DeleteAsync(int id, CancellationToken ct = default) =>
        ExecuteWriteAsync(token => Delete(id, token), ct);

    public bool SupportsHistoricalCorrection => _correctionStore is not null && _unit is not null;

    public async Task<TeacherCorrectionRequest> CaptureCorrectionAsync(
        int id, TeacherUpsert fields, DateTime expectedUpdatedAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        TeacherFailure? failure = Validate(fields);
        if (failure is not null)
        {
            throw new BusinessRuleException(failure.Message, failure.Code);
        }

        TeacherUpsert normalized = NormalizeFields(fields);
        ActorContext actor = CorrectionEligibility.RequireHistoricalCorrectionActor(
            _actor.Current, AcademicWriteIntent.ForYear(Capability.TeachersWrite, normalized.SchoolYear), _clock);
        TeacherCorrectionSnapshot snapshot = await RequireCorrectionSnapshotAsync(id, normalized.SchoolYear, expectedUpdatedAt, actor, ct)
            .ConfigureAwait(false);
        TeacherFunctionMetadata? function = await ReadCorrectionMetadataAsync(snapshot, normalized, ct)
            .ConfigureAwait(false);
        return new TeacherCorrectionRequest(id, normalized, expectedUpdatedAt,
            TeacherCorrection.CycleScope(snapshot.Cycles), string.Empty) { FunctionMetadata = function };
    }

    public async Task CorrectHistoricalTeacherAsync(
        TeacherCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The teacher correction must run inside a confirmed operation.");
        if (request.Fields is null || request.Reason is null)
        {
            throw new InvalidOperationException("The teacher correction does not match the confirmed operation.");
        }

        TeacherFailure? failure = Validate(request.Fields);
        if (failure is not null)
        {
            throw new BusinessRuleException(failure.Message, failure.Code);
        }

        if (request.Fields != NormalizeFields(request.Fields)
            || !correction.Matches(TeacherCorrection.For(request, correction.Operation.CycleCode))
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The teacher correction does not match the confirmed operation.");
        }

        ActorContext actor = CorrectionEligibility.RequireHistoricalCorrectionActor(
            _actor.Current, AcademicWriteIntent.ForYear(Capability.TeachersWrite, request.Fields.SchoolYear), _clock);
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
            TeacherFunctionMetadata? function = await ReadCorrectionMetadataAsync(snapshot, request.Fields, token)
                .ConfigureAwait(false);
            if (request.FunctionMetadata != function)
            {
                throw new BusinessRuleException("تغيرت بيانات المهمة؛ أعد تأكيد التصحيح.", "CONCURRENT_CHANGE");
            }

            await store.UpdateAsync(request, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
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

        // The teacher record is shared. Membership above limits access to this cycle,
        // and the complete affiliation snapshot is checked again before saving.
        return snapshot;
    }

    private static TeacherUpsert NormalizeFields(TeacherUpsert fields) =>
        new(fields.FullName.Trim(), fields.SchoolYear.Trim(), NormalizePpr(fields.Ppr), BlankToNull(fields.Subject),
            BlankToNull(fields.FunctionCode), BlankToNull(fields.Phone), BlankToNull(fields.Email));

    private static string? NormalizePpr(string? ppr) => PprNormalizer.NormalizeOptional(ppr);

    private async Task<T> ExecuteWriteAsync<T>(
        Func<CancellationToken, T> write, CancellationToken ct)
    {
        T result = default!;
        await Task.Run(
            async () =>
            {
                if (_unit is null)
                {
                    result = write(ct);
                    return;
                }

                await _unit.ExecuteAsync(
                    token =>
                    {
                        result = write(token);
                        return Task.CompletedTask;
                    },
                    ct).ConfigureAwait(false);
            },
            ct).ConfigureAwait(false);
        return result;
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
