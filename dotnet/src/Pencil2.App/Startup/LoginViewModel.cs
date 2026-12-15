// Login dialog view-model: thin orchestration over LoginService (all
// verification/lockout logic stays in the service). The password travels as a
// command parameter because PasswordBox cannot bind. Unexpected failures show
// the generic error text (the pre-shell window has no toast surface).

using CommunityToolkit.Mvvm.Input;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.App.Startup;

/// <summary>Login attempt input: password from the PasswordBox plus the remember flag.</summary>
public sealed record LoginRequest(string Password, bool RememberMe);

/// <summary>D-RF7 change-password step input (all three PasswordBoxes).</summary>
public sealed record PasswordChangeRequest(
    string CurrentPassword, string NewPassword, string ConfirmPassword);

/// <summary>Enrollment-code workstation binding input (one-time secret from PasswordBox).</summary>
public sealed record EnrollmentBindRequest(string EnrollmentToken);

/// <summary>First-device workstation binding input authenticated by a <c>directeur</c>.</summary>
public sealed record DirecteurBindRequest(string Password);

public sealed class LoginViewModel : PageViewModel
{
    private sealed record PendingDirecteurBind(
        Uri ServerUri,
        string SchoolCode,
        string OfficeLabel,
        string DirecteurUserName);

    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly LoginService? _login;
    private readonly RememberedLogin? _remembered;
    private readonly PilotSessionState? _pilotSession;
    private readonly RememberedPilotLogin? _rememberedPilot;
    private readonly IOfficeDeviceBindingStore? _officeBindingStore;
    private readonly ILocalizer _localizer;
    private OfficeDeviceBindingWithSecret? _activeBinding;
    private PendingDirecteurBind? _pendingDirecteurBind;
    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private string _schoolCode = string.Empty;
    private string _officeLabel = string.Empty;
    private string _directeurUsername = string.Empty;
    private bool _useDirecteurBinding;
    private bool _isPasswordChangeStep;
    private bool _rememberMe = true;
    private string? _errorMessage;
    private long _pendingUserId;
    private string? _pendingSchoolCode;
    private string? _pendingPasswordChangeReference;

    public LoginViewModel(
        LoginService? login,
        RememberedLogin? remembered,
        ICommandErrorSink errors,
        PilotSessionState? pilotSession = null,
        RememberedPilotLogin? rememberedPilot = null,
        ILocalizer? localizer = null,
        IOfficeDeviceBindingStore? officeBindingStore = null)
        : base(errors)
    {
        _login = login;
        _remembered = remembered;
        _pilotSession = pilotSession;
        _rememberedPilot = rememberedPilot;
        _officeBindingStore = officeBindingStore ?? pilotSession?.OfficeBindingStore;
        _localizer = localizer ?? new ResxLocalizer();
        if (!IsPilotMode)
        {
            ArgumentNullException.ThrowIfNull(login);
        }

        LoginCommand = GuardedCommand<object?>((parameter, ct) =>
            LoginAsync(parameter as LoginRequest ?? new LoginRequest(string.Empty, false), ct));
        ChangePasswordCommand = GuardedCommand<object?>((parameter, ct) =>
            ChangePasswordAsync(
                parameter as PasswordChangeRequest
                    ?? new PasswordChangeRequest(string.Empty, string.Empty, string.Empty),
                ct));
        BindWithEnrollmentCommand = GuardedCommand<object?>((parameter, ct) =>
            BindWithEnrollmentAsync(
                (parameter as EnrollmentBindRequest)?.EnrollmentToken ?? parameter as string ?? string.Empty,
                ct));
        BindWithDirecteurCommand = GuardedCommand<object?>((parameter, ct) =>
            BindWithDirecteurAsync(
                parameter as DirecteurBindRequest ?? new DirecteurBindRequest(parameter as string ?? string.Empty),
                ct));
        ChangeSchoolCommand = GuardedCommand(_ => ChangeSchoolAsync());

        if (IsPilotMode)
        {
            _pilotSession!.OfficeBindingInvalidated += OnPilotOfficeBindingInvalidated;
            RememberedPilotCredentials savedPilot = _rememberedPilot?.Load() ?? new RememberedPilotCredentials(null, null);
            ServerPilotOptions options = _pilotSession.Options;

            // H4: a persisted or configured address outside the authorized origins is
            // discarded here, before it can reach a credential prompt or network probe.
            string? configuredUrl = ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                    options.BaseUrl, options, out Uri? configuredUri, out _)
                ? configuredUri!.AbsoluteUri
                : null;
            string? savedUrl = ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                    savedPilot.ServerUrl, options, out Uri? savedUri, out _)
                ? savedUri!.AbsoluteUri
                : null;

            string initialUrl = configuredUrl
                ?? savedUrl
                ?? options.SingleAuthorizedServerOrigin
                ?? string.Empty;

            if (IsOfficeBindingMode)
            {
                // Load binding strictly from IOfficeDeviceBindingStore (office-binding.json),
                // NEVER from RememberedPilotLogin.SchoolCode or a default school.
                string? pinnedOrigin = configuredUrl ?? options.SingleAuthorizedServerOrigin;
                OfficeDeviceBindingWithSecret? candidate = SafeLoadOfficeBinding(pinnedOrigin);
                if (candidate is not null
                    && ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                        candidate.Binding.ServerOrigin, options, out Uri? boundUri, out _))
                {
                    _activeBinding = candidate;
                    initialUrl = configuredUrl ?? boundUri!.AbsoluteUri;
                }
            }

            ServerUrl = initialUrl;
            if (savedUrl is not null && !string.IsNullOrWhiteSpace(savedPilot.UserName))
            {
                Username = savedPilot.UserName;
                RememberMe = true;
            }

            // Legacy remembered files carry schoolCode only when OfficeBindingMode is disabled;
            // in two-field bound mode, pilot-login.json schoolCode is ignored completely.
            if (!IsOfficeBindingMode && !string.IsNullOrWhiteSpace(savedPilot.SchoolCode))
            {
                SchoolCode = savedPilot.SchoolCode;
            }
        }
        else
        {
            string? saved = _remembered?.Load();
            if (saved is not null)
            {
                Username = saved;
                RememberMe = true;
            }
        }
    }

    /// <summary>
    /// Test seam: replaces the throwaway change-password transport. Null in
    /// production (the pilot transport handler is used).
    /// </summary>
    internal Func<Uri, HttpClient>? PilotChangePasswordClientFactory { get; set; }

    /// <summary>
    /// Test seam: replaces the pre-session office-binding HTTP transport.
    /// Null in production (the pilot transport handler is used).
    /// </summary>
    internal Func<Uri, HttpClient>? PilotOfficeBindingClientFactory { get; set; }

    public IAsyncRelayCommand<object?> LoginCommand { get; }

    public IAsyncRelayCommand<object?> ChangePasswordCommand { get; }

    public IAsyncRelayCommand<object?> BindWithEnrollmentCommand { get; }

    public IAsyncRelayCommand<object?> BindWithDirecteurCommand { get; }

    public IAsyncRelayCommand ChangeSchoolCommand { get; }

    /// <summary>Raised after a successful login so the window can close.</summary>
    public event Action? LoginSucceeded;

    /// <summary>Raised after a failed login so the window can show ErrorMessage.</summary>
    public event Action? LoginFailed;

    /// <summary>D-RF7: the password is temporary; show the change step.</summary>
    public event Action? PasswordChangeRequired;

    /// <summary>Raised when the change step fails so the window can show ErrorMessage.</summary>
    public event Action? PasswordChangeFailed;

    /// <summary>Raised after binding succeeds or a binding is cleared/revoked so UI controls resync.</summary>
    public event Action? BindingStateChanged;

    /// <summary>Raised when a bind attempt fails so the window can display ErrorMessage and clear secrets.</summary>
    public event Action? BindingFailed;

    public bool IsPilotMode => _pilotSession is { IsPilotMode: true };

    public bool IsOfficeBindingMode => IsPilotMode
        && _pilotSession!.Options.TenantRoutingEnabled
        && _pilotSession.Options.OfficeBindingEnabled;

    public bool HasActiveOfficeBinding => _activeBinding is not null;

    public bool IsBoundLoginMode => IsOfficeBindingMode && HasActiveOfficeBinding;

    public bool IsPasswordChangeStep
    {
        get => _isPasswordChangeStep;
        private set
        {
            if (SetProperty(ref _isPasswordChangeStep, value))
            {
                NotifyModePropertiesChanged();
            }
        }
    }

    public bool IsBindOfficePanelVisible => !IsPasswordChangeStep && IsOfficeBindingMode && !HasActiveOfficeBinding;

    public bool IsLoginPanelVisible => !IsPasswordChangeStep && (!IsOfficeBindingMode || HasActiveOfficeBinding);

    public bool IsChangePasswordPanelVisible => IsPasswordChangeStep;

    public bool IsBoundSchoolBannerVisible => !IsPasswordChangeStep && IsBoundLoginMode;

    public bool IsLoginServerUrlVisible => IsPilotMode && !IsBoundLoginMode;

    public bool IsLegacyFirstSetupVisible => IsFirstSetupVisible && !IsOfficeBindingMode;

    public bool IsEnrollmentBindSelected => !UseDirecteurBinding;

    public string? BoundSchoolDisplayName => _activeBinding?.Binding.SchoolDisplayName ?? _activeBinding?.Binding.SchoolCode;

    public string? BoundSchoolCode => _activeBinding?.Binding.SchoolCode;

    public string? BoundOfficeLabel => _activeBinding?.Binding.OfficeLabel;

    public string? BoundSchoolLogoBase64 => _activeBinding?.Binding.LogoBase64;

    public Guid? BoundBindingId => _activeBinding?.Binding.BindingId;

    public string HeadingLabel => IsPilotMode
        ? (IsPasswordChangeStep
            ? _localizer.GetString("Pilot.ChangePasswordHeading")
            : (IsBindOfficePanelVisible
                ? _localizer.GetString("Pilot.OfficeBinding.BindHeading")
                : _localizer.GetString("Pilot.LoginHeading")))
        : "تسجيل الدخول";

    public string? SubtitleLabel => IsPilotMode ? _localizer.GetString("Pilot.LoginSubtitle") : null;

    public string ServerUrlLabel => _localizer.GetString("Pilot.ServerUrlLabel");

    public string OfficeLabelLabel => _localizer.GetString("Pilot.OfficeBinding.OfficeLabel");

    public string OfficeLabelWatermark => _localizer.GetString("Pilot.OfficeBinding.OfficeLabelWatermark");

    public string ModeEnrollmentLabel => _localizer.GetString("Pilot.OfficeBinding.ModeEnrollment");

    public string ModeDirecteurLabel => _localizer.GetString("Pilot.OfficeBinding.ModeDirecteur");

    public string EnrollmentTokenLabel => _localizer.GetString("Pilot.OfficeBinding.EnrollmentTokenLabel");

    public string DirecteurUserLabel => _localizer.GetString("Pilot.OfficeBinding.DirecteurUserLabel");

    public string DirecteurPasswordLabel => _localizer.GetString("Pilot.OfficeBinding.DirecteurPasswordLabel");

    public string BindButtonLabel => _localizer.GetString("Pilot.OfficeBinding.BindButton");

    public string ChangeSchoolButtonLabel => _localizer.GetString("Pilot.OfficeBinding.ChangeSchoolButton");

    public string NewSchoolLinkLabel => _localizer.GetString("Pilot.OfficeBinding.NewSchoolLink");

    public string BoundBadgeLabel => _localizer.GetString("Pilot.OfficeBinding.BoundBadge");

    /// <summary>Tenant routing is opt-in; hidden in single mode and hidden in bound two-field mode.</summary>
    public bool IsSchoolCodeVisible => IsPilotMode
        && _pilotSession!.Options.TenantRoutingEnabled
        && !_pilotSession.Options.OfficeBindingEnabled;

    /// <summary>Wave-8 first-setup entry: visible only when the pilot session
    /// explicitly enabled it (ServerPilot:FirstSetupEnabled, default false and
    /// absent from appsettings.json). Hidden means byte-identical login.</summary>
    public bool IsFirstSetupVisible => IsPilotMode && _pilotSession!.Options.FirstSetupEnabled;

    /// <summary>Caption of the first-setup entry button (resource key already shipped in ar; fr added by patch 04).</summary>
    public string FirstSetupOpenLabel => _localizer.GetString("Pilot.FirstSetup.Open");

    public string SchoolCodeLabel => _localizer.GetString("Pilot.SchoolCodeLabel");

    /// <summary>
    /// School pinned at the login step for the forced password-change step (T05).
    /// The change request always uses this value, never a later edit of the field.
    /// </summary>
    public string? PasswordChangeSchoolCode
    {
        get => _pendingSchoolCode;
        private set
        {
            if (SetProperty(ref _pendingSchoolCode, value))
            {
                OnPropertyChanged(nameof(PasswordChangeSchoolLabel));
            }
        }
    }

    public string? PasswordChangeSchoolLabel =>
        string.IsNullOrWhiteSpace(_pendingSchoolCode) ? null : _pendingSchoolCode;

    public bool IsServerUrlLocked => IsPilotMode && _pilotSession!.Options.SingleAuthorizedServerOrigin is not null;

    public string ServerUrl
    {
        get => _serverUrl;
        set => SetProperty(ref _serverUrl, value);
    }

    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value);
    }

    public string SchoolCode
    {
        get => _schoolCode;
        set => SetProperty(ref _schoolCode, value);
    }

    public string OfficeLabel
    {
        get => _officeLabel;
        set => SetProperty(ref _officeLabel, value);
    }

    public string DirecteurUsername
    {
        get => _directeurUsername;
        set => SetProperty(ref _directeurUsername, value);
    }

    public bool UseDirecteurBinding
    {
        get => _useDirecteurBinding;
        set
        {
            if (SetProperty(ref _useDirecteurBinding, value))
            {
                OnPropertyChanged(nameof(IsEnrollmentBindSelected));
            }
        }
    }

    public bool RememberMe
    {
        get => _rememberMe;
        set => SetProperty(ref _rememberMe, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public async Task<bool> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RememberMe = request.RememberMe;
        using IDisposable busy = BeginBusy();
        try
        {
            if (IsPilotMode)
            {
                return await LoginPilotAsync(request, ct).ConfigureAwait(true);
            }

            var result = await _login!.LoginAsync(Username.Trim(), request.Password, ct).ConfigureAwait(true);
            if (result.PasswordChangeRequired)
            {
                _pendingUserId = result.UserId;
                IsPasswordChangeStep = true;
                ErrorMessage = null;
                PasswordChangeRequired?.Invoke();
                return false;
            }

            if (!result.Succeeded)
            {
                ErrorMessage = result.Message;
                LoginFailed?.Invoke();
                return false;
            }

            _remembered?.Save(request.RememberMe ? Username : null);
            ErrorMessage = null;
            LoginSucceeded?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            LoginFailed?.Invoke();
            return false;
        }
    }

    private async Task<bool> LoginPilotAsync(LoginRequest request, CancellationToken ct)
    {
        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                ServerUrl,
                _pilotSession!.Options,
                out Uri? serverUri,
                out string urlErrorKey))
        {
            ErrorMessage = _localizer.GetString(urlErrorKey);
            LoginFailed?.Invoke();
            return false;
        }

        string trimmedUser = Username.Trim();
        if (string.IsNullOrWhiteSpace(trimmedUser) || string.IsNullOrWhiteSpace(request.Password))
        {
            ErrorMessage = _localizer.GetString("Pilot.UsernameAndPasswordRequired");
            LoginFailed?.Invoke();
            return false;
        }

        if (IsOfficeBindingMode)
        {
            OfficeDeviceBindingWithSecret? binding = _activeBinding;
            if (binding is null)
            {
                ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.Invalid");
                LoginFailed?.Invoke();
                return false;
            }

            if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                    binding.Binding.ServerOrigin,
                    _pilotSession.Options,
                    out Uri? boundServerUri,
                    out string boundUrlErrorKey))
            {
                ClearActiveBindingState(preserveError: false);
                ErrorMessage = _localizer.GetString(boundUrlErrorKey);
                LoginFailed?.Invoke();
                return false;
            }

            try
            {
                await _pilotSession.LoginAsync(
                    boundServerUri!,
                    trimmedUser,
                    request.Password,
                    binding.Binding.SchoolCode,
                    binding.HeaderValue,
                    ct).ConfigureAwait(true);

                // Bound workstations store only origin + last username in RememberedPilotLogin
                // (never schoolCode or any binding secret).
                _rememberedPilot?.SaveForBoundOffice(
                    request.RememberMe ? boundServerUri!.AbsoluteUri : null,
                    request.RememberMe ? trimmedUser : null);
                ErrorMessage = null;
                LoginSucceeded?.Invoke();
                return true;
            }
            catch (Pencil2ApiException apiEx) when (string.Equals(
                apiEx.ErrorCode,
                LoginService.PasswordChangeRequiredCode,
                StringComparison.OrdinalIgnoreCase))
            {
                PasswordChangeSchoolCode = binding.Binding.SchoolCode;
                _pendingPasswordChangeReference = apiEx.PasswordChangeReference;
                IsPasswordChangeStep = true;
                ErrorMessage = null;
                PasswordChangeRequired?.Invoke();
                return false;
            }
            catch (Pencil2ApiException apiEx) when (IsOfficeBindingRejection(apiEx))
            {
                HandleBindingRejected(apiEx.ErrorCode);
                LoginFailed?.Invoke();
                return false;
            }
        }

        // T20 (client side): an invalid or missing school code is rejected before
        // any network call, so no school database can be probed without routing.
        string? normalizedSchoolCode = null;
        if (_pilotSession!.Options.TenantRoutingEnabled)
        {
            try
            {
                normalizedSchoolCode = LoginCode.Normalize(SchoolCode);
            }
            catch (ArgumentException)
            {
                ErrorMessage = _localizer.GetString("Pilot.SchoolCodeInvalid");
                LoginFailed?.Invoke();
                return false;
            }
        }
        else if (!string.IsNullOrWhiteSpace(SchoolCode))
        {
            try
            {
                normalizedSchoolCode = LoginCode.Normalize(SchoolCode);
            }
            catch (ArgumentException)
            {
                normalizedSchoolCode = null;
            }
        }

        try
        {
            await _pilotSession.LoginAsync(serverUri!, trimmedUser, request.Password, normalizedSchoolCode, ct).ConfigureAwait(true);
            _rememberedPilot?.Save(
                request.RememberMe ? serverUri!.AbsoluteUri : null,
                request.RememberMe ? trimmedUser : null,
                request.RememberMe ? normalizedSchoolCode : null);
            ErrorMessage = null;
            LoginSucceeded?.Invoke();
            return true;
        }
        catch (Pencil2ApiException apiEx) when (string.Equals(
            apiEx.ErrorCode,
            LoginService.PasswordChangeRequiredCode,
            StringComparison.OrdinalIgnoreCase))
        {
            // T05: pin the school (and the one-time reference) from THIS login
            // attempt. Editing the code field afterwards cannot retarget the
            // password change to another school.
            PasswordChangeSchoolCode = normalizedSchoolCode;
            _pendingPasswordChangeReference = apiEx.PasswordChangeReference;
            IsPasswordChangeStep = true;
            ErrorMessage = null;
            PasswordChangeRequired?.Invoke();
            return false;
        }
    }

    public async Task<bool> BindWithEnrollmentAsync(string enrollmentToken, CancellationToken ct = default)
    {
        if (!IsOfficeBindingMode)
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            if (!TryValidateBindingInputs(out Uri? serverUri, out string? normalizedCode, out string? trimmedLabel))
            {
                BindingFailed?.Invoke();
                return false;
            }

            string trimmedToken = (enrollmentToken ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(trimmedToken))
            {
                ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.EnrollmentTokenRequired");
                BindingFailed?.Invoke();
                return false;
            }

            var client = new OfficeDeviceBindingClient(_pilotSession!.Options, PilotOfficeBindingClientFactory);
            OfficeBindingCredentialsResponse response = await client
                .RedeemEnrollmentAsync(serverUri!, normalizedCode!, trimmedLabel!, trimmedToken, ct)
                .ConfigureAwait(true);

            PersistNewBinding(serverUri!, response);
            ErrorMessage = null;
            BindingStateChanged?.Invoke();
            return true;
        }
        catch (Pencil2ApiException apiEx) when (apiEx.StatusCode == System.Net.HttpStatusCode.Unauthorized
            || string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.EnrollmentInvalid, StringComparison.OrdinalIgnoreCase))
        {
            ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.EnrollmentRejected");
            BindingFailed?.Invoke();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.StoreError");
            BindingFailed?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            BindingFailed?.Invoke();
            return false;
        }
    }

    public async Task<bool> BindWithDirecteurAsync(DirecteurBindRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsOfficeBindingMode)
        {
            return false;
        }

        using IDisposable busy = BeginBusy();
        try
        {
            if (!TryValidateBindingInputs(out Uri? serverUri, out string? normalizedCode, out string? trimmedLabel))
            {
                BindingFailed?.Invoke();
                return false;
            }

            string trimmedUser = DirecteurUsername.Trim();
            if (string.IsNullOrWhiteSpace(trimmedUser) || string.IsNullOrWhiteSpace(request.Password))
            {
                ErrorMessage = _localizer.GetString("Pilot.UsernameAndPasswordRequired");
                BindingFailed?.Invoke();
                return false;
            }

            var client = new OfficeDeviceBindingClient(_pilotSession!.Options, PilotOfficeBindingClientFactory);
            OfficeBindingCredentialsResponse response = await client
                .BindWithDirecteurAsync(serverUri!, normalizedCode!, trimmedLabel!, trimmedUser, request.Password, ct)
                .ConfigureAwait(true);

            PersistNewBinding(serverUri!, response);
            Username = trimmedUser;
            _pendingDirecteurBind = null;
            ErrorMessage = null;
            BindingStateChanged?.Invoke();
            return true;
        }
        catch (Pencil2ApiException apiEx) when (string.Equals(
            apiEx.ErrorCode,
            LoginService.PasswordChangeRequiredCode,
            StringComparison.OrdinalIgnoreCase))
        {
            if (ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                    ServerUrl, _pilotSession!.Options, out Uri? serverUri, out _))
            {
                string normalizedCode = LoginCode.Normalize(SchoolCode);
                string trimmedUser = DirecteurUsername.Trim();
                _pendingDirecteurBind = new PendingDirecteurBind(
                    serverUri!,
                    normalizedCode,
                    OfficeLabel.Trim(),
                    trimmedUser);
                PasswordChangeSchoolCode = normalizedCode;
                _pendingPasswordChangeReference = apiEx.PasswordChangeReference;
                Username = trimmedUser;
                IsPasswordChangeStep = true;
                ErrorMessage = null;
                PasswordChangeRequired?.Invoke();
                return false;
            }

            ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.DirecteurRejected");
            BindingFailed?.Invoke();
            return false;
        }
        catch (Pencil2ApiException apiEx) when (apiEx.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.DirecteurRejected");
            BindingFailed?.Invoke();
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.StoreError");
            BindingFailed?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            BindingFailed?.Invoke();
            return false;
        }
    }

    public async Task<bool> VerifyCurrentBindingAsync(CancellationToken ct = default)
    {
        if (!IsBoundLoginMode || _activeBinding is not { } binding)
        {
            return false;
        }

        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                binding.Binding.ServerOrigin, _pilotSession!.Options, out Uri? serverUri, out _))
        {
            ClearActiveBindingState(preserveError: false);
            return false;
        }

        try
        {
            var client = new OfficeDeviceBindingClient(_pilotSession.Options, PilotOfficeBindingClientFactory);
            OfficeBindingCurrentResponse current = await client
                .VerifyCurrentAsync(serverUri!, binding.Binding.SchoolCode, binding.HeaderValue, ct)
                .ConfigureAwait(true);

            _officeBindingStore?.UpdateMetadata(current.BindingId, current.SchoolDisplayName, current.LogoBase64);
            _activeBinding = _activeBinding with
            {
                Binding = _activeBinding.Binding with
                {
                    SchoolDisplayName = current.SchoolDisplayName,
                    LogoBase64 = current.LogoBase64,
                },
            };
            NotifyModePropertiesChanged();
            BindingStateChanged?.Invoke();
            return true;
        }
        catch (Pencil2ApiException apiEx) when (IsOfficeBindingRejection(apiEx))
        {
            HandleBindingRejected(apiEx.ErrorCode);
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Transient offline/network failures keep the stored local binding intact until
            // an actual auth attempt or server check confirms validity or revocation.
            return true;
        }
    }

    public Task ChangeSchoolAsync()
    {
        if (!IsOfficeBindingMode)
        {
            return Task.CompletedTask;
        }

        _pilotSession?.ClearLocalSession();
        _rememberedPilot?.Clear();
        _pendingDirecteurBind = null;
        _pendingPasswordChangeReference = null;
        PasswordChangeSchoolCode = null;
        IsPasswordChangeStep = false;
        Username = string.Empty;
        SchoolCode = string.Empty;
        DirecteurUsername = string.Empty;
        OfficeLabel = string.Empty;
        ErrorMessage = null;
        ClearActiveBindingState(preserveError: true);
        return Task.CompletedTask;
    }

    /// <summary>
    /// D-RF7: completes the temporary-password handoff. Only a successful change
    /// signs the user in and lets the window open the shell.
    /// </summary>
    public async Task<bool> ChangePasswordAsync(
        PasswordChangeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using IDisposable busy = BeginBusy();
        try
        {
            if (!string.Equals(request.NewPassword, request.ConfirmPassword, StringComparison.Ordinal))
            {
                ErrorMessage = "كلمتا المرور الجديدتان غير متطابقتين";
                PasswordChangeFailed?.Invoke();
                return false;
            }

            if (IsPilotMode)
            {
                if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                        ServerUrl,
                        _pilotSession!.Options,
                        out Uri? serverUri,
                        out string urlErrorKey))
                {
                    ErrorMessage = _localizer.GetString(urlErrorKey);
                    PasswordChangeFailed?.Invoke();
                    return false;
                }

                string userName = Username.Trim();
                if (string.IsNullOrWhiteSpace(userName))
                {
                    ErrorMessage = _localizer.GetString("Pilot.UsernameAndPasswordRequired");
                    PasswordChangeFailed?.Invoke();
                    return false;
                }

                // T05: always use the school pinned at login (or active binding), never the current
                // field value, and carry the one-time reference when issued.
                string? pinnedSchoolCode = _activeBinding?.Binding.SchoolCode ?? PasswordChangeSchoolCode;
                if (_pilotSession!.Options.TenantRoutingEnabled && string.IsNullOrWhiteSpace(pinnedSchoolCode))
                {
                    ErrorMessage = _localizer.GetString("Pilot.SchoolCodeInvalid");
                    PasswordChangeFailed?.Invoke();
                    return false;
                }

                string? activeBindingHeader = _activeBinding?.HeaderValue;

                // The change response already carries the one usable session:
                // hand it to the normal session setup instead of signing in again.
                LoginResponse login = await ChangePilotPasswordAsync(
                    serverUri!,
                    new ChangePasswordRequest(
                        userName,
                        request.CurrentPassword,
                        request.NewPassword)
                    {
                        PasswordChangeReference = _pendingPasswordChangeReference,
                    },
                    pinnedSchoolCode,
                    activeBindingHeader,
                    ct).ConfigureAwait(true);

                if (_pendingDirecteurBind is { } pendingBind && IsOfficeBindingMode)
                {
                    // First-device bind hit MUST_CHANGE_PASSWORD: bind now using the newly
                    // activated password and then establish an office-pinned session.
                    var bindClient = new OfficeDeviceBindingClient(_pilotSession.Options, PilotOfficeBindingClientFactory);
                    OfficeBindingCredentialsResponse bound = await bindClient
                        .BindWithDirecteurAsync(
                            pendingBind.ServerUri,
                            pendingBind.SchoolCode,
                            pendingBind.OfficeLabel,
                            pendingBind.DirecteurUserName,
                            request.NewPassword,
                            ct)
                        .ConfigureAwait(true);
                    PersistNewBinding(pendingBind.ServerUri, bound);
                    _pendingDirecteurBind = null;
                    _pendingPasswordChangeReference = null;
                    IsPasswordChangeStep = false;
                    await _pilotSession.LoginAsync(
                        pendingBind.ServerUri,
                        pendingBind.DirecteurUserName,
                        request.NewPassword,
                        pendingBind.SchoolCode,
                        _activeBinding!.HeaderValue,
                        ct).ConfigureAwait(true);
                    _rememberedPilot?.SaveForBoundOffice(
                        RememberMe ? pendingBind.ServerUri.AbsoluteUri : null,
                        RememberMe ? pendingBind.DirecteurUserName : null);
                    ErrorMessage = null;
                    BindingStateChanged?.Invoke();
                    LoginSucceeded?.Invoke();
                    return true;
                }

                _pilotSession!.CompleteLoginAsync(serverUri!, login, pinnedSchoolCode, activeBindingHeader);
                if (IsOfficeBindingMode)
                {
                    _rememberedPilot?.SaveForBoundOffice(
                        RememberMe ? serverUri!.AbsoluteUri : null,
                        RememberMe ? userName : null);
                }
                else
                {
                    _rememberedPilot?.Save(
                        RememberMe ? serverUri!.AbsoluteUri : null,
                        RememberMe ? userName : null,
                        RememberMe ? pinnedSchoolCode : null);
                }
                _pendingPasswordChangeReference = null;
                IsPasswordChangeStep = false;
                ErrorMessage = null;
                LoginSucceeded?.Invoke();
                return true;
            }

            if (_pendingUserId <= 0)
            {
                ErrorMessage = "ابدأ بتسجيل الدخول من جديد";
                PasswordChangeFailed?.Invoke();
                return false;
            }

            LoginResult result = await _login!.CompletePasswordChangeAsync(
                _pendingUserId, request.CurrentPassword, request.NewPassword, ct).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                ErrorMessage = result.Message;
                PasswordChangeFailed?.Invoke();
                return false;
            }

            _remembered?.Save(RememberMe ? Username : null);
            _pendingUserId = 0;
            ErrorMessage = null;
            LoginSucceeded?.Invoke();
            return true;
        }
        catch (Pencil2ApiException apiEx) when (IsOfficeBindingMode && IsOfficeBindingRejection(apiEx))
        {
            HandleBindingRejected(apiEx.ErrorCode);
            PasswordChangeFailed?.Invoke();
            return false;
        }
        catch (Exception ex)
        {
            UserError error = DescribeError(ex);
            if (error.Kind == ErrorKind.Cancelled)
            {
                return false;
            }

            ErrorMessage = error.Message;
            PasswordChangeFailed?.Invoke();
            return false;
        }
    }

    private async Task<LoginResponse> ChangePilotPasswordAsync(
        Uri serverUri,
        ChangePasswordRequest request,
        string? schoolCode,
        string? officeBinding,
        CancellationToken ct)
    {
        using HttpClient httpClient = PilotChangePasswordClientFactory?.Invoke(serverUri)
            ?? new HttpClient(PilotTransport.CreateHandler(_pilotSession!.Options))
            {
                BaseAddress = serverUri,
                Timeout = TimeSpan.FromSeconds(_pilotSession!.Options.RequestTimeoutSeconds),
            };
        using HttpRequestMessage message = new(
            HttpMethod.Post,
            new Uri("api/v1/auth/change-password", UriKind.Relative))
        {
            Content = JsonContent.Create(request),
        };
        if (!string.IsNullOrWhiteSpace(schoolCode))
        {
            message.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.SchoolCode,
                schoolCode.Trim());
        }

        if (!string.IsNullOrWhiteSpace(officeBinding))
        {
            message.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.OfficeBinding,
                officeBinding.Trim());
        }

        message.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion,
            _pilotSession!.Options.EffectiveClientAppVersion);

        using HttpResponseMessage response = await httpClient
            .SendAsync(message, ct)
            .ConfigureAwait(true);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(true);
        }

        LoginResponse? login = await response.Content
            .ReadFromJsonAsync<LoginResponse>(ct)
            .ConfigureAwait(true);
        if (login is null)
        {
            throw new Pencil2ApiException(
                response.StatusCode,
                "EMPTY_RESPONSE",
                "Server returned an empty JSON response.");
        }

        return login;
    }

    private static async Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        string fallbackCode = "HTTP_" + ((int)response.StatusCode).ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        string fallbackMessage = $"API request failed with status {(int)response.StatusCode}.";
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                ApiErrorResponse? apiError = JsonSerializer.Deserialize<ApiErrorResponse>(
                    rawBody,
                    ApiJsonOptions);
                if (apiError is not null)
                {
                    return new Pencil2ApiException(
                        response.StatusCode,
                        string.IsNullOrWhiteSpace(apiError.Code) ? fallbackCode : apiError.Code,
                        string.IsNullOrWhiteSpace(apiError.Message) ? fallbackMessage : apiError.Message,
                        apiError.FailureKind,
                        apiError.TraceId,
                        passwordChangeReference: apiError.PasswordChangeReference);
                }
            }
            catch (JsonException)
            {
                // A reverse proxy may return an unstructured response.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }

    public override void Dispose()
    {
        if (_pilotSession is not null)
        {
            _pilotSession.OfficeBindingInvalidated -= OnPilotOfficeBindingInvalidated;
        }

        base.Dispose();
    }

    private OfficeDeviceBindingWithSecret? SafeLoadOfficeBinding(string? expectedServerUrl)
    {
        if (_officeBindingStore is null)
        {
            return null;
        }

        try
        {
            return _officeBindingStore.Load(expectedServerUrl);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool TryValidateBindingInputs(
        out Uri? serverUri,
        out string? normalizedCode,
        out string? trimmedLabel)
    {
        serverUri = null;
        normalizedCode = null;
        trimmedLabel = null;

        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                ServerUrl,
                _pilotSession!.Options,
                out serverUri,
                out string urlErrorKey))
        {
            ErrorMessage = _localizer.GetString(urlErrorKey);
            return false;
        }

        try
        {
            normalizedCode = LoginCode.Normalize(SchoolCode);
        }
        catch (ArgumentException)
        {
            ErrorMessage = _localizer.GetString("Pilot.SchoolCodeInvalid");
            return false;
        }

        trimmedLabel = (OfficeLabel ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedLabel))
        {
            ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.LabelRequired");
            return false;
        }

        return true;
    }

    private void PersistNewBinding(Uri serverUri, OfficeBindingCredentialsResponse response)
    {
        if (_officeBindingStore is null)
        {
            throw new InvalidOperationException("No IOfficeDeviceBindingStore is configured for office binding.");
        }

        ServerPilotOptions.TryNormalizeOrigin(serverUri.AbsoluteUri, out string normalizedOrigin);
        var binding = new OfficeDeviceBindingWithSecret(
            new OfficeDeviceBinding(
                normalizedOrigin,
                response.TenantId,
                LoginCode.Normalize(response.SchoolCode),
                response.SchoolDisplayName,
                response.LogoBase64,
                response.BindingId,
                response.OfficeLabel,
                response.BoundAtUtc),
            response.BindingSecret);
        _officeBindingStore.Save(binding);
        _activeBinding = binding;
        SchoolCode = string.Empty;
        OfficeLabel = string.Empty;
        DirecteurUsername = string.Empty;
        NotifyModePropertiesChanged();
    }

    private void ClearActiveBindingState(bool preserveError)
    {
        try
        {
            _officeBindingStore?.Clear();
        }
        catch (Exception)
        {
            // Best-effort local clear.
        }

        _activeBinding = null;
        if (!preserveError)
        {
            ErrorMessage = null;
        }

        NotifyModePropertiesChanged();
        BindingStateChanged?.Invoke();
    }

    private void HandleBindingRejected(string? errorCode)
    {
        _rememberedPilot?.Clear();
        _pendingDirecteurBind = null;
        _pendingPasswordChangeReference = null;
        PasswordChangeSchoolCode = null;
        IsPasswordChangeStep = false;
        ErrorMessage = string.Equals(errorCode, OfficeBindingErrorCodes.OfficeBindingRevoked, StringComparison.OrdinalIgnoreCase)
            ? _localizer.GetString("Pilot.OfficeBinding.Revoked")
            : _localizer.GetString("Pilot.OfficeBinding.Invalid");
        ClearActiveBindingState(preserveError: true);
    }

    private void OnPilotOfficeBindingInvalidated()
    {
        _activeBinding = null;
        _pendingDirecteurBind = null;
        _pendingPasswordChangeReference = null;
        IsPasswordChangeStep = false;
        ErrorMessage = _localizer.GetString("Pilot.OfficeBinding.Revoked");
        NotifyModePropertiesChanged();
        BindingStateChanged?.Invoke();
    }

    private static bool IsOfficeBindingRejection(Pencil2ApiException apiEx) =>
        apiEx.StatusCode == System.Net.HttpStatusCode.Unauthorized
        && (string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.OfficeBindingRevoked, StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.OfficeBindingInvalid, StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.OfficeBindingRequired, StringComparison.OrdinalIgnoreCase));

    private void NotifyModePropertiesChanged()
    {
        OnPropertyChanged(nameof(HasActiveOfficeBinding));
        OnPropertyChanged(nameof(IsBoundLoginMode));
        OnPropertyChanged(nameof(IsBindOfficePanelVisible));
        OnPropertyChanged(nameof(IsLoginPanelVisible));
        OnPropertyChanged(nameof(IsChangePasswordPanelVisible));
        OnPropertyChanged(nameof(IsBoundSchoolBannerVisible));
        OnPropertyChanged(nameof(IsLoginServerUrlVisible));
        OnPropertyChanged(nameof(IsLegacyFirstSetupVisible));
        OnPropertyChanged(nameof(BoundSchoolDisplayName));
        OnPropertyChanged(nameof(BoundSchoolCode));
        OnPropertyChanged(nameof(BoundOfficeLabel));
        OnPropertyChanged(nameof(BoundSchoolLogoBase64));
        OnPropertyChanged(nameof(BoundBindingId));
        OnPropertyChanged(nameof(HeadingLabel));
    }
}
