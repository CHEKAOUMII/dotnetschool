// Arabic first-setup wizard for the invited directeur (feature 14, phase 5).
// DISABLED BY DEFAULT: FirstSetupWizardOptions defaults to false and every
// entry point is a no-op until the coordinator wires the login entry and the
// ServerPilot:FirstSetupEnabled option. This file must not change production
// behaviour while disabled.
//
// Flow (spec §5.1-§5.2, parallel-acceptance P14-W01/W02):
//   VerifyAndActivate (preview -> choose directeur credentials -> activate)
//   -> DocumentIdentity -> CalendarAndCycles -> Team -> Import (explicit
//   defer or record the approved import) -> FinalVerification -> Completed.
// The login code is pinned at preview (LoginViewModel T05 pattern): later
// actions always use the pinned code, editing the field mid-wizard is
// rejected, and only an explicit Reset() starts another school. Progress is
// saved through IFirstSetupProgressStore inside the target school only; a
// foreign school's progress is never applied here. Every mutating step carries
// an OperationId: replaying one is a no-op, so resume never duplicates users.
// Arabic labels are constants with optional resx keys (Pilot.FirstSetup.*)
// layered on top when the coordinator adds them; role labels come from
// Roles.Labels (ADR-0004 / GLOSSARY), never re-typed here.

using System.ComponentModel;
using System.Globalization;
using System.Net.Http;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Settings;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.App.Startup;

/// <summary>Feature gate for the first-setup wizard. Disabled by default; the coordinator maps it from <c>ServerPilot:FirstSetupEnabled</c> (default false).</summary>
public sealed record FirstSetupWizardOptions(bool FirstSetupEnabled = false);

/// <summary>Activation input from the window's PasswordBoxes. The window clears the boxes immediately; the view-model never retains the passwords.</summary>
public sealed record FirstSetupActivationInput(
    string UserName,
    string Password,
    string ConfirmPassword,
    string? Email = null,
    string? DocumentSchoolName = null)
{
    public override string ToString() =>
        $"FirstSetupActivationInput(UserName={UserName}, Password=<redacted>, ConfirmPassword=<redacted>)";
}

public sealed class FirstSetupWizardViewModel : PageViewModel
{
    private static readonly FirstSetupStep[] OrderedSteps =
    [
        FirstSetupStep.VerifyAndActivate,
        FirstSetupStep.DocumentIdentity,
        FirstSetupStep.CalendarAndCycles,
        FirstSetupStep.Team,
        FirstSetupStep.Import,
        FirstSetupStep.FinalVerification,
    ];

    private readonly IFirstSetupGateway _gateway;
    private readonly IFirstSetupProgressStore _progressStore;
    private readonly ILocalizer? _localizer;
    private readonly TimeProvider _clock;

    private string _loginCodeInput = string.Empty;
    private string _directeurUserName = string.Empty;
    private string _directeurEmail = string.Empty;
    private string? _errorMessage;
    private FirstSetupStep _currentStep = FirstSetupStep.VerifyAndActivate;
    private List<FirstSetupStep> _completedSteps = [];
    private HashSet<string> _recordedOperationIds = new(StringComparer.Ordinal);
    private List<FirstSetupTeamMember> _teamMembers = [];
    private bool _importDeferred;

    private Guid? _pinnedTenantId;
    private string? _pinnedLoginCode;
    private string? _pinnedDisplayName;
    private DateTimeOffset? _previewExpiresAtUtc;
    private string? _invitationToken;
    private string? _activationOperationId;
    private bool _isSchoolCodeSuppliedByLink;
    private Guid? _pendingInvitationId;
    private int _generation;
    private string? _pendingTeamOperationId;
    private string? _pendingTeamKey;

    private string _optionalDocumentSchoolName = string.Empty;
    private string _documentAcademy = string.Empty;
    private string _documentDirectorate = string.Empty;
    private string _documentSchoolName = string.Empty;
    private string _documentCommune = string.Empty;
    private string _documentDirectorName = string.Empty;
    private string _currentSchoolYear = string.Empty;
    private bool _isPrimaryCycleSelected;
    private bool _isCollegialCycleSelected;
    private bool _isQualifiantCycleSelected;
    private string _newTeamFullName = string.Empty;
    private string _newTeamUserName = string.Empty;
    private string? _selectedTeamRole;

    public FirstSetupWizardViewModel(
        IFirstSetupGateway gateway,
        IFirstSetupProgressStore progressStore,
        ICommandErrorSink errors,
        FirstSetupWizardOptions? options = null,
        ILocalizer? localizer = null,
        TimeProvider? clock = null)
        : base(errors)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _progressStore = progressStore ?? throw new ArgumentNullException(nameof(progressStore));
        _localizer = localizer;
        _clock = clock ?? TimeProvider.System;
        IsEnabled = options?.FirstSetupEnabled ?? false;

        TeamRoleOptions = Roles.All
            .Where(slug => !string.Equals(slug, Roles.Directeur, StringComparison.Ordinal))
            .Select(slug => new RoleOption(slug, Roles.Labels[slug]))
            .ToArray();

        PreviewCommand = GuardedCommand<object?>(
            (token, ct) => PreviewAsync(token as string ?? string.Empty, ct));
        ActivateCommand = GuardedCommand<object?>(
            (input, ct) => ActivateAsync(
                input as FirstSetupActivationInput
                    ?? new FirstSetupActivationInput(string.Empty, string.Empty, string.Empty),
                ct));
        CompleteStepCommand = GuardedCommand<object?>(
            (operationId, ct) => CompleteCurrentStepAsync(operationId as string ?? string.Empty, ct));
        DeferImportCommand = GuardedCommand<object?>(
            (operationId, ct) => DeferImportAsync(operationId as string ?? string.Empty, ct));
        RecordApprovedImportCommand = GuardedCommand<object?>(
            (operationId, ct) => RecordApprovedImportAsync(operationId as string ?? string.Empty, ct));
        // Empty operation id = resolve the pending team operation (stable
        // across retries of the same fields; see AddTeamMemberAsync).
        AddTeamMemberCommand = GuardedCommand<object?>((_, ct) => AddTeamMemberAsync(
            NewTeamFullName, NewTeamUserName, SelectedTeamRole ?? string.Empty,
            string.Empty, ct));
    }

    public bool IsEnabled { get; }

    public IAsyncRelayCommand<object?> PreviewCommand { get; }
    public IAsyncRelayCommand<object?> ActivateCommand { get; }
    public IAsyncRelayCommand<object?> CompleteStepCommand { get; }
    public IAsyncRelayCommand<object?> DeferImportCommand { get; }
    public IAsyncRelayCommand<object?> RecordApprovedImportCommand { get; }
    public IAsyncRelayCommand<object?> AddTeamMemberCommand { get; }

    /// <summary>Raised after activation succeeds (or replays as already-consumed-by-same-operation) so the host can continue to normal sign-in when it splits the flow.</summary>
    public event Action? ActivationSucceeded;

    /// <summary>Raised when final verification completes the wizard.</summary>
    public event Action? WizardCompleted;

    /// <summary>
    /// Entered login code. Before the preview pins a school this is free text;
    /// afterwards a different code is rejected and the field reverts to the pin
    /// (the T05 pinning pattern). Use <see cref="Reset"/> to start another school.
    /// </summary>
    public string LoginCodeInput
    {
        get => _loginCodeInput;
        set
        {
            string raw = value ?? string.Empty;
            if (_pinnedLoginCode is not null)
            {
                string? normalized = TryNormalize(raw);
                if (!string.Equals(normalized, _pinnedLoginCode, StringComparison.Ordinal))
                {
                    ErrorMessage = Label("Pilot.FirstSetup.CodePinned", "رمز المؤسسة مثبت لهذه المؤسسة. أعد بدء الإعداد لتغيير المؤسسة.");
                    if (!string.Equals(_loginCodeInput, _pinnedLoginCode, StringComparison.Ordinal))
                    {
                        SetProperty(ref _loginCodeInput, _pinnedLoginCode, nameof(LoginCodeInput));
                    }

                    return;
                }
            }

            SetProperty(ref _loginCodeInput, raw);
        }
    }

    /// <summary>Pinned normalized login code, or null before a successful preview/resume.</summary>
    public string? PinnedLoginCode => _pinnedLoginCode;

    /// <summary>
    /// Pinned tenant id, or null before a successful preview/resume. Exposed so
    /// the login host can prefill the first sign-in and resume this exact
    /// school after an interruption (wave 9); the value is routing identity,
    /// never a credential.
    /// </summary>
    public Guid? PinnedTenantId => _pinnedTenantId;

    /// <summary>Tenant display name shown for review after preview/resume.</summary>
    public string? PinnedTenantDisplayName => _pinnedDisplayName;

    public bool HasPreview => _pinnedLoginCode is not null && _invitationToken is not null;

    public bool HasPin => _pinnedLoginCode is not null;

    /// <summary>True when the school routing code was supplied via a secret-free activation link (no manual code entry needed).</summary>
    public bool IsSchoolCodeSuppliedByLink => _isSchoolCodeSuppliedByLink;

    /// <summary>True when the user must enter the school code manually (no activation link and no pinned school yet).</summary>
    public bool ShowManualLoginCodeInput => !_isSchoolCodeSuppliedByLink && !HasPin;

    /// <summary>Display label for the school code pre-bound from an activation link.</summary>
    public string ResolvedLinkSchoolLabel => _isSchoolCodeSuppliedByLink
        ? (_pinnedDisplayName is null ? _loginCodeInput : $"{_pinnedDisplayName} ({_loginCodeInput})")
        : string.Empty;

    /// <summary>Invitation expiry shown at preview when the server sends one; null otherwise.</summary>
    public DateTimeOffset? PreviewExpiresAtUtc => _previewExpiresAtUtc;

    /// <summary>
    /// Human-readable invitation expiry for the wizard window (wave 11):
    /// empty until a preview pins an expiry, so the directeur learns the
    /// deadline before filling credentials instead of only at rejection.
    /// </summary>
    public string PreviewExpiresLabel => _previewExpiresAtUtc is { } expires
        ? Label("Pilot.FirstSetup.ExpiresAt", "تنتهي صلاحية رمز الدعوة في:")
            + " " + expires.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
        : string.Empty;

    /// <summary>Busy caption bound by the wizard window while a guarded command runs.</summary>
    public string BusyLabel => Label("Pilot.FirstSetup.Busy", "جارٍ تنفيذ العملية…");

    public string PinnedSchoolLabel => _pinnedDisplayName is null
        ? (_pinnedLoginCode ?? string.Empty)
        : $"{_pinnedDisplayName} ({_pinnedLoginCode})";

    public string DirecteurUserName { get => _directeurUserName; set => SetProperty(ref _directeurUserName, value); }
    public string DirecteurEmail { get => _directeurEmail; set => SetProperty(ref _directeurEmail, value); }

    /// <summary>Arabic label of the directeur role (ADR-0004): مدير المؤسسة.</summary>
    public string DirecteurRoleLabel =>
        Label("Pilot.FirstSetup.Role.Directeur", Roles.Labels[Roles.Directeur]);

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    private bool _hasProgressConflict;

    /// <summary>
    /// True after the last save was refused with an optimistic-concurrency
    /// conflict (HTTP 409 <c>FIRST_SETUP_PROGRESS_CONFLICT</c>): another
    /// writer moved the stored progress past the revision this wizard based
    /// its edits on. The wizard did not advance and the user's current field
    /// edits remain on screen untouched; the flag clears on the next
    /// successful save, on an explicit resume (reload), or on Reset.
    /// </summary>
    public bool HasProgressConflict
    {
        get => _hasProgressConflict;
        private set => SetProperty(ref _hasProgressConflict, value);
    }

    public FirstSetupStep CurrentStep
    {
        get => _currentStep;
        private set
        {
            if (SetProperty(ref _currentStep, value))
            {
                NotifyStepChanged();
            }
        }
    }

    public bool IsVerifyStep => _currentStep == FirstSetupStep.VerifyAndActivate;
    public bool IsDocumentIdentityStep => _currentStep == FirstSetupStep.DocumentIdentity;
    public bool IsCalendarStep => _currentStep == FirstSetupStep.CalendarAndCycles;
    public bool IsTeamStep => _currentStep == FirstSetupStep.Team;
    public bool IsImportStep => _currentStep == FirstSetupStep.Import;
    public bool IsFinalStep => _currentStep == FirstSetupStep.FinalVerification;
    public bool IsCompleted => _currentStep == FirstSetupStep.Completed;

    public IReadOnlyList<FirstSetupStep> CompletedSteps => _completedSteps;
    public bool ImportDeferred => _importDeferred;
    public IReadOnlyList<FirstSetupTeamMember> TeamMembers => _teamMembers;

    public string DocumentAcademy { get => _documentAcademy; set => SetProperty(ref _documentAcademy, value); }
    public string DocumentDirectorate { get => _documentDirectorate; set => SetProperty(ref _documentDirectorate, value); }
    public string DocumentSchoolName
    {
        get => _documentSchoolName;
        set
        {
            if (SetProperty(ref _documentSchoolName, value))
            {
                OnPropertyChanged(nameof(IsDocumentSchoolNameUnspecified));
                OnPropertyChanged(nameof(DocumentSchoolNameDisplayLabel));
            }
        }
    }

    /// <summary>Optional document school name entered during first activation (may remain blank and be completed later from import or settings).</summary>
    public string OptionalDocumentSchoolName
    {
        get => _optionalDocumentSchoolName;
        set
        {
            if (SetProperty(ref _optionalDocumentSchoolName, value))
            {
                OnPropertyChanged(nameof(IsDocumentSchoolNameUnspecified));
                OnPropertyChanged(nameof(DocumentSchoolNameDisplayLabel));
            }
        }
    }

    /// <summary>True when no actual document school name has been provided yet.</summary>
    public bool IsDocumentSchoolNameUnspecified
    {
        get
        {
            string? effective = _currentStep == FirstSetupStep.VerifyAndActivate
                ? InvitationConstants.NormalizeOptionalDocumentSchoolName(_optionalDocumentSchoolName)
                  ?? InvitationConstants.NormalizeOptionalDocumentSchoolName(_documentSchoolName)
                : InvitationConstants.NormalizeOptionalDocumentSchoolName(_documentSchoolName);
            return effective is null;
        }
    }

    /// <summary>
    /// UI-only display label for the document school name: shows «اسم المؤسسة غير محدد»
    /// when blank, never persisted as an actual school name.
    /// </summary>
    public string DocumentSchoolNameDisplayLabel
    {
        get
        {
            string? effective = _currentStep == FirstSetupStep.VerifyAndActivate
                ? InvitationConstants.NormalizeOptionalDocumentSchoolName(_optionalDocumentSchoolName)
                  ?? InvitationConstants.NormalizeOptionalDocumentSchoolName(_documentSchoolName)
                : InvitationConstants.NormalizeOptionalDocumentSchoolName(_documentSchoolName);
            return effective ?? InvitationConstants.UnspecifiedDocumentSchoolName;
        }
    }
    public string DocumentCommune { get => _documentCommune; set => SetProperty(ref _documentCommune, value); }
    public string DocumentDirectorName { get => _documentDirectorName; set => SetProperty(ref _documentDirectorName, value); }

    /// <summary>Current school year (السنة الدراسية الحالية), e.g. 2026/2027. Never defaults silently.</summary>
    public string CurrentSchoolYear { get => _currentSchoolYear; set => SetProperty(ref _currentSchoolYear, value); }

    public bool IsPrimaryCycleSelected { get => _isPrimaryCycleSelected; set => SetProperty(ref _isPrimaryCycleSelected, value); }
    public bool IsCollegialCycleSelected { get => _isCollegialCycleSelected; set => SetProperty(ref _isCollegialCycleSelected, value); }
    public bool IsQualifiantCycleSelected { get => _isQualifiantCycleSelected; set => SetProperty(ref _isQualifiantCycleSelected, value); }

    public IReadOnlyList<string> SelectedCycleCodes =>
    [
        .. (_isPrimaryCycleSelected ? new[] { CycleCodes.Primary } : []),
        .. (_isCollegialCycleSelected ? new[] { CycleCodes.Collegial } : []),
        .. (_isQualifiantCycleSelected ? new[] { CycleCodes.Qualifiant } : []),
    ];

    public string NewTeamFullName { get => _newTeamFullName; set => SetProperty(ref _newTeamFullName, value); }
    public string NewTeamUserName { get => _newTeamUserName; set => SetProperty(ref _newTeamUserName, value); }
    public string? SelectedTeamRole { get => _selectedTeamRole; set => SetProperty(ref _selectedTeamRole, value); }

    /// <summary>Team roles offered by the wizard: الناظر والحارس العام والمختص (the directeur is the activator).</summary>
    public IReadOnlyList<RoleOption> TeamRoleOptions { get; }

    // ---- Arabic labels (resx key when present, Arabic constant otherwise) ----

    public string WindowTitleLabel => Label("Pilot.FirstSetup.Title", "تفعيل مؤسسة جديدة وإعدادها الأول");
    public string StepTitle => StepArabicLabel(_currentStep);
    public string StepProgressLabel =>
        _currentStep == FirstSetupStep.Completed
            ? Label("Pilot.FirstSetup.CompletedTitle", "اكتمل الإعداد")
            : $"{Label("Pilot.FirstSetup.StepOf", "الخطوة")} {Array.IndexOf(OrderedSteps, _currentStep) + 1} {Label("Pilot.FirstSetup.Of", "من")} {OrderedSteps.Length}";

    public string FinalSummaryLabel => _currentStep == FirstSetupStep.Completed
        ? Label("Pilot.FirstSetup.FinalDone", "اكتمل الإعداد الأول لهذه المؤسسة. يمكن استكمال الباقي لاحقاً من الإعدادات.")
        : $"{Label("Pilot.FirstSetup.FinalSummary", "اكتملت الخطوات السابقة")} ({_completedSteps.Count})"
            + (_importDeferred
                ? Label("Pilot.FirstSetup.ImportDeferredSummary", " — الاستيراد مؤجل وسيُستكمل لاحقاً.")
                : string.Empty)
            + " " + Label("Pilot.FirstSetup.TeamSummary", "أعضاء الفريق المسجلون:") + $" {_teamMembers.Count}.";

    public string StepArabicLabel(FirstSetupStep step) => step switch
    {
        FirstSetupStep.VerifyAndActivate => Label("Pilot.FirstSetup.Step.Verify", "التحقق من المؤسسة وتفعيل مدير المؤسسة"),
        FirstSetupStep.DocumentIdentity => Label("Pilot.FirstSetup.Step.Documents", "هوية الوثائق"),
        FirstSetupStep.CalendarAndCycles => Label("Pilot.FirstSetup.Step.Calendar", "التقويم والأسلاك التعليمية"),
        FirstSetupStep.Team => Label("Pilot.FirstSetup.Step.Team", "فريق العمل"),
        FirstSetupStep.Import => Label("Pilot.FirstSetup.Step.Import", "استيراد البيانات"),
        FirstSetupStep.FinalVerification => Label("Pilot.FirstSetup.Step.Final", "التحقق النهائي"),
        FirstSetupStep.Completed => Label("Pilot.FirstSetup.CompletedTitle", "اكتمل الإعداد"),
        _ => step.ToString(),
    };

    // ---- Secret-free activation link ----

    /// <summary>
    /// Applies a secret-free activation link (<c>pencil2://activate?school=...</c>),
    /// binding the school code without manual entry. Any link carrying a secret
    /// parameter or URI fragment is rejected fail-closed without echoing input.
    /// </summary>
    public bool ApplyActivationLink(string? rawLink)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        if (!InvitationActivationLink.TryParse(rawLink, out ParsedInvitationActivationLink? parsed, out string? errorCode)
            || parsed is null)
        {
            ErrorMessage = string.Equals(errorCode, "ACTIVATION_LINK_SECRET_FORBIDDEN", StringComparison.Ordinal)
                ? Label("Pilot.FirstSetup.LinkSecretForbidden", "رابط التفعيل غير صالح لأنّه يتضمن بيانات سرية غير مسموح بها في الروابط.")
                : Label("Pilot.FirstSetup.LinkInvalid", "رابط التفعيل غير صالح.");
            return false;
        }

        if (_pinnedLoginCode is not null
            && !string.Equals(_pinnedLoginCode, parsed.LoginCode, StringComparison.Ordinal))
        {
            ErrorMessage = Label("Pilot.FirstSetup.CodePinned", "رمز المؤسسة مثبت لهذه المؤسسة. أعد بدء الإعداد لتغيير المؤسسة.");
            return false;
        }

        _isSchoolCodeSuppliedByLink = true;
        _pendingInvitationId = parsed.InvitationId;
        SetProperty(ref _loginCodeInput, parsed.LoginCode, nameof(LoginCodeInput));
        ErrorMessage = null;
        NotifyPinChanged();
        return true;
    }

    // ---- Preview / activation (no writes before a matching preview) ----

    /// <summary>
    /// Previews the invited school for the entered login code. On success the
    /// tenant + login code are pinned for the rest of the wizard; every invalid
    /// presentation (unknown, expired, revoked, consumed, wrong school) yields
    /// the one uniform Arabic error and pins nothing.
    /// </summary>
    public async Task<bool> PreviewAsync(string invitationToken, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        if (string.IsNullOrWhiteSpace(invitationToken))
        {
            ErrorMessage = Label("Pilot.FirstSetup.TokenRequired", "رمز الدعوة مطلوب.");
            return false;
        }

        string? normalized = TryNormalize(_loginCodeInput);
        if (normalized is null)
        {
            ErrorMessage = Label("Pilot.FirstSetup.CodeInvalid", "رمز المؤسسة غير صالح. أدخل الرمز كما سُلّم إليك.");
            return false;
        }

        int generation = _generation;
        string token = invitationToken.Trim();
        FirstSetupPreview? preview;
        try
        {
            preview = await _gateway.PreviewAsync(token, normalized, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsTransportUnavailable(ex) && !ct.IsCancellationRequested)
        {
            // Availability is not invalidity: a transport failure (or the
            // gateway's HTTP 503 signal) must not tell the directeur that a
            // possibly valid invitation was rejected. Nothing is pinned.
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformPreviewUnavailableLabel();
            return false;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // HttpClient timeout surfacing as cancellation of the transport,
            // not a user cancellation of this command.
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformPreviewUnavailableLabel();
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformPreviewRejectedLabel();
            return false;
        }

        if (generation != _generation)
        {
            return false; // Late response for a cleared/re-pinned wizard: discard.
        }

        if (preview is null
            || preview.TenantId == Guid.Empty
            || !string.Equals(TryNormalize(preview.LoginCode), normalized, StringComparison.Ordinal)
            || (_pendingInvitationId is { } expectedInvitationId
                && preview.InvitationId is { } actualInvitationId
                && actualInvitationId != expectedInvitationId))
        {
            _invitationToken = null;
            ErrorMessage = UniformPreviewRejectedLabel();
            return false;
        }

        _pinnedTenantId = preview.TenantId;
        _pinnedLoginCode = normalized;
        _pinnedDisplayName = preview.TenantDisplayName.Trim();
        _previewExpiresAtUtc = preview.ExpiresAtUtc;
        _invitationToken = token;
        _activationOperationId ??= Guid.NewGuid().ToString("N");
        SetProperty(ref _loginCodeInput, normalized, nameof(LoginCodeInput));
        ErrorMessage = null;
        NotifyPinChanged();
        return true;
    }

    /// <summary>
    /// Activates the pinned school with the invited directeur's chosen
    /// credentials. Reuses the one activation OperationId across retries, so a
    /// replay is the server's already-consumed-by-same-operation case and never
    /// creates a second account. The passwords are used once and not retained.
    /// </summary>
    public async Task<bool> ActivateAsync(FirstSetupActivationInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        if (_pinnedTenantId is not { } tenantId
            || _pinnedLoginCode is null
            || _invitationToken is null
            || _activationOperationId is null)
        {
            ErrorMessage = Label("Pilot.FirstSetup.PreviewFirst", "تحقق من المؤسسة أولاً قبل التفعيل.");
            return false;
        }

        string userName = (input.UserName ?? string.Empty).Trim();
        if (userName.Length == 0)
        {
            ErrorMessage = Label("Pilot.FirstSetup.DirecteurUserNameRequired", "اختر اسم مستخدم لحساب مدير المؤسسة.");
            return false;
        }

        // Retained (not secret) so the login host can prefill the first
        // sign-in after completion and a retry after a lost response keeps
        // the same directeur identity. Set before the network call.
        DirecteurUserName = userName;

        if (!string.Equals(input.Password, input.ConfirmPassword, StringComparison.Ordinal))
        {
            ErrorMessage = Label("Pilot.FirstSetup.PasswordsMismatch", "كلمتا المرور غير متطابقتين.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(input.Password) || input.Password.Length < UserAdminService.MinPasswordLength)
        {
            ErrorMessage = Label(
                "Pilot.FirstSetup.PasswordTooShort",
                $"كلمة المرور مطلوبة ({UserAdminService.MinPasswordLength} أحرف على الأقل).");
            return false;
        }

        int generation = _generation;
        string pinnedCode = _pinnedLoginCode;
        string operationId = _activationOperationId;
        string? optionalDocName = InvitationConstants.NormalizeOptionalDocumentSchoolName(
            input.DocumentSchoolName ?? _optionalDocumentSchoolName);
        FirstSetupActivationResult result;
        try
        {
            result = await _gateway.ActivateAsync(
                new FirstSetupActivationRequest(
                    _invitationToken,
                    pinnedCode,
                    new FirstSetupCredentials(
                        userName,
                        input.Password,
                        string.IsNullOrWhiteSpace(input.Email) ? null : input.Email.Trim(),
                        FullName: null,
                        DocumentSchoolName: optionalDocName),
                    operationId),
                ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsTransportUnavailable(ex) && !ct.IsCancellationRequested)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = Label("Pilot.FirstSetup.ActivationUnavailable", "تعذر الاتصال بالخادم. أعد المحاولة بنفس العملية.");
            return false;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = Label("Pilot.FirstSetup.ActivationUnavailable", "تعذر الاتصال بالخادم. أعد المحاولة بنفس العملية.");
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = Label("Pilot.FirstSetup.ActivationUnavailable", "تعذر الاتصال بالخادم. أعد المحاولة بنفس العملية.");
            return false;
        }

        if (generation != _generation
            || _pinnedTenantId != tenantId
            || !string.Equals(_pinnedLoginCode, pinnedCode, StringComparison.Ordinal))
        {
            return false; // Late response after Reset/re-pin: discard.
        }

        if (result.Outcome == FirstSetupActivationOutcome.Rejected
            || (result.TenantId is { } resultTenant && resultTenant != tenantId)
            || (result.LoginCode is not null
                && !string.Equals(TryNormalize(result.LoginCode), pinnedCode, StringComparison.Ordinal)))
        {
            ErrorMessage = UniformActivationRejectedLabel();
            return false;
        }

        // Persist the activation inside the target school before advancing locally.
        _documentSchoolName = optionalDocName ?? string.Empty;
        FirstSetupProgress candidate = BuildProgress(
            completed: [FirstSetupStep.VerifyAndActivate],
            current: FirstSetupStep.DocumentIdentity,
            importDeferred: _importDeferred,
            teamMembers: _teamMembers,
            extraOperationIds: [operationId]);
        if (!await SaveCandidateAsync(candidate, generation, ct).ConfigureAwait(true))
        {
            return false;
        }

        ApplyProgress(candidate);
        _invitationToken = null;
        _activationOperationId = null;
        NotifyPinChanged();
        CurrentStep = FirstSetupStep.DocumentIdentity;
        ActivationSucceeded?.Invoke();
        return true;
    }

    // ---- Resume ----

    /// <summary>
    /// Resumes stored progress for exactly this tenant + login code. A missing
    /// or foreign progress is rejected with the same message and leaves the
    /// current (unpinned or already pinned) state untouched.
    /// </summary>
    public async Task<bool> ResumeAsync(Guid tenantId, string loginCode, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        string? normalized = TryNormalize(loginCode);
        if (tenantId == Guid.Empty || normalized is null)
        {
            ErrorMessage = UniformResumeRejectedLabel();
            return false;
        }

        int generation = _generation;
        FirstSetupProgress? loaded;
        try
        {
            loaded = await _progressStore.LoadAsync(tenantId, normalized, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsTransportUnavailable(ex) && !ct.IsCancellationRequested)
        {
            // The store distinguishes "cannot tell" (unavailable) from
            // "nothing stored" (null -> uniform rejection below). Do not
            // collapse the first into the second: the user would be told no
            // progress exists when it was never checked.
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformResumeUnavailableLabel();
            return false;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformResumeUnavailableLabel();
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformResumeRejectedLabel();
            return false;
        }

        if (generation != _generation)
        {
            return false;
        }

        if (loaded is null || !loaded.BelongsTo(tenantId, normalized))
        {
            ErrorMessage = UniformResumeRejectedLabel();
            return false;
        }

        ApplyResumedProgress(loaded);
        return true;
    }

    /// <summary>
    /// Resumes stored progress for exactly this normalized login code when the
    /// tenant id is not known locally (pre-sign-in interruption after preview
    /// gave the client the tenant id only in memory; the login host may also
    /// know just the entered code). The store resolves the school from the
    /// pinned code header alone and fails closed when it cannot; the loaded
    /// progress must belong to the requested code and its tenant identity
    /// becomes the pin. A foreign or missing progress is rejected with the
    /// same uniform message and leaves state untouched.
    /// </summary>
    public async Task<bool> ResumeByLoginCodeAsync(string loginCode, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        string? normalized = TryNormalize(loginCode);
        if (normalized is null)
        {
            ErrorMessage = UniformResumeRejectedLabel();
            return false;
        }

        int generation = _generation;
        FirstSetupProgress? loaded;
        try
        {
            loaded = await _progressStore.LoadByLoginCodeAsync(normalized, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsTransportUnavailable(ex) && !ct.IsCancellationRequested)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformResumeUnavailableLabel();
            return false;
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformResumeUnavailableLabel();
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = UniformResumeRejectedLabel();
            return false;
        }

        if (generation != _generation)
        {
            return false;
        }

        if (loaded is null || !loaded.BelongsTo(loaded.TenantId, normalized))
        {
            ErrorMessage = UniformResumeRejectedLabel();
            return false;
        }

        ApplyResumedProgress(loaded);
        return true;
    }

    private void ApplyResumedProgress(FirstSetupProgress loaded)
    {
        _pinnedTenantId = loaded.TenantId;
        _pinnedLoginCode = loaded.LoginCode;
        // Progress carries no preview display name; fall back to the document
        // school name saved with the progress so a resumed wizard still shows
        // the school in Arabic instead of a blank label.
        _pinnedDisplayName = string.IsNullOrWhiteSpace(loaded.DocumentSchoolName)
            ? null
            : loaded.DocumentSchoolName.Trim();
        _previewExpiresAtUtc = null;
        _invitationToken = null;
        _activationOperationId = null;
        _pendingTeamOperationId = null;
        _pendingTeamKey = null;
        SetProperty(ref _loginCodeInput, loaded.LoginCode, nameof(LoginCodeInput));
        ApplyProgress(loaded);
        NotifyPinChanged();
        HasProgressConflict = false;
        ErrorMessage = null;
    }

    // ---- Ordered step completion (OperationId-idempotent) ----

    public Task<bool> CompleteCurrentStepAsync(string operationId, CancellationToken ct = default) =>
        CompleteStepAsync(_currentStep, operationId, ct);

    /// <summary>
    /// Completes <paramref name="step"/> only when it is the current step (or an
    /// already-completed revisit). Future steps are rejected out of order.
    /// Replaying an already-recorded <paramref name="operationId"/> is a no-op
    /// success. Progress is persisted before local state advances.
    /// </summary>
    public async Task<bool> CompleteStepAsync(FirstSetupStep step, string operationId, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        if (_pinnedTenantId is null || _pinnedLoginCode is null)
        {
            ErrorMessage = Label("Pilot.FirstSetup.PreviewFirst", "تحقق من المؤسسة أولاً قبل التفعيل.");
            return false;
        }

        string resolvedOperationId = string.IsNullOrWhiteSpace(operationId)
            ? Guid.NewGuid().ToString("N")
            : operationId.Trim();
        if (_recordedOperationIds.Contains(resolvedOperationId))
        {
            ErrorMessage = null;
            return true; // Duplicate step recording: idempotent no-op.
        }

        if (step is FirstSetupStep.VerifyAndActivate or FirstSetupStep.Completed)
        {
            ErrorMessage = Label("Pilot.FirstSetup.StepViaActivation", "هذه الخطوة تتم عبر التحقق والتفعيل، لا عبر إكمال عادي.");
            return false;
        }

        if (!_completedSteps.Contains(step) && step != _currentStep)
        {
            ErrorMessage = Label("Pilot.FirstSetup.OutOfOrder", "أكمل الخطوات بالترتيب. لا يمكن تخطي خطوة أمامية.");
            return false;
        }

        if (step == FirstSetupStep.Import && !_importDeferred && !HasApprovedImportRecorded())
        {
            ErrorMessage = Label("Pilot.FirstSetup.ImportExplicitChoice", "اختر صراحة: تأجيل الاستيراد، أو تسجيل الاستيراد المعتمد.");
            return false;
        }

        if (!ValidateStepFields(step))
        {
            return false;
        }

        int generation = _generation;
        bool revisiting = _completedSteps.Contains(step);
        List<FirstSetupStep> completed = _completedSteps.Contains(step)
            ? [.. _completedSteps]
            : [.. _completedSteps, step];
        FirstSetupStep nextCurrent = revisiting ? _currentStep : NextUnfinished(completed);

        if (step == FirstSetupStep.FinalVerification)
        {
            nextCurrent = FirstSetupStep.Completed;
        }

        FirstSetupProgress candidate = BuildProgress(
            completed,
            nextCurrent,
            _importDeferred,
            _teamMembers,
            extraOperationIds: [resolvedOperationId]);
        if (!await SaveCandidateAsync(candidate, generation, ct).ConfigureAwait(true))
        {
            return false;
        }

        ApplyProgress(candidate);
        CurrentStep = nextCurrent;
        ErrorMessage = null;
        if (step == FirstSetupStep.FinalVerification)
        {
            WizardCompleted?.Invoke();
        }

        return true;
    }

    /// <summary>Explicitly defers the import step. Deferring approves no import and keeps the last approved result untouched.</summary>
    public async Task<bool> DeferImportAsync(string operationId, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        if (_pinnedTenantId is null || _pinnedLoginCode is null)
        {
            ErrorMessage = Label("Pilot.FirstSetup.PreviewFirst", "تحقق من المؤسسة أولاً قبل التفعيل.");
            return false;
        }

        string resolvedOperationId = string.IsNullOrWhiteSpace(operationId)
            ? Guid.NewGuid().ToString("N")
            : operationId.Trim();
        if (_recordedOperationIds.Contains(resolvedOperationId))
        {
            ErrorMessage = null;
            return true;
        }

        if (_currentStep != FirstSetupStep.Import && !_completedSteps.Contains(FirstSetupStep.Import))
        {
            ErrorMessage = Label("Pilot.FirstSetup.OutOfOrder", "أكمل الخطوات بالترتيب. لا يمكن تخطي خطوة أمامية.");
            return false;
        }

        int generation = _generation;
        List<FirstSetupStep> completed = _completedSteps.Contains(FirstSetupStep.Import)
            ? [.. _completedSteps]
            : [.. _completedSteps, FirstSetupStep.Import];
        FirstSetupStep nextCurrent = _currentStep == FirstSetupStep.Import
            ? FirstSetupStep.FinalVerification
            : _currentStep;
        FirstSetupProgress candidate = BuildProgress(
            completed,
            nextCurrent,
            importDeferred: true,
            _teamMembers,
            extraOperationIds: [resolvedOperationId]);
        if (!await SaveCandidateAsync(candidate, generation, ct).ConfigureAwait(true))
        {
            return false;
        }

        ApplyProgress(candidate);
        CurrentStep = nextCurrent;
        ErrorMessage = null;
        return true;
    }

    /// <summary>
    /// Records an already-approved import operation exactly once. Repeating the
    /// same import operation id is an idempotent no-op (no double approval).
    /// </summary>
    public async Task<bool> RecordApprovedImportAsync(string importOperationId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(importOperationId);
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        if (_pinnedTenantId is null || _pinnedLoginCode is null)
        {
            ErrorMessage = Label("Pilot.FirstSetup.PreviewFirst", "تحقق من المؤسسة أولاً قبل التفعيل.");
            return false;
        }

        string resolvedOperationId = importOperationId.Trim();
        if (_recordedOperationIds.Contains(resolvedOperationId))
        {
            ErrorMessage = null;
            return true;
        }

        bool atImportStep = _currentStep == FirstSetupStep.Import;
        bool recoveringDeferral = _importDeferred && _currentStep == FirstSetupStep.FinalVerification;
        if (!atImportStep && !recoveringDeferral)
        {
            ErrorMessage = Label("Pilot.FirstSetup.OutOfOrder", "أكمل الخطوات بالترتيب. لا يمكن تخطي خطوة أمامية.");
            return false;
        }

        int generation = _generation;
        List<FirstSetupStep> completed = _completedSteps.Contains(FirstSetupStep.Import)
            ? [.. _completedSteps]
            : [.. _completedSteps, FirstSetupStep.Import];
        FirstSetupStep nextCurrent = atImportStep
            ? NextUnfinished(completed)
            : _currentStep;
        FirstSetupProgress candidate = BuildProgress(
            completed,
            nextCurrent,
            importDeferred: false,
            _teamMembers,
            extraOperationIds: [resolvedOperationId]);
        if (!await SaveCandidateAsync(candidate, generation, ct).ConfigureAwait(true))
        {
            return false;
        }

        ApplyProgress(candidate);
        CurrentStep = nextCurrent;
        ErrorMessage = null;
        return true;
    }

    // ---- Team (recorded members only; account creation stays with user admin) ----

    /// <summary>
    /// Records one team member under an explicit operation id. Replaying the
    /// same operation id (or resuming from stored progress) never duplicates
    /// the member — this is the wizard-side half of "resume without duplicate
    /// users"; real account creation must reuse the same operation id in the
    /// school database (coordinator seam, see report).
    /// </summary>
    public async Task<bool> AddTeamMemberAsync(
        string fullName, string userName, string role, string operationId, CancellationToken ct = default)
    {
        if (!IsEnabled)
        {
            ErrorMessage = DisabledLabel();
            return false;
        }

        ArgumentNullException.ThrowIfNull(operationId);
        string trimmedOperationId = operationId.Trim();
        if (trimmedOperationId.Length > 0
            && (_recordedOperationIds.Contains(trimmedOperationId)
                || _teamMembers.Any(member => string.Equals(member.OperationId, trimmedOperationId, StringComparison.Ordinal))))
        {
            ErrorMessage = null;
            return true; // Already recorded: idempotent no-op.
        }

        if (_pinnedTenantId is null || _pinnedLoginCode is null)
        {
            ErrorMessage = Label("Pilot.FirstSetup.PreviewFirst", "تحقق من المؤسسة أولاً قبل التفعيل.");
            return false;
        }

        if (_currentStep != FirstSetupStep.Team && !_completedSteps.Contains(FirstSetupStep.Team))
        {
            ErrorMessage = Label("Pilot.FirstSetup.OutOfOrder", "أكمل الخطوات بالترتيب. لا يمكن تخطي خطوة أمامية.");
            return false;
        }

        string trimmedFullName = (fullName ?? string.Empty).Trim();
        string trimmedUserName = (userName ?? string.Empty).Trim();
        if (trimmedFullName.Length == 0 || trimmedUserName.Length == 0)
        {
            ErrorMessage = Label("Pilot.FirstSetup.TeamFieldsRequired", "الاسم الكامل واسم المستخدم مطلوبان لفريق العمل.");
            return false;
        }

        string? canonicalRole = Roles.Normalize(role);
        if (canonicalRole is null || string.Equals(canonicalRole, Roles.Directeur, StringComparison.Ordinal))
        {
            ErrorMessage = Label("Pilot.FirstSetup.TeamRoleInvalid", "اختر دوراً من أدوار فريق العمل: الناظر أو الحارس العام أو المختص.");
            return false;
        }

        // Wave 9 retry-after-lost-response binding: the window command passes
        // an empty operation id. Resolve one pending id per exact
        // (full name, user name, role) attempt and reuse it until the member
        // is recorded, so retrying after the save response was lost rewrites
        // the same single member instead of adding a duplicate. An explicit
        // operation id (tests / future host drivers) is used verbatim.
        string resolvedOperationId;
        if (trimmedOperationId.Length > 0)
        {
            resolvedOperationId = trimmedOperationId;
        }
        else
        {
            string pendingKey = $"{trimmedFullName}\n{trimmedUserName}\n{canonicalRole}";
            if (!string.Equals(_pendingTeamKey, pendingKey, StringComparison.Ordinal)
                || _pendingTeamOperationId is null)
            {
                _pendingTeamKey = pendingKey;
                _pendingTeamOperationId = Guid.NewGuid().ToString("N");
            }

            resolvedOperationId = _pendingTeamOperationId;
        }

        if (_recordedOperationIds.Contains(resolvedOperationId)
            || _teamMembers.Any(member => string.Equals(member.OperationId, resolvedOperationId, StringComparison.Ordinal)))
        {
            ClearPendingTeamOperation(resolvedOperationId);
            ErrorMessage = null;
            return true; // Pending attempt already recorded (e.g. after resume): no duplicate.
        }

        var member = new FirstSetupTeamMember(trimmedFullName, trimmedUserName, canonicalRole, resolvedOperationId);
        List<FirstSetupTeamMember> members = [.. _teamMembers, member];
        FirstSetupProgress candidate = BuildProgress(
            _completedSteps,
            _currentStep,
            _importDeferred,
            members,
            extraOperationIds: [resolvedOperationId]);
        int generation = _generation;
        if (!await SaveCandidateAsync(candidate, generation, ct).ConfigureAwait(true))
        {
            return false; // Pending id retained: the retry reuses it.
        }

        ApplyProgress(candidate);
        // The member is recorded; leaving the typed fields in place invites
        // an apparent duplicate add (the idempotency guard hides it, which
        // reads as "nothing happened"). Clear the entry fields, keep the role.
        NewTeamFullName = string.Empty;
        NewTeamUserName = string.Empty;
        ClearPendingTeamOperation(resolvedOperationId);
        ErrorMessage = null;
        return true;
    }

    private void ClearPendingTeamOperation(string operationId)
    {
        if (string.Equals(_pendingTeamOperationId, operationId, StringComparison.Ordinal))
        {
            _pendingTeamOperationId = null;
            _pendingTeamKey = null;
        }
    }

    /// <summary>Navigates back to the DocumentIdentity step so the director can complete the optional document name manually.</summary>
    public bool EditDocumentIdentityManually()
    {
        if (!_completedSteps.Contains(FirstSetupStep.VerifyAndActivate)
            || _currentStep == FirstSetupStep.Completed)
        {
            return false;
        }

        ErrorMessage = null;
        CurrentStep = FirstSetupStep.DocumentIdentity;
        return true;
    }

    /// <summary>Navigates to the Import step when already past Team so the director can complete setup via an import file.</summary>
    public bool GoToImportStep()
    {
        if (!_completedSteps.Contains(FirstSetupStep.VerifyAndActivate)
            || _currentStep is FirstSetupStep.VerifyAndActivate or FirstSetupStep.Completed
            || (!_completedSteps.Contains(FirstSetupStep.Team) && _currentStep < FirstSetupStep.Import))
        {
            return false;
        }

        ErrorMessage = null;
        CurrentStep = FirstSetupStep.Import;
        return true;
    }

    /// <summary>Explicitly clears the pin and all local wizard state (the server-side progress of the previous school is untouched). This is the only way to switch school.</summary>
    public void Reset()
    {
        _generation++;
        _pinnedTenantId = null;
        _pinnedLoginCode = null;
        _pinnedDisplayName = null;
        _previewExpiresAtUtc = null;
        _invitationToken = null;
        _activationOperationId = null;
        _isSchoolCodeSuppliedByLink = false;
        _pendingInvitationId = null;
        _completedSteps = [];
        _recordedOperationIds = new HashSet<string>(StringComparer.Ordinal);
        _teamMembers = [];
        _importDeferred = false;
        _optionalDocumentSchoolName = string.Empty;
        _documentAcademy = string.Empty;
        _documentDirectorate = string.Empty;
        _documentSchoolName = string.Empty;
        _documentCommune = string.Empty;
        _documentDirectorName = string.Empty;
        _currentSchoolYear = string.Empty;
        _isPrimaryCycleSelected = false;
        _isCollegialCycleSelected = false;
        _isQualifiantCycleSelected = false;
        _newTeamFullName = string.Empty;
        _newTeamUserName = string.Empty;
        _selectedTeamRole = null;
        _pendingTeamOperationId = null;
        _pendingTeamKey = null;
        HasProgressConflict = false;
        ErrorMessage = null;
        CurrentStep = FirstSetupStep.VerifyAndActivate;
        NotifyPinChanged();
        NotifyFormChanged();
        OnPropertyChanged(nameof(CompletedSteps));
        OnPropertyChanged(nameof(TeamMembers));
    }

    public override void Dispose()
    {
        _generation++; // Any in-flight response is now stale and discarded.
        base.Dispose();
    }

    // ---- Internals ----

    private async Task<bool> SaveCandidateAsync(FirstSetupProgress candidate, int generation, CancellationToken ct)
    {
        try
        {
            await _progressStore.SaveAsync(candidate, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FirstSetupProgressStoreConflictException ex)
        {
            // Wave-10 distinct 409 handling: the stored progress changed
            // under this wizard's edits. Nothing is applied, the wizard does
            // not advance, and every field the user just typed stays on
            // screen (the candidate snapshot is discarded, the live fields
            // are not). The error is reported and shown, never swallowed;
            // recorded operation ids are unchanged, so the same operation
            // can be retried after an explicit resume/reload instead of
            // silently overwriting the other writer's progress.
            if (generation != _generation) { return false; }
            ReportError(ex);
            HasProgressConflict = true;
            ErrorMessage = Label(
                "Pilot.FirstSetup.SaveConflict",
                "تغيّر تقدم الإعداد من مصدر آخر قبل الحفظ. لم يُحفظ تعديلك بعد، لكنه ما يزال على الشاشة كما أدخلته. استأنف التقدم المحفوظ أولاً ثم أعد إدخال تعديلك.");
            return false;
        }
        catch (BusinessRuleException ex)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = Label("Pilot.FirstSetup.SaveRejected", "تعذر حفظ تقدم الإعداد لهذه المؤسسة.");
            return false;
        }
        catch (Exception ex)
        {
            if (generation != _generation) { return false; }
            ReportError(ex);
            ErrorMessage = Label("Pilot.FirstSetup.SaveUnavailable", "تعذر حفظ تقدم الإعداد. أعد المحاولة.");
            return false;
        }

        if (generation == _generation)
        {
            HasProgressConflict = false;
        }

        return generation == _generation;
    }

    private FirstSetupProgress BuildProgress(
        IEnumerable<FirstSetupStep> completed,
        FirstSetupStep current,
        bool importDeferred,
        IReadOnlyList<FirstSetupTeamMember> teamMembers,
        IReadOnlyList<string> extraOperationIds)
    {
        HashSet<string> recorded = new(_recordedOperationIds, StringComparer.Ordinal);
        foreach (string operationId in extraOperationIds)
        {
            recorded.Add(operationId.Trim());
        }

        return new FirstSetupProgress(
            _pinnedTenantId ?? throw new InvalidOperationException("A pinned tenant is required."),
            _pinnedLoginCode ?? throw new InvalidOperationException("A pinned login code is required."),
            current,
            completed,
            recorded,
            importDeferred,
            teamMembers,
            _clock.GetUtcNow())
        {
            DocumentAcademy = _documentAcademy.Trim(),
            DocumentDirectorate = _documentDirectorate.Trim(),
            DocumentSchoolName = InvitationConstants.NormalizeOptionalDocumentSchoolName(_documentSchoolName) ?? string.Empty,
            DocumentCommune = _documentCommune.Trim(),
            DocumentDirectorName = _documentDirectorName.Trim(),
            // Validation accepts Arabic-Indic/Persian digits via
            // NormalizeDigits; persist the same normalized form (wave 11).
            CurrentSchoolYear = NormalizeDigits(_currentSchoolYear.Trim()),
            SelectedCycleCodes = SelectedCycleCodes,
        };
    }

    private void ApplyProgress(FirstSetupProgress progress)
    {
        _completedSteps = progress.CompletedSteps.ToList();
        _recordedOperationIds = new HashSet<string>(progress.RecordedOperationIds, StringComparer.Ordinal);
        _teamMembers = progress.TeamMembers.ToList();
        _importDeferred = progress.ImportDeferred;
        _documentAcademy = progress.DocumentAcademy;
        _documentDirectorate = progress.DocumentDirectorate;
        _documentSchoolName = InvitationConstants.NormalizeOptionalDocumentSchoolName(progress.DocumentSchoolName) ?? string.Empty;
        _optionalDocumentSchoolName = _documentSchoolName;
        _documentCommune = progress.DocumentCommune;
        _documentDirectorName = progress.DocumentDirectorName;
        _currentSchoolYear = progress.CurrentSchoolYear;
        _isPrimaryCycleSelected = progress.SelectedCycleCodes.Contains(CycleCodes.Primary);
        _isCollegialCycleSelected = progress.SelectedCycleCodes.Contains(CycleCodes.Collegial);
        _isQualifiantCycleSelected = progress.SelectedCycleCodes.Contains(CycleCodes.Qualifiant);
        _currentStep = progress.CurrentStep;
        NotifyStepChanged();
        NotifyFormChanged();
        OnPropertyChanged(nameof(CompletedSteps));
        OnPropertyChanged(nameof(TeamMembers));
        OnPropertyChanged(nameof(ImportDeferred));
    }

    private bool ValidateStepFields(FirstSetupStep step)
    {
        switch (step)
        {
            case FirstSetupStep.DocumentIdentity:
                if (string.IsNullOrWhiteSpace(_documentAcademy)
                    || string.IsNullOrWhiteSpace(_documentDirectorate))
                {
                    ErrorMessage = Label("Pilot.FirstSetup.DocumentsRequired", "الأكاديمية والمديرية مطلوبتان لهوية الوثائق.");
                    return false;
                }

                return true;
            case FirstSetupStep.CalendarAndCycles:
                if (!IsValidSchoolYear(_currentSchoolYear))
                {
                    ErrorMessage = Label("Pilot.FirstSetup.SchoolYearInvalid", "أدخل السنة الدراسية الحالية بصيغة مثل 2026/2027.");
                    return false;
                }

                if (SelectedCycleCodes.Count == 0)
                {
                    ErrorMessage = Label("Pilot.FirstSetup.CycleRequired", "اختر سلكاً تعليمياً واحداً على الأقل.");
                    return false;
                }

                return true;
            default:
                return true;
        }
    }

    private bool HasApprovedImportRecorded() =>
        _completedSteps.Contains(FirstSetupStep.Import) && !_importDeferred;

    private static FirstSetupStep NextUnfinished(IReadOnlyCollection<FirstSetupStep> completed)
    {
        foreach (FirstSetupStep step in OrderedSteps)
        {
            if (!completed.Contains(step))
            {
                return step;
            }
        }

        return FirstSetupStep.FinalVerification;
    }

    private static bool IsValidSchoolYear(string? value)
    {
        string trimmed = NormalizeDigits(value?.Trim() ?? string.Empty);
        if (trimmed.Length != 9 || trimmed[4] != '/')
        {
            return false;
        }

        return trimmed[..4].All(char.IsAsciiDigit) && trimmed[5..].All(char.IsAsciiDigit);
    }

    private static string NormalizeDigits(string value)
    {
        char[] chars = value.ToCharArray();
        for (int index = 0; index < chars.Length; index++)
        {
            char current = chars[index];
            if (current is >= '\u0660' and <= '\u0669')
            {
                chars[index] = (char)('0' + (current - '\u0660'));
            }
            else if (current is >= '\u06F0' and <= '\u06F9')
            {
                chars[index] = (char)('0' + (current - '\u06F0'));
            }
        }

        return new string(chars);
    }

    private static string? TryNormalize(string? loginCode)
    {
        try
        {
            return string.IsNullOrWhiteSpace(loginCode) ? null : LoginCode.Normalize(loginCode);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private void NotifyStepChanged()
    {
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(StepProgressLabel));
        OnPropertyChanged(nameof(IsVerifyStep));
        OnPropertyChanged(nameof(IsDocumentIdentityStep));
        OnPropertyChanged(nameof(IsCalendarStep));
        OnPropertyChanged(nameof(IsTeamStep));
        OnPropertyChanged(nameof(IsImportStep));
        OnPropertyChanged(nameof(IsFinalStep));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(FinalSummaryLabel));
        OnPropertyChanged(nameof(IsDocumentSchoolNameUnspecified));
        OnPropertyChanged(nameof(DocumentSchoolNameDisplayLabel));
    }

    private void NotifyPinChanged()
    {
        OnPropertyChanged(nameof(PinnedLoginCode));
        OnPropertyChanged(nameof(PinnedTenantDisplayName));
        OnPropertyChanged(nameof(PinnedSchoolLabel));
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(HasPin));
        OnPropertyChanged(nameof(IsSchoolCodeSuppliedByLink));
        OnPropertyChanged(nameof(ShowManualLoginCodeInput));
        OnPropertyChanged(nameof(ResolvedLinkSchoolLabel));
        OnPropertyChanged(nameof(PreviewExpiresAtUtc));
        OnPropertyChanged(nameof(PreviewExpiresLabel));
    }

    private void NotifyFormChanged()
    {
        OnPropertyChanged(nameof(OptionalDocumentSchoolName));
        OnPropertyChanged(nameof(DocumentAcademy));
        OnPropertyChanged(nameof(DocumentDirectorate));
        OnPropertyChanged(nameof(DocumentSchoolName));
        OnPropertyChanged(nameof(IsDocumentSchoolNameUnspecified));
        OnPropertyChanged(nameof(DocumentSchoolNameDisplayLabel));
        OnPropertyChanged(nameof(DocumentCommune));
        OnPropertyChanged(nameof(DocumentDirectorName));
        OnPropertyChanged(nameof(CurrentSchoolYear));
        OnPropertyChanged(nameof(IsPrimaryCycleSelected));
        OnPropertyChanged(nameof(IsCollegialCycleSelected));
        OnPropertyChanged(nameof(IsQualifiantCycleSelected));
        OnPropertyChanged(nameof(NewTeamFullName));
        OnPropertyChanged(nameof(NewTeamUserName));
        OnPropertyChanged(nameof(SelectedTeamRole));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(ErrorMessage))
        {
            OnPropertyChanged(nameof(HasError));
        }
    }

    private string Label(string key, string fallback)
    {
        if (_localizer is not null
            && _localizer.TryGetString(key, out string? value)
            && !string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return fallback;
    }

    private string DisabledLabel() =>
        Label("Pilot.FirstSetup.Disabled", "إعداد المؤسسة الجديدة غير مفعّل في هذا الإصدار.");

    /// <summary>
    /// True for failures that say nothing about the invitation or the stored
    /// progress: the progress store's unavailable signal, the gateway's
    /// unavailable signal (patch 01b), or a raw transport exception from a
    /// test double. User cancellation is excluded by the catch filters.
    /// </summary>
    private static bool IsTransportUnavailable(Exception ex) =>
        ex is FirstSetupProgressStoreUnavailableException
        || ex is FirstSetupGatewayUnavailableException
        || ex is HttpRequestException;

    private string UniformPreviewUnavailableLabel() =>
        Label("Pilot.FirstSetup.PreviewUnavailable", "تعذر الاتصال بالخادم للتحقق من رمز الدعوة. لم تُرفض الدعوة؛ تحقق من الاتصال ثم أعد المحاولة.");

    private string UniformResumeUnavailableLabel() =>
        Label("Pilot.FirstSetup.ResumeUnavailable", "تعذر الاتصال بالخادم لاستئناف التقدم المحفوظ. لم يُفقد شيء ولم يُرفض؛ تحقق من الاتصال ثم أعد المحاولة.");

    private string UniformPreviewRejectedLabel() =>
        Label("Pilot.FirstSetup.PreviewRejected", "رمز الدعوة غير صالح أو منتهٍ، أو المؤسسة غير مطابقة. تحقق من الرمزين وحاول مجدداً.");

    private string UniformActivationRejectedLabel() =>
        Label("Pilot.FirstSetup.ActivationRejected", "تعذر تفعيل المؤسسة بهذه البيانات. تحقق من رمز الدعوة واسم المستخدم وكلمة المرور وحاول مجدداً.");

    private string UniformResumeRejectedLabel() =>
        Label("Pilot.FirstSetup.ResumeRejected", "لا يوجد تقدم إعداد محفوظ لهذه المؤسسة.");
}
