using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.ImportCenter.SchoolProfiles;

namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// Stage-13 director journeys hosted inside the login window: create a
/// personal director account, verify the contact, sign in with the personal
/// token, apply for a new/existing school (from an inspected file and/or
/// manual entry), submit/track personal subscription requests, redeem a
/// one-time invitation, verify a school request's status, open an entitled
/// assignment into the normal pilot sign-in, request a transfer, open /
/// review a trial workspace, and — after sign-in, before school entry — discover,
/// preview and explicitly confirm migration of trial work into the paid destination
/// with a per-conflict review. This view-model is deliberately separate from
/// the school <c>LoginViewModel</c>: a personal sign-in never creates a school
/// session by itself, and neither token (director bearer or school session)
/// is ever written to the remembered-login stores — both stay in memory only.
/// Opening an assignment is the single controlled crossing: the server mints
/// a school session for the assignment's tenant, the pilot identity is fetched
/// from <c>/auth/me</c> with that token, both server statements must agree
/// (tenant, school code, access generation, local user), and only then is the
/// verified result handed to the login window for the ordinary pilot session
/// setup. There is no local fallback if any check fails. All user-facing text
/// is inline Arabic, matching the surrounding login window; moving these
/// strings into the ar/fr resources is a parent follow-up.
/// </summary>
public sealed partial class DirectorLicensingViewModel : PageViewModel
{
    private readonly IDirectorLicensingClient _client;
    private readonly IDirectorSchoolIdentityFileInspector _fileInspector;
    private readonly Dictionary<string, (string Key, string Display)> _identityEvidence = new(StringComparer.Ordinal);
    private readonly Func<Uri?>? _serverUriProvider;
    private readonly Uri? _fixedServerUri;
    private readonly Func<string?>? _officeBindingHeaderProvider;
    private readonly Func<string?>? _boundSchoolCodeProvider;

    private string _fullName = string.Empty;
    private string _contact = string.Empty;
    private string _verificationCode = string.Empty;
    private string _schoolCode = string.Empty;
    private string _schoolName = string.Empty;
    private string _academy = string.Empty;
    private string _directorate = string.Empty;
    private string _commune = string.Empty;
    private bool _isNewSchool = true;
    private bool _isPurchase = true;
    private bool _cyclePrimary;
    private bool _cycleCollegial;
    private bool _cycleQualifiant;
    private bool _isSignedIn;
    private bool _isCapabilityConfirmed;
    private bool _trialSchoolSessions;
    private DirectorSchoolRequestDetailResponse? _correction;
    private IReadOnlyList<DirectorSubscriptionRequestItem> _subscriptions = [];
    private int _selectedSubscription = -1;
    public int SelectedSubscription
    {
        get => _selectedSubscription;
        set => SetProperty(ref _selectedSubscription, value);
    }

    public bool IsCorrectingSchool => _correction is not null;
    public bool TrialSchoolSessions
    {
        get => _trialSchoolSessions;
        private set => SetProperty(ref _trialSchoolSessions, value);
    }
    private string? _statusMessage;
    private string? _errorMessage;
    private string? _directorToken;
    private string? _pendingSubscriptionIdempotencyKey;
    private string _assignmentIdText = string.Empty;
    private string _schoolRequestIdText = string.Empty;
    private string _transferIdText = string.Empty;
    private string _targetTenantIdText = string.Empty;
    private string _transferReason = string.Empty;
    private string _trialWorkspaceIdText = string.Empty;
    private string _trialTenantIdText = string.Empty;
    private string _trialReviewIdText = string.Empty;
    private string _trialReason = string.Empty;
    private string? _lastSchoolRequestSchoolCode;
    private DirectorTrialWorkspaceDiscoveryResponse? _discoveredTrialWorkspace;
    private DirectorTrialMergePreviewResponse? _trialMergePreview;
    private Guid? _pendingTrialMergeOperationId;
    private bool _trialMergeConfirmed;
    private bool _trialMergeCommitOutcomeUnknown;
    private string _trialMergeDiscoveryLine = string.Empty;
    private string _trialMergeSummaryLine = string.Empty;

    public DirectorLicensingViewModel(
        ICommandErrorSink errors,
        IDirectorLicensingClient client,
        IDirectorSchoolIdentityFileInspector fileInspector,
        Func<Uri?>? serverUriProvider = null,
        Uri? serverUri = null,
        Func<string?>? officeBindingHeaderProvider = null,
        Func<string?>? boundSchoolCodeProvider = null,
        Services.ILocalizer? localizer = null)
        : base(errors)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _fileInspector = fileInspector ?? throw new ArgumentNullException(nameof(fileInspector));
        _serverUriProvider = serverUriProvider;
        _fixedServerUri = serverUri;
        _officeBindingHeaderProvider = officeBindingHeaderProvider;
        _boundSchoolCodeProvider = boundSchoolCodeProvider;
        _labels = localizer ?? new Services.ResxLocalizer();

        RegisterCommand = GuardedCommand<string>((password, ct) =>
            RegisterAsync(password, ct));
        VerifyCommand = GuardedCommand(ct => VerifyContactAsync(ct));
        LoginCommand = GuardedCommand<string>((password, ct) =>
            DirectorLoginAsync(password, ct));
        CreateSchoolRequestCommand = GuardedCommand(ct => CreateSchoolRequestAsync(ct));
        ResubmitSchoolCommand = GuardedCommand(ct => SendSchoolAsync(true, ct));
        ResubmitSubscriptionCommand = GuardedCommand(ct => ResubmitSubscriptionAsync(ct));
        CreateSubscriptionRequestCommand = GuardedCommand(ct => CreateSubscriptionRequestAsync(ct));
        RefreshSubscriptionsCommand = GuardedCommand(ct => RefreshSubscriptionsAsync(ct));
        RedeemInvitationCommand = GuardedCommand<string>((code, ct) =>
            RedeemInvitationAsync(code, ct));
        RefreshSchoolRequestCommand = GuardedCommand(ct => RefreshSchoolRequestAsync(ct));
        OpenAssignmentCommand = GuardedCommand(ct => OpenAssignmentIntoPilotAsync(ct));
        FindAssignmentCommand = GuardedCommand(ct => FindAssignmentAsync(ct));
        CreateTransferCommand = GuardedCommand(ct => CreateTransferAsync(ct));
        RefreshTransferCommand = GuardedCommand(ct => RefreshTransferAsync(ct));
        OpenTrialWorkspaceCommand = GuardedCommand(ct => OpenTrialWorkspaceAsync(ct));
        CreateTrialReviewCommand = GuardedCommand(ct => CreateTrialReviewAsync(ct));
        RefreshTrialReviewCommand = GuardedCommand(ct => RefreshTrialReviewAsync(ct));
        DiscoverTrialWorkspaceCommand = GuardedCommand(ct => DiscoverTrialWorkspaceAsync(ct));
        PreviewTrialMergeCommand = GuardedCommand(ct => PreviewTrialMergeAsync(ct));
        CommitTrialMergeCommand = GuardedCommand(ct => CommitTrialMergeAsync(ct));
        CancelTrialMergeCommand = GuardedSyncCommand(() => CancelTrialMerge());
    }

    public IAsyncRelayCommand<string> RegisterCommand { get; }

    public IAsyncRelayCommand VerifyCommand { get; }

    public IAsyncRelayCommand<string> LoginCommand { get; }

    public IAsyncRelayCommand CreateSchoolRequestCommand { get; }

    public IAsyncRelayCommand ResubmitSchoolCommand { get; }
    public IAsyncRelayCommand ResubmitSubscriptionCommand { get; }

    public IAsyncRelayCommand CreateSubscriptionRequestCommand { get; }

    public IAsyncRelayCommand RefreshSubscriptionsCommand { get; }

    public IAsyncRelayCommand<string> RedeemInvitationCommand { get; }

    public IAsyncRelayCommand RefreshSchoolRequestCommand { get; }

    public IAsyncRelayCommand OpenAssignmentCommand { get; }

    public IAsyncRelayCommand FindAssignmentCommand { get; }

    public async Task<bool> FindAssignmentAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? uri) || !TryRequireDirectorToken() || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        LastAssignmentId = null;
        AssignmentIdText = string.Empty;
        try
        {
            string token = _directorToken!;
            DirectorAssignmentList list = await _client.ListAssignmentsAsync(uri!, token, ct).ConfigureAwait(true);
            if (_directorToken != token)
            {
                return false;
            }

            var current = list.Items.Where(item => item.Status is "Active" or "Ending").ToArray();
            DirectorAssignmentItem? selected = current.Length == 1 ? current[0] :
                list.Items.Count == 1 && list.Items[0].Status == "Verified" ? list.Items[0] : null;
            if (selected is null || selected.Id == Guid.Empty)
            {
                ErrorMessage = list.Items.Count == 0 ? "لم يُعثر على تكليف حالي." : "لديك أكثر من تكليف قيد المراجعة. أدخل رقم التكليف المطلوب.";
                return false;
            }

            // The official identifier is not the routing login code of a bound workstation.
            _lastSchoolRequestSchoolCode = null;
            LastAssignmentId = selected.Id;
            AssignmentIdText = selected.Id.ToString("D");
            StatusMessage = selected.Status == "Verified"
                ? $"تكليف {selected.SchoolName} في انتظار التفعيل."
                : $"تم العثور على تكليفك في {selected.SchoolName}.";
            return true;
        }
        catch (Pencil2ApiException ex)
        {
            ClearDirectorSessionIfUnauthorized(ex);
            ErrorMessage = DescribeApiError(ex);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && HandleClientError(ex))
        {
            return false;
        }
    }

    public IAsyncRelayCommand CreateTransferCommand { get; }

    public IAsyncRelayCommand RefreshTransferCommand { get; }

    public IAsyncRelayCommand OpenTrialWorkspaceCommand { get; }

    public IAsyncRelayCommand CreateTrialReviewCommand { get; }

    public IAsyncRelayCommand RefreshTrialReviewCommand { get; }

    public IAsyncRelayCommand DiscoverTrialWorkspaceCommand { get; }

    public IAsyncRelayCommand PreviewTrialMergeCommand { get; }

    public IAsyncRelayCommand CommitTrialMergeCommand { get; }

    public IRelayCommand CancelTrialMergeCommand { get; }

    /// <summary>
    /// Raised once an entitled assignment was opened and its pilot identity verified
    /// against the open response. The login window owns the pilot session and feeds
    /// the payload into the normal establishment path; this view-model never touches
    /// the pilot session itself and retains no school token after raising.
    /// </summary>
    public event Action<DirectorAssignmentSchoolSessionReady>? AssignmentSchoolSessionReady;

    /// <summary>True after the server reported <c>directorLicensing: true</c>.</summary>
    public bool IsCapabilityConfirmed
    {
        get => _isCapabilityConfirmed;
        private set => SetProperty(ref _isCapabilityConfirmed, value);
    }

    /// <summary>True after a personal director sign-in returned a bearer token.</summary>
    public bool IsSignedIn
    {
        get => _isSignedIn;
        private set => SetProperty(ref _isSignedIn, value);
    }

    internal bool HasDirectorToken => !string.IsNullOrWhiteSpace(_directorToken);

    internal Guid? LastSchoolRequestId { get; private set; }

    internal Guid? LastSubscriptionRequestId { get; private set; }

    internal Guid? LastAssignmentId { get; private set; }

    internal Guid? LastKnownTenantId { get; private set; }

    internal Guid? LastTransferId { get; private set; }

    internal Guid? LastTrialReviewId { get; private set; }

    internal Guid? TrialMergePendingOperationId => _pendingTrialMergeOperationId;

    internal Guid? TrialMergePreviewId => _trialMergePreview?.PreviewId;

    internal Guid? DiscoveredTrialWorkspaceId => _discoveredTrialWorkspace?.WorkspaceId;

    public string FullName
    {
        get => _fullName;
        set => SetProperty(ref _fullName, value);
    }

    public string Contact
    {
        get => _contact;
        set
        {
            if (SetProperty(ref _contact, value))
            {
                OnPropertyChanged(nameof(IsEmailContact));
                OnPropertyChanged(nameof(VerificationCodeDeliveryHint));
            }
        }
    }

    /// <summary>
    /// Hint only (never a validation gate): true when the typed contact looks like an
    /// e-mail address, so the verification code is delivered to that mailbox. A phone
    /// number or any other contact keeps working through its own delivery channel.
    /// </summary>
    public bool IsEmailContact => IsEmailLike(Contact);

    /// <summary>Arabic signup hint describing where the one-time verification code will be delivered.</summary>
    public string VerificationCodeDeliveryHint => IsEmailContact
        ? "سيصل رمز التحقق عبر البريد الإلكتروني إلى هذا العنوان."
        : "لاستلام رمز التحقق عبر البريد الإلكتروني أدخل بريدًا إلكترونيًا؛ أو اترك رقم الهاتف أو وسيلة الاتصال الأخرى كما هي وسيصل الرمز عبرها.";

    internal static bool IsEmailLike(string? contact)
    {
        string trimmed = contact?.Trim() ?? string.Empty;
        int at = trimmed.IndexOf('@');
        return at > 0
            && at == trimmed.LastIndexOf('@')
            && at < trimmed.Length - 1
            && trimmed.IndexOf('.', at + 1) > at + 1
            && !trimmed.Any(char.IsWhiteSpace);
    }

    public string VerificationCode
    {
        get => _verificationCode;
        set => SetProperty(ref _verificationCode, value);
    }

    public string SchoolCode
    {
        get => _schoolCode;
        set => SetProperty(ref _schoolCode, value);
    }

    public string SchoolName
    {
        get => _schoolName;
        set => SetProperty(ref _schoolName, value);
    }

    public string Academy
    {
        get => _academy;
        set => SetProperty(ref _academy, value);
    }

    public string Directorate
    {
        get => _directorate;
        set => SetProperty(ref _directorate, value);
    }

    public string Commune
    {
        get => _commune;
        set => SetProperty(ref _commune, value);
    }

    /// <summary>True for a brand-new school application; false for joining an existing one.</summary>
    public bool IsNewSchool
    {
        get => _isNewSchool;
        set
        {
            if (SetProperty(ref _isNewSchool, value))
            {
                OnPropertyChanged(nameof(IsJoinExisting));
            }
        }
    }

    public bool IsJoinExisting
    {
        get => !_isNewSchool;
        set => IsNewSchool = !value;
    }

    /// <summary>True for a first purchase; false for a renewal.</summary>
    public bool IsPurchase
    {
        get => _isPurchase;
        set
        {
            if (SetProperty(ref _isPurchase, value))
            {
                OnPropertyChanged(nameof(IsRenewal));
            }
        }
    }

    public bool IsRenewal
    {
        get => !_isPurchase;
        set => IsPurchase = !value;
    }

    public bool CyclePrimary
    {
        get => _cyclePrimary;
        set => SetProperty(ref _cyclePrimary, value);
    }

    public bool CycleCollegial
    {
        get => _cycleCollegial;
        set => SetProperty(ref _cycleCollegial, value);
    }

    public bool CycleQualifiant
    {
        get => _cycleQualifiant;
        set => SetProperty(ref _cycleQualifiant, value);
    }

    public string? StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    /// <summary>Display lines for the director's own subscription requests.</summary>
    public ObservableCollection<string> SubscriptionLines { get; } = [];

    /// <summary>Assignment id text (prefilled from a redemption or a previous open).</summary>
    public string AssignmentIdText
    {
        get => _assignmentIdText;
        set => SetProperty(ref _assignmentIdText, value);
    }

    /// <summary>School-request id text (prefilled after creating a school request).</summary>
    public string SchoolRequestIdText
    {
        get => _schoolRequestIdText;
        set => SetProperty(ref _schoolRequestIdText, value);
    }

    /// <summary>Transfer operation id text (prefilled after creating a transfer).</summary>
    public string TransferIdText
    {
        get => _transferIdText;
        set => SetProperty(ref _transferIdText, value);
    }

    /// <summary>Optional destination tenant id for a transfer request.</summary>
    public string TargetTenantIdText
    {
        get => _targetTenantIdText;
        set => SetProperty(ref _targetTenantIdText, value);
    }

    /// <summary>Optional reason shown with a transfer request.</summary>
    public string TransferReason
    {
        get => _transferReason;
        set => SetProperty(ref _transferReason, value);
    }

    /// <summary>Trial workspace id text (the server currently has no discovery route for it).</summary>
    public string TrialWorkspaceIdText
    {
        get => _trialWorkspaceIdText;
        set => SetProperty(ref _trialWorkspaceIdText, value);
    }

    /// <summary>Tenant id for a trial review when the director has no trial row yet.</summary>
    public string TrialTenantIdText
    {
        get => _trialTenantIdText;
        set => SetProperty(ref _trialTenantIdText, value);
    }

    /// <summary>Trial review id text (prefilled after creating a review).</summary>
    public string TrialReviewIdText
    {
        get => _trialReviewIdText;
        set => SetProperty(ref _trialReviewIdText, value);
    }

    /// <summary>Reason for requesting a trial review.</summary>
    public string TrialReason
    {
        get => _trialReason;
        set => SetProperty(ref _trialReason, value);
    }

    /// <summary>Display lines for the last verified school request.</summary>
    public ObservableCollection<string> SchoolRequestLines { get; } = [];

    /// <summary>Display lines for the last transfer operation.</summary>
    public ObservableCollection<string> TransferLines { get; } = [];

    /// <summary>Display lines for the last trial workspace/review state.</summary>
    public ObservableCollection<string> TrialLines { get; } = [];

    /// <summary>Per-conflict review rows for the current trial-merge preview; every row starts undecided.</summary>
    public ObservableCollection<DirectorTrialMergeConflictReviewItem> TrialMergeConflicts { get; } = [];

    /// <summary>True when discovery found a trial workspace for this director account.</summary>
    public bool HasDiscoveredTrialWorkspace => _discoveredTrialWorkspace is not null;

    /// <summary>True when a discovered workspace can still be migrated, or a preview is already loaded.</summary>
    public bool HasTrialMergeOffer =>
        _trialMergePreview is not null
        || _discoveredTrialWorkspace?.Status is DirectorTrialMergeKinds.TrialActive
            or DirectorTrialMergeKinds.TrialExpired
            or DirectorTrialMergeKinds.ConversionPending;

    /// <summary>True while a preview is loaded and awaiting the director's explicit decisions.</summary>
    public bool HasTrialMergePreview => _trialMergePreview is not null;

    /// <summary>True when every preview conflict was explicitly marked "keep existing" (vacuously true with no conflicts).</summary>
    public bool IsTrialMergeConflictsResolved =>
        _trialMergePreview is not null && TrialMergeConflicts.All(item => item.KeepExisting);

    /// <summary>
    /// The director's overall explicit confirmation. Per-conflict choices alone never
    /// commit: this separate acknowledgement is required as well.
    /// </summary>
    public bool TrialMergeConfirmed
    {
        get => _trialMergeConfirmed;
        set
        {
            if (SetProperty(ref _trialMergeConfirmed, value))
            {
                OnPropertyChanged(nameof(CanCommitTrialMerge));
            }
        }
    }

    /// <summary>True when a commit attempt ended with an unknown result and must be retried with the same operation id.</summary>
    public bool TrialMergeCommitOutcomeUnknown
    {
        get => _trialMergeCommitOutcomeUnknown;
        private set => SetProperty(ref _trialMergeCommitOutcomeUnknown, value);
    }

    /// <summary>Commit is possible only with a live preview, every conflict explicitly kept, and the overall confirmation checked.</summary>
    public bool CanCommitTrialMerge =>
        _trialMergePreview is not null
        && _trialMergePreview.ExpiresAt is { } expiresAt
        && expiresAt > DateTimeOffset.UtcNow
        && IsTrialMergeConflictsResolved
        && _trialMergeConfirmed;

    /// <summary>Discovery outcome line for the trial-merge section.</summary>
    public string TrialMergeDiscoveryLine
    {
        get => _trialMergeDiscoveryLine;
        private set => SetProperty(ref _trialMergeDiscoveryLine, value);
    }

    /// <summary>Exact preview/commit counts line for the trial-merge section.</summary>
    public string TrialMergeSummaryLine
    {
        get => _trialMergeSummaryLine;
        private set => SetProperty(ref _trialMergeSummaryLine, value);
    }

    /// <summary>Canonical cycle codes for the checked boxes, in catalog order.</summary>
    internal IReadOnlyList<string> SelectedCycles() =>
        SelectedCycles(CyclePrimary, CycleCollegial, CycleQualifiant);

    internal static IReadOnlyList<string> SelectedCycles(bool primary, bool collegial, bool qualifiant)
    {
        var cycles = new List<string>(3);
        if (primary)
        {
            cycles.Add(CycleCodes.Primary);
        }

        if (collegial)
        {
            cycles.Add(CycleCodes.Collegial);
        }

        if (qualifiant)
        {
            cycles.Add(CycleCodes.Qualifiant);
        }

        return cycles;
    }

    /// <summary>
    /// Probes <c>GET /api/v1/capabilities</c> on the configured server. The
    /// panel may only open when this returns true; any failure leaves it closed.
    /// </summary>
    public async Task<bool> ProbeCapabilitiesAsync(CancellationToken ct = default)
    {
        TrialSchoolSessions = false;
        Uri? serverUri = ResolveServerUri();
        if (serverUri is null)
        {
            IsCapabilityConfirmed = false;
            ErrorMessage = "عنوان الخادم غير صالح أو خارج قائمة الخوادم المعتمدة.";
            return false;
        }

        try
        {
            DirectorCapabilitiesResponse capabilities =
                await _client.GetCapabilitiesAsync(serverUri, ct).ConfigureAwait(true);
            IsCapabilityConfirmed = capabilities.DirectorLicensing;
            TrialSchoolSessions = capabilities.DirectorLicensing && capabilities.TrialSchoolSessions;
            if (capabilities.DirectorLicensing)
            {
                ErrorMessage = null;
            }
            else
            {
                ErrorMessage = "الخادم الحالي لا يدعم حساب المدير والاشتراك الشخصي بعد.";
            }

            return capabilities.DirectorLicensing;
        }
        catch (Pencil2ApiException ex)
        {
            IsCapabilityConfirmed = false;
            ErrorMessage = DescribeApiError(ex);
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            IsCapabilityConfirmed = false;
            ErrorMessage = DescribeError(ex).Message;
            return false;
        }
    }

    /// <summary>Creates a personal director account (no school session is created).</summary>
    public async Task<bool> RegisterAsync(string password, CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(FullName) || string.IsNullOrWhiteSpace(Contact)
            || string.IsNullOrWhiteSpace(password))
        {
            ErrorMessage = "أدخل الاسم الكامل ووسيلة الاتصال وكلمة المرور.";
            return false;
        }

        try
        {
            await _client.RegisterAccountAsync(
                serverUri!, FullName.Trim(), Contact.Trim(), password, ct).ConfigureAwait(true);
            StatusMessage = "تم إنشاء حساب المدير. تحقق من وسيلة الاتصال ثم أدخل رمز التحقق.";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>Verifies the contact with the code sent to it.</summary>
    public async Task<bool> VerifyContactAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(Contact) || string.IsNullOrWhiteSpace(VerificationCode))
        {
            ErrorMessage = "أدخل وسيلة الاتصال ورمز التحقق.";
            return false;
        }

        try
        {
            await _client.VerifyContactAsync(
                serverUri!, Contact.Trim(), VerificationCode.Trim(), ct).ConfigureAwait(true);
            StatusMessage = "تم التحقق من وسيلة الاتصال. يمكنك الآن تسجيل دخول المدير.";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Personal sign-in. The returned bearer token authorizes only director
    /// endpoints (school/subscription requests); it is kept in memory for
    /// this window's lifetime and never persisted or handed to school login.
    /// </summary>
    public async Task<bool> DirectorLoginAsync(string password, CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(Contact) || string.IsNullOrWhiteSpace(password))
        {
            ErrorMessage = "أدخل وسيلة الاتصال وكلمة المرور.";
            return false;
        }

        try
        {
            DirectorLoginResponse login = await _client.LoginAsync(
                serverUri!, Contact.Trim(), password, ct).ConfigureAwait(true);
            string? token = login.EffectiveToken;
            if (string.IsNullOrWhiteSpace(token))
            {
                ErrorMessage = "لم يُرجع الخادم رمز جلسة صالحًا. أعد المحاولة.";
                return false;
            }

            // A new sign-in is an account change: any preview, conflict choice or
            // pending merge operation from a previous director is discarded before
            // the new token is used, so one director can never act on another's review.
            ClearDirectorSession();
            _currentDeviceId = login.DeviceId;
            _directorToken = token;
            IsSignedIn = true;
            StatusMessage = "تم تسجيل دخول المدير. يمكنك الآن تقديم طلب المؤسسة أو الاشتراك.";
            if (IsCapabilityConfirmed
                && !await TryDiscoverTrialWorkspaceAfterLoginAsync(serverUri!, token!, ct).ConfigureAwait(true))
            {
                return false;
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Inspects one local file through the stage-05 seam and fills the form:
    /// unambiguously proposed values replace manual entry, conflicting or
    /// missing fields keep the manual value for the director to complete.
    /// The file is read locally only; nothing about it is sent anywhere.
    /// </summary>
    public Task<bool> InspectFileAsync(string path, CancellationToken ct = default) =>
        InspectFileAsync(path, null, ct);

    public async Task<bool> InspectFileAsync(string path, Func<string, bool>? confirmCombination,
        CancellationToken ct = default)
    {
        ClearMessages();
        if (string.IsNullOrWhiteSpace(path))
        {
            ErrorMessage = "اختر ملفًا أولًا لاستخراج هوية المؤسسة.";
            return false;
        }

        try
        {
            string? session = _directorToken;
            SchoolIdentityFileProposal proposal =
                await _fileInspector.InspectAsync(path, ct).ConfigureAwait(true);
            if (session != _directorToken)
            {
                return false;
            }
            var next = new Dictionary<string, (string Key, string Display)>(StringComparer.Ordinal);
            foreach ((string field, SchoolIdentityFieldProvenance source) in proposal.Provenance)
            {
                if (field == SchoolIdentityFields.Cycles || source.State != SchoolIdentityFieldState.Proposed
                    || string.IsNullOrWhiteSpace(source.Value))
                {
                    continue;
                }
                string key = source.Candidates.Count == 0 ? source.Value.Trim() : source.Candidates[0].NormalizedValue;
                if (_identityEvidence.TryGetValue(field, out var prior)
                    && !string.Equals(prior.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    ErrorMessage = $"تعارض بين الملفين في «{prior.Display}» و«{source.Value}». لم تُضف بيانات الملف الأخير. راجع المؤسسة أو أدخل التصحيح يدويًا.";
                    return false;
                }
                next.Add(field, (key, source.Value));
            }
            if (_identityEvidence.Count > 0 && (!_identityEvidence.ContainsKey(SchoolIdentityFields.SchoolCode)
                || !next.ContainsKey(SchoolIdentityFields.SchoolCode)))
            {
                string previous = string.Join("، ", _identityEvidence.Values.Select(v => v.Display));
                string incoming = string.Join("، ", next.Values.Select(v => v.Display));
                if (confirmCombination?.Invoke($"لا يوجد رمز مشترك يثبت تطابق المؤسسة.\nالبيانات السابقة — {previous}\nالملف الجديد — {incoming}\nهل تؤكد أن الملفين يخصّان المؤسسة نفسها؟") != true)
                {
                    StatusMessage = "احتُفظ بالبيانات السابقة دون إضافة الملف الجديد.";
                    return false;
                }
            }
            DirectorSchoolIdentityMerged merged = DirectorSchoolIdentityMerger.Merge(
                proposal,
                SchoolCode,
                SchoolName,
                Academy,
                Directorate,
                Commune,
                SelectedCycles());
            SchoolCode = merged.SchoolCode ?? string.Empty;
            SchoolName = merged.SchoolName ?? string.Empty;
            Academy = merged.Academy ?? string.Empty;
            Directorate = merged.Directorate ?? string.Empty;
            Commune = merged.Commune ?? string.Empty;
            ApplyCycles(merged.Cycles);
            foreach (var entry in next)
            {
                _identityEvidence[entry.Key] = entry.Value;
            }

            if (proposal.HasConflicts)
            {
                string fields = string.Join("، ", proposal.Conflicts.Select(conflict => conflict.Field));
                StatusMessage = $"تمت قراءة الملف مع تعارضات ({fields}). لم تُملأ القيم المتعارضة؛ راجعها وأدخلها يدويًا.";
            }
            else
            {
                StatusMessage = "تم اقتراح قيم هوية المؤسسة من الملف. راجع الحقول وأكمل الناقص يدويًا قبل الإرسال.";
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            ErrorMessage = "تعذر قراءة الملف. تأكد أنه ملف لائحة التلاميذ (xlsx) أو ملف الموظفين (xml) ثم أعد المحاولة.";
            return false;
        }
    }

    /// <summary>Sends the reviewed school application with the director bearer token.</summary>
    public Task<bool> CreateSchoolRequestAsync(CancellationToken ct = default) => SendSchoolAsync(false, ct);

    private async Task<bool> SendSchoolAsync(bool correction, CancellationToken ct)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken())
        {
            return false;
        }

        IReadOnlyList<string> cycles = SelectedCycles();
        if (string.IsNullOrWhiteSpace(SchoolCode) || string.IsNullOrWhiteSpace(SchoolName))
        {
            ErrorMessage = "أدخل رمز المؤسسة واسمها.";
            return false;
        }

        if (cycles.Count == 0)
        {
            ErrorMessage = "اختر سلكًا تعليميًا واحدًا على الأقل.";
            return false;
        }

        var request = new DirectorSchoolRequestCreateRequest(
            IsNewSchool ? DirectorSchoolRequestKinds.NewSchool : DirectorSchoolRequestKinds.JoinExisting,
            SchoolCode.Trim(),
            SchoolName.Trim(),
            Academy.Trim(),
            Directorate.Trim(),
            Commune.Trim(),
            cycles);
        try
        {
            DirectorSchoolRequestCreatedResponse created;
            if (correction)
            {
                if (_correction is not { Id: Guid expected, Revision: long revision } ||
                    !Guid.TryParse(SchoolRequestIdText, out Guid current) || expected != current)
                {
                    ErrorMessage = "حدّث حالة طلب المؤسسة المطلوب قبل إعادة الإرسال.";
                    return false;
                }

                created = await _client.ResubmitSchoolAsync(serverUri!, _directorToken!, expected, revision, request, ct)
                    .ConfigureAwait(true);
            }
            else
            {
                created = await _client.CreateSchoolRequestAsync(
                    serverUri!, _directorToken!, request, ct).ConfigureAwait(true);
            }

            _correction = null;
            OnPropertyChanged(nameof(IsCorrectingSchool));
            LastSchoolRequestId = created.Id;
            if (created.Id is { } createdId)
            {
                SchoolRequestIdText = createdId.ToString("D");
            }

            string reference = created.Id is { } id ? $" رقم الطلب: {id}." : string.Empty;
            StatusMessage = $"تم إرسال طلب المؤسسة.{reference} الحالة: {created.Status ?? "Pending"}.";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Submits one subscription request. A single idempotency key is reused
    /// across retries of the same logical submission and rotated only after
    /// the server confirms creation, so a lost response cannot duplicate it.
    /// </summary>
    public async Task<bool> CreateSubscriptionRequestAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken())
        {
            return false;
        }

        string kind = IsPurchase
            ? DirectorSubscriptionRequestKinds.Purchase
            : DirectorSubscriptionRequestKinds.Renewal;
        _pendingSubscriptionIdempotencyKey ??= Guid.NewGuid().ToString("N");
        try
        {
            DirectorSubscriptionRequestCreatedResponse created = await _client.CreateSubscriptionRequestAsync(
                serverUri!, _directorToken!, kind, _pendingSubscriptionIdempotencyKey, ct).ConfigureAwait(true);
            LastSubscriptionRequestId = created.Id;
            _pendingSubscriptionIdempotencyKey = null;
            string reference = created.Id is { } id ? $" رقم الطلب: {id}." : string.Empty;
            StatusMessage = $"تم إرسال طلب الاشتراك.{reference} الحالة: {created.Status ?? "Pending"}.";
            await RefreshSubscriptionsBestEffortAsync(serverUri!, ct).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>Reloads the director's own subscription requests from the server.</summary>
    public async Task<bool> RefreshSubscriptionsAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken())
        {
            return false;
        }

        try
        {
            DirectorSubscriptionListResponse list = await _client.ListSubscriptionRequestsAsync(
                serverUri!, _directorToken!, ct).ConfigureAwait(true);
            PopulateSubscriptionLines(list.Items);
            StatusMessage = list.Items.Count == 0
                ? "لا توجد طلبات اشتراك بعد."
                : "تم تحديث قائمة طلبات الاشتراك.";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Consumes the one-time invitation code with the director bearer. The code is
    /// passed in from a PasswordBox, used once, and never stored on this view-model.
    /// Success records the assignment id (in memory and in the form text) so the
    /// director can verify the school request and open the assignment next.
    /// </summary>
    public async Task<bool> RedeemInvitationAsync(string code, CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            ErrorMessage = "أدخل رمز الدعوة.";
            return false;
        }

        try
        {
            DirectorInvitationRedeemResponse redeemed = await _client.RedeemInvitationAsync(
                serverUri!, _directorToken!, code.Trim(), ct).ConfigureAwait(true);
            if (redeemed.AssignmentId is not { } assignmentId || assignmentId == Guid.Empty)
            {
                ErrorMessage = "لم يُرجع الخادم رقم تكليف صالحًا. لم يتم فتح أي مؤسسة.";
                return false;
            }

            LastAssignmentId = assignmentId;
            AssignmentIdText = assignmentId.ToString("D");
            StatusMessage = $"تم استهلاك الدعوة واعتماد التكليف. رقم التكليف: {assignmentId:D}. تحقق من حالة طلب المؤسسة ثم افتح التكليف.";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "رمز الدعوة غير صالح أو منتهٍ أو غير مخصص لحسابك.",
                "هذا الحساب مكلَّف بمؤسسة أخرى حاليًا أو الدعوة مستعملة في تعارض.",
                "الحساب غير متحقق منه. تحقق من وسيلة الاتصال أولًا ثم أعد استهلاك الدعوة.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Reloads the director's own school request and shows its server status,
    /// revision and tenant. The tenant/school-code facts are remembered only to
    /// guard the later assignment open against a stale bound-workstation context;
    /// they never select a tenant by themselves (the assignment row does).
    /// </summary>
    public async Task<bool> RefreshSchoolRequestAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (!TryResolveGuidInput(SchoolRequestIdText, LastSchoolRequestId, "رقم طلب المؤسسة", out Guid requestId))
        {
            return false;
        }

        try
        {
            DirectorSchoolRequestDetailResponse detail = await _client.GetSchoolRequestAsync(
                serverUri!, _directorToken!, requestId, ct).ConfigureAwait(true);
            PopulateSchoolRequestLines(detail);
            _correction = detail.Status == "NeedsInfo" && detail.Id == requestId && detail.Revision > 0 ? detail : null;
            OnPropertyChanged(nameof(IsCorrectingSchool));
            if (_correction is not null)
            {
                SchoolRequestIdText = requestId.ToString("D");
                _identityEvidence.Clear();
                SchoolCode = detail.SchoolCode ?? string.Empty;
                SchoolName = detail.SchoolName ?? string.Empty;
                Academy = detail.Academy ?? string.Empty;
                Directorate = detail.Directorate ?? string.Empty;
                Commune = detail.Commune ?? string.Empty;
                IsNewSchool = detail.Kind == DirectorSchoolRequestKinds.NewSchool;
                ApplyCycles(detail.Cycles);
                StatusMessage = $"افتح قسم طلب مؤسسة وصحّح البيانات ثم أعد الإرسال. {detail.Message}";
                return true;
            }
            StatusMessage = string.IsNullOrWhiteSpace(detail.Status)
                ? "لم يُرجع الخادم حالة طلب المؤسسة. لم يتم فتح أي مؤسسة."
                : $"حالة طلب المؤسسة: {detail.Status}.";
            return !string.IsNullOrWhiteSpace(detail.Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "طلب المؤسسة غير موجود أو لا يخص حسابك.",
                "تعارض مع الحالة الحالية لطلب المؤسسة. حدّث الحالة ثم أعد المحاولة.",
                "غير مصرح بالاطلاع على طلب المؤسسة هذا.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Opens an entitled assignment through <c>POST /director/assignments/{id}/open</c>
    /// and hands the verified school session to the login window's normal pilot
    /// sign-in. Fail-closed at every step: capabilities must be confirmed, the director
    /// bearer must be present, a bound workstation's school (when known) must match the
    /// assignment's school, the open response must be complete, and the pilot identity
    /// from <c>/auth/me</c> must describe exactly that tenant/user/generation. On any
    /// failure the minted school token is discarded unused — no local session is created.
    /// </summary>
    public async Task<bool> OpenAssignmentIntoPilotAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (!TryResolveGuidInput(AssignmentIdText, LastAssignmentId, "رقم التكليف", out Guid assignmentId))
        {
            return false;
        }

        // A loaded trial-merge preview must be finished or explicitly cancelled first:
        // school entry never silently abandons a migration the director was reviewing.
        if (HasTrialMergePreview)
        {
            ErrorMessage = "أنهِ نقل عمل التجربة أو ألغِه أولًا، ثم افتح المؤسسة.";
            return false;
        }

        string? boundSchoolCode = DirectorAssignmentSchoolSessionGuard.TryNormalizeSchoolCode(
            SafeBoundSchoolCode());
        string? knownSchoolCode = DirectorAssignmentSchoolSessionGuard.TryNormalizeSchoolCode(
            _lastSchoolRequestSchoolCode);
        if (boundSchoolCode is not null && knownSchoolCode is not null
            && !string.Equals(boundSchoolCode, knownSchoolCode, StringComparison.Ordinal))
        {
            ErrorMessage = "هذا المكتب مرتبط بمؤسسة أخرى. غيّر المؤسسة المرتبطة أولًا ثم افتح هذا التكليف.";
            return false;
        }

        string? officeBindingHeader = SafeOfficeBindingHeader();
        DirectorAssignmentOpenResponse open;
        try
        {
            open = await _client.OpenAssignmentAsync(
                serverUri!, _directorToken!, assignmentId, officeBindingHeader, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "التكليف غير موجود أو لا يخص حسابك.",
                "لا يمكن فتح هذا التكليف في حالته الحالية. تحقق من حالة الطلب والاشتراك ثم أعد المحاولة.",
                "غير مصرح بفتح هذا التكليف.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }

        return await CompleteSchoolSessionAsync(open, assignmentId, serverUri!, boundSchoolCode, officeBindingHeader, ct)
            .ConfigureAwait(true);
    }

    private async Task<bool> CompleteSchoolSessionAsync(DirectorAssignmentOpenResponse open,
        Guid assignmentId, Uri serverUri, string? boundSchoolCode, string? officeBindingHeader, CancellationToken ct,
        bool isTrialWorkspace = false)
    {
        if (!DirectorAssignmentSchoolSessionGuard.TryValidateOpen(
                open, assignmentId, out string schoolToken, out string normalizedSchoolCode))
        {
            ErrorMessage = "رد الخادم على فتح التكليف غير مكتمل أو غير متطابق مع التكليف المطلوب. لم يتم الدخول إلى المؤسسة.";
            return false;
        }

        if (boundSchoolCode is not null
            && !string.Equals(boundSchoolCode, normalizedSchoolCode, StringComparison.Ordinal))
        {
            // The workstation is bound to a different school than this assignment:
            // refuse to establish a session for a tenant this office is not bound to.
            ErrorMessage = "هذا المكتب مرتبط بمؤسسة أخرى. غيّر المؤسسة المرتبطة أولًا ثم افتح هذا التكليف.";
            return false;
        }

        SessionInfoDto sessionInfo;
        try
        {
            sessionInfo = await _client.GetSchoolSessionInfoAsync(
                serverUri!, schoolToken, normalizedSchoolCode, officeBindingHeader, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "تعذر التحقق من جلسة المؤسسة. لم يتم الدخول إليها.",
                "تعذر التحقق من جلسة المؤسسة. لم يتم الدخول إليها.",
                "غير مصرح بهذه الجلسة المدرسية. لم يتم الدخول إلى المؤسسة.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }

        if (!DirectorAssignmentSchoolSessionGuard.TryValidateSessionInfo(
                open, sessionInfo, normalizedSchoolCode))
        {
            ErrorMessage = "هوية جلسة المؤسسة لا تطابق التكليف المفتوح (المؤسسة أو المستخدم أو الجيل). لم يتم الدخول.";
            return false;
        }

        LastAssignmentId = assignmentId;
        LastKnownTenantId = open.TenantId;
        // The school token is used only to build this handoff; it is not stored here.
        var login = new LoginResponse(schoolToken, open.ExpiresAtUtc!.Value, sessionInfo);
        AssignmentSchoolSessionReady?.Invoke(
            new DirectorAssignmentSchoolSessionReady(
                serverUri!, login, open.TenantId!.Value, normalizedSchoolCode, assignmentId, isTrialWorkspace));
        StatusMessage = "تم فتح التكليف والتحقق من الجلسة المدرسية. جارٍ الدخول إلى المؤسسة…";
        return true;
    }

    /// <summary>Records a transfer request for the current assignment. The client never chooses a cutoff instant; only the owner confirms it.</summary>
    public async Task<bool> CreateTransferAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (!TryResolveGuidInput(AssignmentIdText, LastAssignmentId, "رقم التكليف", out Guid assignmentId))
        {
            return false;
        }

        if (!TryParseOptionalGuid(TargetTenantIdText, "رقم المؤسسة الوجهة", out Guid? targetTenantId))
        {
            return false;
        }

        string? reason = string.IsNullOrWhiteSpace(TransferReason) ? null : TransferReason.Trim();
        var request = new DirectorTransferCreateRequest(assignmentId, targetTenantId, reason);
        try
        {
            DirectorTransferCreatedResponse created = await _client.CreateTransferAsync(
                serverUri!, _directorToken!, request, ct).ConfigureAwait(true);
            if (created.Id is not { } transferId || transferId == Guid.Empty)
            {
                ErrorMessage = "لم يُرجع الخادم رقم عملية نقل صالحًا.";
                return false;
            }

            LastTransferId = transferId;
            TransferIdText = transferId.ToString("D");
            string reference = $" رقم عملية النقل: {transferId:D}.";
            StatusMessage = $"تم إرسال طلب النقل.{reference} الحالة: {created.Status ?? "Requested"}.";
            await RefreshTransferBestEffortAsync(serverUri!, transferId, ct).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "التكليف غير موجود أو لا يخص حسابك.",
                "يوجد طلب نقل مفتوح لهذا التكليف أصلًا أو تعارض مع حالته الحالية.",
                "غير مصرح بطلب نقل هذا التكليف.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>Reloads the director's own transfer operation, including the effective (time-driven) status.</summary>
    public async Task<bool> RefreshTransferAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (!TryResolveGuidInput(TransferIdText, LastTransferId, "رقم عملية النقل", out Guid transferId))
        {
            return false;
        }

        try
        {
            DirectorTransferDetailResponse detail = await _client.GetTransferAsync(
                serverUri!, _directorToken!, transferId, ct).ConfigureAwait(true);
            PopulateTransferLines(detail);
            StatusMessage = string.IsNullOrWhiteSpace(detail.EffectiveStatus ?? detail.Status)
                ? "لم يُرجع الخادم حالة عملية النقل."
                : $"حالة عملية النقل: {detail.EffectiveStatus ?? detail.Status}.";
            return !string.IsNullOrWhiteSpace(detail.EffectiveStatus ?? detail.Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "عملية النقل غير موجودة أو لا تخص حسابك.",
                "تعارض مع الحالة الحالية لعملية النقل. حدّث الحالة ثم أعد المحاولة.",
                "غير مصرح بالاطلاع على عملية النقل هذه.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Opens (first use starts, then reopens) the director's isolated trial workspace.
    /// Only enter a verified workspace destination distinct from the source school.
    /// </summary>
    public async Task<bool> OpenTrialWorkspaceAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        try
        {
            Guid? expected = null;
            if (TrialSchoolSessions)
            {
                if (!TryResolveGuidInput(AssignmentIdText, LastAssignmentId, "رقم التكليف", out Guid assignment))
                {
                    return false;
                }

                expected = assignment;
                var slot = await _client.AllocateTrialAsync(serverUri!, _directorToken!, assignment, ct).ConfigureAwait(true);
                TrialTenantIdText = slot.TenantId?.ToString("D") ?? string.Empty;
                TrialWorkspaceIdText = slot.WorkspaceId?.ToString("D") ?? string.Empty;
                if (slot.Status is not ("Ready" or "TrialActive") || slot.WorkspaceId is null)
                {
                    StatusMessage = slot.Status switch
                    {
                        "TrialReview" => "تحتاج التجربة إلى مراجعة المالك. لم تبدأ مدة التجربة.",
                        "WaitingForCapacity" => "في انتظار مساحة متاحة. لم تبدأ مدة التجربة.",
                        _ => "لا توجد تجربة متاحة لهذا الحساب.",
                    };
                    return false;
                }
            }

            if (!TryResolveGuidInput(TrialWorkspaceIdText, null, "رقم مساحة التجربة", out Guid workspaceId))
            {
                return false;
            }

            DirectorTrialWorkspaceOpenResponse state = await _client.OpenTrialWorkspaceAsync(
                serverUri!, _directorToken!, workspaceId, ct).ConfigureAwait(true);
            PopulateTrialWorkspaceLines(state);
            if (expected is Guid expectedAssignment)
            {
                if (state.Status != "TrialActive" || state.Session is not { } session ||
                    state.WorkspaceId != workspaceId || session.TenantId != workspaceId ||
                    state.TenantId == workspaceId || state.TenantId is null ||
                    session.AssignmentId != expectedAssignment || state.Generation != session.AccessGeneration)
                {
                    ErrorMessage = "تعذر التحقق من عزل مساحة التجربة.";
                    return false;
                }

                return await CompleteSchoolSessionAsync(session, expectedAssignment, serverUri!, null, null, ct,
                    isTrialWorkspace: true)
                    .ConfigureAwait(true);
            }
            StatusMessage = state.Status == "TrialActive"
                ? "مساحة التجربة مفتوحة ونشطة. الخادم لم يُرجع بعد رمز جلسة مدرسية لمساحة التجربة، لذلك لم يتم الدخول إلى واجهة المؤسسة."
                : $"حالة مساحة التجربة: {state.Status ?? "غير معروفة"}.";
            return !string.IsNullOrWhiteSpace(state.Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "مساحة التجربة غير موجودة أو لا تخص حسابك.",
                "التجربة منتهية أو مساحة التجربة غير قابلة للفتح حاليًا.",
                "غير مصرح بفتح مساحة التجربة هذه.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>Asks the platform owner to review a suspected prior trial benefit for this director.</summary>
    public async Task<bool> CreateTrialReviewAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(TrialReason))
        {
            ErrorMessage = "اكتب سبب طلب مراجعة التجربة.";
            return false;
        }

        if (!TryParseOptionalGuid(TrialTenantIdText, "رقم المؤسسة", out Guid? tenantId))
        {
            return false;
        }

        tenantId ??= LastKnownTenantId;
        try
        {
            DirectorTrialReviewResponse review = await _client.CreateTrialReviewAsync(
                serverUri!, _directorToken!, tenantId, TrialReason.Trim(), ct).ConfigureAwait(true);
            Guid reviewId = review.EffectiveId;
            if (reviewId == Guid.Empty)
            {
                ErrorMessage = "لم يُرجع الخادم رقم مراجعة تجربة صالحًا.";
                return false;
            }

            LastTrialReviewId = reviewId;
            TrialReviewIdText = reviewId.ToString("D");
            PopulateTrialReviewLines(review);
            StatusMessage = $"تم إرسال طلب مراجعة التجربة. رقم المراجعة: {reviewId:D}. الحالة: {review.Status ?? "Pending"}.";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "تعذر إرسال طلب المراجعة. لم يتم فتح أي تجربة.",
                "مراجعة التجربة غير متاحة في الحالة الحالية للتجربة.",
                "غير مصرح بطلب مراجعة التجربة هذه.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>Reloads the director's own trial review, including the owner message declared to them.</summary>
    public async Task<bool> RefreshTrialReviewAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (!TryResolveGuidInput(TrialReviewIdText, LastTrialReviewId, "رقم المراجعة", out Guid reviewId))
        {
            return false;
        }

        try
        {
            DirectorTrialReviewResponse review = await _client.GetTrialReviewAsync(
                serverUri!, _directorToken!, reviewId, ct).ConfigureAwait(true);
            PopulateTrialReviewLines(review);
            StatusMessage = string.IsNullOrWhiteSpace(review.Status)
                ? "لم يُرجع الخادم حالة مراجعة التجربة."
                : $"حالة مراجعة التجربة: {review.Status}.";
            return !string.IsNullOrWhiteSpace(review.Status);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            ErrorMessage = DescribeFlowApiError(
                ex,
                "مراجعة التجربة غير موجودة أو لا تخص حسابك.",
                "تعارض مع الحالة الحالية لمراجعة التجربة. حدّث الحالة ثم أعد المحاولة.",
                "غير مصرح بالاطلاع على مراجعة التجربة هذه.");
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Discovers the signed-in director's own trial workspace
    /// (<c>GET /api/v1/director/trial-workspace</c>). A 404 simply means this account
    /// has no trial work to migrate; any discovered mergeable workspace is offered for
    /// preview before school entry.
    /// </summary>
    public async Task<bool> DiscoverTrialWorkspaceAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        string token = _directorToken!;
        try
        {
            DirectorTrialWorkspaceDiscoveryResponse discovered = await _client.GetTrialWorkspaceAsync(
                serverUri!, token, ct).ConfigureAwait(true);
            if (_directorToken != token)
            {
                return false;
            }

            if (discovered.WorkspaceId is not { } workspaceId || workspaceId == Guid.Empty)
            {
                StoreDiscoveredTrialWorkspace(null);
                StatusMessage = "لا توجد مساحة تجربة مرتبطة بهذا الحساب.";
                return false;
            }

            StoreDiscoveredTrialWorkspace(discovered);
            StatusMessage = HasTrialMergeOffer
                ? "وجدنا عمل تجربة بانتظار النقل إلى مؤسستك الرئيسية. عاين النقل وراجع التعارضات قبل فتح المؤسسة."
                : TrialMergeDiscoveryLine;
            return HasTrialMergeOffer;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex) when ((int)ex.StatusCode == 404)
        {
            if (_directorToken == token)
            {
                StoreDiscoveredTrialWorkspace(null);
                StatusMessage = "لا توجد مساحة تجربة مرتبطة بهذا الحساب.";
            }

            return false;
        }
        catch (Pencil2ApiException ex)
        {
            if (_directorToken != token)
            {
                return false;
            }

            ErrorMessage = DescribeTrialMergeApiError(ex);
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (ex is NotSupportedException)
        {
            ErrorMessage = "اكتشاف مساحة التجربة غير متاح على الخادم الحالي بعد.";
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Best-effort discovery immediately after a successful personal sign-in, so a
    /// director who now holds a paid licence is offered trial-work migration before
    /// entering the school. A missing/unavailable discovery never fails the sign-in
    /// itself (except a 401, which means the just-issued token was rejected).
    /// </summary>
    private async Task<bool> TryDiscoverTrialWorkspaceAfterLoginAsync(Uri serverUri, string token, CancellationToken ct)
    {
        try
        {
            DirectorTrialWorkspaceDiscoveryResponse discovered = await _client.GetTrialWorkspaceAsync(
                serverUri, token, ct).ConfigureAwait(true);
            if (_directorToken != token)
            {
                return true;
            }

            if (discovered.WorkspaceId is { } workspaceId && workspaceId != Guid.Empty)
            {
                StoreDiscoveredTrialWorkspace(discovered);
                if (HasTrialMergeOffer)
                {
                    StatusMessage = "تم تسجيل دخول المدير. يوجد عمل تجريبي بانتظار النقل إلى مؤسستك الرئيسية؛ راجعه في قسم «نقل عمل التجربة» قبل فتح المؤسسة.";
                }
            }
            else
            {
                StoreDiscoveredTrialWorkspace(null);
            }

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex) when ((int)ex.StatusCode == 404)
        {
            if (_directorToken == token)
            {
                StoreDiscoveredTrialWorkspace(null);
            }

            return true;
        }
        catch (Pencil2ApiException ex) when ((int)ex.StatusCode == 401)
        {
            if (_directorToken == token)
            {
                ClearDirectorSession();
                ErrorMessage = "انتهت جلسة المدير الشخصية. سجّل دخول المدير من جديد.";
            }

            return false;
        }
        catch (Exception ex) when (ex is NotSupportedException or Pencil2ApiException
            or System.Net.Http.HttpRequestException or IOException or ArgumentException)
        {
            // Sign-in already succeeded; the director can retry discovery manually.
            _ = ex;
            return true;
        }
    }

    /// <summary>
    /// Builds the trial-merge preview for the discovered (or manually entered) trial
    /// workspace and shows its exact counts and conflicts. Nothing is copied: each
    /// conflict starts undecided and must be explicitly marked "keep existing".
    /// </summary>
    public async Task<bool> PreviewTrialMergeAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (!TryResolveTrialMergeWorkspace(out Guid workspaceId))
        {
            return false;
        }

        Guid? destinationTenantId = _discoveredTrialWorkspace?.TenantId is { } discoveredTenant
            && discoveredTenant != Guid.Empty
                ? discoveredTenant
                : null;
        if (destinationTenantId is null
            && !TryParseOptionalGuid(TrialTenantIdText, "رقم المؤسسة الوجهة", out destinationTenantId))
        {
            return false;
        }

        // A new preview supersedes any previous review: choices and any pending
        // operation id belonged to the old preview and are discarded with it.
        ClearTrialMergePreviewState();
        string token = _directorToken!;
        try
        {
            DirectorTrialMergePreviewResponse preview = await _client.PreviewTrialMergeAsync(
                serverUri!, token, workspaceId, destinationTenantId, ct).ConfigureAwait(true);
            if (_directorToken != token)
            {
                return false;
            }

            if (!TryValidatePreview(preview, workspaceId, out string validationError))
            {
                ErrorMessage = validationError;
                return false;
            }

            _trialMergePreview = preview;
            _pendingTrialMergeOperationId = preview.ResumeOperationId;
            TrialMergeCommitOutcomeUnknown = preview.ResumeOperationId.HasValue;
            foreach (DirectorTrialMergeConflict conflict in preview.Conflicts)
            {
                var item = new DirectorTrialMergeConflictReviewItem(conflict);
                item.PropertyChanged += OnTrialMergeConflictPropertyChanged;
                TrialMergeConflicts.Add(item);
            }

            TrialMergeSummaryLine = DescribePreviewCounts(preview);
            StatusMessage = preview.ResumeOperationId.HasValue
                ? "هناك عملية نقل سابقة لم يكتمل تأكيد نتيجتها. راجع اختياراتك لاستئنافها دون تكرار النسخ."
                : preview.ConflictCount == 0
                ? "لا توجد تعارضات. أكّد النقل لنسخ كل عمل التجربة القابل للإدراج."
                : "راجِع كل تعارض واختر «الاحتفاظ بالموجود» صراحةً، أو ألغِ النقل. لم يُنسخ شيء بعد.";
            RaiseTrialMergeStateChanged();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            if (_directorToken != token)
            {
                return false;
            }

            ErrorMessage = DescribeTrialMergeApiError(ex);
            ClearDirectorSessionIfUnauthorized(ex);
            return false;
        }
        catch (Exception ex) when (ex is NotSupportedException)
        {
            ErrorMessage = "معاينة نقل عمل التجربة غير متاحة على الخادم الحالي بعد.";
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && HandleClientError(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Commits the reviewed preview. Every server-reported conflict must have been
    /// explicitly marked "keep existing" and the overall confirmation must be checked;
    /// otherwise nothing is sent — a conflict is never skipped silently. The operation
    /// id is generated once and retained across a retry after an unknown result, so
    /// re-committing cannot copy the same work twice.
    /// </summary>
    public async Task<bool> CommitTrialMergeAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? serverUri) || !TryRequireDirectorToken()
            || !TryRequireCapabilityConfirmed())
        {
            return false;
        }

        if (_trialMergePreview is not { PreviewId: { } previewId } || previewId == Guid.Empty)
        {
            ErrorMessage = "عاين نقل عمل التجربة أولًا، ثم راجِع التعارضات وأكّد النقل.";
            return false;
        }

        if (!TryResolveTrialMergeWorkspace(out Guid workspaceId))
        {
            return false;
        }

        if (_trialMergePreview.ExpiresAt is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow)
        {
            ClearTrialMergePreviewState();
            ErrorMessage = "انتهت صلاحية هذه المعاينة. عاين النقل من جديد قبل التأكيد.";
            return false;
        }

        int undecided = TrialMergeConflicts.Count(item => !item.KeepExisting);
        if (undecided > 0)
        {
            ErrorMessage = $"لم تُراجَع بعد تعارضات ({undecided.ToString(CultureInfo.InvariantCulture)}). اختر «الاحتفاظ بالموجود» لكل تعارض أو ألغِ النقل؛ لن يتم تخطي أي تعارض تلقائيًا.";
            return false;
        }

        if (!_trialMergeConfirmed)
        {
            ErrorMessage = "أكّد صراحةً مراجعة التعارضات والاحتفاظ بسجلات الوجهة الموجودة قبل النقل.";
            return false;
        }

        _pendingTrialMergeOperationId ??= Guid.NewGuid();
        Guid operationId = _pendingTrialMergeOperationId.Value;
        var request = new DirectorTrialMergeCommitRequest(
            previewId,
            operationId,
            TrialMergeConflicts
                .Select(item => new DirectorTrialMergeResolutionRequest(
                    item.Scope, item.NaturalKey, DirectorTrialMergeResolutionChoices.Skip))
                .ToArray());
        string token = _directorToken!;
        try
        {
            DirectorTrialMergeCommitResponse committed = await _client.CommitTrialMergeAsync(
                serverUri!, token, workspaceId, request, ct).ConfigureAwait(true);
            if (_directorToken != token)
            {
                return false;
            }

            if (committed.OperationId != operationId
                || committed.PreviewId != previewId
                || committed.Status != DirectorTrialMergeKinds.Succeeded)
            {
                // The outcome cannot be proven from this reply: keep the same
                // operation id so the retry replays/resumes the same operation.
                TrialMergeCommitOutcomeUnknown = true;
                ErrorMessage = "لم يتم التحقق من نتيجة النقل. أعد المحاولة وسيُستعمل رقم العملية نفسه.";
                return false;
            }

            string resultLine = DescribeCommitCounts(committed);
            ClearTrialMergePreviewState();
            _discoveredTrialWorkspace = null;
            TrialMergeDiscoveryLine = "تم نقل عمل التجربة إلى مؤسستك الرئيسية.";
            TrialMergeSummaryLine = resultLine;
            RaiseTrialMergeStateChanged();
            StatusMessage = $"تم نقل عمل التجربة بنجاح. {resultLine}";
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Pencil2ApiException ex)
        {
            return HandleTrialMergeCommitApiError(ex, token);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException
            or TaskCanceledException or TimeoutException)
        {
            if (_directorToken != token)
            {
                return false;
            }

            // Lost/unknown result: the server may already have applied this exact
            // operation. Retaining the operation id makes the retry safe.
            _ = ex;
            TrialMergeCommitOutcomeUnknown = true;
            ErrorMessage = "النتيجة غير مؤكدة بسبب انقطاع الاتصال. أعد المحاولة وسيُستعمل رقم العملية نفسه؛ لن يُنسخ العمل مرتين.";
            return false;
        }
        catch (Exception ex) when (ex is NotSupportedException)
        {
            _ = ex;
            ErrorMessage = "نقل عمل التجربة غير متاح على الخادم الحالي بعد. لم يتم نسخ أي شيء.";
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && HandleClientError(ex))
        {
            return false;
        }
    }

    private bool HandleTrialMergeCommitApiError(Pencil2ApiException ex, string token)
    {
        if (_directorToken != token)
        {
            // The account changed while the commit was in flight; the new session's
            // state must not be touched by the previous account's failure.
            return false;
        }

        ErrorMessage = DescribeTrialMergeApiError(ex);
        if ((int)ex.StatusCode >= 500)
        {
            // Server-side failure mid-commit: the outcome is unknown, so the same
            // operation id (and the reviewed preview) are retained for a safe retry.
            TrialMergeCommitOutcomeUnknown = true;
            ErrorMessage = "النتيجة غير مؤكدة بسبب خطأ على الخادم. أعد المحاولة وسيُستعمل رقم العملية نفسه.";
            return false;
        }

        ClearDirectorSessionIfUnauthorized(ex);
        switch (ex.ErrorCode)
        {
            case "preview_stale":
            case "preview_expired":
            case "preview_consumed":
            case "preview_not_found":
            case "basis_changed":
            case "destination_version_mismatch":
            case "dataset_changed":
            case "operation_payload_conflict":
                // This preview/operation pairing can never commit as-is; drop it so
                // the next attempt starts from a fresh preview and a fresh operation.
                ClearTrialMergePreviewState();
                ErrorMessage += " عاين النقل من جديد قبل التأكيد.";
                return false;
            case TrialMergeFailureCodes.TrialNotFound:
                ClearTrialMergeState();
                return false;
            default:
                // Definitive rejection (licence, approval, unresolved conflicts, …):
                // keep the reviewed preview and operation id so the director can fix
                // the cause and retry the same logical operation.
                return false;
        }
    }

    /// <summary>
    /// Cancels the in-flight trial-merge review locally: preview, conflict choices and
    /// any pending operation id are discarded and nothing further is sent to the server.
    /// The discovered trial workspace remains available for a fresh preview.
    /// </summary>
    public bool CancelTrialMerge()
    {
        bool hadPreview = _trialMergePreview is not null;
        bool unknown = TrialMergeCommitOutcomeUnknown;
        ClearTrialMergePreviewState();
        if (string.IsNullOrWhiteSpace(ErrorMessage))
        {
            StatusMessage = unknown
                ? "أُغلقت المعاينة. تحقّق من نتيجة العملية السابقة عند العودة."
                : hadPreview
                ? "تم إلغاء نقل عمل التجربة. لم يُنسخ أي شيء، ويمكنك إعادة المعاينة في أي وقت."
                : "لا توجد معاينة نقل مفتوحة لإلغائها.";
        }

        return hadPreview;
    }

    private bool TryResolveTrialMergeWorkspace(out Guid workspaceId)
    {
        if (_discoveredTrialWorkspace?.WorkspaceId is { } discovered && discovered != Guid.Empty)
        {
            workspaceId = discovered;
            return true;
        }

        return TryResolveGuidInput(TrialWorkspaceIdText, null, "رقم مساحة التجربة", out workspaceId);
    }

    private static bool TryValidatePreview(
        DirectorTrialMergePreviewResponse preview, Guid workspaceId, out string validationError)
    {
        validationError = string.Empty;
        int? source = preview.SourceEntryCount;
        int? insertable = preview.InsertableCount;
        int? alreadyPresent = preview.AlreadyPresentCount;
        int? conflicts = preview.ConflictCount;
        if (preview.PreviewId is not { } previewId || previewId == Guid.Empty
            || preview.WorkspaceId != workspaceId || preview.ResumeOperationId == Guid.Empty
            || preview.ExpiresAt is null
            || source is null or < 0
            || insertable is null or < 0
            || alreadyPresent is null or < 0
            || conflicts is null or < 0
            || preview.DestinationEntryCount is null or < 0
            || source.Value != insertable.Value + alreadyPresent.Value + conflicts.Value
            || preview.Conflicts is null
            || preview.Conflicts.Count != conflicts.Value
            || preview.Conflicts.Any(conflict =>
                string.IsNullOrWhiteSpace(conflict.Scope) || string.IsNullOrWhiteSpace(conflict.NaturalKey)))
        {
            validationError = "رد الخادم على معاينة النقل غير مكتمل أو غير متطابق. لم يتم عرض أي أعداد ولم يتم نسخ أي شيء.";
            return false;
        }

        return true;
    }

    private static string DescribePreviewCounts(DirectorTrialMergePreviewResponse preview)
    {
        string destinationKind = preview.DestinationKind switch
        {
            DirectorTrialMergeKinds.RestoredArchive => "أرشيف مستعاد",
            DirectorTrialMergeKinds.NewGeneration => "جيل جديد",
            _ => preview.DestinationKind ?? string.Empty,
        };
        return
            $"معاينة النقل ({destinationKind}) — سجلات التجربة: {Count(preview.SourceEntryCount)}؛ " +
            $"سجلات الوجهة الحالية: {Count(preview.DestinationEntryCount)}؛ " +
            $"سيُنسخ: {Count(preview.InsertableCount)}؛ موجود أصلًا: {Count(preview.AlreadyPresentCount)}؛ " +
            $"تعارضات: {Count(preview.ConflictCount)}.";
    }

    private static string DescribeCommitCounts(DirectorTrialMergeCommitResponse committed) =>
        $"نُسخ: {Count(committed.InsertedCount)}؛ كان موجودًا أصلًا: {Count(committed.SkippedExistingCount)}؛ " +
        $"سجلات احتفظت المؤسسة بنسختها عند التعارض: {Count(committed.SkippedConflictCount)}.";

    private static string Count(int? value) =>
        (value ?? 0).ToString(CultureInfo.InvariantCulture);

    private void StoreDiscoveredTrialWorkspace(DirectorTrialWorkspaceDiscoveryResponse? discovered)
    {
        if (_discoveredTrialWorkspace?.WorkspaceId != discovered?.WorkspaceId
            || discovered is null
            || discovered.Status is not (DirectorTrialMergeKinds.TrialActive
                or DirectorTrialMergeKinds.TrialExpired
                or DirectorTrialMergeKinds.ConversionPending))
        {
            // A different workspace, no workspace, or a workspace that is no longer
            // mergeable invalidates any preview built for the previous state.
            ClearTrialMergePreviewState();
        }

        _discoveredTrialWorkspace = discovered;
        if (discovered?.WorkspaceId is { } workspaceId && workspaceId != Guid.Empty)
        {
            TrialWorkspaceIdText = workspaceId.ToString("D");
            if (discovered.TenantId is { } tenantId && tenantId != Guid.Empty)
            {
                TrialTenantIdText = tenantId.ToString("D");
            }
        }

        string? discoveredStatus = discovered?.Status;
        TrialMergeDiscoveryLine = discoveredStatus switch
        {
            null => string.Empty,
            DirectorTrialMergeKinds.Converted => "تم نقل عمل التجربة إلى مؤسستك الرئيسية من قبل.",
            DirectorTrialMergeKinds.TrialActive or DirectorTrialMergeKinds.TrialExpired
                or DirectorTrialMergeKinds.ConversionPending =>
                $"وجدنا مساحة تجربة ({discoveredStatus}) بانتظار النقل إلى مؤسستك الرئيسية. عاين النقل وراجع التعارضات قبل فتح المؤسسة.",
            _ => $"حالة مساحة التجربة: {discoveredStatus}. لا يمكن نقلها في هذه الحالة.",
        };
        RaiseTrialMergeStateChanged();
    }

    private void OnTrialMergeConflictPropertyChanged(
        object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is null or nameof(DirectorTrialMergeConflictReviewItem.KeepExisting))
        {
            RaiseTrialMergeStateChanged();
        }
    }

    private void ClearTrialMergePreviewState()
    {
        foreach (DirectorTrialMergeConflictReviewItem item in TrialMergeConflicts)
        {
            item.PropertyChanged -= OnTrialMergeConflictPropertyChanged;
        }

        TrialMergeConflicts.Clear();
        _trialMergePreview = null;
        _pendingTrialMergeOperationId = null;
        _trialMergeConfirmed = false;
        OnPropertyChanged(nameof(TrialMergeConfirmed));
        TrialMergeCommitOutcomeUnknown = false;
        TrialMergeSummaryLine = string.Empty;
        RaiseTrialMergeStateChanged();
    }

    private void ClearTrialMergeState()
    {
        ClearTrialMergePreviewState();
        _discoveredTrialWorkspace = null;
        TrialMergeDiscoveryLine = string.Empty;
        RaiseTrialMergeStateChanged();
    }

    private void RaiseTrialMergeStateChanged()
    {
        OnPropertyChanged(nameof(HasDiscoveredTrialWorkspace));
        OnPropertyChanged(nameof(HasTrialMergeOffer));
        OnPropertyChanged(nameof(HasTrialMergePreview));
        OnPropertyChanged(nameof(IsTrialMergeConflictsResolved));
        OnPropertyChanged(nameof(CanCommitTrialMerge));
    }

    /// <summary>Maps stage-12B trial-merge failure codes to Arabic; unknown codes fall back to the generic mapping.</summary>
    private static string DescribeTrialMergeApiError(Pencil2ApiException ex)
    {
        switch (ex.ErrorCode)
        {
            case TrialMergeFailureCodes.LicenseNotValid:
                return "الترخيص المدفوع (أو المنحة المؤهلة للجيل الجديد) غير سارٍ حاليًا. لم يتم نقل أي شيء.";
            case TrialMergeFailureCodes.DestinationNotApproved:
                return "وجهة النقل غير معتمدة بعد من مالك المنصة. لم يتم نقل أي شيء.";
            case TrialMergeFailureCodes.AssignmentNotValid:
                return "التكليف الحالي غير سارٍ. لم يتم نقل أي شيء.";
            case TrialMergeFailureCodes.ArchiveNotRestored:
                return "أرشيف الوجهة غير مستعاد أو تغيّر. لم يتم نقل أي شيء.";
            case TrialMergeFailureCodes.TrialNotMergeable:
                return "مساحة التجربة في حالة لا تسمح بالنقل حاليًا.";
            case TrialMergeFailureCodes.TrialNotFound:
                return "لا توجد مساحة تجربة مرتبطة بهذا الحساب.";
            case TrialMergeFailureCodes.DestinationMismatch:
                return "المؤسسة الوجهة المختارة لا تطابق الوجهة المعتمدة للنقل.";
            case TrialMergeFailureCodes.PreviewStale:
            case TrialMergeFailureCodes.BasisChanged:
            case TrialMergeFailureCodes.DestinationVersionMismatch:
            case TrialMergeFailureCodes.DatasetChanged:
                return "تغيّرت سجلات التجربة أو الوجهة منذ المعاينة. عاين النقل من جديد.";
            case TrialMergeFailureCodes.PreviewExpired:
                return "انتهت صلاحية هذه المعاينة. عاين النقل من جديد.";
            case TrialMergeFailureCodes.PreviewConsumed:
                return "هذه المعاينة مستعملة من قبل. عاين النقل من جديد إن لزم.";
            case TrialMergeFailureCodes.PreviewNotFound:
                return "المعاينة غير موجودة. عاين النقل من جديد.";
            case TrialMergeFailureCodes.UnresolvedConflicts:
                return "توجد تعارضات لم تُراجَع. لم يتم نقل أي شيء.";
            case TrialMergeFailureCodes.InvalidResolution:
                return "قرار الاحتفاظ بالموجود غير صالح لأحد التعارضات. راجع التعارضات ثم أعد المحاولة.";
            case TrialMergeFailureCodes.OperationPayloadConflict:
                return "رقم العملية مستعمل لطلب مختلف. عاين النقل من جديد قبل أي محاولة أخرى.";
            case TrialMergeFailureCodes.DatasetUnavailable:
                return "بيانات التجربة أو الوجهة غير متاحة حاليًا على الخادم. أعد المحاولة بعد قليل.";
            case TrialMergeFailureCodes.DatasetExecutionFailed:
                return "تعذر إتمام نسخ بيانات التجربة على الخادم. لم يتم تأكيد أي نقل.";
        }

        return DescribeFlowApiError(
            ex,
            "مساحة التجربة غير موجودة أو لا تخص حسابك.",
            "تعارض مع حالة نقل عمل التجربة الحالية. حدّث الحالة ثم أعد المحاولة.",
            "غير مصرح بنقل عمل التجربة هذا.");
    }

    private async Task RefreshTransferBestEffortAsync(Uri serverUri, Guid transferId, CancellationToken ct)
    {
        string? successMessage = StatusMessage;
        try
        {
            DirectorTransferDetailResponse detail = await _client.GetTransferAsync(
                serverUri, _directorToken!, transferId, ct).ConfigureAwait(true);
            PopulateTransferLines(detail);
        }
        catch (Exception)
        {
            // Best effort only: creation already succeeded; do not mask it.
        }

        StatusMessage = successMessage;
    }

    private void PopulateSchoolRequestLines(DirectorSchoolRequestDetailResponse detail)
    {
        SchoolRequestLines.Clear();
        if (detail.TenantId is { } tenantId && tenantId != Guid.Empty)
        {
            LastKnownTenantId = tenantId;
        }

        _lastSchoolRequestSchoolCode = detail.SchoolCode;
        if (detail.TenantId is { } knownTenant && knownTenant != Guid.Empty
            && string.IsNullOrWhiteSpace(TrialTenantIdText))
        {
            TrialTenantIdText = knownTenant.ToString("D");
        }

        string line = $"طلب المؤسسة — {detail.Status ?? string.Empty}";
        if (!string.IsNullOrWhiteSpace(detail.SchoolCode))
        {
            line += $" — {detail.SchoolCode.Trim()}";
        }

        if (!string.IsNullOrWhiteSpace(detail.SchoolName))
        {
            line += $" — {detail.SchoolName.Trim()}";
        }

        if (detail.Revision is { } revision)
        {
            line += $" — المراجعة {revision.ToString(CultureInfo.InvariantCulture)}";
        }

        if (detail.TenantId is { } tenant)
        {
            line += $" — المؤسسة {tenant:D}";
        }

        if (!string.IsNullOrWhiteSpace(detail.Message))
        {
            line += $" — {detail.Message.Trim()}";
        }

        SchoolRequestLines.Add(line);
    }

    private void PopulateTransferLines(DirectorTransferDetailResponse detail)
    {
        TransferLines.Clear();
        string status = detail.EffectiveStatus ?? detail.Status ?? string.Empty;
        string line = $"عملية النقل — {status}";
        if (detail.Revision is { } revision)
        {
            line += $" — المراجعة {revision.ToString(CultureInfo.InvariantCulture)}";
        }

        if (detail.CutoffUtc is { } cutoff)
        {
            line += $" — القطع {FormatDate(cutoff)}";
        }

        if (detail.PurgeAtUtc is { } purgeAt)
        {
            line += $" — الحذف {FormatDate(purgeAt)}";
        }

        if (detail.TargetTenantId is { } targetTenant && targetTenant != Guid.Empty)
        {
            line += $" — الوجهة {targetTenant:D}";
        }

        if (!string.IsNullOrWhiteSpace(detail.Reason))
        {
            line += $" — {detail.Reason.Trim()}";
        }

        TransferLines.Add(line);
    }

    private void PopulateTrialWorkspaceLines(DirectorTrialWorkspaceOpenResponse state)
    {
        TrialLines.Clear();
        if (state.TenantId is { } tenantId && tenantId != Guid.Empty)
        {
            LastKnownTenantId = tenantId;
            if (string.IsNullOrWhiteSpace(TrialTenantIdText))
            {
                TrialTenantIdText = tenantId.ToString("D");
            }
        }

        string line = $"مساحة التجربة — {state.Status ?? string.Empty}";
        if (state.StartsAt is { } startsAt)
        {
            line += $" — تبدأ {FormatDateTime(startsAt)}";
        }

        if (state.EndsAt is { } endsAt)
        {
            line += $" — تنتهي {FormatDateTime(endsAt)}";
        }

        if (state.Revision is { } revision)
        {
            line += $" — المراجعة {revision.ToString(CultureInfo.InvariantCulture)}";
        }

        TrialLines.Add(line);
    }

    private void PopulateTrialReviewLines(DirectorTrialReviewResponse review)
    {
        TrialLines.Clear();
        string line = $"مراجعة التجربة — {review.Status ?? string.Empty}";
        if (review.Revision is { } revision)
        {
            line += $" — المراجعة {revision.ToString(CultureInfo.InvariantCulture)}";
        }

        if (!string.IsNullOrWhiteSpace(review.OwnerMessage))
        {
            line += $" — {review.OwnerMessage.Trim()}";
        }
        else if (!string.IsNullOrWhiteSpace(review.Reason))
        {
            line += $" — {review.Reason.Trim()}";
        }

        TrialLines.Add(line);
    }

    private static string FormatDate(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string FormatDateTime(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private bool TryRequireCapabilityConfirmed()
    {
        if (!IsCapabilityConfirmed)
        {
            ErrorMessage = "الخادم الحالي لا يدعم حساب المدير والاشتراك الشخصي بعد. لم يتم إرسال أي طلب.";
            return false;
        }

        return true;
    }

    private string? SafeOfficeBindingHeader()
    {
        try
        {
            string? header = _officeBindingHeaderProvider?.Invoke();
            return string.IsNullOrWhiteSpace(header) ? null : header.Trim();
        }
        catch (Exception)
        {
            // A bound-workstation header that cannot be loaded must never be guessed;
            // the server-side binding check (when required) then fails closed.
            return null;
        }
    }

    private string? SafeBoundSchoolCode()
    {
        try
        {
            return _boundSchoolCodeProvider?.Invoke();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Discards the in-memory director bearer when the server rejects it (401), collapsing the signed-in section.</summary>
    private void ClearDirectorSessionIfUnauthorized(Pencil2ApiException exception)
    {
        if ((int)exception.StatusCode == 401)
        {
            ClearDirectorSession();
        }
    }

    public async Task<bool> SignOutAsync()
    {
        bool revoked = _directorToken is null;
        try
        {
            if (_directorToken is { } token && TryResolveServerUri(out Uri? uri))
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await _client.LogoutAsync(uri!, token, timeout.Token).ConfigureAwait(true);
                revoked = true;
            }
        }
        catch (Pencil2ApiException ex) when ((int)ex.StatusCode == 401)
        {
            revoked = true;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or
            Pencil2ApiException or InvalidOperationException or NotSupportedException or System.IO.IOException or ArgumentException)
        {
            revoked = false;
        }
        finally
        {
            ClearDirectorSession();
            Contact = FullName = VerificationCode = string.Empty;
            ClearMessages();
        }

        return revoked;
    }

    private void ClearDirectorSession()
    {
        // Trial-merge review state (preview, conflict choices, pending operation)
        // is sensitive to the signed-in account and must never survive it.
        ClearTrialMergeState();
        _directorToken = null;
        _currentDeviceId = null;
        PersonalDevices.Clear();
        _pendingSubscriptionIdempotencyKey = null;
        LastAssignmentId = LastSchoolRequestId = LastSubscriptionRequestId = LastKnownTenantId = null;
        _correction = null;
        OnPropertyChanged(nameof(IsCorrectingSchool));
        _subscriptions = [];
        SelectedSubscription = -1;
        LastTransferId = LastTrialReviewId = null;
        _lastSchoolRequestSchoolCode = null;
        AssignmentIdText = SchoolRequestIdText = TransferIdText = TargetTenantIdText = string.Empty;
        TrialWorkspaceIdText = TrialTenantIdText = TrialReviewIdText = TrialReason = TransferReason = string.Empty;
        _identityEvidence.Clear();
        SchoolCode = SchoolName = Academy = Directorate = Commune = string.Empty;
        CyclePrimary = CycleCollegial = CycleQualifiant = false;
        SubscriptionLines.Clear();
        SchoolRequestLines.Clear();
        TrialLines.Clear();
        TransferLines.Clear();
        IsSignedIn = false;
    }

    private bool TryResolveGuidInput(string? text, Guid? fallback, string fieldLabel, out Guid value)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            return TryParseRequiredGuid(text, fieldLabel, out value);
        }

        if (fallback is { } remembered && remembered != Guid.Empty)
        {
            value = remembered;
            return true;
        }

        value = Guid.Empty;
        ErrorMessage = $"أدخل {fieldLabel} صحيحًا.";
        return false;
    }

    private bool TryParseRequiredGuid(string? text, string fieldLabel, out Guid value)
    {
        if (Guid.TryParse(text?.Trim(), out value) && value != Guid.Empty)
        {
            return true;
        }

        value = Guid.Empty;
        ErrorMessage = $"أدخل {fieldLabel} صحيحًا (معرّف).";
        return false;
    }

    private bool TryParseOptionalGuid(string? text, string fieldLabel, out Guid? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (Guid.TryParse(text.Trim(), out Guid parsed) && parsed != Guid.Empty)
        {
            value = parsed;
            return true;
        }

        ErrorMessage = $"أدخل {fieldLabel} صحيحًا (معرّف) أو اتركه فارغًا.";
        return false;
    }

    /// <summary>
    /// Maps an API failure in the invitation/assignment/transfer/trial flows to
    /// Arabic, preferring stable server reason codes (assignment-open denials,
    /// trial state codes) over the generic status mapping.
    /// </summary>
    private static string DescribeFlowApiError(
        Pencil2ApiException exception, string notFoundMessage, string conflictMessage, string forbiddenMessage)
    {
        switch (exception.ErrorCode)
        {
            case "LICENSE_TRIAL_WORKSPACE_REQUIRED":
                return "هذا التكليف بترخيص تجربة. افتح مساحة التجربة المعزولة بدل المؤسسة الأصلية.";
            case "LICENSE_EXPIRED":
                return "انتهى الترخيص الشخصي. جدّد الاشتراك من قسم الاشتراك ثم أعد المحاولة.";
            case "LICENSE_MISSING":
            case "LICENSE_NOT_ENABLED":
                return "لا يوجد ترخيص شخصي سارٍ لهذا الحساب بعد. قدّم طلب اشتراك وانتظر قرار المالك.";
            case "LICENSE_NOT_STARTED":
                return "الترخيص الشخصي لم يبدأ سريانه بعد.";
            case "DIRECTOR_NOT_VERIFIED":
                return "الحساب الشخصي غير متحقق منه. تحقق من وسيلة الاتصال أولًا.";
            case "LOCAL_USER_NOT_LINKED":
                return "التكليف غير مرتبط بعد بحساب مدير محلي في هذه المؤسسة. لم يتم فتح أي جلسة.";
            case "SCHOOL_ARCHIVED":
                return "المؤسسة مؤرشفة ومغلقة حاليًا. لا يمكن فتحها بهذه الجلسة.";
            case "TENANT_FROZEN":
                return "المؤسسة مجمّدة. لا يمكن فتحها حاليًا.";
            case "ENTITLEMENT_MODE_NOT_PERSONAL":
                return "هذه المؤسسة ليست بعد في وضع الترخيص الشخصي. لم يتم فتح أي جلسة.";
            case "TRIAL_EXPIRED":
                return "انتهت فترة التجربة. لا يمكن فتح مساحة التجربة ولا المؤسسة الأصلية بها.";
            case "TRIAL_NOT_OPENABLE":
                return "مساحة التجربة غير قابلة للفتح حاليًا. راجع حالة التجربة مع مالك المنصة.";
            case "invitation-not-found":
                return notFoundMessage;
            case "director-account-not-verified":
                return "الحساب الشخصي غير متحقق منه. تحقق من وسيلة الاتصال أولًا ثم أعد استهلاك الدعوة.";
            case "director-already-assigned":
                return conflictMessage;
            case "duplicate_open_transfer":
                return conflictMessage;
            case "stale_revision_or_state":
            case "duplicate_open_request":
                return conflictMessage;
        }

        return (int)exception.StatusCode switch
        {
            401 => "انتهت جلسة المدير الشخصية. سجّل دخول المدير من جديد.",
            403 => forbiddenMessage,
            404 => notFoundMessage,
            409 => conflictMessage,
            422 => string.IsNullOrWhiteSpace(exception.Message)
                ? "بعض الحقول ناقصة أو غير صالحة."
                : exception.Message,
            429 => "محاولات كثيرة. انتظر قليلًا ثم أعد المحاولة.",
            503 => "تعذر التحقق من الخادم حاليًا. لم يتم فتح أي جلسة؛ أعد المحاولة بعد قليل.",
            _ => DescribeApiError(exception),
        };
    }

    private async Task RefreshSubscriptionsBestEffortAsync(Uri serverUri, CancellationToken ct)
    {
        string? successMessage = StatusMessage;
        try
        {
            DirectorSubscriptionListResponse list = await _client.ListSubscriptionRequestsAsync(
                serverUri!, _directorToken!, ct).ConfigureAwait(true);
            PopulateSubscriptionLines(list.Items);
        }
        catch (Exception)
        {
            // Best effort only: submission already succeeded; do not mask it.
        }

        StatusMessage = successMessage;
    }

    public async Task<bool> ResubmitSubscriptionAsync(CancellationToken ct = default)
    {
        ClearMessages();
        if (!TryResolveServerUri(out Uri? uri) || !TryRequireDirectorToken())
        {
            return false;
        }

        int selected = SelectedSubscription;
        if (selected < 0 || selected >= _subscriptions.Count ||
            _subscriptions[selected] is not { Status: "NeedsInfo", Id: Guid id, Revision: long revision })
        {
            ErrorMessage = "اختر طلب اشتراك يحتاج إلى استكمال من القائمة.";
            return false;
        }

        try
        {
            await _client.ResubmitSubscriptionAsync(uri!, _directorToken!, id, revision, ct).ConfigureAwait(true);
            SelectedSubscription = -1;
            return await RefreshSubscriptionsAsync(ct).ConfigureAwait(true);
        }
        catch (Pencil2ApiException ex)
        {
            ClearDirectorSessionIfUnauthorized(ex);
            ErrorMessage = DescribeApiError(ex);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && HandleClientError(ex))
        {
            return false;
        }
    }

    private void PopulateSubscriptionLines(IReadOnlyList<DirectorSubscriptionRequestItem> items)
    {
        _subscriptions = items;
        SelectedSubscription = -1;
        SubscriptionLines.Clear();
        foreach (DirectorSubscriptionRequestItem item in items)
        {
            string kindLabel = item.Kind switch
            {
                DirectorSubscriptionRequestKinds.Purchase => "شراء اشتراك",
                DirectorSubscriptionRequestKinds.Renewal => "تجديد اشتراك",
                _ => item.Kind ?? "اشتراك",
            };
            string line = $"{kindLabel} — {item.Status ?? string.Empty}";
            if ((item.CreatedAtUtc ?? item.CreatedAt) is { } created)
            {
                line += $" — {created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
            }

            if (item.LicenseEndsAt is { } licenseEnds)
            {
                line += $" — ينتهي {licenseEnds.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
            }

            if (!string.IsNullOrWhiteSpace(item.Message))
            {
                line += $" — {item.Message.Trim()}";
            }

            SubscriptionLines.Add(line);
        }
    }

    private void ApplyCycles(IReadOnlyList<string> cycles)
    {
        CyclePrimary = cycles.Contains(CycleCodes.Primary, StringComparer.OrdinalIgnoreCase);
        CycleCollegial = cycles.Contains(CycleCodes.Collegial, StringComparer.OrdinalIgnoreCase);
        CycleQualifiant = cycles.Contains(CycleCodes.Qualifiant, StringComparer.OrdinalIgnoreCase);
    }

    private Uri? ResolveServerUri() => _fixedServerUri ?? _serverUriProvider?.Invoke();

    private bool TryResolveServerUri(out Uri? serverUri)
    {
        serverUri = ResolveServerUri();
        if (serverUri is null)
        {
            ErrorMessage = "عنوان الخادم غير صالح أو خارج قائمة الخوادم المعتمدة.";
            return false;
        }

        return true;
    }

    private bool TryRequireDirectorToken()
    {
        if (string.IsNullOrWhiteSpace(_directorToken))
        {
            ErrorMessage = "سجّل دخول المدير أولًا، ثم أعد إرسال الطلب.";
            return false;
        }

        return true;
    }

    private void ClearMessages()
    {
        ErrorMessage = null;
        StatusMessage = null;
    }

    /// <summary>Maps a client failure to Arabic text. Cancellation is handled by callers before this point.</summary>
    private bool HandleClientError(Exception exception)
    {
        switch (exception)
        {
            case Pencil2ApiException apiException:
                ErrorMessage = DescribeApiError(apiException);
                return true;
            case ArgumentException:
                ErrorMessage = "عنوان الخادم غير صالح أو خارج قائمة الخوادم المعتمدة.";
                return true;
            default:
                ErrorMessage = DescribeError(exception).Message;
                return true;
        }
    }

    /// <summary>Discards the in-memory director bearer before the base teardown; tokens are never persisted anywhere.</summary>
    public override void Dispose()
    {
        ClearDirectorSession();
        base.Dispose();
    }

    /// <summary>Stable stage-12B trial-merge failure codes (<c>TrialMergeCodes</c> on the server).</summary>
    private static class TrialMergeFailureCodes
    {
        internal const string TrialNotFound = "trial_not_found";
        internal const string TrialNotMergeable = "trial_not_mergeable";
        internal const string DestinationNotApproved = "destination_not_approved";
        internal const string DestinationVersionMismatch = "destination_version_mismatch";
        internal const string AssignmentNotValid = "assignment_not_valid";
        internal const string LicenseNotValid = "license_not_valid";
        internal const string ArchiveNotRestored = "archive_not_restored";
        internal const string BasisChanged = "basis_changed";
        internal const string PreviewNotFound = "preview_not_found";
        internal const string PreviewStale = "preview_stale";
        internal const string PreviewExpired = "preview_expired";
        internal const string PreviewConsumed = "preview_consumed";
        internal const string OperationPayloadConflict = "operation_payload_conflict";
        internal const string UnresolvedConflicts = "unresolved_conflicts";
        internal const string InvalidResolution = "invalid_resolution";
        internal const string DestinationMismatch = "destination_mismatch";
        internal const string DatasetUnavailable = "dataset_unavailable";
        internal const string DatasetChanged = "dataset_changed";
        internal const string DatasetExecutionFailed = "dataset_execution_failed";
    }

    internal static string DescribeApiError(Pencil2ApiException exception) =>
        (int)exception.StatusCode switch
        {
            401 => "بيانات الدخول غير صحيحة أو انتهت الجلسة. سجّل دخول المدير من جديد.",
            403 => "غير مصرح بهذه العملية.",
            404 => "الخدمة المطلوبة غير متاحة على الخادم الحالي.",
            409 => "تعارض مع الحالة الحالية على الخادم. حدّث القائمة ثم أعد المحاولة.",
            422 => string.IsNullOrWhiteSpace(exception.Message)
                ? "بعض الحقول ناقصة أو غير صالحة."
                : exception.Message,
            429 => "محاولات كثيرة. انتظر قليلًا ثم أعد المحاولة.",
            _ => string.IsNullOrWhiteSpace(exception.Message)
                ? "تعذر إتمام العملية. تحقق من الاتصال ثم أعد المحاولة."
                : exception.Message,
        };
}
