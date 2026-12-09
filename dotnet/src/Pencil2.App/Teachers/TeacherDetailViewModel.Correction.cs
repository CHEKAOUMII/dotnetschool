using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Teachers;

public sealed partial class TeacherDetailViewModel
{
    private IActorProvider? _actorProvider;
    private ISchoolYearProvider? _schoolYears;
    private ICorrectionSessionEvents? _correctionSessionEvents;
    private CorrectionExecution? _corrections;
    private TimeProvider _clock = TimeProvider.System;
    private TeacherAffiliationCorrectionEditorViewModel? _affiliationCorrectionEditor;
    private TeacherAssignmentCorrectionEditorViewModel? _assignmentCorrectionEditor;
    private CancellationTokenSource? _correctionCancellation;
    private int _correctionGeneration;
    private bool _correctionDisposed;

    public TeacherAffiliationCorrectionEditorViewModel? AffiliationCorrectionEditor
    {
        get => _affiliationCorrectionEditor;
        private set
        {
            if (SetProperty(ref _affiliationCorrectionEditor, value))
            {
                OnPropertyChanged(nameof(HasAffiliationCorrectionEditor));
            }
        }
    }

    public bool HasAffiliationCorrectionEditor => _affiliationCorrectionEditor is not null;

    public TeacherAssignmentCorrectionEditorViewModel? AssignmentCorrectionEditor
    {
        get => _assignmentCorrectionEditor;
        private set
        {
            if (SetProperty(ref _assignmentCorrectionEditor, value))
            {
                OnPropertyChanged(nameof(HasAssignmentCorrectionEditor));
            }
        }
    }

    public bool HasAssignmentCorrectionEditor => _assignmentCorrectionEditor is not null;

    public IAsyncRelayCommand<object?> BeginAffiliationCorrectionCommand { get; private set; } = null!;
    public IAsyncRelayCommand BeginToolbarAffiliationCorrectionCommand { get; private set; } = null!;
    public IAsyncRelayCommand<object?> BeginAssignmentCorrectionCommand { get; private set; } = null!;

    public bool CanCorrectAffiliations
    {
        get
        {
            if (_correctionDisposed || _corrections is null || _actorProvider is null || _messages is null
                || !_affiliationService.SupportsHistoricalCorrection || !CanMutateTeacher || string.IsNullOrWhiteSpace(SchoolYear))
            {
                return false;
            }

            try
            {
                return CorrectionEligibility.CanCorrectHistoricalYear(
                    _actorProvider.Current,
                    AcademicWriteIntent.ForYear(Capability.TeachersWrite, SchoolYear),
                    _clock);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    public bool CanCorrectAssignments
    {
        get
        {
            if (_correctionDisposed || _corrections is null || _actorProvider is null || _messages is null
                || _assignmentReview is null || !_assignmentReview.SupportsHistoricalCorrection
                || !CanMutateTeacher || string.IsNullOrWhiteSpace(SchoolYear))
            {
                return false;
            }

            try
            {
                ActorContext actor = _actorProvider.Current;
                return AssignmentReviewService.IsManager(actor)
                    && CorrectionEligibility.CanCorrectHistoricalYear(
                        actor,
                        AcademicWriteIntent.ForYear(Capability.TeachersWrite, SchoolYear),
                        _clock);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    partial void InitializeCorrection(
        IActorProvider? actorProvider,
        ISchoolYearProvider? schoolYears,
        CorrectionExecution? corrections,
        TimeProvider? timeProvider)
    {
        _actorProvider = actorProvider;
        _schoolYears = schoolYears;
        _corrections = corrections;
        _clock = timeProvider ?? TimeProvider.System;

        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged += OnCorrectionYearChanged;
        }

        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
        }
        _correctionSessionEvents = actorProvider as ICorrectionSessionEvents;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged += OnCorrectionContextChanged;
        }

        BeginAffiliationCorrectionCommand = GuardedCommand<object?>(
            (p, ct) => BeginAffiliationCorrectionAsync(p, ct),
            _ => CanCorrectAffiliations && !IsBusy);

        BeginToolbarAffiliationCorrectionCommand = GuardedCommand(
            ct => BeginAffiliationCorrectionAsync(null, ct),
            () => CanCorrectAffiliations && !IsBusy);

        BeginAssignmentCorrectionCommand = GuardedCommand<object?>(
            (p, ct) => BeginAssignmentCorrectionAsync(p, ct),
            _ => CanCorrectAssignments && !IsBusy);
    }

    private void OnCorrectionYearChanged(string? newYear)
    {
        CancelAffiliationCorrection();
        CancelAssignmentCorrection();
        RaiseCorrectionState();
    }

    private void OnCorrectionContextChanged()
    {
        CancelAffiliationCorrection();
        CancelAssignmentCorrection();
        RaiseCorrectionState();
    }

    private void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(CanCorrectAffiliations));
        OnPropertyChanged(nameof(CanCorrectAssignments));
        OnPropertyChanged(nameof(HasAffiliationCorrectionEditor));
        OnPropertyChanged(nameof(HasAssignmentCorrectionEditor));
        BeginAffiliationCorrectionCommand?.NotifyCanExecuteChanged();
        BeginToolbarAffiliationCorrectionCommand?.NotifyCanExecuteChanged();
        BeginAssignmentCorrectionCommand?.NotifyCanExecuteChanged();
    }

    private sealed record AffiliationCorrectionContext(
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        long ActorId,
        HashSet<string> Roles,
        string SessionCycle,
        CorrectionSessionStamp Stamp,
        int Generation);

    private bool IsAffiliationCorrectionCurrent(AffiliationCorrectionContext captured)
    {
        if (!CanCorrectAffiliations || _correctionGeneration != captured.Generation)
        {
            return false;
        }

        if (TeacherId != captured.TeacherId || SchoolYear != captured.SchoolYear)
        {
            return false;
        }

        ActorContext actor = _actorProvider!.Current;
        CorrectionSessionStamp stamp = (_actorProvider as ICorrectionSession)?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, SchoolYear);

        return actor.UserId == captured.ActorId
            && captured.Roles.SetEquals(actor.Roles)
            && stamp == captured.Stamp;
    }

    public async Task BeginAffiliationCorrectionAsync(object? parameter, CancellationToken ct)
    {
        if (!CanCorrectAffiliations || !HasTeacher)
        {
            return;
        }

        string cycleCode = parameter switch
        {
            TeacherAffiliationRow row => row.CycleCode,
            string s when !string.IsNullOrWhiteSpace(s) => s.Trim(),
            _ => AffiliationCycleCode?.Trim() ?? string.Empty,
        };

        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            StatusMessage = "يرجى تحديد السلك أولاً.";
            return;
        }

        bool isRemoval = parameter is TeacherAffiliationRow;

        CancelAffiliationCorrection();
        CancelAssignmentCorrection();

        ActorContext actor = _actorProvider!.Current;
        CorrectionSessionStamp stamp = (_actorProvider as ICorrectionSession)?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, SchoolYear);
        string sessionCycle = actor.CycleCode ?? cycleCode;

        var captured = new AffiliationCorrectionContext(
            TeacherId,
            SchoolYear,
            cycleCode,
            actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            sessionCycle,
            stamp,
            _correctionGeneration);

        _correctionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _correctionCancellation.Token;
        using IDisposable busy = BeginBusy();

        AffiliationCorrectionSnapshot? snapshot = await _affiliationService.CaptureCorrectionAsync(
            captured.TeacherId, captured.SchoolYear, captured.CycleCode, token).ConfigureAwait(true);

        if (!IsAffiliationCorrectionCurrent(captured) || token.IsCancellationRequested || snapshot is null)
        {
            CancelAffiliationCorrection();
            return;
        }

        if (snapshot.Source == AffiliationSource.Ministry)
        {
            var notice = TeacherStaffDialogs.MinistryAffiliationNotice();
            StatusMessage = notice.Message;
            _messages?.Toast(notice.Message, MessageSeverity.Warning);
            CancelAffiliationCorrection();
            return;
        }

        var editor = new TeacherAffiliationCorrectionEditorViewModel(
            ErrorSink,
            snapshot,
            () => ConfirmAffiliationCorrectionAsync(captured, token),
            CancelAffiliationCorrection,
            isRemoval && snapshot.Exists);

        AffiliationCorrectionEditor = editor;
        RaiseCorrectionState();
    }

    private async Task ConfirmAffiliationCorrectionAsync(AffiliationCorrectionContext captured, CancellationToken ct)
    {
        TeacherAffiliationCorrectionEditorViewModel? editor = AffiliationCorrectionEditor;
        if (editor is null || !CanCorrectAffiliations || _corrections is null || _actorProvider is null)
        {
            CancelAffiliationCorrection();
            return;
        }

        if (!IsAffiliationCorrectionCurrent(captured) || ct.IsCancellationRequested
            || !ReferenceEquals(editor, AffiliationCorrectionEditor))
        {
            CancelAffiliationCorrection();
            StatusMessage = "تغير سياق التصحيح؛ يرجى إعادة المحاولة.";
            return;
        }

        if (!editor.HasChanges)
        {
            StatusMessage = "لا توجد تغييرات لتصحيحها.";
            return;
        }

        // Freeze proposal and request BEFORE opening confirmation dialog
        var frozenRequest = editor.CreateRequest(string.Empty);
        AffiliationCorrection.Validate(frozenRequest);

        CorrectionOperation frozenProposal = AffiliationCorrection.For(frozenRequest, captured.SessionCycle);
        using PendingCorrection pending = _corrections.Prepare(frozenProposal);

        var confirmRequest = new ConfirmRequest(
            "تصحيح انتماء تاريخي",
            editor.BuildConfirmMessage(),
            ConfirmType.Warning,
            Detail: $"{editor.BuildConfirmDetail()}\nتنبيه: لا يتغير سوى هذا الانتماء في هذه السنة الدراسية؛ لا يتم حذف سجل الأستاذ أو تعديل بياناته الأساسية.",
            ConfirmText: "تأكيد التصحيح",
            RequireInput: true,
            InputPlaceholder: "سبب التصحيح الإداري مطلوب");

        ConfirmResult answer = await _messages!.ConfirmAsync(confirmRequest, ct).ConfigureAwait(true);
        if (!answer.Confirmed)
        {
            CancelAffiliationCorrection();
            return;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            StatusMessage = "سبب التصحيح الإداري مطلوب.";
            return;
        }

        // Compare exact frozen proposal and context after dialog; reject mutation or away/back changes
        if (!IsAffiliationCorrectionCurrent(captured) || ct.IsCancellationRequested
            || !ReferenceEquals(editor, AffiliationCorrectionEditor))
        {
            CancelAffiliationCorrection();
            StatusMessage = "تغير سياق التصحيح أثناء التأكيد؛ يرجى إعادة المحاولة.";
            return;
        }

        if (editor.ProposedShouldExist != frozenRequest.ShouldExist
            || editor.ProposedIsActive != frozenRequest.IsActive
            || !string.Equals(editor.ProposedNote, frozenRequest.Note, StringComparison.Ordinal))
        {
            CancelAffiliationCorrection();
            StatusMessage = "تغيرت قيم التصحيح أثناء نافذة التأكيد؛ يرجى إعادة المحاولة.";
            return;
        }

        var confirmedRequest = frozenRequest with { Reason = answer.Input.Trim() };
        using IDisposable busy = BeginBusy();

        try
        {
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());
            await confirmed.ExecuteAsync(token => _affiliationService.CorrectHistoricalAffiliationAsync(
                confirmedRequest, token), ct).ConfigureAwait(true);

            if (IsAffiliationCorrectionCurrent(captured))
            {
                await RefreshAffiliationsAsync(CancellationToken.None).ConfigureAwait(true);
                CancelAffiliationCorrection();
                StatusMessage = "تم تصحيح الانتماء وحفظ سجل التدقيق.";
                _messages.Toast("تم تصحيح الانتماء وحفظ سجل التدقيق.", MessageSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessRuleException ex)
        {
            var error = DescribeError(ex);
            StatusMessage = error.Message;
            _messages?.Toast(error.Message, error.Severity);
        }
        catch (Exception ex)
        {
            var error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = error.Message;
            }
        }
    }

    public void CancelAffiliationCorrection()
    {
        _correctionGeneration++;
        _correctionCancellation?.Cancel();
        _correctionCancellation?.Dispose();
        _correctionCancellation = null;
        AffiliationCorrectionEditor = null;
        RaiseCorrectionState();
    }

    private sealed record AssignmentCorrectionContext(
        int AssignmentId,
        int TeacherId,
        string SchoolYear,
        string SourceCycleCode,
        long ActorId,
        HashSet<string> Roles,
        string SessionCycle,
        CorrectionSessionStamp Stamp,
        int Generation);

    private bool IsAssignmentCorrectionCurrent(AssignmentCorrectionContext captured)
    {
        if (!CanCorrectAssignments || _correctionGeneration != captured.Generation)
        {
            return false;
        }

        if (TeacherId != captured.TeacherId || SchoolYear != captured.SchoolYear)
        {
            return false;
        }

        ActorContext actor = _actorProvider!.Current;
        CorrectionSessionStamp stamp = (_actorProvider as ICorrectionSession)?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, SchoolYear);

        return actor.UserId == captured.ActorId
            && captured.Roles.SetEquals(actor.Roles)
            && stamp == captured.Stamp;
    }

    public async Task BeginAssignmentCorrectionAsync(object? parameter, CancellationToken ct)
    {
        if (!CanCorrectAssignments || !HasTeacher || _assignmentReview is null)
        {
            return;
        }

        if (parameter is not TeacherAssignmentRow row)
        {
            return;
        }

        CancelAffiliationCorrection();
        CancelAssignmentCorrection();

        ActorContext actor = _actorProvider!.Current;
        CorrectionSessionStamp stamp = (_actorProvider as ICorrectionSession)?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, SchoolYear);
        string sessionCycle = actor.CycleCode ?? row.Cycle;

        var captured = new AssignmentCorrectionContext(
            row.Source.Assignment.Id,
            TeacherId,
            SchoolYear,
            row.Cycle,
            actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            sessionCycle,
            stamp,
            _correctionGeneration);

        _correctionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _correctionCancellation.Token;
        using IDisposable busy = BeginBusy();

        AssignmentCorrectionSnapshot? snapshot = await _assignmentReview.CaptureCorrectionAsync(
            captured.AssignmentId, token).ConfigureAwait(true);

        if (!IsAssignmentCorrectionCurrent(captured) || token.IsCancellationRequested || snapshot is null)
        {
            CancelAssignmentCorrection();
            return;
        }

        var editor = new TeacherAssignmentCorrectionEditorViewModel(
            ErrorSink,
            snapshot,
            sessionCycle,
            () => ConfirmAssignmentCorrectionAsync(captured, token),
            CancelAssignmentCorrection,
            MoveCycleCode);

        AssignmentCorrectionEditor = editor;
        RaiseCorrectionState();
    }

    private async Task ConfirmAssignmentCorrectionAsync(AssignmentCorrectionContext captured, CancellationToken ct)
    {
        TeacherAssignmentCorrectionEditorViewModel? editor = AssignmentCorrectionEditor;
        if (editor is null || !CanCorrectAssignments || _corrections is null || _actorProvider is null || _assignmentReview is null)
        {
            CancelAssignmentCorrection();
            return;
        }

        if (!IsAssignmentCorrectionCurrent(captured) || ct.IsCancellationRequested
            || !ReferenceEquals(editor, AssignmentCorrectionEditor))
        {
            CancelAssignmentCorrection();
            StatusMessage = "تغير سياق التصحيح؛ يرجى إعادة المحاولة.";
            return;
        }

        if (!editor.HasChanges)
        {
            StatusMessage = "لا توجد تغييرات لتصحيحها.";
            return;
        }

        // Freeze proposal and request BEFORE opening confirmation dialog
        var frozenRequest = editor.CreateRequest(string.Empty);
        AssignmentCorrection.Validate(frozenRequest);

        CorrectionOperation frozenProposal = AssignmentCorrection.For(frozenRequest, captured.SessionCycle);
        using PendingCorrection pending = _corrections.Prepare(frozenProposal);

        var confirmRequest = new ConfirmRequest(
            "تصحيح مراجعة تعيين تاريخي",
            editor.BuildConfirmMessage(captured.SessionCycle),
            ConfirmType.Warning,
            Detail: $"{editor.BuildConfirmDetail()}\nتنبيه: يقتصر هذا الإجراء على تعديل قرار المراجعة ونقل السلك فقط؛ تبقى كافة بيانات المواد والصفوف وسجلات النقط محفوظة دون تعديل.",
            ConfirmText: "تأكيد التصحيح",
            RequireInput: true,
            InputPlaceholder: "سبب التصحيح الإداري مطلوب");

        ConfirmResult answer = await _messages!.ConfirmAsync(confirmRequest, ct).ConfigureAwait(true);
        if (!answer.Confirmed)
        {
            CancelAssignmentCorrection();
            return;
        }

        if (string.IsNullOrWhiteSpace(answer.Input))
        {
            StatusMessage = "سبب التصحيح الإداري مطلوب.";
            return;
        }

        // Compare exact frozen proposal and context after dialog; reject mutation or away/back changes
        if (!IsAssignmentCorrectionCurrent(captured) || ct.IsCancellationRequested
            || !ReferenceEquals(editor, AssignmentCorrectionEditor))
        {
            CancelAssignmentCorrection();
            StatusMessage = "تغير سياق التصحيح أثناء التأكيد؛ يرجى إعادة المحاولة.";
            return;
        }

        if (!string.Equals(editor.ProposedConfidence, frozenRequest.Confidence, StringComparison.Ordinal)
            || !string.Equals(editor.ProposedTargetCycleCode, frozenRequest.TargetCycleCode, StringComparison.Ordinal))
        {
            CancelAssignmentCorrection();
            StatusMessage = "تغيرت قيم التصحيح أثناء نافذة التأكيد؛ يرجى إعادة المحاولة.";
            return;
        }

        var confirmedRequest = frozenRequest with { Reason = answer.Input.Trim() };
        using IDisposable busy = BeginBusy();

        try
        {
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());
            await confirmed.ExecuteAsync(token => _assignmentReview.CorrectHistoricalAssignmentAsync(
                confirmedRequest, token), ct).ConfigureAwait(true);

            if (IsAssignmentCorrectionCurrent(captured))
            {
                await LoadAssignmentRowsAsync(captured.TeacherId, captured.SchoolYear, CancellationToken.None).ConfigureAwait(true);
                CancelAssignmentCorrection();
                StatusMessage = "تم تصحيح قرار التعيين وحفظ سجل التدقيق.";
                _messages?.Toast("تم تصحيح قرار التعيين وحفظ سجل التدقيق.", MessageSeverity.Success);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (BusinessRuleException ex)
        {
            var error = DescribeError(ex);
            StatusMessage = error.Message;
            _messages?.Toast(error.Message, error.Severity);
        }
        catch (Exception ex)
        {
            var error = DescribeError(ex);
            if (error.Kind != ErrorKind.Cancelled)
            {
                StatusMessage = error.Message;
            }
        }
    }

    public void CancelAssignmentCorrection()
    {
        _correctionGeneration++;
        _correctionCancellation?.Cancel();
        _correctionCancellation?.Dispose();
        _correctionCancellation = null;
        AssignmentCorrectionEditor = null;
        RaiseCorrectionState();
    }

    private void DisposeCorrection()
    {
        _correctionDisposed = true;
        if (_schoolYears is not null)
        {
            _schoolYears.ActiveYearChanged -= OnCorrectionYearChanged;
        }
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
            _correctionSessionEvents = null;
        }
        CancelAffiliationCorrection();
        CancelAssignmentCorrection();
    }
}
