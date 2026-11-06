using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Grades;

public sealed partial class GradesSheetsViewModel
{
    private GradeTeacherCorrectionEditorViewModel? teacherCorrectionEditor;
    private CancellationTokenSource? teacherCorrectionCancellation;
    private int teacherCorrectionGeneration;

    public GradeTeacherCorrectionEditorViewModel? TeacherCorrectionEditor
    {
        get => teacherCorrectionEditor;
        private set => SetProperty(ref teacherCorrectionEditor, value);
    }

    public IAsyncRelayCommand BeginTeacherCorrectionCommand { get; }

    public bool CanCorrectTeacher
    {
        get
        {
            if (correctionDisposed || corrections is null || correctionSession is null || messages is null
                || !IsReadOnly || SelectedRow is not { Id: > 0 } row || !Rows.Contains(row))
            {
                return false;
            }
            try
            {
                ActorContext actor = correctionSession.Current;
                if (!AssignmentReviewService.IsManager(actor))
                {
                    return false;
                }
                string year = SchoolYearCalendar.ValidateSchoolYear(Filter.SchoolYear);
                return string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(clock)) < 0
                    && actor.CycleCode == Filter.CycleCode
                    && correctionSession.CorrectionStamp.SelectedYear == year
                    && AccessPolicy.IsAllowed(actor, Capability.YearReopen)
                    && AccessPolicy.IsAllowed(actor, Capability.GradesWrite)
                    && AccessPolicy.IsAllowed(actor, Capability.TeachersWrite);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    private sealed record TeacherCorrectionEditorContext(
        GradeRowViewModel Row,
        string Year,
        string Cycle,
        string? SectionFilter,
        string? SubjectFilter,
        string? SemesterFilter,
        long ActorId,
        HashSet<string> Roles,
        CorrectionSessionStamp Stamp,
        int Generation);

    private bool IsCurrentTeacherCorrection(TeacherCorrectionEditorContext captured)
    {
        if (!CanCorrectTeacher
            || teacherCorrectionGeneration != captured.Generation
            || !ReferenceEquals(SelectedRow, captured.Row)
            || SelectedRow?.Id != captured.Row.Id
            || Filter.SchoolYear != captured.Year
            || Filter.CycleCode != captured.Cycle
            || Filter.ClassName != captured.SectionFilter
            || Filter.Subject != captured.SubjectFilter
            || Filter.Semester != captured.SemesterFilter)
        {
            return false;
        }

        ActorContext actor = correctionSession!.Current;
        return actor.UserId == captured.ActorId
            && captured.Roles.SetEquals(actor.Roles)
            && correctionSession.CorrectionStamp == captured.Stamp;
    }

    private async Task BeginTeacherCorrectionAsync(CancellationToken ct)
    {
        if (!CanCorrectTeacher)
        {
            return;
        }

        CancelTeacherCorrection();
        CancelCorrection();

        ActorContext actor = correctionSession!.Current;
        var captured = new TeacherCorrectionEditorContext(
            SelectedRow!,
            Filter.SchoolYear,
            Filter.CycleCode,
            Filter.ClassName,
            Filter.Subject,
            Filter.Semester,
            actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            correctionSession.CorrectionStamp,
            teacherCorrectionGeneration);

        teacherCorrectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = teacherCorrectionCancellation.Token;

        using IDisposable busy = BeginBusy();
        GradeTeacherCorrectionSnapshot? snapshot = await grades.GetTeacherCorrectionSnapshotAsync(captured.Row.Id, token).ConfigureAwait(true);
        var eligibleTeachers = await grades.ListEligibleTeachersAsync(captured.Year, captured.Cycle, token).ConfigureAwait(true);

        if (!IsCurrentTeacherCorrection(captured) || token.IsCancellationRequested || snapshot is null
            || snapshot.SchoolYear != captured.Year || snapshot.CycleCode != captured.Cycle
            || snapshot.GradeId != captured.Row.Id)
        {
            CancelTeacherCorrection();
            StatusMessage = "تغيرت البيانات أو وجهة التصحيح؛ يرجى إعادة التحميل.";
            return;
        }

        TeacherCorrectionEditor = new GradeTeacherCorrectionEditorViewModel(
            ErrorSink,
            snapshot,
            eligibleTeachers,
            () => ConfirmGradeTeacherCorrectionAsync(captured, token),
            CancelTeacherCorrection);
    }

    private async Task ConfirmGradeTeacherCorrectionAsync(TeacherCorrectionEditorContext captured, CancellationToken ct)
    {
        GradeTeacherCorrectionEditorViewModel? editor = TeacherCorrectionEditor;
        if (editor is null || !IsCurrentTeacherCorrection(captured) || ct.IsCancellationRequested)
        {
            CancelTeacherCorrection();
            return;
        }

        try
        {
            EligibleTeacherOption? targetTeacher = editor.SelectedTeacher;
            if (targetTeacher is null || targetTeacher.TeacherId <= 0)
            {
                StatusMessage = "يجب اختيار أستاذ صالح ومعتمد.";
                return;
            }

            // Freeze the full reviewed option (identity + eligibility state), not
            // just the teacher id. EligibleTeacherOption is a record, so equality
            // covers name, specialty, year, cycle and affiliation id.
            EligibleTeacherOption frozenChoice = targetTeacher;

            GradeTeacherCorrectionSnapshot source = editor.Snapshot;
            if (source.TeacherId == targetTeacher.TeacherId
                && string.Equals(source.TeacherName, targetTeacher.FullName, StringComparison.Ordinal)
                && string.Equals(source.TeacherResolution, GradeTeacherCorrection.ResolvedResolution, StringComparison.Ordinal))
            {
                StatusMessage = "لا توجد تغييرات لتصحيحها.";
                return;
            }

            var reviewedTarget = new ReviewedTeacherTarget(
                targetTeacher.TeacherId,
                targetTeacher.FullName,
                targetTeacher.SchoolYear,
                true,
                targetTeacher.AffiliationId,
                targetTeacher.CycleCode,
                true);

            var request = new GradeTeacherCorrectionRequest(
                source.GradeId,
                source.SchoolYear,
                source.CycleCode,
                source.StudentCode,
                source.Subject,
                source.SubjectCode,
                source.Assessment,
                source.Semester,
                source.Section,
                source.TeacherId,
                source.TeacherName,
                source.TeacherResolution,
                source.UpdatedAt,
                targetTeacher.TeacherId,
                targetTeacher.FullName,
                reviewedTarget,
                string.Empty,
                source.StateHash);

            GradeTeacherCorrection.Validate(request);

            using PendingCorrection pending = corrections!.Prepare(GradeTeacherCorrection.For(request, captured.Cycle));

            ConfirmResult answer = await messages!.ConfirmAsync(new ConfirmRequest(
                "تصحيح هوية أستاذ تاريخي",
                $"تصحيح هوية أستاذ النقطة للتلميذ {source.StudentName} ({source.StudentCode}) للسنة {source.SchoolYear}.",
                ConfirmType.Warning,
                Detail: $"المادة: {source.Subject}، التقييم: {editor.AssessmentText}، الدورة: {source.Semester}، القسم: {source.Section}. "
                    + $"الأستاذ الحالي: {source.TeacherName ?? "غير محدد"}، الأستاذ البديل المعتمد: {targetTeacher.FullName}. "
                    + "تنبيه: تبقى النقطة العددية وسجلات الإصدارات السابقة محفوظة دون تغيير؛ قد تتغير بيانات الأستاذ في الكشوف والوثائق اللاحقة.",
                ConfirmText: "تأكيد التصحيح",
                RequireInput: true,
                InputPlaceholder: "سبب التصحيح مطلوب"), ct).ConfigureAwait(true);

            if (!answer.Confirmed)
            {
                CancelTeacherCorrection();
                return;
            }

            if (string.IsNullOrWhiteSpace(answer.Input))
            {
                StatusMessage = "سبب التصحيح مطلوب.";
                return;
            }

            if (!IsCurrentTeacherCorrection(captured) || ct.IsCancellationRequested
                || !ReferenceEquals(editor, TeacherCorrectionEditor)
                || editor.Snapshot != source
                || editor.SelectedTeacher != frozenChoice
                || editor.SelectedTeacher is null
                || editor.SelectedTeacher.TeacherId != request.ReviewedTarget.TeacherId
                || editor.SelectedTeacher.FullName != request.ReviewedTarget.TeacherName
                || editor.SelectedTeacher.SchoolYear != request.ReviewedTarget.SchoolYear
                || editor.SelectedTeacher.CycleCode != request.ReviewedTarget.AffiliationCycleCode
                || editor.SelectedTeacher.AffiliationId != request.ReviewedTarget.AffiliationId)
            {
                CancelTeacherCorrection();
                StatusMessage = "تغير سياق التصحيح أو بياناته أثناء التأكيد؛ يرجى إعادة المحاولة.";
                return;
            }

            using IDisposable busy = BeginBusy();
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());
            await confirmed.ExecuteAsync(token => grades.CorrectHistoricalGradeTeacherAsync(
                request with { Reason = answer.Input.Trim() }, token), ct).ConfigureAwait(true);

            if (IsCurrentTeacherCorrection(captured))
            {
                await LoadAsync(CancellationToken.None).ConfigureAwait(true);
                StatusMessage = "تم تصحيح هوية الأستاذ وحفظ سبب التصحيح.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "أُلغي التصحيح بسبب تغيير وجهة العمل أو إلغاء العملية.";
        }
        catch (Exception ex)
        {
            StatusMessage = DescribeError(ex).Message;
        }
    }

    private void CancelTeacherCorrection()
    {
        teacherCorrectionGeneration++;
        teacherCorrectionCancellation?.Cancel();
        teacherCorrectionCancellation?.Dispose();
        teacherCorrectionCancellation = null;
        TeacherCorrectionEditor = null;
    }

    private void RaiseTeacherCorrectionState()
    {
        OnPropertyChanged(nameof(CanCorrectTeacher));
        BeginTeacherCorrectionCommand?.NotifyCanExecuteChanged();
    }
}
