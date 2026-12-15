using System.Net;
using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Session-scoped WPF gateway for server-backed Import Center (<c>settings-imports</c>)
/// and staged Massar roster commit (<c>students-roster-preview</c>). Never touches SQLite.
/// </summary>
public interface IImportCenterPilotGateway
{
    Task<ImportCenterStateResponse> GetStateAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task<ImportCenterPreviewOutcome> PreviewAsync(
        Stream content,
        string fileName,
        ImportKind kind,
        string schoolYear,
        string? institutionCode = null,
        string? institutionName = null,
        CancellationToken ct = default);

    Task<ImportCenterCommitOutcome> CommitAsync(
        ImportCenterCommitRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<ImportCenterCommitOutcome> CommitMassarRosterAsync(
        MassarRosterStagedCommitRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<GradeUndoResult> UndoGradeImportAsync(
        string schoolYear,
        int batchId,
        string operationId,
        CancellationToken ct = default);

    Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
        ImportDepartedStatusRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
        string schoolYear,
        bool reopen,
        string? reason,
        string operationId,
        CancellationToken ct = default);
}

/// <summary>
/// Default <see cref="IImportCenterPilotGateway"/> backed by <see cref="PilotSessionState"/>
/// and <see cref="IImportCenterPilotClient"/>.
/// </summary>
public sealed class PilotImportCenterGateway : IImportCenterPilotGateway, IDisposable
{
    private const string ImportCenterPageId = "settings-imports";
    private const string MassarRosterPreviewPageId = "students-roster-preview";

    private readonly PilotSessionState _sessionState;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly IImportCenterPilotClient? _clientOverride;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private ImportCenterPilotClient? _ownedClient;
    private Uri? _baseUri;
    private bool _disposed;

    public PilotImportCenterGateway(PilotSessionState sessionState)
        : this(sessionState, httpClientFactory: null, clientOverride: null)
    {
    }

    internal PilotImportCenterGateway(
        PilotSessionState sessionState,
        Func<Uri, HttpClient>? httpClientFactory,
        IImportCenterPilotClient? clientOverride = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _httpClientFactory = httpClientFactory;
        _clientOverride = clientOverride;
    }

    public async Task<ImportCenterStateResponse> GetStateAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        (string year, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            schoolYear,
            allowRosterPreviewFallback: false,
            requireSchoolSettingsWrite: false,
            requireYearReopen: false);
        IImportCenterPilotClient client = GetClient();

        try
        {
            ImportCenterStateResponse response = await client
                .GetStateAsync(year, scope, ct)
                .ConfigureAwait(false);
            EnsureResponseScope(response.CycleCode, response.SchoolYear, scope.CycleCode, year);
            return response;
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public async Task<ImportCenterPreviewOutcome> PreviewAsync(
        Stream content,
        string fileName,
        ImportKind kind,
        string schoolYear,
        string? institutionCode = null,
        string? institutionName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        (string year, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            schoolYear,
            allowRosterPreviewFallback: false,
            requireSchoolSettingsWrite: false,
            requireYearReopen: false);
        scope = scope with
        {
            InstitutionCode = institutionCode ?? _sessionState.Bootstrap?.SchoolCode,
            InstitutionName = institutionName ?? _sessionState.Bootstrap?.SchoolName,
        };
        IImportCenterPilotClient client = GetClient();

        try
        {
            ImportCenterPreviewOutcome outcome = await client
                .TryPreviewAsync(content, fileName, kind, scope, ct)
                .ConfigureAwait(false);
            if (outcome.Preview is { } preview)
            {
                EnsureResponseScope(preview.CycleCode, preview.SchoolYear, scope.CycleCode, year);
            }

            return outcome;
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public async Task<ImportCenterCommitOutcome> CommitAsync(
        ImportCenterCommitRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        (string year, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            request.SchoolYear ?? _sessionState.RequireClient().SelectedSchoolYear ?? string.Empty,
            allowRosterPreviewFallback: false,
            requireSchoolSettingsWrite: false,
            requireYearReopen: false);
        IImportCenterPilotClient client = GetClient();

        try
        {
            ImportCenterCommitRequest normalized = request with
            {
                SchoolYear = year,
                CycleCode = scope.CycleCode,
            };
            return await client
                .TryCommitAsync(normalized, operationId.Trim(), scope, ct)
                .ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public async Task<ImportCenterCommitOutcome> CommitMassarRosterAsync(
        MassarRosterStagedCommitRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        (string year, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            request.SchoolYear ?? _sessionState.RequireClient().SelectedSchoolYear ?? string.Empty,
            allowRosterPreviewFallback: true,
            requireSchoolSettingsWrite: false,
            requireYearReopen: false);
        IImportCenterPilotClient client = GetClient();

        try
        {
            MassarRosterStagedCommitRequest normalized = request with
            {
                SchoolYear = year,
                CycleCode = scope.CycleCode,
            };
            return await client
                .TryCommitMassarRosterAsync(normalized, operationId.Trim(), scope, ct)
                .ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public async Task<GradeUndoResult> UndoGradeImportAsync(
        string schoolYear,
        int batchId,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        (_, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            schoolYear,
            allowRosterPreviewFallback: false,
            requireSchoolSettingsWrite: false,
            requireYearReopen: false);
        IImportCenterPilotClient client = GetClient();

        try
        {
            return await client
                .UndoGradeImportAsync(batchId, operationId.Trim(), scope, ct)
                .ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public async Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
        ImportDepartedStatusRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        (string year, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            request.SchoolYear,
            allowRosterPreviewFallback: false,
            requireSchoolSettingsWrite: false,
            requireYearReopen: false);
        IImportCenterPilotClient client = GetClient();

        try
        {
            ImportDepartedStatusRequest normalized = request with { SchoolYear = year };
            return await client
                .UpdateDepartedStatusAsync(normalized, operationId.Trim(), scope, ct)
                .ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public async Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
        string schoolYear,
        bool reopen,
        string? reason,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);

        (string year, PilotImportCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(
            schoolYear,
            allowRosterPreviewFallback: false,
            requireSchoolSettingsWrite: true,
            requireYearReopen: reopen);
        IImportCenterPilotClient client = GetClient();

        try
        {
            string targetState = reopen ? "reopened" : "closed";
            return await client
                .TransitionSchoolYearAsync(
                    year,
                    new CalendarYearTransitionRequest(targetState, reason),
                    operationId.Trim(),
                    scope,
                    ct)
                .ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (IsSessionInvalidation(ex))
        {
            _sessionState.NotifyUnauthorized(scope.SessionToken);
            throw;
        }
        finally
        {
            PublishConfigVersion(client, sessionScope);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        HttpClient? httpClient;
        lock (_sync)
        {
            httpClient = _httpClient;
            _httpClient = null;
            _ownedClient = null;
        }

        httpClient?.Dispose();
    }

    private (string Year, PilotImportCallScope Scope, PilotSessionState.RequestScope SessionScope) CaptureVerifiedScope(
        string schoolYear,
        bool allowRosterPreviewFallback,
        bool requireSchoolSettingsWrite,
        bool requireYearReopen)
    {
        if (!_sessionState.IsPilotMode)
        {
            throw new BusinessRuleException("وضع الخادم غير مفعّل.", "PILOT_DISABLED");
        }

        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        }

        string year = schoolYear.Trim();
        PilotSessionState.RequestScope sessionScope = _sessionState.CaptureScope();
        IPencil2PilotClient pilot = _sessionState.RequireClient();
        if (string.IsNullOrWhiteSpace(pilot.ActiveCycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        string? selectedYear = pilot.SelectedSchoolYear?.Trim();
        if (!string.Equals(selectedYear, year, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السنة الدراسية لا تطابق سنة الجلسة.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        SettingsBootstrapResponse bootstrap = _sessionState.Bootstrap
            ?? throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "يجب تحديث جلسة الخادم قبل تنفيذ هذه العملية.");

        if (!HasCapability(bootstrap, Capability.ImportWrite))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        if (requireSchoolSettingsWrite && !HasCapability(bootstrap, Capability.SchoolSettingsWrite))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        if (requireYearReopen && !HasCapability(bootstrap, Capability.YearReopen))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        bool pageAllowed = bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), ImportCenterPageId, StringComparison.OrdinalIgnoreCase)
            || (allowRosterPreviewFallback
                && string.Equals(PageAccess.NormalizePageKey(page), MassarRosterPreviewPageId, StringComparison.OrdinalIgnoreCase)));
        if (!pageAllowed)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        string appVersion = string.IsNullOrWhiteSpace(pilot.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : pilot.AppVersion.Trim();

        return (year, new PilotImportCallScope(
            pilot.SessionToken!,
            pilot.ActiveCycleCode.Trim(),
            year,
            appVersion)
        {
            SchoolCode = pilot.SchoolCode,
        }, sessionScope);
    }

    private static bool HasCapability(SettingsBootstrapResponse bootstrap, Capability capability) =>
        bootstrap.GrantedCapabilities.Contains(capability.Name, StringComparer.OrdinalIgnoreCase);

    private IImportCenterPilotClient GetClient()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_clientOverride is not null)
        {
            return _clientOverride;
        }

        Uri baseUri = _sessionState.ServerBaseUri ?? throw new AuthorizationException(
            AuthorizationErrorCodes.AuthRequired,
            "عنوان خادم الوضع التجريبي غير متوفر.");

        lock (_sync)
        {
            if (_ownedClient is not null && _baseUri == baseUri)
            {
                return _ownedClient;
            }

            _httpClient?.Dispose();
            HttpClient httpClient = _httpClientFactory?.Invoke(baseUri) ?? CreateHttpClient(baseUri);
            httpClient.BaseAddress ??= baseUri;

            _httpClient = httpClient;
            _baseUri = baseUri;
            _ownedClient = new ImportCenterPilotClient(httpClient);
            return _ownedClient;
        }
    }

    private HttpClient CreateHttpClient(Uri baseUri) =>
        new(PilotTransport.CreateHandler(_sessionState.Options))
        {
            BaseAddress = baseUri,
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
        };

    private void PublishConfigVersion(IImportCenterPilotClient client, PilotSessionState.RequestScope sessionScope)
    {
        if (client is ImportCenterPilotClient httpClient && httpClient.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(sessionScope, httpClient.LastObservedConfigVersion);
        }
    }

    private static void EnsureResponseScope(
        string? actualCycle,
        string? actualYear,
        string expectedCycle,
        string expectedYear)
    {
        if (!string.Equals(actualCycle?.Trim(), expectedCycle, StringComparison.Ordinal)
            || !string.Equals(actualYear?.Trim(), expectedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "استجابة الخادم لا تطابق السلك التعليمي أو السنة الدراسية للجلسة.",
                "PILOT_SCOPE_MISMATCH");
        }
    }

    private static bool IsSessionInvalidation(Pencil2ApiException ex) =>
        ex.StatusCode == HttpStatusCode.Unauthorized
        && (string.Equals(ex.ErrorCode, "UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ex.ErrorCode, "ACCOUNT_DISABLED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ex.ErrorCode, AuthorizationErrorCodes.AuthRequired, StringComparison.OrdinalIgnoreCase));
}
