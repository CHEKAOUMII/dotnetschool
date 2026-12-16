using System.Net;
using System.Net.Http;
using Pencil2.Application.Auth;
using Pencil2.Application.Councils;
using Pencil2.Application.Profile;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Read-only student orientation screen gateway backed by <c>GET /api/v1/orientation/screen</c>.
/// Enforces active pilot session, education cycle, session school year, and page read rights
/// before sending HTTP requests and never opens SQLite.
/// </summary>
public interface IPilotOrientationScreenGateway
{
    bool SupportsWrites => false;

    Task<OrientationScreenResponse> LoadScreenAsync(
        string schoolYear,
        OrientationScreenQuery? query = null,
        CancellationToken ct = default);

    Task<OrientationOperationOutcome> SaveChoicesAsync(
        SaveOrientationChoicesRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<OrientationOperationOutcome> ApproveDecisionAsync(
        ApproveOrientationDecisionRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<OrientationOperationOutcome> ReopenDecisionAsync(
        ReopenOrientationDecisionRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>
/// Session-scoped <see cref="IPilotOrientationScreenGateway"/> using <see cref="OrientationScreenHttpClient"/>
/// without modifying <see cref="IPencil2PilotClient"/>.
/// </summary>
public sealed class PilotOrientationScreenGateway : IPilotOrientationScreenGateway, IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _operations;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private OrientationScreenHttpClient? _client;
    private Uri? _baseUri;
    private bool _disposed;

    public bool SupportsWrites => true;

    public PilotOrientationScreenGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner? operations = null)
        : this(sessionState, httpClientFactory: null, operations)
    {
    }

    internal PilotOrientationScreenGateway(
        PilotSessionState sessionState,
        Func<Uri, HttpClient>? httpClientFactory,
        PilotIdempotentOperationRunner? operations = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _httpClientFactory = httpClientFactory;
        _operations = operations ?? new PilotIdempotentOperationRunner();
    }

    public async Task<OrientationScreenResponse> LoadScreenAsync(
        string schoolYear,
        OrientationScreenQuery? query = null,
        CancellationToken ct = default)
    {
        (string year, OrientationCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(schoolYear);
        OrientationScreenHttpClient client = GetClient();

        try
        {
            OrientationScreenResponse response = await client
                .GetScreenAsync(year, scope, query, ct)
                .ConfigureAwait(false);
            EnsureResponseScope(response, scope.CycleCode!, year);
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

    public Task<OrientationOperationOutcome> SaveChoicesAsync(
        SaveOrientationChoicesRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "orientation.choices",
            request.SchoolYear,
            request,
            (client, scope, opId, token) => client.SaveChoicesAsync(request, scope, opId, token),
            ct);
    }

    public Task<OrientationOperationOutcome> ApproveDecisionAsync(
        ApproveOrientationDecisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "orientation.approve",
            request.SchoolYear,
            request,
            (client, scope, opId, token) => client.ApproveDecisionAsync(request, scope, opId, token),
            ct);
    }

    public Task<OrientationOperationOutcome> ReopenDecisionAsync(
        ReopenOrientationDecisionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "orientation.reopen",
            request.SchoolYear,
            request,
            (client, scope, opId, token) => client.ReopenDecisionAsync(request, scope, opId, token),
            ct);
    }

    private Task<OrientationOperationOutcome> ExecuteWriteAsync<TPayload>(
        string operationKey,
        string schoolYear,
        TPayload payload,
        Func<OrientationScreenHttpClient, OrientationCallScope, string, CancellationToken, Task<OrientationOperationOutcome>> call,
        CancellationToken ct)
    {
        (string year, OrientationCallScope scope, PilotSessionState.RequestScope sessionScope) = CaptureVerifiedScope(schoolYear);
        OrientationScreenHttpClient client = GetClient();
        return _operations.ExecuteAsync(
            operationKey,
            scope.CycleCode!,
            year,
            payload,
            async (operationId, token) =>
            {
                try
                {
                    return await call(client, scope, operationId, token).ConfigureAwait(false);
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
            },
            ct);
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
            _client = null;
        }

        httpClient?.Dispose();
    }

    private (string Year, OrientationCallScope Scope, PilotSessionState.RequestScope SessionScope) CaptureVerifiedScope(string schoolYear)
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

        SettingsBootstrapResponse? bootstrap = _sessionState.Bootstrap;
        if (bootstrap is null)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.AuthRequired,
                "يجب تحديث جلسة الخادم قبل عرض هذه الصفحة.");
        }

        string normalizedPage = PageAccess.NormalizePageKey(OrientationService.OrientationPageId);
        bool allowed = bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), normalizedPage, StringComparison.OrdinalIgnoreCase));
        if (!allowed)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        string appVersion = string.IsNullOrWhiteSpace(pilot.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : pilot.AppVersion.Trim();

        return (year, new OrientationCallScope(
            pilot.SessionToken,
            pilot.ActiveCycleCode.Trim(),
            year,
            appVersion)
        {
            SchoolCode = pilot.SchoolCode,
        }, sessionScope);
    }

    private OrientationScreenHttpClient GetClient()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Uri baseUri = _sessionState.ServerBaseUri ?? throw new AuthorizationException(
            AuthorizationErrorCodes.AuthRequired,
            "عنوان خادم الوضع التجريبي غير متوفر.");

        lock (_sync)
        {
            if (_client is not null && _baseUri == baseUri)
            {
                return _client;
            }

            _httpClient?.Dispose();
            HttpClient httpClient = _httpClientFactory?.Invoke(baseUri) ?? CreateHttpClient(baseUri);
            httpClient.BaseAddress ??= baseUri;

            _httpClient = httpClient;
            _baseUri = baseUri;
            _client = new OrientationScreenHttpClient(httpClient);
            return _client;
        }
    }

    private HttpClient CreateHttpClient(Uri baseUri) =>
        new(PilotTransport.CreateHandler(_sessionState.Options))
        {
            BaseAddress = baseUri,
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
        };

    private void PublishConfigVersion(OrientationScreenHttpClient client, PilotSessionState.RequestScope sessionScope)
    {
        if (client.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(sessionScope, client.LastObservedConfigVersion);
        }
    }

    private static void EnsureResponseScope(
        OrientationScreenResponse response,
        string expectedCycle,
        string expectedYear)
    {
        if (!string.Equals(response.CycleCode?.Trim(), expectedCycle, StringComparison.Ordinal)
            || !string.Equals(response.SchoolYear?.Trim(), expectedYear, StringComparison.Ordinal))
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

/// <summary>
/// Read-only, server-backed <see cref="IOrientationRepository"/> for WPF Pilot mode.
/// Loads workspace data via bounded HTTPS screen reads and fails closed on all write
/// or local-only operations without opening SQLite.
/// </summary>
public sealed class PilotOrientationRepository(
    PilotSessionState sessionState,
    IPilotOrientationScreenGateway gateway) : IOrientationRepository
{
    private readonly PilotSessionState _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
    private readonly IPilotOrientationScreenGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    public IReadOnlyList<OrientationRecord> List(string schoolYear, string cycleCode, CancellationToken ct = default) =>
        throw UnsupportedPilotOperation();

    public Task<OrientationImportResult> BulkUpsertAsync(
        string schoolYear, string cycleCode, IReadOnlyList<OrientationRecord> records, CancellationToken ct = default) =>
        throw UnsupportedPilotOperation();

    public Task<int> ClearYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
        throw UnsupportedPilotOperation();

    public Task<bool> DeleteAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
        throw UnsupportedPilotOperation();

    public async Task<OrientationRepositorySnapshot> LoadWorkspaceAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);

        List<OrientationCaseDto> cases = [];
        OrientationScreenResponse? firstPage = null;
        int page = 1;

        while (true)
        {
            OrientationScreenResponse response = await _gateway.LoadScreenAsync(
                schoolYear,
                new OrientationScreenQuery(Page: page, PageSize: OrientationScreenHttpClient.MaxPageSize),
                ct).ConfigureAwait(false);

            firstPage ??= response;
            if (!string.Equals(response.CycleCode, cycleCode.Trim(), StringComparison.Ordinal))
            {
                throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
            }

            foreach (OrientationScreenCaseDto item in response.Items)
            {
                cases.Add(MapToCaseDto(item, response.SchoolYear, response.CycleCode));
            }

            if (cases.Count >= response.TotalCount || response.Items.Count == 0)
            {
                break;
            }

            page++;
        }

        IReadOnlyList<OrientationStreamOption> streamOptions = firstPage!.StreamOptions
            .Select(s => new OrientationStreamOption(s.Code, s.LabelAr, s.CycleCode))
            .ToList();

        return new OrientationRepositorySnapshot(
            firstPage.SchoolYear,
            firstPage.CycleCode,
            firstPage.CurrentSchoolName,
            cases,
            streamOptions,
            firstPage.SectionOptions,
            firstPage.InstitutionOptions,
            new Dictionary<string, OrientationStudentIndexEntry>(StringComparer.OrdinalIgnoreCase));
    }

    public Task<OrientationOperationOutcome> SaveChoicesAsync(
        string schoolYear, string cycleCode, SaveOrientationChoicesRequest request, string actorName,
        CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        return _gateway.SupportsWrites
            ? _gateway.SaveChoicesAsync(request with { SchoolYear = schoolYear }, ct)
            : throw UnsupportedPilotOperation();
    }

    public Task<OrientationOperationOutcome> ApproveDecisionAsync(
        string schoolYear, string cycleCode, ApproveOrientationDecisionRequest request,
        long actorUserId, string actorName, DateTime approvedAtUtc, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        return _gateway.SupportsWrites
            ? _gateway.ApproveDecisionAsync(request with { SchoolYear = schoolYear }, ct)
            : throw UnsupportedPilotOperation();
    }

    public Task<OrientationOperationOutcome> ReopenDecisionAsync(
        string schoolYear, string cycleCode, ReopenOrientationDecisionRequest request,
        long actorUserId, string actorName, CancellationToken ct = default)
    {
        EnsureCycleMatches(cycleCode);
        return _gateway.SupportsWrites
            ? _gateway.ReopenDecisionAsync(request with { SchoolYear = schoolYear }, ct)
            : throw UnsupportedPilotOperation();
    }

    public Task<OrientationBatchApplyResult> ApplyChoicesBatchAsync(
        string schoolYear, string cycleCode, IReadOnlyList<OrientationChoiceImportRow> rows, string actorName,
        CancellationToken ct = default) =>
        throw UnsupportedPilotOperation();

    private void EnsureCycleMatches(string cycleCode)
    {
        string? activeCycle = _sessionState.RequireClient().ActiveCycleCode;
        if (!string.IsNullOrWhiteSpace(activeCycle)
            && !string.IsNullOrWhiteSpace(cycleCode)
            && !string.Equals(activeCycle.Trim(), cycleCode.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.CycleRequired, string.Empty);
        }
    }

    internal static OrientationCaseDto MapToCaseDto(
        OrientationScreenCaseDto dto,
        string schoolYear,
        string cycleCode)
    {
        OrientationDecisionStatus status = OrientationDecisionStatusCodes.Parse(dto.DecisionStatus);
        List<OrientationChoiceEntry> ranked = dto.RankedChoices
            .Select(c => new OrientationChoiceEntry(c.Rank, c.StreamCode, c.TargetInstitution))
            .ToList();

        return new OrientationCaseDto(
            StudentId: 0,
            StudentCode: dto.StudentCode,
            FullName: dto.FullName,
            Gender: null,
            Section: dto.Section,
            Level: null,
            StudentSchoolName: string.Empty,
            OrientationId: null,
            SchoolYear: schoolYear,
            CycleCode: cycleCode,
            OriginStream: dto.OriginStream,
            RankedChoices: ranked,
            Choice1: dto.Choice1,
            Choice1Institution: dto.Choice1Institution,
            Choice2: dto.Choice2,
            Choice2Institution: dto.Choice2Institution,
            Choice3: dto.Choice3,
            Choice3Institution: dto.Choice3Institution,
            AssignedStream: dto.AssignedStream,
            ReceivingInstitution: dto.ReceivingInstitution,
            DecisionStatus: status,
            DeviationReason: dto.DeviationReason,
            DiffersFromChoices: dto.DiffersFromChoices,
            IsTransferred: dto.IsTransferred,
            Average: null,
            RankNum: null,
            Notes: dto.Notes,
            ApprovedByUserId: null,
            ApprovedByName: dto.ApprovedByName,
            ApprovedAtUtc: dto.ApprovedAtUtc,
            UpdatedAt: null)
        {
            CouncilDecisionLabel = dto.CouncilDecisionLabel,
        };
    }

    internal static BusinessRuleException UnsupportedPilotOperation() =>
        new(
            "هذه العملية غير مدعومة في الوضع التجريبي للخادم المركزي، وتم منع الوصول إلى قاعدة البيانات المحلية.",
            "PILOT_WRITE_NOT_SUPPORTED");
}

/// <summary>
/// Pilot replacement for <see cref="IClassCouncilDecisionSummaryReader"/> so
/// <see cref="OrientationService.LoadWorkspaceAsync"/> never opens SQLite; the server
/// orientation screen already carries the enriched <c>CouncilDecisionLabel</c>.
/// </summary>
public sealed class PilotOrientationCouncilSummaryReader : IClassCouncilDecisionSummaryReader
{
    public Task<IReadOnlyDictionary<string, StudentCouncilDecisionSummary>> ListApprovedByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, StudentCouncilDecisionSummary>>(
            new Dictionary<string, StudentCouncilDecisionSummary>(StringComparer.OrdinalIgnoreCase));
}
