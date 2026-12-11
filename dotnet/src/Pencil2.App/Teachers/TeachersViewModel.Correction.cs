using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.App.Teachers;

public sealed partial class TeachersViewModel
{
    private IActorProvider? _correctionActorProvider;
    private ISchoolYearProvider? _correctionSchoolYears;
    private ICorrectionSessionEvents? _correctionSessionEvents;
    private CorrectionExecution? _correctionExecution;
    private TimeProvider _correctionClock = TimeProvider.System;
    private TeacherAffiliationCorrectionEditorViewModel? _affiliationCorrectionEditor;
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

    public IAsyncRelayCommand<object?> BeginAffiliationCorrectionCommand { get; private set; } = null!;
    public IAsyncRelayCommand BeginToolbarAffiliationCorrectionCommand { get; private set; } = null!;

    public bool CanCorrectAffiliations
    {
        get
        {
            if (IsServerReadOnly || _correctionDisposed || _correctionExecution is null || _correctionActorProvider is null || _messages is null
                || !_affiliations.SupportsHistoricalCorrection || SelectedTeacher is null || string.IsNullOrWhiteSpace(SchoolYear))
            {
                return false;
            }

            try
            {
                return CorrectionEligibility.CanCorrectHistoricalYear(
                    _correctionActorProvider.Current,
                    AcademicWriteIntent.ForYear(Capability.TeachersWrite, SchoolYear),
                    _correctionClock);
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
        _correctionActorProvider = actorProvider;
        _correctionSchoolYears = schoolYears;
        _correctionExecution = corrections;
        _correctionClock = timeProvider ?? TimeProvider.System;

        if (_correctionSchoolYears is not null)
        {
            _correctionSchoolYears.ActiveYearChanged += OnCorrectionYearChanged;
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
    }

    private void OnCorrectionYearChanged(string? newYear)
    {
        CancelAffiliationCorrection();
        RaiseCorrectionState();
    }

    private void OnCorrectionContextChanged()
    {
        CancelAffiliationCorrection();
        RaiseCorrectionState();
    }

    private void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(CanCorrectAffiliations));
        OnPropertyChanged(nameof(HasAffiliationCorrectionEditor));
        BeginAffiliationCorrectionCommand?.NotifyCanExecuteChanged();
        BeginToolbarAffiliationCorrectionCommand?.NotifyCanExecuteChanged();
    }

    private enum AffiliationDestinationMode
    {
        None,
        ListInput,
        RowButton,
    }

    private AffiliationDestinationMode _activeCorrectionDestinationMode;

    partial void OnAffiliationCycleCodeChanged(string? previous, string? current)
    {
        if (string.Equals(previous?.Trim(), current?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (_activeCorrectionDestinationMode == AffiliationDestinationMode.ListInput)
        {
            CancelAffiliationCorrection();
        }
    }

    private sealed record ListAffiliationCorrectionContext(
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        long ActorId,
        HashSet<string> Roles,
        string SessionCycle,
        CorrectionSessionStamp Stamp,
        int Generation,
        AffiliationDestinationMode DestinationMode,
        string CapturedInputCycleCode);

    private bool IsListAffiliationCorrectionCurrent(ListAffiliationCorrectionContext captured)
    {
        if (!CanCorrectAffiliations || _correctionGeneration != captured.Generation)
        {
            return false;
        }

        if (SelectedTeacher?.Id != captured.TeacherId || SchoolYear != captured.SchoolYear)
        {
            return false;
        }

        if (captured.DestinationMode == AffiliationDestinationMode.ListInput
            && !string.Equals(AffiliationCycleCode?.Trim(), captured.CapturedInputCycleCode, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ActorContext actor = _correctionActorProvider!.Current;
        CorrectionSessionStamp stamp = (_correctionActorProvider as ICorrectionSession)?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, SchoolYear);

        return actor.UserId == captured.ActorId
            && captured.Roles.SetEquals(actor.Roles)
            && stamp == captured.Stamp;
    }

    public async Task BeginAffiliationCorrectionAsync(object? parameter, CancellationToken ct)
    {
        if (parameter is TeacherGridRow row)
        {
            SelectedRow = row;
            SelectedTeacher = row.Teacher;
        }
        else if (parameter is TeacherListItem teacher)
        {
            SelectedTeacher = teacher;
        }

        if (!CanCorrectAffiliations || SelectedTeacher is null)
        {
            return;
        }

        AffiliationDestinationMode mode = (parameter is TeacherGridRow or TeacherListItem)
            ? AffiliationDestinationMode.RowButton
            : AffiliationDestinationMode.ListInput;

        string cycleCode = parameter switch
        {
            string s when !string.IsNullOrWhiteSpace(s) => s.Trim(),
            _ => AffiliationCycleCode?.Trim() ?? string.Empty,
        };

        if (string.IsNullOrWhiteSpace(cycleCode))
        {
            StatusMessage = "يرجى تحديد السلك أولاً.";
            return;
        }

        CancelAffiliationCorrection();
        _activeCorrectionDestinationMode = mode;

        ActorContext actor = _correctionActorProvider!.Current;
        CorrectionSessionStamp stamp = (_correctionActorProvider as ICorrectionSession)?.CorrectionStamp
            ?? new CorrectionSessionStamp(0, 0, SchoolYear);
        string sessionCycle = actor.CycleCode ?? cycleCode;

        var captured = new ListAffiliationCorrectionContext(
            SelectedTeacher.Id,
            SchoolYear,
            cycleCode,
            actor.UserId,
            new HashSet<string>(actor.Roles, StringComparer.Ordinal),
            sessionCycle,
            stamp,
            _correctionGeneration,
            mode,
            AffiliationCycleCode?.Trim() ?? string.Empty);

        _correctionCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken token = _correctionCancellation.Token;
        using IDisposable busy = BeginBusy();

        AffiliationCorrectionSnapshot? snapshot = await _affiliations.CaptureCorrectionAsync(
            captured.TeacherId, captured.SchoolYear, captured.CycleCode, token).ConfigureAwait(true);

        if (!IsListAffiliationCorrectionCurrent(captured) || token.IsCancellationRequested || snapshot is null)
        {
            CancelAffiliationCorrection();
            return;
        }

        if (snapshot.Source == Pencil2.Domain.Teachers.AffiliationSource.Ministry)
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
            false);

        AffiliationCorrectionEditor = editor;
        RaiseCorrectionState();
    }

    private async Task ConfirmAffiliationCorrectionAsync(ListAffiliationCorrectionContext captured, CancellationToken ct)
    {
        TeacherAffiliationCorrectionEditorViewModel? editor = AffiliationCorrectionEditor;
        if (editor is null || !CanCorrectAffiliations || _correctionExecution is null || _correctionActorProvider is null)
        {
            CancelAffiliationCorrection();
            return;
        }

        if (!IsListAffiliationCorrectionCurrent(captured) || ct.IsCancellationRequested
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
        using PendingCorrection pending = _correctionExecution.Prepare(frozenProposal);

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
        if (!IsListAffiliationCorrectionCurrent(captured) || ct.IsCancellationRequested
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
            await confirmed.ExecuteAsync(token => _affiliations.CorrectHistoricalAffiliationAsync(
                confirmedRequest, token), ct).ConfigureAwait(true);

            if (IsListAffiliationCorrectionCurrent(captured))
            {
                await RefreshAsync(CancellationToken.None).ConfigureAwait(true);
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
        _activeCorrectionDestinationMode = AffiliationDestinationMode.None;
        _correctionGeneration++;
        _correctionCancellation?.Cancel();
        _correctionCancellation?.Dispose();
        _correctionCancellation = null;
        AffiliationCorrectionEditor = null;
        RaiseCorrectionState();
    }

    partial void DisposeCorrection()
    {
        _correctionDisposed = true;
        if (_correctionSchoolYears is not null)
        {
            _correctionSchoolYears.ActiveYearChanged -= OnCorrectionYearChanged;
        }
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
        }
        CancelAffiliationCorrection();
    }
}
