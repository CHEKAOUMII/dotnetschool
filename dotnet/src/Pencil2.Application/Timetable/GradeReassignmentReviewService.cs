using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Evaluated review item for an assignment row in timetable redistribution (Ticket 08).
/// Captures eligibility, matched records, exclusions, and explanatory reasons.
/// </summary>
public sealed record GradeSyncReviewItem(
    string ClassName,
    string SubjectCode,
    string? SubjectName,
    string OldTeacherKey,
    int? OldTeacherId,
    string? OldTeacherName,
    string NewTeacherKey,
    int? NewTeacherId,
    string? NewTeacherName,
    IReadOnlyList<int> SelectedSemesters,
    int MatchedRecordsCount,
    IReadOnlyList<int> PreviewedGradeIds,
    bool CanSync,
    bool IsSubgroupAmbiguous,
    bool IsPermissionDenied,
    string? Reason,
    IReadOnlyList<string>? AttributableStudentCodes = null)
{
    /// <summary>
    /// Creates a pending workspace <see cref="TimetableGradeSyncIntent"/> from this review item.
    /// </summary>
    public TimetableGradeSyncIntent ToGradeSyncIntent() =>
        TimetableGradeSyncIntent.Create(
            className: ClassName,
            subjectCode: SubjectCode,
            oldTeacherKey: OldTeacherKey,
            newTeacherKey: NewTeacherKey,
            semesters: SelectedSemesters,
            recordsCount: MatchedRecordsCount,
            subjectName: SubjectName,
            oldTeacherName: OldTeacherName,
            newTeacherName: NewTeacherName,
            details: Reason,
            oldTeacherId: OldTeacherId,
            newTeacherId: NewTeacherId,
            previewedGradeIds: PreviewedGradeIds,
            attributableStudentCodes: AttributableStudentCodes,
            isSubgroupExcluded: IsSubgroupAmbiguous || !CanSync,
            exclusionReason: Reason);
}

/// <summary>
/// Service providing review and scope controls for opt-in grade teacher synchronization (Ticket 08).
/// Enforces permissions, term locks, explicit semesters, and ambiguous subgroup exclusion.
/// </summary>
public sealed class GradeReassignmentReviewService
{
    private readonly IGradeStore _gradeStore;
    private readonly IAcademicWriteGuard _writeGuard;

    public GradeReassignmentReviewService(IGradeStore gradeStore, IAcademicWriteGuard writeGuard)
    {
        _gradeStore = gradeStore ?? throw new ArgumentNullException(nameof(gradeStore));
        _writeGuard = writeGuard ?? throw new ArgumentNullException(nameof(writeGuard));
    }

    /// <summary>
    /// Evaluates a candidate assignment redistribution row for grade synchronization.
    /// Strictly excludes ambiguous subgroups without broadening to whole-class.
    /// </summary>
    public async Task<GradeSyncReviewItem> EvaluateCandidateAsync(
        string schoolYear,
        string cycleCode,
        string className,
        string subjectCode,
        string? subjectName,
        string oldTeacherKey,
        int? oldTeacherId,
        string? oldTeacherName,
        string newTeacherKey,
        int? newTeacherId,
        string? newTeacherName,
        IReadOnlyList<StudentGroupReference>? studentGroups,
        IReadOnlyList<int> selectedSemesters,
        ActorContext actor,
        IReadOnlyList<string>? attributableStudentCodes = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        ArgumentNullException.ThrowIfNull(actor);

        var semesters = selectedSemesters ?? [];

        // 1. Explicit semester selection is required
        if (semesters.Count == 0 || semesters.Any(s => s is not (1 or 2))
            || newTeacherId is not > 0
            || (oldTeacherId is not > 0 && string.IsNullOrWhiteSpace(oldTeacherName))
            || (studentGroups is not null && studentGroups.Select(g => g.ClassName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
        {
            return new GradeSyncReviewItem(
                ClassName: className,
                SubjectCode: subjectCode ?? string.Empty,
                SubjectName: subjectName,
                OldTeacherKey: oldTeacherKey ?? string.Empty,
                OldTeacherId: oldTeacherId,
                OldTeacherName: oldTeacherName,
                NewTeacherKey: newTeacherKey ?? string.Empty,
                NewTeacherId: newTeacherId,
                NewTeacherName: newTeacherName,
                SelectedSemesters: semesters,
                MatchedRecordsCount: 0,
                PreviewedGradeIds: [],
                CanSync: false,
                IsSubgroupAmbiguous: false,
                IsPermissionDenied: false,
                Reason: "A resolved target, identifiable source, valid semesters and an unambiguous class are required for grade synchronization.");
        }

        // 2. Grade write permissions check (Capability.GradesWrite)
        if (!AccessPolicy.IsAllowed(actor, Capability.GradesWrite))
        {
            return new GradeSyncReviewItem(
                ClassName: className,
                SubjectCode: subjectCode ?? string.Empty,
                SubjectName: subjectName,
                OldTeacherKey: oldTeacherKey ?? string.Empty,
                OldTeacherId: oldTeacherId,
                OldTeacherName: oldTeacherName,
                NewTeacherKey: newTeacherKey ?? string.Empty,
                NewTeacherId: newTeacherId,
                NewTeacherName: newTeacherName,
                SelectedSemesters: semesters,
                MatchedRecordsCount: 0,
                PreviewedGradeIds: [],
                CanSync: false,
                IsSubgroupAmbiguous: false,
                IsPermissionDenied: true,
                Reason: "Actor lacks GradesWrite capability. Timetable-only redistribution remains available.");
        }

        // 3. Term lock checks via AcademicWriteGuard for each selected semester
        foreach (int semester in semesters)
        {
            var writeIntent = AcademicWriteIntent.ForGrade(
                schoolYear,
                section: className,
                subjectCode: subjectCode,
                termCode: semester.ToString(CultureInfo.InvariantCulture));

            AcademicWriteDecision decision = _writeGuard.Evaluate(writeIntent);
            if (decision.IsRefused)
            {
                return new GradeSyncReviewItem(
                    ClassName: className,
                    SubjectCode: subjectCode ?? string.Empty,
                    SubjectName: subjectName,
                    OldTeacherKey: oldTeacherKey ?? string.Empty,
                    OldTeacherId: oldTeacherId,
                    OldTeacherName: oldTeacherName,
                    NewTeacherKey: newTeacherKey ?? string.Empty,
                    NewTeacherId: newTeacherId,
                    NewTeacherName: newTeacherName,
                    SelectedSemesters: semesters,
                    MatchedRecordsCount: 0,
                    PreviewedGradeIds: [],
                    CanSync: false,
                    IsSubgroupAmbiguous: false,
                    IsPermissionDenied: true,
                    Reason: decision.Reason ?? "Academic term is closed for grade modifications.");
            }
        }

        // 4. Ambiguous subgroup exclusion
        bool hasSubgroup = studentGroups is not null && studentGroups.Any(g => !g.IsWholeClass);
        bool hasAttribution = attributableStudentCodes is not null && attributableStudentCodes.Count > 0;

        if (hasSubgroup && !hasAttribution)
        {
            return new GradeSyncReviewItem(
                ClassName: className,
                SubjectCode: subjectCode ?? string.Empty,
                SubjectName: subjectName,
                OldTeacherKey: oldTeacherKey ?? string.Empty,
                OldTeacherId: oldTeacherId,
                OldTeacherName: oldTeacherName,
                NewTeacherKey: newTeacherKey ?? string.Empty,
                NewTeacherId: newTeacherId,
                NewTeacherName: newTeacherName,
                SelectedSemesters: semesters,
                MatchedRecordsCount: 0,
                PreviewedGradeIds: [],
                CanSync: false,
                IsSubgroupAmbiguous: true,
                IsPermissionDenied: false,
                Reason: "Grade rows do not have an automatic subgroup-membership model. Synchronizing grades for a subgroup without proven student attribution is disabled to prevent whole-class corruption. Timetable redistribution remains available.");
        }

        // 5. Verify target teacher is active in the data school year and actively affiliated with the education cycle
        bool isTargetEligible = await _gradeStore.IsTeacherEligibleForCycleAsync(
            newTeacherId.Value,
            schoolYear.Trim(),
            cycleCode.Trim(),
            ct).ConfigureAwait(false);
        if (!isTargetEligible)
        {
            return new GradeSyncReviewItem(
                ClassName: className,
                SubjectCode: subjectCode ?? string.Empty,
                SubjectName: subjectName,
                OldTeacherKey: oldTeacherKey ?? string.Empty,
                OldTeacherId: oldTeacherId,
                OldTeacherName: oldTeacherName,
                NewTeacherKey: newTeacherKey ?? string.Empty,
                NewTeacherId: newTeacherId,
                NewTeacherName: newTeacherName,
                SelectedSemesters: semesters,
                MatchedRecordsCount: 0,
                PreviewedGradeIds: [],
                CanSync: false,
                IsSubgroupAmbiguous: false,
                IsPermissionDenied: false,
                Reason: "الأستاذ المستهدف غير نشط أو غير منتسب لهذا السلك في هذه السنة الدراسية.");
        }

        // 6. Query matching grade records for preview
        string subject = !string.IsNullOrWhiteSpace(subjectCode) ? subjectCode : (subjectName ?? string.Empty);
        var previewRequest = new ReassignGradeTeacherRequest(
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            ClassName: className,
            Subject: subject,
            Semesters: semesters.Select(s => s.ToString(CultureInfo.InvariantCulture)).ToList(),
            ExpectedOldTeacherId: oldTeacherId,
            ExpectedOldTeacherName: oldTeacherName,
            NewTeacherId: newTeacherId,
            NewTeacherName: newTeacherName,
            AttributableStudentCodes: attributableStudentCodes);

        var previewRows = await _gradeStore.PreviewReassignmentAsync(previewRequest, ct).ConfigureAwait(false);
        var previewedIds = previewRows.Select(r => r.Id).ToList();

        if (previewRows.Count == 0)
        {
            return new GradeSyncReviewItem(
                ClassName: className,
                SubjectCode: subjectCode ?? string.Empty,
                SubjectName: subjectName,
                OldTeacherKey: oldTeacherKey ?? string.Empty,
                OldTeacherId: oldTeacherId,
                OldTeacherName: oldTeacherName,
                NewTeacherKey: newTeacherKey ?? string.Empty,
                NewTeacherId: newTeacherId,
                NewTeacherName: newTeacherName,
                SelectedSemesters: semesters,
                MatchedRecordsCount: 0,
                PreviewedGradeIds: [],
                CanSync: false,
                IsSubgroupAmbiguous: false,
                IsPermissionDenied: false,
                Reason: "No matching grade records found for the specified criteria.");
        }

        return new GradeSyncReviewItem(
            ClassName: className,
            SubjectCode: subjectCode ?? string.Empty,
            SubjectName: subjectName,
            OldTeacherKey: oldTeacherKey ?? string.Empty,
            OldTeacherId: oldTeacherId,
            OldTeacherName: oldTeacherName,
            NewTeacherKey: newTeacherKey ?? string.Empty,
            NewTeacherId: newTeacherId,
            NewTeacherName: newTeacherName,
            SelectedSemesters: semesters,
            MatchedRecordsCount: previewRows.Count,
            PreviewedGradeIds: previewedIds,
            CanSync: true,
            IsSubgroupAmbiguous: false,
            IsPermissionDenied: false,
            Reason: null,
            AttributableStudentCodes: attributableStudentCodes);
    }
}
