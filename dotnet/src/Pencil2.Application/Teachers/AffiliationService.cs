// M6 affiliations: ministry-function classifier + affiliation rules.
// Spec: js/shared/education/ministry-function-codes.js (E001/E002 contract),
// main/repos/teacher-affiliations.js §3.3 (ministry vs manual ownership).

using Pencil2.Application.Auth;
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
    TeacherCycleAffiliation? Find(int teacherId, string schoolYear, string cycleCode,
        CancellationToken ct = default);
    IReadOnlyList<TeacherCycleAffiliation> ListForTeacher(int teacherId, string schoolYear,
        CancellationToken ct = default);
    Teacher? FindTeacher(int teacherId, CancellationToken ct = default);
    bool IsKnownCycle(string cycleCode);
    bool IsInstitutionCycle(string cycleCode);
    void Upsert(TeacherCycleAffiliation affiliation, CancellationToken ct = default);
    void DeleteManual(int teacherId, string schoolYear, string cycleCode,
        CancellationToken ct = default);
    void Audit(string kind, int teacherId, string schoolYear, string source,
        IReadOnlyList<string> cycles, CancellationToken ct = default);
}

public sealed class AffiliationService
{
    private readonly IAffiliationRepository _repo;
    private readonly IActorProvider _actor;

    public AffiliationService(IAffiliationRepository repo, IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
    }

    /// <summary>
    /// Director-owned manual row. Imports never touch manual rows; manual wins on
    /// the same key (blocks the ministry upsert).
    /// </summary>
    public AffiliationFailure? AddManual(int teacherId, string schoolYear, string cycleCode,
        string? note, CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);
        var failure = RequireTeacherInYear(teacherId, schoolYear, ct)
            ?? RequireInstitutionCycle(cycleCode);
        if (failure is not null)
        {
            return failure;
        }

        if (note is not null && note.Length > AffiliationErrors.ManualNoteMaxLength)
        {
            return new AffiliationFailure("INVALID_TRANSITION", "سبب الانتماء اليدوي يتجاوز الحد الأقصى");
        }

        var existing = _repo.Find(teacherId, schoolYear, cycleCode, ct);
        _repo.Upsert(new TeacherCycleAffiliation
        {
            Id = existing?.Id ?? 0,
            TeacherId = teacherId,
            SchoolYear = schoolYear,
            CycleCode = cycleCode,
            Source = AffiliationSource.Manual,
            IsActive = true,
            Note = note
        }, ct);
        _repo.Audit("manual_upsert", teacherId, schoolYear, "manual", [cycleCode], ct);
        return null;
    }

    public AffiliationFailure? RemoveManual(int teacherId, string schoolYear, string cycleCode,
        CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);
        var failure = RequireTeacherInYear(teacherId, schoolYear, ct)
            ?? RequireInstitutionCycle(cycleCode);
        if (failure is not null)
        {
            return failure;
        }

        var existing = _repo.Find(teacherId, schoolYear, cycleCode, ct);
        if (existing is null)
        {
            return new AffiliationFailure(AffiliationErrors.AffiliationNotFound, "الانتماء غير موجود");
        }

        if (existing.Source != AffiliationSource.Manual)
        {
            return new AffiliationFailure(AffiliationErrors.AffiliationNotManual,
                "لا يمكن حذف انتماء وزاري يدويا");
        }

        _repo.DeleteManual(teacherId, schoolYear, cycleCode, ct);
        _repo.Audit("manual_delete", teacherId, schoolYear, "manual", [cycleCode], ct);
        return null;
    }

    /// <summary>
    /// Ministry-XML import: ministry rows are replaced on re-import; vanished
    /// cycles are disabled (is_active = 0), never deleted; a manual row on the
    /// same key blocks the ministry upsert.
    /// </summary>
    public AffiliationFailure? ApplyMinistryImport(MinistryAffiliationImport import,
        CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.TeachersWrite);
        var failure = RequireTeacherInYear(import.TeacherId, import.SchoolYear, ct);
        if (failure is not null)
        {
            return failure;
        }

        foreach (string cycle in import.CycleCodes)
        {
            var cycleFailure = RequireInstitutionCycle(cycle);
            if (cycleFailure is not null)
            {
                return cycleFailure;
            }
        }

        var current = _repo.ListForTeacher(import.TeacherId, import.SchoolYear, ct);
        var wanted = new HashSet<string>(import.CycleCodes, StringComparer.Ordinal);

        foreach (string cycle in import.CycleCodes)
        {
            var existing = current.FirstOrDefault(a => a.CycleCode == cycle);
            if (existing?.Source == AffiliationSource.Manual)
            {
                continue; // manual wins
            }

            _repo.Upsert(new TeacherCycleAffiliation
            {
                Id = existing?.Id ?? 0,
                TeacherId = import.TeacherId,
                SchoolYear = import.SchoolYear,
                CycleCode = cycle,
                Source = AffiliationSource.Ministry,
                IsActive = true,
                Reason = import.Reason
            }, ct);
        }

        foreach (var row in current.Where(a =>
                     a.Source == AffiliationSource.Ministry && a.IsActive && !wanted.Contains(a.CycleCode)))
        {
            row.IsActive = false;
            _repo.Upsert(row, ct);
        }

        _repo.Audit("ministry_import", import.TeacherId, import.SchoolYear, "ministry",
            import.CycleCodes, ct);
        return null;
    }

    private AffiliationFailure? RequireTeacherInYear(int teacherId, string schoolYear,
        CancellationToken ct)
    {
        if (teacherId <= 0)
        {
            return new AffiliationFailure(AffiliationErrors.TeacherNotFound, "الأستاذ غير موجود");
        }

        var teacher = _repo.FindTeacher(teacherId, ct);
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

    private AffiliationFailure? RequireInstitutionCycle(string cycleCode)
    {
        string code = (cycleCode ?? string.Empty).Trim();
        if (!_repo.IsKnownCycle(code))
        {
            return new AffiliationFailure(AffiliationErrors.UnknownCycle, "السلك التعليمي غير معروف");
        }

        if (!_repo.IsInstitutionCycle(code))
        {
            return new AffiliationFailure(AffiliationErrors.CycleNotInInstitution, "السلك غير مضاف إلى المؤسسة");
        }

        return null;
    }
}
