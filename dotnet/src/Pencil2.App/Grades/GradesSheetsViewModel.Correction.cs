using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Grades;

public sealed partial class GradesSheetsViewModel
{
    private readonly ICorrectionSession? correctionSession;
    private readonly CorrectionExecution? corrections;
    private readonly TimeProvider clock;
    private GradeRowViewModel? selectedRow;
    private GradeCorrectionEditorViewModel? correctionEditor;
    private CancellationTokenSource? correctionCancellation;
    private bool correctionDisposed;
    private int correctionGeneration;

    public GradeRowViewModel? SelectedRow
    {
        get => selectedRow;
        set
        {
            if (SetProperty(ref selectedRow, value))
            {
                CancelCorrection();
                CancelTeacherCorrection();
                RaiseCorrectionState();
                RaiseTeacherCorrectionState();
            }
        }
    }

    public GradeCorrectionEditorViewModel? CorrectionEditor
    {
        get => correctionEditor;
        private set => SetProperty(ref correctionEditor, value);
    }

    public IAsyncRelayCommand BeginCorrectionCommand { get; }

    public bool CanCorrect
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
                string year = SchoolYearCalendar.ValidateSchoolYear(Filter.SchoolYear);
                return string.CompareOrdinal(year, SchoolYearCalendar.FromTimeProvider(clock)) < 0
                    && actor.CycleCode == Filter.CycleCode && correctionSession.CorrectionStamp.SelectedYear == year
                    && AccessPolicy.IsAllowed(actor, Capability.YearReopen)
                    && AccessPolicy.IsAllowed(actor, Capability.GradesWrite);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    private sealed record CorrectionEditorContext(GradeRowViewModel Row, string Year, string Cycle,
        string? SectionFilter, string? SubjectFilter, string? SemesterFilter, long ActorId,
        HashSet<string> Roles, CorrectionSessionStamp Stamp, int Generation);

    private bool IsCurrent(CorrectionEditorContext captured)
    {
        if (!CanCorrect || correctionGeneration != captured.Generation || !ReferenceEquals(SelectedRow, captured.Row)
            || Filter.SchoolYear != captured.Year || Filter.CycleCode != captured.Cycle
            || Filter.ClassName != captured.SectionFilter || Filter.Subject != captured.SubjectFilter
            || Filter.Semester != captured.SemesterFilter)
        {
            return false;
        }
        ActorContext actor = correctionSession!.Current;
        return actor.UserId == captured.ActorId && captured.Roles.SetEquals(actor.Roles)
            && correctionSession.CorrectionStamp == captured.Stamp;
    }

    private async Task BeginCorrectionAsync(CancellationToken ct)
    {
        if (!CanCorrect)
        {
            return;
        }
        CancelCorrection();
        CancelTeacherCorrection();
        ActorContext actor = correctionSession!.Current;
        var captured = new CorrectionEditorContext(SelectedRow!, Filter.SchoolYear, Filter.CycleCode,
            Filter.ClassName, Filter.Subject, Filter.Semester, actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal), correctionSession.CorrectionStamp, correctionGeneration);
        correctionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = correctionCancellation.Token;
        using IDisposable busy = BeginBusy();
        GradeCorrectionSnapshot? snapshot = await grades.GetCorrectionSnapshotAsync(captured.Row.Id, token).ConfigureAwait(true);
        if (!IsCurrent(captured) || token.IsCancellationRequested || snapshot is null
            || snapshot.SchoolYear != captured.Year || snapshot.CycleCode != captured.Cycle
            || snapshot.GradeId != captured.Row.Id)
        {
            CancelCorrection();
            StatusMessage = "تغيرت البيانات أو وجهة التصحيح؛ يرجى إعادة التحميل.";
            return;
        }
        CorrectionEditor = new GradeCorrectionEditorViewModel(ErrorSink, snapshot,
            () => ConfirmGradeCorrectionAsync(captured, token), CancelCorrection);
    }

    private async Task ConfirmGradeCorrectionAsync(CorrectionEditorContext captured, CancellationToken ct)
    {
        GradeCorrectionEditorViewModel? editor = CorrectionEditor;
        if (editor is null || !IsCurrent(captured) || ct.IsCancellationRequested)
        {
            CancelCorrection();
            return;
        }
        try
        {
            if (editor.HasParseError)
            {
                StatusMessage = "النقطة المدخلة غير صالحة.";
                return;
            }
            GradeCorrectionSnapshot source = editor.Snapshot;
            var request = new GradeCorrectionRequest(source.GradeId, source.SchoolYear, source.CycleCode,
                source.StudentCode, source.Subject, source.SubjectCode, source.Assessment, source.Semester,
                source.Section, source.Grade, source.Absence, source.UpdatedAt, editor.ProposedGrade,
                editor.IsJustifiedAbsence ? Pencil2.Domain.Grading.GradeValues.JustifiedAbsence : null,
                string.Empty, source.StateHash);
            GradeCorrection.Validate(request);
            if (request.ExpectedGrade == request.ProposedGrade && request.ExpectedAbsence == request.ProposedAbsence)
            {
                StatusMessage = "لا توجد تغييرات لتصحيحها.";
                return;
            }
            using PendingCorrection pending = corrections!.Prepare(GradeCorrection.For(request, captured.Cycle));
            ConfirmResult answer = await messages!.ConfirmAsync(new ConfirmRequest(
                "تصحيح نقطة تاريخية", $"تصحيح نقطة {source.StudentName} ({source.StudentCode}) للسنة {source.SchoolYear}.",
                ConfirmType.Warning,
                Detail: $"المادة: {source.Subject}، التقييم: {editor.AssessmentText}، الدورة: {source.Semester}، القسم: {source.Section}. "
                    + $"القيمة السابقة: {FormatCorrectionValue(source.Grade, source.Absence)}، القيمة المطلوبة: {FormatCorrectionValue(request.ProposedGrade, request.ProposedAbsence)}. "
                    + "قد تتغير نتائج الحسابات اللاحقة؛ تبقى سجلات الإصدارات السابقة محفوظة دون تغيير.",
                ConfirmText: "تأكيد التصحيح", RequireInput: true, InputPlaceholder: "سبب التصحيح مطلوب"), ct).ConfigureAwait(true);
            if (!answer.Confirmed)
            {
                CancelCorrection();
                return;
            }
            if (string.IsNullOrWhiteSpace(answer.Input))
            {
                StatusMessage = "سبب التصحيح مطلوب.";
                return;
            }
            if (!IsCurrent(captured) || ct.IsCancellationRequested || !ReferenceEquals(editor, CorrectionEditor)
                || editor.HasParseError || editor.ProposedGrade != request.ProposedGrade
                || editor.IsJustifiedAbsence != (request.ProposedAbsence is not null))
            {
                CancelCorrection();
                StatusMessage = "تغير سياق التصحيح أو قيمه أثناء التأكيد؛ يرجى إعادة المحاولة.";
                return;
            }
            using IDisposable busy = BeginBusy();
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input);
            await confirmed.ExecuteAsync(token => grades.CorrectHistoricalGradeAsync(
                request with { Reason = answer.Input.Trim() }, token), ct).ConfigureAwait(true);
            if (IsCurrent(captured))
            {
                // Loading invalidates the editor and its token after the committed correction.
                await LoadAsync(CancellationToken.None).ConfigureAwait(true);
                StatusMessage = "تم تصحيح النقطة وحفظ سبب التصحيح.";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            StatusMessage = "ألغي التصحيح بسبب تغير وجهة العمل أو إلغاء العملية.";
        }
        catch (Exception ex)
        {
            StatusMessage = DescribeError(ex).Message;
        }
    }

    private static string FormatCorrectionValue(double? grade, string? absence) =>
        absence is not null ? "غياب مبرر" : grade?.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "بدون نقطة";

    private void CancelCorrection()
    {
        correctionGeneration++;
        correctionCancellation?.Cancel();
        correctionCancellation?.Dispose();
        correctionCancellation = null;
        CorrectionEditor = null;
    }

    private void InvalidateCorrectionForYear(string _) => InvalidateCorrectionContext();

    private void InvalidateCorrectionContext()
    {
        CancelCorrection();
        CancelTeacherCorrection();
        RaiseCorrectionState();
        RaiseTeacherCorrectionState();
    }

    private void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(CanCorrect));
        BeginCorrectionCommand?.NotifyCanExecuteChanged();
    }
}
