using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Session-scoped <see cref="IGradeSheetOverviewClient"/>. Reads the active pilot token
/// and cycle, then calls <see cref="GradeSheetOverviewHttpClient"/> without extending
/// <see cref="IPencil2PilotClient"/>.
/// </summary>
public sealed class PilotGradeSheetOverviewGateway : IGradeSheetOverviewClient, IDisposable
{
    private readonly PilotSessionState _session;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private GradeSheetOverviewHttpClient? _client;
    private Uri? _baseUri;
    private bool _disposed;

    public PilotGradeSheetOverviewGateway(PilotSessionState sessionState)
        : this(sessionState, httpClientFactory: null)
    {
    }

    internal PilotGradeSheetOverviewGateway(
        PilotSessionState sessionState,
        Func<Uri, HttpClient>? httpClientFactory)
    {
        _session = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _httpClientFactory = httpClientFactory;
    }

    public Task<GradeSheetOverviewScopeResponse> GetScopeAsync(string schoolYear, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return SendAsync(
            (client, scope, token) => client.GetScopeAsync(schoolYear, scope, token),
            schoolYear,
            ct);
    }

    public Task<GradesSheetOverviewResponse> GetOverviewAsync(
        string schoolYear,
        string section,
        int semester,
        string? subject,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return SendAsync(
            (client, scope, token) => client.GetOverviewAsync(schoolYear, section, semester, subject, scope, token),
            schoolYear,
            ct);
    }

    public void Dispose()
    {
        HttpClient? httpClient;
        lock (_sync)
        {
            _disposed = true;
            httpClient = _httpClient;
            _httpClient = null;
            _client = null;
        }

        httpClient?.Dispose();
    }

    private async Task<T> SendAsync<T>(
        Func<GradeSheetOverviewHttpClient, GradeSheetOverviewCallScope, CancellationToken, Task<T>> send,
        string schoolYear,
        CancellationToken ct)
    {
        PilotSessionState.RequestScope destination = _session.CaptureScope();
        if (!string.Equals(destination.SchoolYear, schoolYear.Trim(), StringComparison.Ordinal))
        {
            throw new BusinessRuleException("السنة الدراسية لا تطابق سنة الجلسة.", "PILOT_SCOPE_MISMATCH");
        }

        (T result, GradeSheetOverviewHttpClient client) = await _session.ExecuteAsync(
            destination,
            async (pilot, token) =>
            {
                GradeSheetOverviewHttpClient requestClient = GetClient();
                string appVersion = string.IsNullOrWhiteSpace(pilot.AppVersion)
                    ? ServerPilotOptions.ResolveClientAppVersion()
                    : pilot.AppVersion.Trim();
                GradeSheetOverviewCallScope request = new(
                    destination.Token, destination.CycleCode, destination.SchoolYear, appVersion)
                {
                    SchoolCode = destination.SchoolCode,
                };
                T response = await send(requestClient, request, token).ConfigureAwait(false);
                return (response, requestClient);
            },
            ct).ConfigureAwait(false);
        PublishConfigVersion(client, destination);
        return result;
    }

    private GradeSheetOverviewHttpClient GetClient()
    {
        Uri baseUri = _session.ServerBaseUri ?? throw new AuthorizationException(
            AuthorizationErrorCodes.AuthRequired,
            "عنوان خادم الوضع التجريبي غير متوفر.");

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null && _baseUri == baseUri)
            {
                return _client;
            }

            HttpClient? previous = _httpClient;
            _httpClient = null;
            _client = null;
            previous?.Dispose();
            HttpClient httpClient = _httpClientFactory?.Invoke(baseUri) ?? CreateHttpClient(baseUri);
            httpClient.BaseAddress ??= baseUri;

            _httpClient = httpClient;
            _baseUri = baseUri;
            _client = new GradeSheetOverviewHttpClient(httpClient);
            return _client;
        }
    }

    private HttpClient CreateHttpClient(Uri baseUri)
    {
        return new HttpClient(PilotTransport.CreateHandler(_session.Options))
        {
            BaseAddress = baseUri,
            Timeout = TimeSpan.FromSeconds(_session.Options.RequestTimeoutSeconds),
        };
    }

    private void PublishConfigVersion(GradeSheetOverviewHttpClient client, PilotSessionState.RequestScope scope)
    {
        if (client.HasObservedConfigVersion)
        {
            _session.ObserveConfigVersion(scope, client.LastObservedConfigVersion);
        }
    }
}
