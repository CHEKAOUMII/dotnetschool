using System.Net;
using System.Net.Http;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Councils;

/// <summary>
/// Pilot-session-backed <see cref="IClassCouncilOverviewClient"/> that binds active session headers,
/// forwards <c>X-Config-Version</c> updates, handles 401 session invalidation, and verifies scope
/// matching without touching local SQLite.
/// </summary>
public sealed class ClassCouncilPilotOverviewClient(PilotSessionState sessionState)
    : IClassCouncilOverviewClient, IDisposable
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly object _httpGate = new();
    private HttpClient? _httpClient;
    private ClassCouncilOverviewHttpClient? _overviewClient;
    private Uri? _boundBaseUri;
    private bool _disposed;

    public async Task<ClassCouncilOverviewScopeResponse> GetScopeAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        string trimmedYear = schoolYear.Trim();
        (ClassCouncilOverviewHttpClient http, ClassCouncilOverviewCallScope callScope) = BindCallScope(trimmedYear);

        try
        {
            ClassCouncilOverviewScopeResponse response = await http
                .GetScopeAsync(trimmedYear, callScope, ct)
                .ConfigureAwait(false);
            SyncConfigVersion(http);
            ValidateScopeMatch(response.CycleCode, response.SchoolYear, callScope.CycleCode, trimmedYear);
            return response;
        }
        catch (Pencil2ApiException apiEx) when (IsSessionInvalidation(apiEx))
        {
            _sessionState.NotifyUnauthorized(callScope.SessionToken);
            throw;
        }
    }

    public async Task<ClassCouncilOverviewResponse> GetOverviewAsync(
        string schoolYear,
        string termCode,
        string sectionCode,
        string? referenceDateText = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(termCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionCode);

        string trimmedYear = schoolYear.Trim();
        string trimmedTerm = termCode.Trim();
        string trimmedSection = sectionCode.Trim();
        (ClassCouncilOverviewHttpClient http, ClassCouncilOverviewCallScope callScope) = BindCallScope(trimmedYear);

        try
        {
            ClassCouncilOverviewResponse response = await http
                .GetOverviewAsync(trimmedYear, trimmedTerm, trimmedSection, referenceDateText, callScope, ct)
                .ConfigureAwait(false);
            SyncConfigVersion(http);
            ValidateScopeMatch(response.CycleCode, response.SchoolYear, callScope.CycleCode, trimmedYear);
            if (!string.Equals(response.TermCode, trimmedTerm, StringComparison.Ordinal)
                || !string.Equals(response.SectionCode, trimmedSection, StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException(
                    "استجابة مجلس القسم لا تطابق الدورة أو القسم المطلوب.");
            }

            return response;
        }
        catch (Pencil2ApiException apiEx) when (IsSessionInvalidation(apiEx))
        {
            _sessionState.NotifyUnauthorized(callScope.SessionToken);
            throw;
        }
    }

    public void Dispose()
    {
        lock (_httpGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _httpClient?.Dispose();
            _httpClient = null;
            _overviewClient = null;
            _boundBaseUri = null;
        }
    }

    private (ClassCouncilOverviewHttpClient Http, ClassCouncilOverviewCallScope CallScope) BindCallScope(string requestedYear)
    {
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new AuthorizationException(AuthorizationErrorCodes.AuthRequired, string.Empty);
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();

        if (!string.IsNullOrWhiteSpace(scope.SchoolYear)
            && !string.Equals(scope.SchoolYear.Trim(), requestedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "سنة البيانات المطلوبة لا تطابق سنة الجلسة النشطة.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        string appVersion = string.IsNullOrWhiteSpace(scope.Client.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : scope.Client.AppVersion;

        ClassCouncilOverviewCallScope callScope = new(
            scope.Token,
            scope.CycleCode,
            scope.SchoolYear ?? requestedYear,
            appVersion);

        lock (_httpGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_httpClient is null
                || _overviewClient is null
                || _boundBaseUri is null
                || Uri.Compare(
                    _boundBaseUri,
                    baseUri,
                    UriComponents.SchemeAndServer | UriComponents.Path,
                    UriFormat.SafeUnescaped,
                    StringComparison.OrdinalIgnoreCase) != 0)
            {
                _httpClient?.Dispose();
                _httpClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
                {
                    BaseAddress = baseUri,
                    Timeout = TimeSpan.FromSeconds(_sessionState.Options.RequestTimeoutSeconds),
                };
                _overviewClient = new ClassCouncilOverviewHttpClient(_httpClient);
                _boundBaseUri = baseUri;
            }

            return (_overviewClient, callScope);
        }
    }

    private void SyncConfigVersion(ClassCouncilOverviewHttpClient http)
    {
        if (http.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(http.LastObservedConfigVersion);
        }
    }

    private static void ValidateScopeMatch(
        string responseCycle,
        string responseYear,
        string? expectedCycle,
        string expectedYear)
    {
        if (!string.IsNullOrWhiteSpace(expectedCycle)
            && !string.Equals(responseCycle, expectedCycle.Trim(), StringComparison.Ordinal))
        {
            throw new BusinessRuleException("السلك التعليمي المستلم من الخادم لا يطابق السلك النشط.");
        }

        if (!string.Equals(responseYear, expectedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException("سنة البيانات المستلمة من الخادم لا تطابق سنة الجلسة.");
        }
    }

    private static bool IsSessionInvalidation(Pencil2ApiException apiEx) =>
        apiEx.StatusCode == HttpStatusCode.Unauthorized
        && (string.Equals(apiEx.ErrorCode, "UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, "ACCOUNT_DISABLED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(apiEx.ErrorCode, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase));
}
