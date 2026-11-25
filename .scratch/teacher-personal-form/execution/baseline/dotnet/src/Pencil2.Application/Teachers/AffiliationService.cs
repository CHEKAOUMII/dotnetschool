// M6 affiliations: ministry-function classifier + affiliation rules.
// Spec: js/shared/education/ministry-function-codes.js (E001/E002 contract),
// main/repos/teacher-affiliations.js §3.3 (ministry vs manual ownership).

using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

/// <summary>
/// Ministry-XML CD_FONC classifier. Single source of truth for the
/// teaching-vs-institution-wide whitelist; the importer must call this.
/// </summary>
public static class MinistryFunctionClassifier
{
    public static readonly IReadOnlyList<string> TeachingFunctionCodes = ["E001", "E002"];

    public static MinistryFunctionClassification Classify(string? code)
    {
        string normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (normalized.Length == 0)
        {
            // Never guessed as institution-wide; surfaced in the «تحتاج مراجعة» report.
            return new MinistryFunctionClassification(TeacherScopeType.TeachingAssignment, NeedsReview: true);
        }

        return TeachingFunctionCodes.Contains(normalized)
            ? new MinistryFunctionClassification(TeacherScopeType.TeachingAssignment, NeedsReview: false)
            : new MinistryFunctionClassification(TeacherScopeType.InstitutionWide, NeedsReview: false);
    }
}

public sealed record AffiliationFailure(string Code, string Message);

public sealed record MinistryAffiliationImport(
    int TeacherId,
    string SchoolYear,
    IReadOnlyList<string> CycleCodes,
    string Reason);

public interface IAffiliationRepository
{
    Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear, string cycleCode,
        CancellationToken ct = default);
    Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default);
    Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default);
    Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default);
    Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default);
    Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default);
    Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode,
        CancellationToken ct = default);
    Task AuditAsync(string kind, int teacherId, string schoolYear, string source,
        IReadOnlyList<string> cycles, CancellationToken ct = default);
}

public sealed class AffiliationService
{
    private readonly IAffiliationRepository _repo;
    private readonly IActorProvider _actor;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAcademicWriteGuard _guard;
    private readonly IAffiliationCorrectionStore? _correctionStore;
    private readonly TimeProvider _clock;

    public AffiliationService(
        IAffiliationRepository repo,
        IActorProvider actor,
        IUnitOfWork unitOfWork,
        IAcademicWriteGuard? guard = null,
        IAffiliationCorrectionStore? correctionStore = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(unitOfWork);
        _repo = repo;
        _actor = actor;
        _unitOfWork = unitOfWork;
        _correctionStore = correctionStore;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => null, _clock);
    }

    public bool SupportsHistoricalCorrection => _correctionStore is not null && _unitOfWork is not null;

    public async Task<AffiliationCorrectionSnapshot?> CaptureCorrectionAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Affiliation correction persistence is not registered.");
        }

        string year = SchoolYearCalendar.ValidateSchoolYear(schoolYear);
        ActorContext actor = RequireCorrectionActor(year);
        CycleAccess.RequireActorCycle(actor, cycleCode);

        return await _correctionStore.ReadSnapshotAsync(teacherId, year, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<AffiliationFailure?> CorrectHistoricalAffiliationAsync(
        AffiliationCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The affiliation correction must run inside a confirmed operation.");

        if (!correction.Matches(AffiliationCorrection.For(request, correction.Operation.CycleCode))
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The affiliation correction does not match the confirmed operation.");
        }

        AffiliationCorrection.Validate(request);
        ActorContext actor = RequireCorrectionActor(request.SchoolYear);
        CycleAccess.RequireActorCycle(actor, request.CycleCode);

        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Affiliation correction persistence is not registered.");
        }

        _guard.Require(new AcademicWriteIntent(Capability.TeachersWrite, request.SchoolYear,
            Operation: AffiliationCorrection.Operation, TeacherId: request.TeacherId,
            CycleCode: request.CycleCode,
            TargetDigest: AffiliationCorrection.For(request, correction.Operation.CycleCode).Target.InputDigest));

        await _correctionStore.CorrectAsync(request, ct).ConfigureAwait(false);
        return null;
    }

    private ActorContext RequireCorrectionActor(string year)
    {
        string validatedYear = SchoolYearCalendar.ValidateSchoolYear(year);
        if (string.CompareOrdinal(validatedYear, SchoolYearCalendar.FromTimeProvider(_clock)) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        AccessPolicy.RequireCycle(actor);
        return actor;
    }

    /// <summary>
    /// Director-owned manual row. Imports never touch manual rows; manual wins on
    /// the same key (blocks the ministry upsert). The row write and its audit row
    /// share one unit of work.
    /// </summary>
    public async Task<AffiliationFailure?> AddManualAsync(int teacherId, string schoolYear,
        string cycleCode, string? note, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);
        if (note is not null && note.Length > AffiliationErrors.ManualNoteMaxLength)
        {
            return new AffiliationFailure("INVALID_TRANSITION", "سبب الانتماء اليدوي يتجاوز الحد الأقصى");
        }

        string year = (schoolYear ?? string.Empty).Trim();
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, year));
        string cycle = (cycleCode ?? string.Empty).Trim();
        CycleAccess.RequireActorCycle(_actor.Current, cycle);
        return await _unitOfWork.ExecuteAsync(async token =>
        {
            var failure = await RequireTeacherInYearAsync(teacherId, year, token)
                .ConfigureAwait(false)
                ?? await RequireInstitutionCycleAsync(cycle, token).ConfigureAwait(false);
            if (failure is not null)
            {
                return failure;
            }

            var existing = await _repo.FindAsync(teacherId, year, cycle, token).ConfigureAwait(false);
            await _repo.UpsertAsync(new TeacherCycleAffiliation
            {
                Id = existing?.Id ?? 0,
                TeacherId = teacherId,
                SchoolYear = year,
                CycleCode = cycle,
                Source = AffiliationSource.Manual,
                IsActive = true,
                Note = note
            }, token).ConfigureAwait(false);
            await _repo.AuditAsync("manual_upsert", teacherId, year, "manual", [cycle], token)
                .ConfigureAwait(false);
            return null;
        }, ct).ConfigureAwait(false);
    }

    public async Task<AffiliationFailure?> RemoveManualAsync(int teacherId, string schoolYear,
        string cycleCode, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);
        string year = (schoolYear ?? string.Empty).Trim();
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, year));
        string cycle = (cycleCode ?? string.Empty).Trim();
        CycleAccess.RequireActorCycle(_actor.Current, cycle);
        return await _unitOfWork.ExecuteAsync(async token =>
        {
            var failure = await RequireTeacherInYearAsync(teacherId, year, token)
                .ConfigureAwait(false)
                ?? await RequireInstitutionCycleAsync(cycle, token).ConfigureAwait(false);
            if (failure is not null)
            {
                return failure;
            }

            var existing = await _repo.FindAsync(teacherId, year, cycle, token).ConfigureAwait(false);
            if (existing is null)
            {
                return new AffiliationFailure(AffiliationErrors.AffiliationNotFound, "الانتماء غير موجود");
            }

            if (existing.Source != AffiliationSource.Manual)
            {
                return new AffiliationFailure(AffiliationErrors.AffiliationNotManual,
                    "لا يمكن حذف انتماء وزاري يدويا");
            }

            await _repo.DeleteManualAsync(teacherId, year, cycle, token).ConfigureAwait(false);
            await _repo.AuditAsync("manual_delete", teacherId, year, "manual", [cycle], token)
                .ConfigureAwait(false);
            return null;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ministry-XML import: ministry rows are replaced on re-import; vanished
    /// cycles are disabled (is_active = 0), never deleted; a manual row on the
    /// same key blocks the ministry upsert.
    /// </summary>
    public async Task<AffiliationFailure?> ApplyMinistryImportAsync(MinistryAffiliationImport import,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(import);
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);
        string year = (import.SchoolYear ?? string.Empty).Trim();
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, year));
        return await _unitOfWork.ExecuteAsync(async token =>
        {
            var failure = await RequireTeacherInYearAsync(import.TeacherId, year, token)
                .ConfigureAwait(false);
            if (failure is not null)
            {
                return failure;
            }

            foreach (string requested in import.CycleCodes)
            {
                string cycle = (requested ?? string.Empty).Trim();
                CycleAccess.RequireActorCycle(_actor.Current, cycle);
                var cycleFailure = await RequireInstitutionCycleAsync(cycle, token).ConfigureAwait(false);
                if (cycleFailure is not null)
                {
                    return cycleFailure;
                }
            }

            var current = await _repo.ListForTeacherAsync(import.TeacherId, year, token)
                .ConfigureAwait(false);
            var wanted = new HashSet<string>(
                import.CycleCodes.Select(c => (c ?? string.Empty).Trim()), StringComparer.Ordinal);
            foreach (var row in current.Where(a =>
                         a.Source == AffiliationSource.Ministry && a.IsActive && !wanted.Contains(a.CycleCode)))
            {
                CycleAccess.RequireActorCycle(_actor.Current, row.CycleCode);
            }

            foreach (string cycle in wanted)
            {
                var existing = current.FirstOrDefault(a => a.CycleCode == cycle);
                if (existing?.Source == AffiliationSource.Manual)
                {
                    continue; // manual wins
                }

                await _repo.UpsertAsync(new TeacherCycleAffiliation
                {
                    Id = existing?.Id ?? 0,
                    TeacherId = import.TeacherId,
                    SchoolYear = year,
                    CycleCode = cycle,
                    Source = AffiliationSource.Ministry,
                    IsActive = true,
                    Reason = import.Reason
                }, token).ConfigureAwait(false);
            }

            foreach (var row in current.Where(a =>
                         a.Source == AffiliationSource.Ministry && a.IsActive && !wanted.Contains(a.CycleCode)))
            {
                row.IsActive = false;
                await _repo.UpsertAsync(row, token).ConfigureAwait(false);
            }

            await _repo.AuditAsync("ministry_import", import.TeacherId, year, "ministry",
                import.CycleCodes, token).ConfigureAwait(false);
            return null;
        }, ct).ConfigureAwait(false);
    }

    private async Task<AffiliationFailure?> RequireTeacherInYearAsync(int teacherId, string schoolYear,
        CancellationToken ct)
    {
        if (teacherId <= 0)
        {
            return new AffiliationFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        var teacher = await _repo.FindTeacherAsync(teacherId, ct).ConfigureAwait(false);
        if (teacher is null)
        {
            return new AffiliationFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        if (!string.Equals(teacher.SchoolYear?.Trim(), schoolYear?.Trim(), StringComparison.Ordinal))
        {
            return new AffiliationFailure(AffiliationErrors.SchoolYearMismatch,
                "السنة الدراسية للانتماء لا تطابق سنة الأستاذ");
        }

        return null;
    }

    private async Task<AffiliationFailure?> RequireInstitutionCycleAsync(string cycleCode,
        CancellationToken ct)
    {
        string code = (cycleCode ?? string.Empty).Trim();
        if (!await _repo.IsKnownCycleAsync(code, ct).ConfigureAwait(false))
        {
            return new AffiliationFailure(AffiliationErrors.UnknownCycle, "السلك التعليمي غير معروف");
        }

        if (!await _repo.IsInstitutionCycleAsync(code, ct).ConfigureAwait(false))
        {
            return new AffiliationFailure(AffiliationErrors.CycleNotInInstitution, "السلك غير مضاف إلى المؤسسة");
        }

        return null;
    }
}
