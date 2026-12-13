using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;

namespace Pencil2.App.Students;

public sealed partial class StudentMovementsViewModel
{
    private StudentMovementCorrectionService? _movementCorrectionService;
    private ICorrectionSession? _correctionSession;
    private CorrectionExecution? _corrections;
    private IMessageService? _messages;
    private ICorrectionSessionEvents? _correctionSessionEvents;
    private CancellationTokenSource? _activeCorrectionCts;

    private bool _isCorrecting;
    public bool IsCorrecting
    {
        get => _isCorrecting;
        private set
        {
            if (SetProperty(ref _isCorrecting, value))
            {
                OnPropertyChanged(nameof(CanCorrectHistoricalMovement));
                (BeginHistoricalCorrectionCommand as IAsyncRelayCommand)?.NotifyCanExecuteChanged();
            }
        }
    }

    private StudentMovementCorrectionEditorViewModel? _editor;
    public StudentMovementCorrectionEditorViewModel? Editor
    {
        get => _editor;
        private set => SetProperty(ref _editor, value);
    }

    private string? _statusMessage;
    public string? StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public IAsyncRelayCommand BeginHistoricalCorrectionCommand { get; }
    public IRelayCommand CancelCorrectionCommand { get; }

    public bool CanCorrectHistoricalMovement
    {
        get
        {
            if (!HasSelectedMovement || IsCorrecting || _correctionSession is null)
            {
                return false;
            }

            try
            {
                return CorrectionEligibility.CanCorrectHistoricalYear(
                    _correctionSession.Current,
                    AcademicWriteIntent.ForYear(Capability.StudentsWrite, SchoolYear),
                    _clock);
            }
            catch (Exception ex) when (ex is AuthorizationException or ArgumentException)
            {
                return false;
            }
        }
    }

    public void InitializeCorrection(
        StudentMovementCorrectionService? movementCorrectionService,
        ICorrectionSession? correctionSession,
        CorrectionExecution? corrections,
        IMessageService? messages,
        TimeProvider? clock = null)
    {
        _movementCorrectionService = movementCorrectionService;
        _correctionSession = correctionSession;
        _corrections = corrections;
        _messages = messages;
        if (clock is not null)
        {
            _clock = clock;
        }

        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
        }

        _correctionSessionEvents = correctionSession as ICorrectionSessionEvents;
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged += OnCorrectionContextChanged;
        }

        RaiseCorrectionState();
    }

    public void CancelCorrection()
    {
        _activeCorrectionCts?.Cancel();
        _activeCorrectionCts?.Dispose();
        _activeCorrectionCts = null;

        if (IsCorrecting)
        {
            IsCorrecting = false;
            Editor = null;
            StatusMessage = null;
            RaiseCorrectionState();
        }
    }

    private void RaiseCorrectionState()
    {
        OnPropertyChanged(nameof(CanCorrectHistoricalMovement));
        (BeginHistoricalCorrectionCommand as IAsyncRelayCommand)?.NotifyCanExecuteChanged();
    }

    private void OnCorrectionContextChanged()
    {
        CancelCorrection();
        RaiseCorrectionState();
    }

    private sealed record CapturedContext(
        long ActorId,
        string Cycle,
        string SchoolYear,
        int SelectedMovementId,
        long SelectedStudentId,
        CorrectionSessionStamp Stamp);

    private CapturedContext? CaptureContext()
    {
        if (_correctionSession is null || SelectedRow is null || SelectedRow.Id <= 0)
        {
            return null;
        }

        ActorContext actor = _correctionSession.Current;
        return new CapturedContext(
            actor.UserId,
            actor.CycleCode,
            SchoolYear,
            (int)SelectedRow.Id,
            SelectedRow.StudentId,
            _correctionSession.CorrectionStamp);
    }

    private bool IsCurrentCorrection(CapturedContext? captured)
    {
        if (captured is null || _correctionSession is null || SelectedRow is null)
        {
            return false;
        }

        ActorContext actor = _correctionSession.Current;
        return actor.UserId == captured.ActorId
            && string.Equals(actor.CycleCode, captured.Cycle, StringComparison.Ordinal)
            && string.Equals(SchoolYear, captured.SchoolYear, StringComparison.Ordinal)
            && SelectedRow.Id == captured.SelectedMovementId
            && SelectedRow.StudentId == captured.SelectedStudentId
            && _correctionSession.CorrectionStamp == captured.Stamp;
    }

    private async Task BeginHistoricalCorrectionAsync(CancellationToken ct)
    {
        if (_movementCorrectionService is null || _corrections is null || _messages is null || SelectedRow is null)
        {
            return;
        }

        CapturedContext? captured = CaptureContext();
        if (captured is null)
        {
            return;
        }

        _activeCorrectionCts?.Cancel();
        _activeCorrectionCts?.Dispose();
        _activeCorrectionCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken loadToken = _activeCorrectionCts.Token;

        using IDisposable busy = BeginBusy();
        try
        {
            int movementId = (int)SelectedRow.Id;
            StudentMovementCorrectionSnapshot? snapshot = await _movementCorrectionService
                .ReadSnapshotAsync(movementId, loadToken)
                .ConfigureAwait(true);

            if (snapshot is null)
            {
                StatusMessage = "تعذر تحميل بيانات الحركة المحددة للتصحيح.";
                return;
            }

            if (!snapshot.IsLatestMovement)
            {
                StatusMessage = "لا يمكن تصحيح إلا أحدث حركة مسجلة للتلميذ في هذه السنة الدراسية.";
                return;
            }

            IReadOnlyList<string> sections = await _movementCorrectionService
                .ListCanonicalSectionsAsync(snapshot.SchoolYear, snapshot.CycleCode, loadToken)
                .ConfigureAwait(true);

            if (!IsCurrentCorrection(captured) || loadToken.IsCancellationRequested)
            {
                StatusMessage = "تغير سياق التحديد أثناء بدء عملية التصحيح.";
                return;
            }

            Editor = new StudentMovementCorrectionEditorViewModel(
                ErrorSink,
                snapshot,
                sections,
                () => ConfirmCorrectionAsync(Editor!, captured, PageToken),
                CancelCorrection);

            IsCorrecting = true;
            StatusMessage = null;
        }
        catch (OperationCanceledException) when (loadToken.IsCancellationRequested)
        {
            // Clean cancellation
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    private async Task ConfirmCorrectionAsync(
        StudentMovementCorrectionEditorViewModel editor,
        CapturedContext captured,
        CancellationToken ct)
    {
        if (_movementCorrectionService is null || _corrections is null || _messages is null)
        {
            return;
        }

        if (!IsCurrentCorrection(captured) || !ReferenceEquals(editor, Editor))
        {
            CancelCorrection();
            StatusMessage = "تغير سياق التحديد أو تم إلغاء نموذج التصحيح.";
            return;
        }

        if (!editor.CanConfirm)
        {
            StatusMessage = editor.ValidationError ?? "بيانات التصحيح غير مكتملة أو غير صالحة.";
            return;
        }

        _activeCorrectionCts?.Cancel();
        _activeCorrectionCts?.Dispose();
        _activeCorrectionCts = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        CancellationToken opToken = _activeCorrectionCts.Token;

        try
        {
            // Freeze immutable proposal descriptor before displaying the modal
            CorrectionProposalDescriptor frozenDescriptor = editor.CreateDescriptor();
            StudentMovementCorrectionRequest request = editor.BuildRequest(string.Empty);
            StudentMovementCorrection.Validate(request);

            using PendingCorrection pending = _corrections.Prepare(
                StudentMovementCorrection.For(request, captured.Cycle));

            ConfirmResult answer = await _messages.ConfirmAsync(new ConfirmRequest(
                "تصحيح أحدث حركة تلميذ تاريخية",
                $"تصحيح أحدث حركة للتلميذ {editor.Snapshot.StudentFullName} ({editor.Snapshot.StudentCode}) للسنة {editor.Snapshot.SchoolYear}.",
                ConfirmType.Warning,
                Detail: $"نوع الحركة: {editor.ProposedMovementType}، التاريخ: {editor.ProposedMovementDate:dd/MM/yyyy}، القسم المعتمد: {editor.ProposedStudentSection ?? "—"}، الوضعية المعتمدة: {editor.ProposedStudentStatus}. "
                    + "تنبيه: تصحيح أحدث حركة يراجع ويعتمد وضعية وقسم التلميذ صراحة دون إعادة حساب بقية الحركات. تبقى الحركات السابقة وسجلات الإصدارات التاريخية مصونة دون تغيير، وقد تنعكس التغييرات في الوثائق والكشوف اللاحقة.",
                ConfirmText: "تأكيد التصحيح",
                RequireInput: true,
                InputPlaceholder: "سبب التصحيح مطلوب"), opToken).ConfigureAwait(true);

            if (!answer.Confirmed || opToken.IsCancellationRequested)
            {
                CancelCorrection();
                return;
            }

            if (string.IsNullOrWhiteSpace(answer.Input))
            {
                StatusMessage = "سبب التصحيح مطلوب.";
                return;
            }

            if (!IsCurrentCorrection(captured) || !ReferenceEquals(editor, Editor) || !IsCorrecting)
            {
                CancelCorrection();
                StatusMessage = "تغير سياق التصحيح أثناء التأكيد؛ يرجى إعادة المحاولة.";
                return;
            }

            // Explicitly reject ANY proposal modification, revoked acknowledgement, or destination drift during modal
            if (!editor.EnrollmentExplicitlyReviewed)
            {
                CancelCorrection();
                StatusMessage = "تم إلغاء إقرار مراجعة التمدرس أثناء نافذة التأكيد؛ أُلغيت العملية.";
                return;
            }

            if (!editor.CanConfirm || editor.HasValidationError)
            {
                CancelCorrection();
                StatusMessage = editor.ValidationError ?? "بيانات التصحيح أصبحت غير صالحة.";
                return;
            }

            CorrectionProposalDescriptor currentDescriptor = editor.CreateDescriptor();
            if (currentDescriptor != frozenDescriptor)
            {
                CancelCorrection();
                StatusMessage = "تم تعديل بيانات الحركة أو التمدرس أثناء نافذة التأكيد؛ أُلغيت العملية.";
                return;
            }

            using IDisposable busy = BeginBusy();
            using ConfirmedCorrection confirmed = pending.Confirm(answer.Input.Trim());

            StudentMovementCorrectionRequest confirmedRequest = editor.BuildRequest(answer.Input.Trim());

            await confirmed.ExecuteAsync(token => _movementCorrectionService.CorrectHistoricalMovementAsync(
                confirmedRequest, token), opToken).ConfigureAwait(true);

            if (IsCurrentCorrection(captured))
            {
                CancelCorrection();
                await LoadAsync(CancellationToken.None).ConfigureAwait(true);
                StatusMessage = "تم تصحيح أحدث حركة للتلميذ واعتماد وضعيته وقسمه بنجاح.";
            }
        }
        catch (OperationCanceledException) when (opToken.IsCancellationRequested)
        {
            StatusMessage = "أُلغي التصحيح بسبب تغيير وجهة العمل أو إلغاء العملية.";
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }

    public override void Dispose()
    {
        StopRealtime();
        if (_correctionSessionEvents is not null)
        {
            _correctionSessionEvents.ContextChanged -= OnCorrectionContextChanged;
            _correctionSessionEvents = null;
        }

        _activeCorrectionCts?.Cancel();
        _activeCorrectionCts?.Dispose();
        _activeCorrectionCts = null;

        _movementDraft?.Dispose();
        _studentLookupDebouncer.Dispose();
        CancelCorrection();
        base.Dispose();
    }
}
