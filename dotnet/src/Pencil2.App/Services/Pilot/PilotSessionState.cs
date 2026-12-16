using System.Net;
using System.Net.Http;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;
using Serilog;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Owns the active HTTPS pilot session, server metadata (<c>SessionInfoDto</c>,
/// <c>SettingsBootstrapResponse</c>, <c>CalendarYearsOverviewResponse</c>),
/// and centralized handling for token revocation/expiration and <c>X-Config-Version</c> changes.
/// </summary>
public sealed class PilotSessionState : IDisposable
{
    private readonly ServerPilotOptions _options;
    private readonly SessionContext _sessionContext;
    private readonly Func<Uri, IPencil2PilotClient> _clientFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IOfficeDeviceBindingStore? _officeBindingStore;
    private readonly List<HttpClient> _ownedHttpClients = [];
    private readonly Lock _sync = new();
    // The shared client's event carries only a version. Keep the originating
    // scope across awaits, even when the next login completes without HTTP.
    private readonly AsyncLocal<RequestScope?> _requestScope = new();

    private IPencil2PilotClient? _client;
    private Uri? _serverBaseUri;
    private SessionInfoDto? _sessionInfo;
    private SchoolSessionIdentity? _currentSchool;
    private SettingsBootstrapResponse? _bootstrap;
    private CalendarYearsOverviewResponse? _calendarOverview;
    private DateTimeOffset? _expiresAtUtc;
    private long? _lastActivityTimestamp;
    private long _lastConfigVersion;
    private long _sessionEpoch;
    private int _expiryNotified;
    private bool _disposed;
    private OfficeMeasurements? _measurements;

    internal OfficeMeasurements? Measurements
    {
        get { lock (_sync) { return _measurements; } }
    }

    public PilotSessionState(
        ServerPilotOptions options,
        SessionContext sessionContext,
        Func<Uri, IPencil2PilotClient>? clientFactory = null,
        TimeProvider? timeProvider = null,
        IOfficeDeviceBindingStore? officeBindingStore = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sessionContext = sessionContext ?? throw new ArgumentNullException(nameof(sessionContext));
        _clientFactory = clientFactory ?? CreateDefaultClient;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _officeBindingStore = officeBindingStore;

        // A persisted/configured address outside the authorized origins is dropped here,
        // before it can be used for any credential, session, or network probe.
        if (!string.IsNullOrWhiteSpace(_options.BaseUrl)
            && ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                _options.BaseUrl,
                _options,
                out Uri? initialUri,
                out _))
        {
            _serverBaseUri = initialUri;
        }
    }

    internal string? DraftDirectory { get; init; }

    internal IOfficeDeviceBindingStore? OfficeBindingStore => _officeBindingStore;

    public bool IsPilotMode => _options.Enabled;

    public ServerPilotOptions Options => _options;

    public Uri? ServerBaseUri
    {
        get { lock (_sync) { return _serverBaseUri; } }
    }

    public SessionInfoDto? SessionInfo
    {
        get { lock (_sync) { return _sessionInfo; } }
    }

    /// <summary>
    /// Tenant identity pinned by the active session snapshot
    /// (<see cref="SessionInfoDto.School"/>). Null in preserved single-school mode
    /// and before sign-in. Late responses are validated against this snapshot.
    /// </summary>
    public SchoolSessionIdentity? School
    {
        get { lock (_sync) { return _currentSchool; } }
    }

    public SettingsBootstrapResponse? Bootstrap
    {
        get { lock (_sync) { return _bootstrap; } }
    }

    public CalendarYearsOverviewResponse? CalendarOverview
    {
        get { lock (_sync) { return _calendarOverview; } }
        internal set
        {
            lock (_sync)
            {
                _calendarOverview = value;
            }
            StateChanged?.Invoke();
        }
    }

    public DateTimeOffset? ExpiresAtUtc
    {
        get { lock (_sync) { return _expiresAtUtc; } }
    }

    public bool IsAuthenticated
    {
        get
        {
            lock (_sync)
            {
                return _client is not null
                    && !string.IsNullOrWhiteSpace(_client.SessionToken)
                    && _sessionContext.Current is not null;
            }
        }
    }

    public long LastConfigVersion => Volatile.Read(ref _lastConfigVersion);

    public string? DefaultSchoolYear
    {
        get
        {
            lock (_sync)
            {
                return _sessionInfo?.DefaultSchoolYear;
            }
        }
    }

    public event Action? SessionExpired;

    public event Action? OfficeBindingInvalidated;

    public event Action<long>? ConfigVersionChanged;

    public event Action? StateChanged;

    public IPencil2PilotClient RequireClient()
    {
        CheckIdleLockAndExpiry();
        lock (_sync)
        {
            if (_client is null || string.IsNullOrWhiteSpace(_client.SessionToken) || _sessionContext.Current is null)
            {
                throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
            }

            return _client;
        }
    }

    /// <summary>Records input from the active session's window.</summary>
    public void TouchActivity()
    {
        lock (_sync)
        {
            if (_client?.SessionToken is not null && !IsIdleOrExpiredLocked())
            {
                _lastActivityTimestamp = _timeProvider.GetTimestamp();
            }
        }
    }

    public bool CheckIdleLockAndExpiry() => EndIdleSession() is not null;

    /// <summary>
    /// Async idle/expiry lock used by the shell timer: clears the local session first
    /// (protecting the UI), then best-effort revokes the captured token on the server.
    /// </summary>
    public async Task<bool> LockSessionIfIdleOrExpiredAsync(CancellationToken ct = default)
    {
        EndedSession? ended = EndIdleSession();
        if (ended is null)
        {
            return false;
        }

        if (ended.Client is Pencil2HttpPilotClient client)
        {
            try
            {
                await client.RevokeSessionAsync(ended.Token, ended.SchoolCode, ended.OfficeBinding, ct).ConfigureAwait(false);
            }
            catch (Pencil2ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                // The server has already ended the session.
            }
            catch (Exception ex) when (ex is HttpRequestException or Pencil2ApiException or OperationCanceledException)
            {
                Log.Warning(ex, "Pilot session revocation after idle lock failed");
            }
        }

        return true;
    }

    private sealed record EndedSession(IPencil2PilotClient Client, string Token, string? SchoolCode, string? OfficeBinding);

    private EndedSession? EndIdleSession()
    {
        EndedSession ended;
        lock (_sync)
        {
            if (_client?.SessionToken is not { Length: > 0 } token || !IsIdleOrExpiredLocked())
            {
                return null;
            }

            ended = new EndedSession(_client, token, _client.SchoolCode, _client.OfficeBinding);
            ClearLocalSessionLocked();
        }

        StateChanged?.Invoke();
        RaiseSessionExpiredOnce();
        return ended;
    }

    private bool IsIdleOrExpiredLocked()
    {
        if (_expiresAtUtc is { } expiresAtUtc && _timeProvider.GetUtcNow() >= expiresAtUtc)
        {
            return true;
        }

        int idleMinutes = _options.EffectiveIdleLockMinutes;
        return idleMinutes > 0
            && _lastActivityTimestamp is { } timestamp
            && _timeProvider.GetElapsedTime(timestamp) >= TimeSpan.FromMinutes(idleMinutes);
    }

    private void RaiseSessionExpiredOnce()
    {
        if (Interlocked.CompareExchange(ref _expiryNotified, 1, 0) == 0)
        {
            SessionExpired?.Invoke();
        }
    }

    public Task<LoginResponse> LoginAsync(
        Uri serverUri,
        string userName,
        string password,
        string? schoolCode = null,
        CancellationToken ct = default)
        => LoginAsync(serverUri, userName, password, schoolCode, officeBinding: null, ct);

    public async Task<LoginResponse> LoginAsync(
        Uri serverUri,
        string userName,
        string password,
        string? schoolCode,
        string? officeBinding,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        string? normalizedSchoolCode = NormalizeSchoolCode(schoolCode);
        string? normalizedOfficeBinding = string.IsNullOrWhiteSpace(officeBinding) ? null : officeBinding.Trim();

        // H4: reject an unauthorized origin before creating a client or sending credentials.
        if (!_options.IsAuthorizedServerUri(serverUri)
            || !ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                serverUri.AbsoluteUri, _options, out Uri? authorizedUri, out _)
            || authorizedUri is null)
        {
            throw new BusinessRuleException(
                "عنوان الخادم غير مصرح به.",
                "Pilot.ServerUrlNotAuthorized");
        }

        serverUri = authorizedUri;
        IPencil2PilotClient client;
        long epoch;
        Task<LoginResponse> pending;
        lock (_sync)
        {
            ClearLocalSessionLocked();
            epoch = _sessionEpoch;
            client = GetOrCreateClient(serverUri);
            client.SchoolCode = normalizedSchoolCode;
            client.OfficeBinding = normalizedOfficeBinding;
            Pencil2.Contracts.LoginRequest request = new(userName.Trim(), password);
            pending = client is Pencil2HttpPilotClient http
                ? http.RequestLoginAsync(request, ct)
                : client.LoginAsync(request, ct);
        }

        LoginResponse response = await pending.ConfigureAwait(false);
        return ApplyLoginResponse(serverUri, client, response, normalizedSchoolCode, normalizedOfficeBinding, epoch);
    }

    /// <summary>
    /// Establishes the shell session from a <see cref="LoginResponse"/> the
    /// server already issued, without a second sign-in. Used after a forced
    /// (temporary-password) change: the change response carries the one usable
    /// session, and signing in again would mint a duplicate.
    /// </summary>
    public LoginResponse CompleteLoginAsync(Uri serverUri, LoginResponse response, string? schoolCode = null)
        => CompleteLoginAsync(serverUri, response, schoolCode, officeBinding: null);

    public LoginResponse CompleteLoginAsync(
        Uri serverUri,
        LoginResponse response,
        string? schoolCode,
        string? officeBinding)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        ArgumentNullException.ThrowIfNull(response);

        if (!_options.IsAuthorizedServerUri(serverUri)
            || !ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                serverUri.AbsoluteUri, _options, out Uri? authorizedUri, out _)
            || authorizedUri is null)
        {
            throw new BusinessRuleException(
                "عنوان الخادم غير مصرح به.",
                "Pilot.ServerUrlNotAuthorized");
        }

        IPencil2PilotClient client;
        long epoch;
        string? normalizedSchoolCode;
        string? normalizedOfficeBinding;
        lock (_sync)
        {
            client = GetOrCreateClient(authorizedUri);
            normalizedSchoolCode = string.IsNullOrWhiteSpace(schoolCode)
                ? client.SchoolCode
                : NormalizeSchoolCode(schoolCode);
            normalizedOfficeBinding = string.IsNullOrWhiteSpace(officeBinding)
                ? client.OfficeBinding
                : officeBinding.Trim();
            ClearLocalSessionLocked();
            epoch = _sessionEpoch;
            client.SchoolCode = normalizedSchoolCode;
            client.OfficeBinding = normalizedOfficeBinding;
        }

        return ApplyLoginResponse(authorizedUri, client, response, normalizedSchoolCode, normalizedOfficeBinding, epoch);
    }

    private LoginResponse ApplyLoginResponse(
        Uri serverUri,
        IPencil2PilotClient client,
        LoginResponse response,
        string? expectedSchoolCode,
        string? expectedOfficeBinding,
        long epoch)
    {
        lock (_sync)
        {
            if (_disposed || epoch != _sessionEpoch || !ReferenceEquals(client, _client))
            {
                throw new BusinessRuleException("تغيرت جلسة الدخول.", "STALE_LOGIN");
            }
            EstablishSession(serverUri, client, response, expectedSchoolCode, expectedOfficeBinding);
        }
        StateChanged?.Invoke();
        return response;
    }

    private void EstablishSession(
        Uri serverUri,
        IPencil2PilotClient client,
        LoginResponse response,
        string? expectedSchoolCode,
        string? expectedOfficeBinding)
    {
        // Tenant routing (opt-in): the returned school identity must match the
        // code the user entered. A missing or different identity fails closed
        // before any shell session is established. Single mode tolerates a
        // missing identity (older servers omit it).
        if (_options.TenantRoutingEnabled
            && !SchoolMatches(response.Session.School, expectedSchoolCode))
        {
            client.SessionToken = null;
            client.SchoolCode = null;
            client.OfficeBinding = null;
            client.SetDestination(null, null);
            throw new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                "SCHOOL_MISMATCH",
                "The server session does not match the requested school.");
        }

        // M3: a 200 OK carrying MustChangePassword must not establish a shell session;
        // route through the temporary-password change flow instead.
        if (response.Session.MustChangePassword)
        {
            client.SessionToken = null;
            client.SetDestination(null, null);
            throw new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                LoginService.PasswordChangeRequiredCode,
                "Password change required.");
        }

        // ADR 0004: only the four stored roles may hold a session. Anything else
        // (blank, unknown, retired or internal) fails closed at sign-in.
        string resolvedRole = Roles.Normalize(response.Session.Role)
            ?? throw new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                "INVALID_ROLE",
                "الدور غير صالح.");

        SessionUser user = new(
            response.Session.UserId,
            response.Session.UserName,
            response.Session.Email,
            resolvedRole);

        client.SessionToken = response.SessionToken;
        client.OfficeBinding = expectedOfficeBinding;
        _serverBaseUri = serverUri;
        _sessionInfo = response.Session;
        _currentSchool = response.Session.School;
        _expiresAtUtc = response.ExpiresAtUtc;
        _lastActivityTimestamp = _timeProvider.GetTimestamp();
        _bootstrap = null;
        _calendarOverview = null;
        Interlocked.Exchange(ref _lastConfigVersion, response.Session.ConfigVersion);
        Interlocked.Exchange(ref _expiryNotified, 0);
        _sessionContext.SignIn(user);
        _measurements?.Dispose();
        _measurements = null;
        if (_options.Enabled && response.OfficeTelemetryEnabled && serverUri.Scheme == Uri.UriSchemeHttps)
        {
            string token = response.SessionToken;
            _measurements = OfficeMeasurements.Start(_options, serverUri, token, client.AppVersion, client.SchoolCode, () =>
            {
                lock (_sync)
                {
                    return !_disposed && ReferenceEquals(_client, client) && client.SessionToken == token
                        && !IsIdleOrExpiredLocked() && _sessionContext.Current is not null;
                }
            });
        }
    }

    /// <summary>
    /// Normalizes the entered tenant login code. In tenant-routing mode a code is
    /// required and an invalid shape fails closed before any network call; in
    /// single mode a missing code stays null (header omitted) while a supplied
    /// code is still normalized.
    /// </summary>
    private string? NormalizeSchoolCode(string? schoolCode)
    {
        if (string.IsNullOrWhiteSpace(schoolCode))
        {
            if (_options.TenantRoutingEnabled)
            {
                throw new BusinessRuleException(
                    "رمز المؤسسة مطلوب.",
                    "Pilot.SchoolCodeInvalid");
            }

            return null;
        }

        try
        {
            return LoginCode.Normalize(schoolCode);
        }
        catch (ArgumentException)
        {
            throw new BusinessRuleException(
                "رمز المؤسسة غير صالح.",
                "Pilot.SchoolCodeInvalid");
        }
    }

    private static bool SchoolMatches(SchoolSessionIdentity? school, string? expectedCode)
    {
        if (school is null || school.TenantId == Guid.Empty || school.AccessGeneration < 1 || expectedCode is null)
        {
            return false;
        }

        string? actual;
        try
        {
            actual = LoginCode.Normalize(school.LoginCode);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return string.Equals(actual, expectedCode, StringComparison.Ordinal);
    }

    internal sealed record RequestScope(
        IPencil2PilotClient Client,
        string? Token,
        string? CycleCode,
        string? SchoolYear,
        string? SchoolCode,
        string? OfficeBinding,
        long Epoch);

    internal bool IsCurrentDraftScope(RequestScope scope, long? userId)
    {
        lock (_sync)
        {
            // T14: a draft captured under school A must never restore under school B
            // on the same workstation, even when user ids collide across schools.
            return !_disposed && scope.Epoch == _sessionEpoch && userId is > 0 && _sessionInfo?.UserId == userId && IsAuthenticated
                && !IsIdleOrExpiredLocked() && ReferenceEquals(scope.Client, _client)
                && scope.Client.SessionToken == scope.Token && scope.Client.ActiveCycleCode == scope.CycleCode
                && scope.Client.SelectedSchoolYear == scope.SchoolYear
                && string.Equals(scope.SchoolCode, scope.Client.SchoolCode, StringComparison.Ordinal)
                && string.Equals(scope.OfficeBinding, scope.Client.OfficeBinding, StringComparison.Ordinal)
                && string.Equals(scope.SchoolCode, _currentSchool?.LoginCode, StringComparison.Ordinal);
        }
    }

    internal RequestScope CaptureScope()
    {
        lock (_sync)
        {
            IPencil2PilotClient client = RequireClient();
            return new RequestScope(client, client.SessionToken, client.ActiveCycleCode, client.SelectedSchoolYear, client.SchoolCode, client.OfficeBinding, _sessionEpoch);
        }
    }

    public Task<T> ExecuteAsync<T>(
        Func<IPencil2PilotClient, CancellationToken, Task<T>> operation,
        CancellationToken ct = default) => ExecuteAsync(CaptureScope(), operation, ct);

    internal async Task<T> ExecuteAsync<T>(RequestScope scope,
        Func<IPencil2PilotClient, CancellationToken, Task<T>> operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        try
        {
            Task<T> pending;
            lock (_sync)
            {
                RequireCurrentScope(scope);
                _requestScope.Value = scope;
                pending = operation(scope.Client, ct);
            }

            T response = await pending.ConfigureAwait(false);
            lock (_sync)
            {
                RequireCurrentScope(scope);
            }

            return response;
        }
        catch (Pencil2ApiException apiEx) when (IsSessionInvalidation(apiEx))
        {
            HandleUnauthorizedSession(scope, IsOfficeBindingInvalidation(apiEx));
            throw;
        }
    }

    public Task ExecuteAsync(Func<IPencil2PilotClient, CancellationToken, Task> operation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return ExecuteAsync(async (client, token) =>
        {
            await operation(client, token).ConfigureAwait(false);
            return true;
        }, ct);
    }

    internal void RequireCurrentScope(RequestScope scope)
    {
        // T15: a response arriving after a school switch (or sign-out) is stale and
        // must be discarded instead of updating the new school's screen.
        lock (_sync)
        {
            if (!IsCurrentScopeLocked(scope))
            {
                throw new BusinessRuleException("تغيرت الجلسة أو الوجهة الدراسية؛ أعد تحميل البيانات.",
                    AcademicWriteGuardErrorCodes.NonCurrentYear);
            }
        }
    }

    private bool IsCurrentScopeLocked(RequestScope scope) =>
        scope.Epoch == _sessionEpoch && ReferenceEquals(_client, scope.Client) && scope.Client.SessionToken == scope.Token
        && scope.Client.ActiveCycleCode == scope.CycleCode && scope.Client.SelectedSchoolYear == scope.SchoolYear
        && string.Equals(scope.Client.SchoolCode, scope.SchoolCode, StringComparison.Ordinal)
        && string.Equals(scope.Client.OfficeBinding, scope.OfficeBinding, StringComparison.Ordinal);

    public async Task RefreshBootstrapAsync(CancellationToken ct = default)
    {
        RequestScope scope = CaptureScope();
        SettingsBootstrapResponse bootstrap = await ExecuteAsync(
            scope,
            static (client, token) => client.GetSettingsBootstrapAsync(token),
            ct).ConfigureAwait(false);

        lock (_sync)
        {
            RequireCurrentScope(scope);
            _bootstrap = bootstrap;
        }

        ObserveConfigVersion(scope, bootstrap.ConfigVersion);
        StateChanged?.Invoke();
    }

    public async Task RefreshMeAsync(CancellationToken ct = default)
    {
        RequestScope scope = CaptureScope();
        SessionInfoDto me = await ExecuteAsync(
            scope,
            static (client, token) => client.GetMeAsync(token),
            ct).ConfigureAwait(false);

        if (me.MustChangePassword)
        {
            HandleUnauthorizedSession(scope);
            throw new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                LoginService.PasswordChangeRequiredCode,
                "Password change required.");
        }

        // The refreshed identity must still be the pinned school (tenant + routing
        // generation). A drift means the session no longer belongs to this school.
        SchoolSessionIdentity? pinned;
        lock (_sync)
        {
            pinned = _currentSchool;
        }

        if (pinned is not null
            && (me.School is null
                || me.School.TenantId != pinned.TenantId
                || me.School.AccessGeneration != pinned.AccessGeneration
                || me.School.TenantKind != pinned.TenantKind
                || !string.Equals(me.School.LoginCode, pinned.LoginCode, StringComparison.Ordinal)))
        {
            HandleUnauthorizedSession(scope);
            throw new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                "SCHOOL_MISMATCH",
                "The server session does not match the active school.");
        }

        string resolvedRole = Roles.Normalize(me.Role)
            ?? throw new Pencil2ApiException(
                HttpStatusCode.Forbidden,
                "INVALID_ROLE",
                "الدور غير صالح.");
        SessionUser updatedUser = new(me.UserId, me.UserName, me.Email, resolvedRole);

        lock (_sync)
        {
            RequireCurrentScope(scope);
            _sessionInfo = me;
            _currentSchool = me.School ?? _currentSchool;
            _sessionContext.SignIn(updatedUser);
        }

        ObserveConfigVersion(scope, me.ConfigVersion);
        StateChanged?.Invoke();
    }

    public void SyncDestination(string? cycleCode, string? schoolYear)
    {
        lock (_sync)
        {
            if (_client is not null)
            {
                _client.SetDestination(string.IsNullOrWhiteSpace(cycleCode) ? null : cycleCode.Trim(),
                    string.IsNullOrWhiteSpace(schoolYear) ? null : schoolYear.Trim());
            }
        }
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        long ending = 0;
        try
        {
            Task revoke;
            lock (_sync)
            {
                ending = _sessionEpoch;
                revoke = _client is { SessionToken.Length: > 0 } client
                    ? client.LogoutAsync(ct)
                    : Task.CompletedTask;
            }
            await revoke.ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiEx) when (apiEx.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Token already expired/revoked on server; local clear completes sign-out.
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or Pencil2ApiException)
        {
            Log.Warning(ex, "Pilot logout call failed; clearing local pilot session state");
        }
        finally
        {
            bool cleared;
            lock (_sync)
            {
                cleared = ending == _sessionEpoch;
                if (cleared)
                {
                    ClearLocalSessionLocked();
                }
            }
            if (cleared)
            {
                StateChanged?.Invoke();
            }
        }
    }

    public void ClearLocalSession()
    {
        lock (_sync)
        {
            ClearLocalSessionLocked();
        }

        StateChanged?.Invoke();
    }

    private void ClearLocalSessionLocked()
    {
        _sessionEpoch++;
        _measurements?.Dispose();
        _measurements = null;
        if (_client is not null)
        {
            _client.SessionToken = null;
            _client.SchoolCode = null;
            _client.OfficeBinding = null;
            _client.SetDestination(null, null);
        }

        _currentSchool = null;
        _sessionInfo = null;
        _bootstrap = null;
        _calendarOverview = null;
        _expiresAtUtc = null;
        _lastActivityTimestamp = null;
        _sessionContext.SignOut();
    }

    private IPencil2PilotClient GetOrCreateClient(Uri serverUri)
    {
        lock (_sync)
        {
            if (_client is not null && _serverBaseUri is not null && Uri.Compare(
                _serverBaseUri,
                serverUri,
                UriComponents.SchemeAndServer | UriComponents.Path,
                UriFormat.SafeUnescaped,
                StringComparison.OrdinalIgnoreCase) == 0)
            {
                return _client;
            }

            if (_client is not null)
            {
                _client.ConfigVersionChanged -= OnClientConfigVersionChanged;
            }

            IPencil2PilotClient client = _clientFactory(serverUri);
            client.AppVersion = _options.EffectiveClientAppVersion;
            client.ConfigVersionChanged += OnClientConfigVersionChanged;
            _client = client;
            _serverBaseUri = serverUri;
            return client;
        }
    }

    private Pencil2HttpPilotClient CreateDefaultClient(Uri serverUri)
    {
        HttpClient httpClient = PilotTransport.CreateHttpClient(_options, serverUri);
        lock (_sync)
        {
            _ownedHttpClients.Add(httpClient);
        }

        return new Pencil2HttpPilotClient(httpClient);
    }

    private void OnClientConfigVersionChanged(long version)
    {
        if (_requestScope.Value is { } scope)
        {
            ObserveConfigVersion(scope, version);
        }
    }

    private bool UpdateConfigVersion(long version)
    {
        while (true)
        {
            long current = Volatile.Read(ref _lastConfigVersion);
            if (version <= current)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _lastConfigVersion, version, current) == current)
            {
                return true;
            }
        }
    }

    private void HandleUnauthorizedSession(RequestScope scope, bool clearOfficeBinding = false)
    {
        lock (_sync)
        {
            if (scope.Epoch != _sessionEpoch || !ReferenceEquals(_client, scope.Client) || scope.Client.SessionToken != scope.Token
                || scope.Client.SchoolCode != scope.SchoolCode
                || !string.Equals(scope.Client.OfficeBinding, scope.OfficeBinding, StringComparison.Ordinal))
            {
                return;
            }

            ClearLocalSessionLocked();
        }
        if (clearOfficeBinding)
        {
            try
            {
                _officeBindingStore?.Clear();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Clearing revoked office binding failed");
            }

            OfficeBindingInvalidated?.Invoke();
        }
        StateChanged?.Invoke();
        RaiseSessionExpiredOnce();
    }

    private static bool IsSessionInvalidation(Pencil2ApiException apiEx) =>
        (apiEx.StatusCode == HttpStatusCode.Forbidden
            && string.Equals(apiEx.ErrorCode, LoginService.PasswordChangeRequiredCode, StringComparison.OrdinalIgnoreCase))
        || (apiEx.StatusCode == HttpStatusCode.Unauthorized
        && (string.Equals(apiEx.ErrorCode, "UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, "ACCOUNT_DISABLED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase)
            || IsOfficeBindingInvalidation(apiEx)));

    private static bool IsOfficeBindingInvalidation(Pencil2ApiException apiEx) =>
        apiEx.StatusCode == HttpStatusCode.Unauthorized
        && (string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.OfficeBindingRevoked, StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.OfficeBindingInvalid, StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, OfficeBindingErrorCodes.OfficeBindingRequired, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Records a newer <c>X-Config-Version</c> observed under
    /// <paramref name="scope"/>. The version is only applied (and the event only
    /// raised) while the scope is still the active session: a late response from a
    /// previous school/session cannot mutate the new school's counter or suppress
    /// its next valid version. Returns whether the counter advanced.
    /// </summary>
    internal bool ObserveConfigVersion(RequestScope scope, long version)
    {
        ArgumentNullException.ThrowIfNull(scope);
        bool advanced;
        lock (_sync)
        {
            if (_disposed || !IsCurrentScopeLocked(scope))
            {
                return false;
            }

            advanced = UpdateConfigVersion(version);
        }

        if (advanced)
        {
            ConfigVersionChanged?.Invoke(version);
        }

        return advanced;
    }

    /// <summary>
    /// Records a newer <c>X-Config-Version</c> observed by a facade client that does not
    /// share <see cref="IPencil2PilotClient"/>. Callers must only invoke this for the
    /// currently active session (prefer the scoped overload, which revalidates the
    /// originating request scope); without an authenticated session the observation
    /// is dropped.
    /// </summary>
    public void ObserveConfigVersion(long version)
    {
        if (!IsAuthenticated)
        {
            return;
        }

        if (UpdateConfigVersion(version))
        {
            ConfigVersionChanged?.Invoke(version);
        }
    }

    /// <summary>
    /// Clears the pilot session when a facade client receives a revoked or expired token.
    /// Raises <see cref="SessionExpired"/> once, matching <see cref="ExecuteAsync"/>.
    /// </summary>
    public void NotifyUnauthorized(string? sessionToken)
    {
        RequestScope scope;
        lock (_sync)
        {
            if (_client is not { } client)
            {
                return;
            }
            scope = new RequestScope(client, sessionToken, client.ActiveCycleCode,
                client.SelectedSchoolYear, client.SchoolCode, client.OfficeBinding, _sessionEpoch);
        }

        HandleUnauthorizedSession(scope);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<HttpClient> clientsToDispose;
        lock (_sync)
        {
            _measurements?.Dispose();
            _measurements = null;
            if (_client is not null)
            {
                _client.ConfigVersionChanged -= OnClientConfigVersionChanged;
            }

            clientsToDispose = [.. _ownedHttpClients];
            _ownedHttpClients.Clear();
        }

        foreach (HttpClient httpClient in clientsToDispose)
        {
            httpClient.Dispose();
        }
    }
}
