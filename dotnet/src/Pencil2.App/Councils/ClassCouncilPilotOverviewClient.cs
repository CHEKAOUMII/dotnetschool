using System.Net;
using System.Net.Http;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Councils;

namespace Pencil2.App.Councils;

/// <summary>
/// Pilot-session-backed <see cref="IClassCouncilOverviewClient"/> that binds active session headers,
/// forwards <c>X-Config-Version</c> updates, handles 401 session invalidation, and verifies scope
/// matching without touching local SQLite.
/// </summary>
public sealed class ClassCouncilPilotOverviewClient(
    PilotSessionState sessionState,
    PilotIdempotentOperationRunner? operations = null)
    : IClassCouncilOverviewClient, IDisposable
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly PilotIdempotentOperationRunner _operations = operations ?? new PilotIdempotentOperationRunner();
    private readonly Lock _httpGate = new();
    private HttpClient? _httpClient;
    private ClassCouncilOverviewHttpClient? _overviewClient;
    private Uri? _boundBaseUri;
    private bool _disposed;

    public bool SupportsWrites => true;

    public async Task<ClassCouncilOverviewScopeResponse> GetScopeAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);

        string trimmedYear = schoolYear.Trim();
        (ClassCouncilOverviewHttpClient http, ClassCouncilOverviewCallScope callScope, PilotSessionState.RequestScope sessionScope) = BindCallScope(trimmedYear);

        try
        {
            ClassCouncilOverviewScopeResponse response = await http
                .GetScopeAsync(trimmedYear, callScope, ct)
                .ConfigureAwait(false);
            SyncConfigVersion(http, sessionScope);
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
        (ClassCouncilOverviewHttpClient http, ClassCouncilOverviewCallScope callScope, PilotSessionState.RequestScope sessionScope) = BindCallScope(trimmedYear);

        try
        {
            ClassCouncilOverviewResponse response = await http
                .GetOverviewAsync(trimmedYear, trimmedTerm, trimmedSection, referenceDateText, callScope, ct)
                .ConfigureAwait(false);
            SyncConfigVersion(http, sessionScope);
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

    public Task<ClassCouncilDecision> SaveDraftReviewAsync(
        SaveClassCouncilReviewRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "councils.review",
            request.SchoolYear,
            request,
            (http, scope, opId, token) => http.SaveDraftReviewAsync(request, scope, opId, token),
            ct);
    }

    public Task<ApproveClassCouncilResult> ApproveDecisionsAsync(
        ApproveClassCouncilRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "councils.approve",
            request.SchoolYear,
            request,
            (http, scope, opId, token) => http.ApproveDecisionsAsync(request, scope, opId, token),
            ct);
    }

    public Task<ClassCouncilDecision> CreateRevisionAsync(
        ReviseClassCouncilDecisionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "councils.revise",
            request.SchoolYear,
            request,
            (http, scope, opId, token) => http.CreateRevisionAsync(request, scope, opId, token),
            ct);
    }

    private Task<TResponse> ExecuteWriteAsync<TPayload, TResponse>(
        string operationKey,
        string schoolYear,
        TPayload payload,
        Func<ClassCouncilOverviewHttpClient, ClassCouncilOverviewCallScope, string, CancellationToken, Task<TResponse>> call,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        string trimmedYear = schoolYear.Trim();
        (ClassCouncilOverviewHttpClient http, ClassCouncilOverviewCallScope callScope, PilotSessionState.RequestScope sessionScope) = BindCallScope(trimmedYear);
        return _operations.ExecuteAsync(
            operationKey,
            callScope.CycleCode ?? string.Empty,
            trimmedYear,
            payload,
            async (operationId, token) =>
            {
                try
                {
                    TResponse response = await call(http, callScope, operationId, token).ConfigureAwait(false);
                    SyncConfigVersion(http, sessionScope);
                    return response;
                }
                catch (Pencil2ApiException apiEx) when (IsSessionInvalidation(apiEx))
                {
                    _sessionState.NotifyUnauthorized(callScope.SessionToken);
                    throw;
                }
            },
            ct);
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

    private (ClassCouncilOverviewHttpClient Http, ClassCouncilOverviewCallScope CallScope, PilotSessionState.RequestScope SessionScope) BindCallScope(string requestedYear)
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
            appVersion)
        {
            SchoolCode = scope.SchoolCode,
        };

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
                _httpClient = new HttpClient(PilotTransport.CreateHandler(_sessionState.Options))
                {
                    BaseAddress = baseUri,
                    Timeout = TimeSpan.FromSeconds(_sessionState.Options.RequestTimeoutSeconds),
                };
                _overviewClient = new ClassCouncilOverviewHttpClient(_httpClient);
                _boundBaseUri = baseUri;
            }

            return (_overviewClient, callScope, scope);
        }
    }

    private void SyncConfigVersion(ClassCouncilOverviewHttpClient http, PilotSessionState.RequestScope sessionScope)
    {
        if (http.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(sessionScope, http.LastObservedConfigVersion);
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
