using System.ComponentModel;
using System.Net;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;

namespace Pencil2.App.ImportCenter;

/// <summary>
/// Pilot view-model for Massar student roster preview and staged commit backed by
/// <see cref="IPilotMassarRosterPreviewClient"/> and <see cref="IImportCenterPilotGateway"/>
/// without local pipeline commits or SQLite access.
/// </summary>
public sealed class PilotMassarRosterPreviewViewModel : PageViewModel
{
    public const string BackPageId = "students-list";

    private readonly IPilotMassarRosterPreviewClient _previewClient;
    private readonly IImportCenterPilotGateway? _importGateway;
    private readonly PilotSessionState _pilotSession;
    private readonly ILocalizer _localizer;
    private readonly IUserPrompts? _prompts;
    private readonly INavigationService? _navigation;
    private readonly IDestinationSwitchCoordinator? _destinationCoordinator;
    private readonly Func<string?> _filePicker;
    private readonly Func<string, Stream> _openRead;
    private readonly IRelayCommand _chooseFileCommand;
    private readonly IAsyncRelayCommand _previewCommand;
    private readonly IAsyncRelayCommand _commitCommand;
    private readonly IAsyncRelayCommand _backCommand;

    private string? _filePath;
    private string _fileName = string.Empty;
    private MassarRosterStagedPreviewResponse? _review;
    private string? _failureMessage;
    private ImportCommitResult? _commitResult;
    private bool _isCommitted;
    private bool _changesConfirmed;
    private bool _isCommitting;
    private SchoolNameUpdateAction _selectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
    private string _manualSchoolNameInput = string.Empty;
    private readonly PilotImportCommitCoordinator _commitCoordinator = new();
    private bool _isCommitOutcomeUncertain;
    private PilotSessionState.RequestScope? _activeScope;
    private CancellationTokenSource? _previewCancellation;
    private bool _disposed;

    public PilotMassarRosterPreviewViewModel(
        IPilotMassarRosterPreviewClient previewClient,
        PilotSessionState pilotSession,
        ICommandErrorSink errors,
        ILocalizer? localizer = null,
        INavigationService? navigation = null,
        IDestinationSwitchCoordinator? destinationCoordinator = null,
        Func<string?>? filePicker = null,
        Func<string, Stream>? openRead = null,
        IImportCenterPilotGateway? importGateway = null,
        IUserPrompts? prompts = null)
        : base(errors)
    {
        _previewClient = previewClient ?? throw new ArgumentNullException(nameof(previewClient));
        _pilotSession = pilotSession ?? throw new ArgumentNullException(nameof(pilotSession));
        _localizer = localizer ?? new ResxLocalizer();
        _navigation = navigation;
        _destinationCoordinator = destinationCoordinator;
        _filePicker = filePicker ?? DefaultPickExcelFile;
        _openRead = openRead ?? DefaultOpenRead;
        _importGateway = importGateway;
        _prompts = prompts;

        _chooseFileCommand = GuardedSyncCommand(ChooseFile, () => !IsBusy);
        _previewCommand = GuardedCommand(PreviewAsync, () => !IsBusy && HasFile && _pilotSession.IsAuthenticated);
        _commitCommand = GuardedCommand(CommitAsync, () => CanCommit);
        _backCommand = GuardedCommand(BackAsync, () => _navigation is not null);

        _pilotSession.StateChanged += OnPilotStateChanged;
        if (_destinationCoordinator is not null)
        {
            _destinationCoordinator.DestinationPreparing += OnDestinationPreparing;
        }

        RefreshScope();
    }

    public ICommand ChooseFileCommand => _chooseFileCommand;
    public ICommand PreviewCommand => _previewCommand;
    public ICommand CommitCommand => _commitCommand;
    public ICommand BackCommand => _backCommand;
    public string FileName { get => _fileName; private set => SetProperty(ref _fileName, value); }
    public bool HasFile => !string.IsNullOrWhiteSpace(_filePath);
    public MassarRosterStagedPreviewResponse? Review
    {
        get => _review;
        private set
        {
            if (SetProperty(ref _review, value))
            {
                _commitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                IsCommitted = false;
                CommitResult = null;
                ChangesConfirmed = false;
                _selectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
                _manualSchoolNameInput = string.Empty;
                OnPropertyChanged(nameof(SchoolNameSuggestion));
                OnPropertyChanged(nameof(HasSchoolNameSuggestion));
                OnPropertyChanged(nameof(SchoolNameSuggestionSummary));
                OnPropertyChanged(nameof(KeepCurrentSchoolNameLabel));
                OnPropertyChanged(nameof(AdoptExtractedSchoolNameLabel));
                OnPropertyChanged(nameof(ManualSchoolNameInput));
                OnPropertyChanged(nameof(SelectedSchoolNameAction));
                OnPropertyChanged(nameof(IsKeepCurrentSchoolName));
                OnPropertyChanged(nameof(IsAdoptExtractedSchoolName));
                OnPropertyChanged(nameof(IsEditManualSchoolName));
                OnPropertyChanged(nameof(IsManualSchoolNameInputVisible));
                OnPropertyChanged(nameof(IsConfirmationRequired));
                OnPropertyChanged(nameof(ConfirmationText));
                OnPropertyChanged(nameof(CanCommit));
                _commitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string? FailureMessage { get => _failureMessage; private set => SetProperty(ref _failureMessage, value); }
    public ImportCommitResult? CommitResult
    {
        get => _commitResult;
        private set
        {
            if (SetProperty(ref _commitResult, value))
            {
                OnPropertyChanged(nameof(CommitSuccessMessage));
            }
        }
    }

    public string? CommitSuccessMessage => CommitResult is { } result
        ? ImportReportBuilder.CompletionMessage(result, _localizer)
        : null;

    public bool IsCommitted
    {
        get => _isCommitted;
        private set
        {
            if (SetProperty(ref _isCommitted, value))
            {
                OnPropertyChanged(nameof(CanCommit));
                _commitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool ChangesConfirmed
    {
        get => _changesConfirmed;
        set
        {
            if (SetProperty(ref _changesConfirmed, value))
            {
                // A changed confirmation is changed input: never replay the
                // pending operation id for it.
                _commitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                OnPropertyChanged(nameof(CanCommit));
                _commitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string UncertainCommitMessage => _localizer.GetString("Import_OutcomeUncertain");

    public bool IsCommitOutcomeUncertain
    {
        get => _isCommitOutcomeUncertain;
        private set => SetProperty(ref _isCommitOutcomeUncertain, value);
    }

    private bool HasDestination => Review?.DestinationSchoolCode is not null || Review?.DestinationSchoolName is not null;

    private bool IsServerDestinationPermitted =>
        string.Equals(Review?.DestinationStatus, "Allowed", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Review?.DestinationStatus, "ConfirmationRequired", StringComparison.OrdinalIgnoreCase);

    private bool DestinationMismatch =>
        HasDestination
        && !IsServerDestinationPermitted
        && Review?.Warnings.Any(w => w.Code == ImportErrorCodes.InstitutionCodeMismatch) == true;

    public bool IsConfirmationRequired =>
        HasDestination
        || string.Equals(Review?.DestinationStatus, "ConfirmationRequired", StringComparison.OrdinalIgnoreCase)
        || Review?.Warnings.Any(w =>
            string.Equals(w.Code, ImportErrorCodes.InstitutionCodeMismatch, StringComparison.Ordinal)
            || string.Equals(w.Code, "STALE_FILE", StringComparison.Ordinal)) == true;

    public SchoolNameSuggestionDto? SchoolNameSuggestion => Review?.SchoolNameSuggestion;

    public bool HasSchoolNameSuggestion => SchoolNameSuggestion is not null;

    public SchoolNameUpdateAction SelectedSchoolNameAction
    {
        get => _selectedSchoolNameAction;
        set
        {
            if (SetProperty(ref _selectedSchoolNameAction, value))
            {
                _commitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                OnPropertyChanged(nameof(IsKeepCurrentSchoolName));
                OnPropertyChanged(nameof(IsAdoptExtractedSchoolName));
                OnPropertyChanged(nameof(IsEditManualSchoolName));
                OnPropertyChanged(nameof(IsManualSchoolNameInputVisible));
                OnPropertyChanged(nameof(CanCommit));
                _commitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool IsKeepCurrentSchoolName
    {
        get => SelectedSchoolNameAction == SchoolNameUpdateAction.KeepCurrent;
        set
        {
            if (value)
            {
                SelectedSchoolNameAction = SchoolNameUpdateAction.KeepCurrent;
            }
        }
    }

    public bool IsAdoptExtractedSchoolName
    {
        get => SelectedSchoolNameAction == SchoolNameUpdateAction.AdoptExtracted;
        set
        {
            if (value)
            {
                SelectedSchoolNameAction = SchoolNameUpdateAction.AdoptExtracted;
            }
        }
    }

    public bool IsEditManualSchoolName
    {
        get => SelectedSchoolNameAction == SchoolNameUpdateAction.EditManually;
        set
        {
            if (value)
            {
                SelectedSchoolNameAction = SchoolNameUpdateAction.EditManually;
            }
        }
    }

    public bool IsManualSchoolNameInputVisible =>
        HasSchoolNameSuggestion && SelectedSchoolNameAction == SchoolNameUpdateAction.EditManually;

    public string ManualSchoolNameInput
    {
        get => _manualSchoolNameInput;
        set
        {
            if (SetProperty(ref _manualSchoolNameInput, value))
            {
                _commitCoordinator.ClearPending();
                IsCommitOutcomeUncertain = false;
                OnPropertyChanged(nameof(CanCommit));
                _commitCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public string SchoolNameSuggestionSummary
    {
        get
        {
            if (SchoolNameSuggestion is not { } suggestion)
            {
                return string.Empty;
            }

            if (string.IsNullOrWhiteSpace(suggestion.CurrentSchoolName) || Review?.IsDestinationSchoolNameProvisional == true)
            {
                return $"يحتوي هذا الملف ذو الرمز الرسمي المطابق على اسم مؤسسة متّسق: «{suggestion.ExtractedSchoolName}». اختر إجراء الاسم للوثائق قبل الاعتماد:";
            }

            return $"اسم المؤسسة الحالي للوثائق «{suggestion.CurrentSchoolName}» يختلف عن الاسم المستخرج من الملف المطابق «{suggestion.ExtractedSchoolName}». اختر الإجراء قبل الاعتماد:";
        }
    }

    public string KeepCurrentSchoolNameLabel
    {
        get
        {
            if (SchoolNameSuggestion is not { } suggestion || string.IsNullOrWhiteSpace(suggestion.CurrentSchoolName))
            {
                return "الإبقاء على الاسم الحالي (غير محدد)";
            }

            return Review?.IsDestinationSchoolNameProvisional == true
                ? $"الإبقاء على الاسم الحالي المؤقت ({suggestion.CurrentSchoolName})"
                : $"الإبقاء على الاسم الحالي ({suggestion.CurrentSchoolName})";
        }
    }

    public string AdoptExtractedSchoolNameLabel =>
        SchoolNameSuggestion is { } suggestion
            ? $"اعتماد الاسم المستخرج من الملف ({suggestion.ExtractedSchoolName})"
            : "اعتماد الاسم المستخرج من الملف";

    private SchoolNameUpdateDecisionDto? BuildSchoolNameDecision()
    {
        if (!HasSchoolNameSuggestion)
        {
            return null;
        }

        return SelectedSchoolNameAction switch
        {
            SchoolNameUpdateAction.AdoptExtracted => new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.AdoptExtracted),
            SchoolNameUpdateAction.EditManually => new SchoolNameUpdateDecisionDto(
                SchoolNameUpdateAction.EditManually,
                SchoolIdentity.NormalizeDocumentSchoolName(ManualSchoolNameInput)),
            _ => new SchoolNameUpdateDecisionDto(SchoolNameUpdateAction.KeepCurrent),
        };
    }

    public string ConfirmationText =>
        HasDestination ? _localizer.GetString("Import_ConfirmDestination",
            Review!.DestinationSchoolName ?? "—", Review.DestinationSchoolCode ?? "—") :
        Review?.Warnings.Any(w =>
            string.Equals(w.Code, ImportErrorCodes.InstitutionCodeMismatch, StringComparison.Ordinal)) == true
            ? _localizer.GetString("Import_ConfirmInstitutionMismatch")
            : "أؤكد المتابعة واعتماد هذه اللائحة على مسؤوليتي.";

    public string BusyText => _isCommitting
        ? "جاري اعتماد لائحة التلاميذ على الخادم…"
        : "جاري رفع ومعاينة لائحة التلاميذ على الخادم…";

    private bool CanCommitCore() =>
        _importGateway is not null
        && _pilotSession.IsPilotMode
        && _pilotSession.IsAuthenticated
        && Review is { Outcome: MassarRosterStagedPreviewResponse.PreviewOutcome, AcceptedRows: > 0 } review
        && !string.IsNullOrWhiteSpace(review.StageToken)
        && !DestinationMismatch
        && !IsCommitted
        && (!HasSchoolNameSuggestion || SelectedSchoolNameAction != SchoolNameUpdateAction.EditManually
            || !string.IsNullOrEmpty(SchoolIdentity.NormalizeDocumentSchoolName(ManualSchoolNameInput)))
        && (!IsConfirmationRequired || ChangesConfirmed);

    public bool CanCommit => !IsBusy && CanCommitCore();

    private bool IsScopeSwitching => _destinationCoordinator is { IsPreparing: true };

    public override void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pilotSession.StateChanged -= OnPilotStateChanged;
        if (_destinationCoordinator is not null)
        {
            _destinationCoordinator.DestinationPreparing -= OnDestinationPreparing;
        }

        base.Dispose();
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(IsBusy) || string.IsNullOrEmpty(e.PropertyName))
        {
            _chooseFileCommand.NotifyCanExecuteChanged();
            _previewCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanCommit));
            _commitCommand.NotifyCanExecuteChanged();
        }
    }

    private void ChooseFile()
    {
        string? selected = _filePicker();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        string trimmed = selected.Trim();
        if (!IsSupportedExcelFile(trimmed))
        {
            SetSelectedFile(null);
            Review = null;
            FailureMessage = "صيغة الملف غير مدعومة. يرجى اختيار ملف Excel بامتداد ‎.xlsx أو ‎.xls.";
            return;
        }

        SetSelectedFile(trimmed);
        Review = null;
        FailureMessage = null;
    }

    private async Task PreviewAsync(CancellationToken ct)
    {
        if (!HasFile || _filePath is null)
        {
            return;
        }

        Review = null;
        FailureMessage = null;
        if (!_pilotSession.IsPilotMode)
        {
            FailureMessage = "وضع الخادم المركزي غير مفعّل.";
            return;
        }

        if (IsScopeSwitching)
        {
            FailureMessage = _localizer.GetString("Import_Error_DESTINATION_SWITCHING");
            return;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        _previewCancellation = linked;
        try
        {
            PilotSessionState.RequestScope captured = _pilotSession.CaptureScope();
            _activeScope = captured;
            string? cycle = string.IsNullOrWhiteSpace(captured.CycleCode) ? null : captured.CycleCode.Trim();
            string? year = string.IsNullOrWhiteSpace(captured.SchoolYear) ? null : captured.SchoolYear.Trim();
            string? missingKey = (cycle, year) switch
            {
                (null, null) => ImportErrorCodes.DestinationContextUnavailable,
                (null, _) => ImportErrorCodes.DestinationCycleMissing,
                (_, null) => ImportErrorCodes.DestinationYearMissing,
                _ => null,
            };
            if (missingKey is not null)
            {
                FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(missingKey));
                return;
            }

            await using Stream content = _openRead(_filePath);
            if (content.CanSeek && content.Length == 0)
            {
                FailureMessage = _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.EmptyFile));
                return;
            }

            MassarRosterStagedPreviewResponse response = await _pilotSession.ExecuteAsync(
                captured,
                (client, token) =>
                {
                    string version = string.IsNullOrWhiteSpace(client.AppVersion)
                        ? ServerPilotOptions.ResolveClientAppVersion()
                        : client.AppVersion.Trim();
                    var scope = new PilotMassarRosterPreviewScope(captured.Token!, cycle!, year!, version)
                    {
                        SchoolCode = captured.SchoolCode,
                        InstitutionCode = _pilotSession.Bootstrap?.SchoolCode,
                        InstitutionName = _pilotSession.Bootstrap?.SchoolName,
                    };
                    return _previewClient.PreviewAsync(content, FileName, scope, token);
                },
                linked.Token).ConfigureAwait(true);

            if (linked.IsCancellationRequested || IsScopeSwitching || !Equals(CaptureActiveScope(), captured))
            {
                return;
            }

            if (!MatchesScope(response, captured))
            {
                FailureMessage = "استجابة الخادم لا تطابق السلك التعليمي أو السنة الدراسية للجلسة.";
                return;
            }

            if (response.Outcome != MassarRosterStagedPreviewResponse.PreviewOutcome)
            {
                FailureMessage = "تعذر التحقق من نتيجة المعاينة المستلمة من الخادم.";
                return;
            }

            Review = response;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException)
        {
            FailureMessage = _localizer.GetString("Import_Error_PREVIEW_TIMEOUT");
        }
        catch (Exception) when (linked.IsCancellationRequested)
        {
        }
        catch (Pencil2ApiException apiEx)
        {
            FailureMessage = FormatApiError(apiEx);
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            FailureMessage = ex is IOException && error.Kind == ErrorKind.Unexpected
                ? _localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.FileReadError))
                : error.Message;
        }
        finally
        {
            _previewCancellation = null;
        }
    }

    private async Task CommitAsync(CancellationToken ct)
    {
        if (_importGateway is null)
        {
            FailureMessage = "اعتماد المعاينة غير متاح في هذه الجلسة (PILOT_WRITE_NOT_SUPPORTED).";
            return;
        }

        if (!CanCommitCore() || Review is not { } review)
        {
            return;
        }

        if (!_pilotSession.IsPilotMode)
        {
            FailureMessage = "وضع الخادم المركزي غير مفعّل.";
            return;
        }

        if (IsScopeSwitching)
        {
            FailureMessage = _localizer.GetString("Import_Error_DESTINATION_SWITCHING");
            return;
        }

        PilotSessionState.RequestScope captured = _pilotSession.CaptureScope();
        if (!MatchesScope(review, captured))
        {
            FailureMessage = "تغيرت الوجهة الدراسية للجلسة؛ يرجى إعادة المعاينة قبل الاعتماد.";
            return;
        }

        FailureMessage = null;
        _isCommitting = true;
        OnPropertyChanged(nameof(BusyText));
        SchoolNameUpdateDecisionDto? schoolNameDecision = BuildSchoolNameDecision();
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, PageToken);
        string operationId = _commitCoordinator.GetOrCreateOperationId(
            PilotImportCommitCoordinator.Fingerprint(
                review.StageToken,
                review.UploadId,
                ChangesConfirmed ? "1" : "0",
                schoolNameDecision?.Action.ToString() ?? "none",
                schoolNameDecision?.ManualSchoolName ?? string.Empty,
                review.SchoolYear,
                review.CycleCode,
                captured.Token,
                captured.CycleCode,
                captured.SchoolYear));
        try
        {
            MassarRosterStagedCommitRequest request = new(
                review.StageToken,
                review.UploadId,
                ChangesConfirmed,
                SchoolYear: review.SchoolYear,
                CycleCode: review.CycleCode,
                SchoolNameDecision: schoolNameDecision);

            ImportCenterCommitOutcome outcome = await _importGateway
                .CommitMassarRosterAsync(request, operationId, linked.Token)
                .ConfigureAwait(true);

            if (linked.IsCancellationRequested || IsScopeSwitching || !Equals(CaptureActiveScope(), captured))
            {
                return;
            }

            if (outcome.Commit is { } commit)
            {
                _commitCoordinator.MarkDefinitiveOutcome();
                IsCommitOutcomeUncertain = false;
                IsCommitted = true;
                CommitResult = commit.Result;
                _prompts?.Toast(_localizer.GetString("Import_Committed"));
                return;
            }

            if (outcome.Failure is { } failure)
            {
                // An outcome the server could not decide retains the
                // operation id for a manual replay.
                PilotCommitFailureDisposition disposition =
                    _commitCoordinator.ApplyFailureOutcome(failure.OutcomeConfirmed);
                IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
                FailureMessage = FormatImportFailure(failure);
                _prompts?.Toast(FailureMessage, isError: true);
            }
        }
        catch (OperationCanceledException ex) when (linked.IsCancellationRequested)
        {
            // The server may already have committed: retain the identity.
            PilotCommitFailureDisposition disposition =
                _commitCoordinator.ApplyException(ex);
            IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
        }
        catch (OperationCanceledException ex)
        {
            PilotCommitFailureDisposition disposition = _commitCoordinator.ApplyException(ex);
            IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
            FailureMessage = _localizer.GetString("Import_Error_PREVIEW_TIMEOUT");
        }
        catch (Exception) when (linked.IsCancellationRequested)
        {
        }
        catch (Pencil2ApiException apiEx)
        {
            // Shared runner classification: retryable failures (5xx, 408,
            // 409 OPERATION_IN_FLIGHT, DB_BUSY) retain the operation id as
            // uncertain; payload mismatch and permanent failures clear it.
            PilotCommitFailureDisposition disposition = _commitCoordinator.ApplyException(apiEx);
            IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;

            FailureMessage = FormatApiError(apiEx);
            _prompts?.Toast(FailureMessage, isError: true);
        }
        catch (Exception ex)
        {
            PilotCommitFailureDisposition disposition =
                _commitCoordinator.ApplyException(ex);
            IsCommitOutcomeUncertain = disposition == PilotCommitFailureDisposition.RetainedUncertain;
            UserError error = DescribeError(ex);
            FailureMessage = error.Message;
            _prompts?.Toast(error.Message, isError: true);
        }
        finally
        {
            _isCommitting = false;
            OnPropertyChanged(nameof(BusyText));
        }
    }

    private async Task BackAsync(CancellationToken ct)
    {
        if (_navigation is not null)
        {
            await _navigation.NavigateAsync(BackPageId, ct).ConfigureAwait(true);
        }
    }

    private void OnPilotStateChanged()
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(RefreshScope);
            return;
        }

        RefreshScope();
    }

    private void OnDestinationPreparing(SessionDestination _)
    {
        _previewCancellation?.Cancel();
        Review = null;
        FailureMessage = null;
    }

    private void RefreshScope()
    {
        if (_disposed)
        {
            return;
        }

        PilotSessionState.RequestScope? current = CaptureActiveScope();
        if (!Equals(current, _activeScope))
        {
            _activeScope = current;
            _previewCancellation?.Cancel();
            Review = null;
            FailureMessage = null;
        }

        _previewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanCommit));
        _commitCommand.NotifyCanExecuteChanged();
    }

    private PilotSessionState.RequestScope? CaptureActiveScope()
    {
        if (!_pilotSession.IsAuthenticated)
        {
            return null;
        }

        try
        {
            return _pilotSession.CaptureScope();
        }
        catch (AuthorizationException)
        {
            return null;
        }
    }

    private static bool MatchesScope(MassarRosterStagedPreviewResponse response, PilotSessionState.RequestScope scope) =>
        string.Equals(response.CycleCode?.Trim(), scope.CycleCode?.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(response.SchoolYear?.Trim(), scope.SchoolYear?.Trim(), StringComparison.OrdinalIgnoreCase);

    private void SetSelectedFile(string? path)
    {
        bool hadFile = HasFile;
        _filePath = path;
        FileName = path is null ? string.Empty : Path.GetFileName(path);
        if (hadFile != HasFile)
        {
            OnPropertyChanged(nameof(HasFile));
        }

        _previewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanCommit));
        _commitCommand.NotifyCanExecuteChanged();
    }

    private string FormatApiError(Pencil2ApiException apiEx)
    {
        if (apiEx.StatusCode == HttpStatusCode.RequestEntityTooLarge
            || string.Equals(apiEx.ErrorCode, "STAGED_UPLOAD_TOO_LARGE", StringComparison.OrdinalIgnoreCase))
        {
            return "حجم الملف يتجاوز الحد الأقصى المسموح به للرفع على الخادم.";
        }

        if (!string.IsNullOrWhiteSpace(apiEx.ErrorCode))
        {
            string code = apiEx.ErrorCode.Trim();
            if (_localizer.TryGetString(ImportErrorCodes.MessageKey(code), out string importMessage)
                || _localizer.TryGetString($"Errors.{code}", out importMessage))
            {
                return importMessage;
            }
        }

        return DescribeError(apiEx).Message;
    }

    private string FormatImportFailure(ImportFailure failure)
    {
        if (!string.IsNullOrWhiteSpace(failure.Code)
            && (_localizer.TryGetString(ImportErrorCodes.MessageKey(failure.Code), out string localized)
                || _localizer.TryGetString($"Errors.{failure.Code}", out localized)))
        {
            return localized;
        }

        return failure.Details.Count > 0
            ? string.Join(" ", failure.Details)
            : failure.Code;
    }

    private static bool IsSupportedExcelFile(string path)
    {
        string ext = Path.GetExtension(path);
        return string.Equals(ext, ".xlsx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".xls", StringComparison.OrdinalIgnoreCase);
    }

    private static string? DefaultPickExcelFile()
    {
        OpenFileDialog dialog = new()
        {
            Title = "اختيار ملف لائحة التلاميذ (مسار)",
            Filter = "ملفات Excel (*.xlsx;*.xls)|*.xlsx;*.xls",
            CheckFileExists = true,
            Multiselect = false,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static FileStream DefaultOpenRead(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
}
