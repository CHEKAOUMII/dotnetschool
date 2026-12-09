using System.Net;
using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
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
    private readonly List<HttpClient> _ownedHttpClients = [];
    private readonly object _sync = new();

    private IPencil2PilotClient? _client;
    private Uri? _serverBaseUri;
    private SessionInfoDto? _sessionInfo;
    private SettingsBootstrapResponse? _bootstrap;
    private CalendarYearsOverviewResponse? _calendarOverview;
    private DateTimeOffset? _expiresAtUtc;
    private long _lastConfigVersion;
    private int _expiryNotified;
    private bool _disposed;

    public PilotSessionState(
        ServerPilotOptions options,
        SessionContext sessionContext,
        Func<Uri, IPencil2PilotClient>? clientFactory = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _sessionContext = sessionContext ?? throw new ArgumentNullException(nameof(sessionContext));
        _clientFactory = clientFactory ?? CreateDefaultClient;

        if (!string.IsNullOrWhiteSpace(_options.BaseUrl)
            && ServerPilotOptions.TryValidateBaseUrl(
                _options.BaseUrl,
                _options.AllowInsecureLoopbackHttp,
                out Uri? initialUri,
                out _))
        {
            _serverBaseUri = initialUri;
        }
    }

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

    public IReadOnlyList<string> AllowedCycles
    {
        get
        {
            lock (_sync)
            {
                return _sessionInfo?.AllowedCycles ?? [];
            }
        }
    }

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

    public event Action<long>? ConfigVersionChanged;

    public event Action? StateChanged;

    public IPencil2PilotClient RequireClient()
    {
        lock (_sync)
        {
            if (_client is null || string.IsNullOrWhiteSpace(_client.SessionToken) || _sessionContext.Current is null)
            {
                throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
            }

            return _client;
        }
    }

    public async Task<LoginResponse> LoginAsync(
        Uri serverUri,
        string userName,
        string password,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        IPencil2PilotClient client = GetOrCreateClient(serverUri);
        client.SessionToken = null;
        client.SetDestination(null, null);

        LoginResponse response = await client
            .LoginAsync(new LoginRequest(userName.Trim(), password), ct)
            .ConfigureAwait(false);

        string resolvedRole = Roles.ResolveRole(response.Session.Role);
        SessionUser user = new(
            response.Session.UserId,
            response.Session.UserName,
            response.Session.Email,
            resolvedRole);

        lock (_sync)
        {
            _serverBaseUri = serverUri;
            _sessionInfo = response.Session;
            _expiresAtUtc = response.ExpiresAtUtc;
            _bootstrap = null;
            _calendarOverview = null;
        }

        Interlocked.Exchange(ref _lastConfigVersion, response.Session.ConfigVersion);
        Interlocked.Exchange(ref _expiryNotified, 0);
        _sessionContext.SignIn(user);
        StateChanged?.Invoke();
        return response;
    }

    internal sealed record RequestScope(IPencil2PilotClient Client, string? Token, string? CycleCode, string? SchoolYear);

    internal RequestScope CaptureScope()
    {
        lock (_sync)
        {
            IPencil2PilotClient client = RequireClient();
            return new RequestScope(client, client.SessionToken, client.ActiveCycleCode, client.SelectedSchoolYear);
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
            HandleUnauthorizedSession(scope);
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

    private void RequireCurrentScope(RequestScope scope)
    {
        if (!ReferenceEquals(_client, scope.Client) || scope.Client.SessionToken != scope.Token
            || scope.Client.ActiveCycleCode != scope.CycleCode || scope.Client.SelectedSchoolYear != scope.SchoolYear)
        {
            throw new BusinessRuleException("تغيرت الجلسة أو الوجهة الدراسية؛ أعد تحميل البيانات.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }
    }

    public async Task RefreshBootstrapAsync(CancellationToken ct = default)
    {
        SettingsBootstrapResponse bootstrap = await ExecuteAsync(
            static (client, token) => client.GetSettingsBootstrapAsync(token),
            ct).ConfigureAwait(false);

        lock (_sync)
        {
            _bootstrap = bootstrap;
        }

        UpdateConfigVersion(bootstrap.ConfigVersion);
        StateChanged?.Invoke();
    }

    public async Task RefreshMeAsync(CancellationToken ct = default)
    {
        SessionInfoDto me = await ExecuteAsync(
            static (client, token) => client.GetMeAsync(token),
            ct).ConfigureAwait(false);

        string resolvedRole = Roles.ResolveRole(me.Role);
        SessionUser updatedUser = new(me.UserId, me.UserName, me.Email, resolvedRole);

        lock (_sync)
        {
            _sessionInfo = me;
        }

        _sessionContext.SignIn(updatedUser);
        UpdateConfigVersion(me.ConfigVersion);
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
        IPencil2PilotClient? client;
        lock (_sync)
        {
            client = _client;
        }

        try
        {
            if (client is not null && !string.IsNullOrWhiteSpace(client.SessionToken))
            {
                await client.LogoutAsync(ct).ConfigureAwait(false);
            }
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
            ClearLocalSession();
        }
    }

    public void ClearLocalSession()
    {
        lock (_sync)
        {
            if (_client is not null)
            {
                _client.SessionToken = null;
                _client.SetDestination(null, null);
            }

            _sessionInfo = null;
            _bootstrap = null;
            _calendarOverview = null;
            _expiresAtUtc = null;
        }

        _sessionContext.SignOut();
        StateChanged?.Invoke();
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
            client.AppVersion = ServerPilotOptions.ResolveClientAppVersion();
            client.ConfigVersionChanged += OnClientConfigVersionChanged;
            _client = client;
            _serverBaseUri = serverUri;
            return client;
        }
    }

    private Pencil2HttpPilotClient CreateDefaultClient(Uri serverUri)
    {
        HttpClient httpClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = serverUri,
            Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds),
        };
        lock (_sync)
        {
            _ownedHttpClients.Add(httpClient);
        }

        return new Pencil2HttpPilotClient(httpClient);
    }

    private void OnClientConfigVersionChanged(long version)
    {
        if (UpdateConfigVersion(version))
        {
            ConfigVersionChanged?.Invoke(version);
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

    private void HandleUnauthorizedSession(RequestScope scope)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_client, scope.Client) || scope.Client.SessionToken != scope.Token)
            {
                return;
            }

            ClearLocalSession();
        }
        if (Interlocked.CompareExchange(ref _expiryNotified, 1, 0) == 0)
        {
            SessionExpired?.Invoke();
        }
    }

    private static bool IsSessionInvalidation(Pencil2ApiException apiEx) =>
        apiEx.StatusCode == HttpStatusCode.Unauthorized
        && (string.Equals(apiEx.ErrorCode, "UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, "ACCOUNT_DISABLED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Records a newer <c>X-Config-Version</c> observed by a facade client that does not
    /// share <see cref="IPencil2PilotClient"/>.
    /// </summary>
    public void ObserveConfigVersion(long version)
    {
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
        IPencil2PilotClient? client;
        lock (_sync)
        {
            client = _client;
        }

        if (client is null)
        {
            return;
        }

        HandleUnauthorizedSession(new RequestScope(
            client,
            sessionToken,
            client.ActiveCycleCode,
            client.SelectedSchoolYear));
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
