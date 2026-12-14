// Login dialog view-model: thin orchestration over LoginService (all
// verification/lockout logic stays in the service). The password travels as a
// command parameter because PasswordBox cannot bind. Unexpected failures show
// the generic error text (the pre-shell window has no toast surface).

using CommunityToolkit.Mvvm.Input;
using System.Net.Http;
using System.Net.Http.Json;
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

public sealed class LoginViewModel : PageViewModel
{
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly LoginService? _login;
    private readonly RememberedLogin? _remembered;
    private readonly PilotSessionState? _pilotSession;
    private readonly RememberedPilotLogin? _rememberedPilot;
    private readonly ILocalizer _localizer;
    private string _serverUrl = string.Empty;
    private string _username = string.Empty;
    private string _schoolCode = string.Empty;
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
        ILocalizer? localizer = null)
        : base(errors)
    {
        _login = login;
        _remembered = remembered;
        _pilotSession = pilotSession;
        _rememberedPilot = rememberedPilot;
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

        if (IsPilotMode)
        {
            RememberedPilotCredentials savedPilot = _rememberedPilot?.Load() ?? new RememberedPilotCredentials(null, null);
            ServerPilotOptions options = _pilotSession!.Options;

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

            ServerUrl = configuredUrl
                ?? savedUrl
                ?? options.SingleAuthorizedServerOrigin
                ?? string.Empty;
            if (savedUrl is not null && !string.IsNullOrWhiteSpace(savedPilot.UserName))
            {
                Username = savedPilot.UserName;
                RememberMe = true;
            }

            // Legacy remembered files carry no code: the field stays empty and the
            // user must enter the school code before tenant-routed sign-in (§1.5).
            if (!string.IsNullOrWhiteSpace(savedPilot.SchoolCode))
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

    public IAsyncRelayCommand<object?> LoginCommand { get; }

    public IAsyncRelayCommand<object?> ChangePasswordCommand { get; }

    /// <summary>Raised after a successful login so the window can close.</summary>
    public event Action? LoginSucceeded;

    /// <summary>Raised after a failed login so the window can show ErrorMessage.</summary>
    public event Action? LoginFailed;

    /// <summary>D-RF7: the password is temporary; show the change step.</summary>
    public event Action? PasswordChangeRequired;

    /// <summary>Raised when the change step fails so the window can show ErrorMessage.</summary>
    public event Action? PasswordChangeFailed;

    public bool IsPilotMode => _pilotSession is { IsPilotMode: true };

    public string HeadingLabel => IsPilotMode ? _localizer.GetString("Pilot.LoginHeading") : "تسجيل الدخول";

    public string? SubtitleLabel => IsPilotMode ? _localizer.GetString("Pilot.LoginSubtitle") : null;

    public string ServerUrlLabel => _localizer.GetString("Pilot.ServerUrlLabel");

    /// <summary>Tenant routing is opt-in; single mode hides the school field entirely.</summary>
    public bool IsSchoolCodeVisible => IsPilotMode && _pilotSession!.Options.TenantRoutingEnabled;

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
            ErrorMessage = null;
            PasswordChangeRequired?.Invoke();
            return false;
        }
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

                // T05: always use the school pinned at login, never the current
                // field value, and carry the one-time reference when issued.
                string? pinnedSchoolCode = PasswordChangeSchoolCode;
                if (_pilotSession!.Options.TenantRoutingEnabled && string.IsNullOrWhiteSpace(pinnedSchoolCode))
                {
                    ErrorMessage = _localizer.GetString("Pilot.SchoolCodeInvalid");
                    PasswordChangeFailed?.Invoke();
                    return false;
                }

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
                    ct).ConfigureAwait(true);
                _pilotSession!.CompleteLoginAsync(serverUri!, login, pinnedSchoolCode);
                _rememberedPilot?.Save(
                    RememberMe ? serverUri!.AbsoluteUri : null,
                    RememberMe ? userName : null,
                    RememberMe ? pinnedSchoolCode : null);
                _pendingPasswordChangeReference = null;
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
}
