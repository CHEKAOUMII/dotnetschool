using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Timetable;

/// <summary>
/// Timetable save participant that executes opt-in reviewed grade teacher reassignment
/// inside the same ambient unit of work and transaction as the timetable save (Ticket 08).
/// Enforces grade write capabilities and term locks, re-checks previewed row identities,
/// and rolls back timetable and grades together if any grade update or audit fails.
/// </summary>
public sealed class GradeReassignmentSaveParticipant : ITimetableSaveParticipant
{
    private readonly IGradeStore _gradeStore;
    private readonly IAcademicWriteGuard _writeGuard;
    private readonly IReadOnlyList<ReassignGradeTeacherRequest> _requests;

    public int TotalReassignedRecords { get; private set; }
    public IReadOnlyList<ReassignGradeTeacherResult> Results { get; private set; } = [];

    public GradeReassignmentSaveParticipant(
        IGradeStore gradeStore,
        IAcademicWriteGuard writeGuard,
        IReadOnlyList<ReassignGradeTeacherRequest> requests)
    {
        _gradeStore = gradeStore ?? throw new ArgumentNullException(nameof(gradeStore));
        _writeGuard = writeGuard ?? throw new ArgumentNullException(nameof(writeGuard));
        _requests = requests ?? throw new ArgumentNullException(nameof(requests));
    }

    public GradeReassignmentSaveParticipant(
        IGradeStore gradeStore,
        IAcademicWriteGuard writeGuard,
        string schoolYear,
        string cycleCode,
        IReadOnlyList<TimetableGradeSyncIntent> intents)
        : this(gradeStore, writeGuard, BuildRequests(schoolYear, cycleCode, intents))
    {
    }

    public async Task ExecuteAsync(TimetableSaveParticipantContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (_requests.Count == 0)
        {
            return;
        }

        // 1. Grade permissions check: requires Capability.GradesWrite
        if (!AccessPolicy.IsAllowed(context.Actor, Capability.GradesWrite))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "ليست لديك صلاحية مزامنة النقط المرتبطة بجدول الحصص.");
        }

        // 2. Term locks check via AcademicWriteGuard for each affected section/subject/semester
        foreach (ReassignGradeTeacherRequest request in _requests)
        {
            foreach (string semester in request.Semesters)
            {
                var writeIntent = AcademicWriteIntent.ForGrade(
                    context.SchoolYear,
                    section: request.ClassName,
                    subjectCode: request.Subject,
                    termCode: semester);

                AcademicWriteDecision decision = _writeGuard.Evaluate(writeIntent);
                if (decision.IsRefused)
                {
                    string reason = !string.IsNullOrWhiteSpace(decision.Reason) && ContainsArabic(decision.Reason)
                        ? decision.Reason
                        : "الفترة الدراسية مغلقة أمام تعديل النقط.";
                    throw new BusinessRuleException(
                        reason,
                        decision.Code ?? AcademicWriteGuardErrorCodes.TermClosed);
                }
            }
        }

        // 3. Execute teacher metadata updates within the active transaction
        int totalUpdated = 0;
        var results = new List<ReassignGradeTeacherResult>(_requests.Count);

        foreach (ReassignGradeTeacherRequest request in _requests)
        {
            ReassignGradeTeacherRequest boundRequest = request with
            {
                SchoolYear = context.SchoolYear,
                CycleCode = context.CycleCode,
            };

            ReassignGradeTeacherResult result = await _gradeStore.ReassignTeacherAsync(boundRequest, ct).ConfigureAwait(false);
            totalUpdated += result.UpdatedCount;
            results.Add(result);
        }

        TotalReassignedRecords = totalUpdated;
        Results = results;
    }

    private static List<ReassignGradeTeacherRequest> BuildRequests(
        string schoolYear,
        string cycleCode,
        IReadOnlyList<TimetableGradeSyncIntent> intents)
    {
        ArgumentNullException.ThrowIfNull(intents);

        var list = new List<ReassignGradeTeacherRequest>();
        foreach (TimetableGradeSyncIntent intent in intents)
        {
            if (intent.IsSubgroupExcluded || intent.Semesters.Count == 0
                || intent.Semesters.Any(s => s is not (1 or 2))
                || intent.NewTeacherId is not > 0
                || (intent.OldTeacherId is not > 0 && string.IsNullOrWhiteSpace(intent.OldTeacherName))
                || string.IsNullOrWhiteSpace(intent.ClassName)
                || (string.IsNullOrWhiteSpace(intent.SubjectCode) && string.IsNullOrWhiteSpace(intent.SubjectName))
                || intent.RecordsCount <= 0 || intent.PreviewedGradeIds is null
                || intent.PreviewedGradeIds.Count != intent.RecordsCount
                || intent.PreviewedGradeIds.Any(id => id <= 0)
                || intent.PreviewedGradeIds.Distinct().Count() != intent.RecordsCount)
            {
                throw new GradeReassignmentRollbackException("مزامنة النقط تتطلب مراجعة صالحة ومعتمدة للإسنادات قبل الحفظ.");
            }

            list.Add(new ReassignGradeTeacherRequest(
                SchoolYear: schoolYear,
                CycleCode: cycleCode,
                ClassName: intent.ClassName,
                Subject: !string.IsNullOrWhiteSpace(intent.SubjectCode) ? intent.SubjectCode : (intent.SubjectName ?? string.Empty),
                Semesters: intent.Semesters.Select(s => s.ToString(CultureInfo.InvariantCulture)).ToList(),
                ExpectedOldTeacherId: intent.OldTeacherId,
                ExpectedOldTeacherName: intent.OldTeacherName,
                NewTeacherId: intent.NewTeacherId,
                NewTeacherName: intent.NewTeacherName,
                ExpectedGradeIds: intent.PreviewedGradeIds,
                AttributableStudentCodes: intent.AttributableStudentCodes));
        }

        return list;
    }

    private static bool ContainsArabic(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0600' and <= '\u06FF')
            {
                return true;
            }
        }

        return false;
    }
}
