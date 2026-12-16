using System.Globalization;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;

namespace Pencil2.App.Services.Pilot;

// ── Screen-loader & gateway seams for single-round-trip WPF Pilot mode ──

public sealed record CompensationScreenSnapshot(
    CompensationSeedOutcome SeedOutcome,
    CompensationFilterOptions FilterOptions,
    CompensationStats Stats,
    IReadOnlyList<CompensationTopItem> TopTeachers,
    IReadOnlyList<CompensationTopItem> TopSections,
    CompensationPage Page,
    AcademicWriteDecision? WriteDecision = null);

public interface ICompensationScreenLoader
{
    Task<CompensationScreenSnapshot> LoadScreenAsync(
        CompensationFilter filter,
        string? statusCode,
        bool seed,
        CancellationToken ct = default);
}

public interface IDailyReportMentionBatchSearcher
{
    Task<IReadOnlyList<MentionCandidate>> SearchAllAsync(string query, CancellationToken ct = default);
}

public sealed record WorkCertificatesScreenData(
    IReadOnlyList<Teacher> Employees,
    IReadOnlyList<WorkCertificate> Certificates,
    int NextNumber,
    AcademicWriteDecision WriteDecision);

public interface IPilotWorkCertificatesGateway
{
    Task<WorkCertificatesScreenData> LoadAsync(string schoolYear, CancellationToken ct = default);

    Task<WorkCertificate> IssueAsync(IssueWorkCertificateRequest request, CancellationToken ct = default);

    Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct = default);
}

public sealed record StaffMinutesScreenData(
    IReadOnlyList<Teacher> Employees,
    IReadOnlyDictionary<StaffMinutesKind, StaffMinutesLayout?> Layouts,
    AcademicWriteDecision WriteDecision);

public interface IPilotStaffMinutesGateway
{
    Task<StaffMinutesScreenData> LoadAsync(string schoolYear, CancellationToken ct = default);

    Task SaveLayoutAsync(string schoolYear, StaffMinutesKind kind, StaffMinutesLayout layout, CancellationToken ct = default);
}

public interface IPerformanceScreenLoader
{
    Task<TeacherPerformanceScreenResponse> LoadScreenAsync(
        PerformanceInputs inputs,
        CancellationToken ct = default);
}

/// <summary>
/// Shared HTTP client gateway for the five server-backed Staff operations pages.
/// Enforces active pilot session, education cycle, session school year, page grant,
/// and idempotent operation execution. Never reads or writes local SQLite.
/// </summary>
public sealed class StaffOperationsPilotGateway : IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _operations;
    private readonly Func<Uri, IStaffOperationsClient> _clientFactory;
    private readonly Dictionary<string, IStaffOperationsClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private bool _disposed;

    public StaffOperationsPilotGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner operations,
        Func<Uri, IStaffOperationsClient>? clientFactory = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _clientFactory = clientFactory ?? CreateHttpClient;
    }

    internal PilotSessionState SessionState => _sessionState;

    public async Task<TResponse> ExecuteReadAsync<TResponse>(
        string? schoolYear,
        string pageId,
        Func<IStaffOperationsClient, string, string, CancellationToken, Task<TResponse>> call,
        Func<TResponse, (string? CycleCode, string? SchoolYear)> scopeSelector,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scopeSelector);
        (PilotSessionState.RequestScope scope, string year) = RequireDestination(schoolYear, pageId);

        IStaffOperationsClient? capturedClient = null;
        TResponse response = await _sessionState.ExecuteAsync(scope, async (pilotClient, token) =>
        {
            IStaffOperationsClient client = GetClient(pilotClient);
            capturedClient = client;
            TResponse result = await call(client, scope.CycleCode!, year, token).ConfigureAwait(false);
            (string? responseCycle, string? responseYear) = scopeSelector(result);
            EnsureResponseScope(responseCycle, responseYear, scope.CycleCode!, year);
            return result;
        }, ct).ConfigureAwait(false);
        PublishConfigVersion(capturedClient, scope);
        return response;
    }

    public async Task<TResponse> ExecuteWriteAsync<TPayload, TResponse>(
        string operationKey,
        string? schoolYear,
        string pageId,
        TPayload payload,
        Func<IStaffOperationsClient, string, string, string, CancellationToken, Task<TResponse>> call,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey);
        ArgumentNullException.ThrowIfNull(call);
        (PilotSessionState.RequestScope scope, string year) = RequireDestination(schoolYear, pageId);

        IStaffOperationsClient? capturedClient = null;
        TResponse result = await _operations.ExecuteAsync(
            operationKey,
            scope.CycleCode!,
            year,
            payload,
            (operationId, token) => _sessionState.ExecuteAsync(scope, (pilotClient, requestToken) =>
            {
                IStaffOperationsClient client = GetClient(pilotClient);
                capturedClient = client;
                return call(client, year, operationId, scope.CycleCode!, requestToken);
            }, token),
            ct).ConfigureAwait(false);
        PublishConfigVersion(capturedClient, scope);
        return result;
    }

    public async Task<TResponse> ExecuteWriteAsync<TPayload, TResponse>(
        string operationKey,
        string? schoolYear,
        string pageId,
        TPayload payload,
        Func<IStaffOperationsClient, string, string, string, CancellationToken, Task<TResponse>> call,
        Func<TResponse, (string? CycleCode, string? SchoolYear)> scopeSelector,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationKey);
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scopeSelector);
        (PilotSessionState.RequestScope scope, string year) = RequireDestination(schoolYear, pageId);

        IStaffOperationsClient? capturedClient = null;
        TResponse result = await _operations.ExecuteAsync(
            operationKey,
            scope.CycleCode!,
            year,
            payload,
            async (operationId, token) => await _sessionState.ExecuteAsync(scope, async (pilotClient, requestToken) =>
            {
                IStaffOperationsClient client = GetClient(pilotClient);
                capturedClient = client;
                TResponse response = await call(client, year, operationId, scope.CycleCode!, requestToken).ConfigureAwait(false);
                (string? responseCycle, string? responseYear) = scopeSelector(response);
                EnsureResponseScope(responseCycle, responseYear, scope.CycleCode!, year);
                return response;
            }, token).ConfigureAwait(false),
            ct).ConfigureAwait(false);
        PublishConfigVersion(capturedClient, scope);
        return result;
    }

    internal static Teacher ToTeacher(StaffEmployeeDto dto) =>
        new()
        {
            Id = dto.Id,
            SchoolYear = dto.SchoolYear,
            FullName = dto.FullName,
            FullNameFr = dto.FullNameFr,
            Ppr = dto.Ppr,
            Cin = dto.Cin,
            Gender = dto.Gender,
            Cadre = dto.Cadre,
            Grade = dto.Grade,
            FunctionTitle = dto.FunctionTitle,
            FunctionCode = dto.FunctionCode,
            ScopeType = dto.ScopeType,
            SpecialtySubject = dto.SpecialtySubject,
            Subject = dto.Subject,
            Address = dto.Address,
            Phone = dto.Phone,
            HireDate = dto.HireDate,
            Active = dto.Active,
        };

    internal static AcademicWriteDecision ToWriteDecision(StaffWriteDecisionDto dto) =>
        dto.IsAllowed
            ? AcademicWriteDecision.Allowed
            : AcademicWriteDecision.Refused(
                string.IsNullOrWhiteSpace(dto.Code) ? AuthorizationErrorCodes.Forbidden : dto.Code,
                dto.Reason ?? AcademicWriteGuard.DefaultForbiddenReason);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<IStaffOperationsClient> clients;
        lock (_gate)
        {
            clients = [.. _clients.Values];
            _clients.Clear();
        }

        foreach (IStaffOperationsClient client in clients)
        {
            if (client is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private (PilotSessionState.RequestScope Scope, string Year) RequireDestination(
        string? schoolYear,
        string pageId)
    {
        if (!_sessionState.IsPilotMode)
        {
            throw new BusinessRuleException("وضع الخادم غير مفعّل.", "PILOT_DISABLED");
        }

        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        if (string.IsNullOrWhiteSpace(scope.CycleCode))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.CycleRequired,
                AcademicWriteGuard.DefaultCycleRequiredReason);
        }

        string year = string.IsNullOrWhiteSpace(schoolYear)
            ? scope.SchoolYear?.Trim() ?? string.Empty
            : schoolYear.Trim();
        if (string.IsNullOrWhiteSpace(year))
        {
            throw new BusinessRuleException("السنة الدراسية مطلوبة.", "SCHOOL_YEAR_REQUIRED");
        }

        if (!string.Equals(scope.SchoolYear?.Trim(), year, StringComparison.Ordinal))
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

        string normalized = PageAccess.NormalizePageKey(pageId);
        bool allowed = bootstrap.AllowedPages.Any(page =>
            string.Equals(PageAccess.NormalizePageKey(page), normalized, StringComparison.OrdinalIgnoreCase));
        if (!allowed)
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                AcademicWriteGuard.DefaultForbiddenReason);
        }

        return (scope, year);
    }

    private static void EnsureResponseScope(
        string? responseCycle,
        string? responseYear,
        string expectedCycle,
        string expectedYear)
    {
        if (!string.Equals(responseCycle?.Trim(), expectedCycle.Trim(), StringComparison.Ordinal)
            || !string.Equals(responseYear?.Trim(), expectedYear, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "استجابة الخادم لا تطابق السلك التعليمي أو السنة الدراسية للجلسة.",
                "PILOT_SCOPE_MISMATCH");
        }
    }

    private IStaffOperationsClient GetClient(IPencil2PilotClient pilot)
    {
        Uri baseUri = _sessionState.ServerBaseUri
            ?? throw new BusinessRuleException("عنوان خادم الجلسة غير معروف.", "PILOT_SERVER_URI_REQUIRED");

        string key = baseUri.AbsoluteUri;
        IStaffOperationsClient client;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_clients.TryGetValue(key, out client!))
            {
                client = _clientFactory(baseUri);
                _clients[key] = client;
            }
        }

        client.SessionToken = pilot.SessionToken;
        client.SchoolCode = pilot.SchoolCode;
        client.ActiveCycleCode = pilot.ActiveCycleCode;
        client.SelectedSchoolYear = pilot.SelectedSchoolYear;
        client.AppVersion = pilot.AppVersion;
        return client;
    }

    private void PublishConfigVersion(IStaffOperationsClient? client, PilotSessionState.RequestScope scope)
    {
        if (client is StaffOperationsClient httpClient && httpClient.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(scope, httpClient.LastObservedConfigVersion);
        }
    }

    private StaffOperationsClient CreateHttpClient(Uri serverUri)
    {
        HttpClient httpClient = new(PilotTransport.CreateHandler(_sessionState.Options))
        {
            BaseAddress = serverUri,
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
        };
        return new StaffOperationsClient(httpClient);
    }
}

public sealed class PilotCompensationService(
    StaffOperationsPilotGateway gateway,
    TimeProvider? clock = null) : ICompensationService, ICompensationScreenLoader
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Lock _refusalSync = new();
    private (string CycleCode, string SchoolYear, AcademicWriteDecision Refusal)? _cachedPostRefusal;

    public async Task<CompensationScreenSnapshot> LoadScreenAsync(
        CompensationFilter filter,
        string? statusCode,
        bool seed,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        CompensationSeedOutcome seedOutcome = new(0, 0);
        AcademicWriteDecision? postRefusal = null;
        if (seed)
        {
            try
            {
                CompensationSeedResponse seedResponse = await SeedCoreAsync(filter.SchoolYear, filter.From, filter.To, ct)
                    .ConfigureAwait(false);
                seedOutcome = seedResponse.Outcome;
                ClearCachedPostRefusal();
            }
            catch (Pencil2ApiException apiEx) when (IsSeedingDisallowed(apiEx))
            {
                postRefusal = ToReadOnlyRefusal(apiEx);
            }
        }

        string? capturedCycle = null;
        string? capturedYear = null;
        CompensationScreenResponse response = await _gateway.ExecuteReadAsync(
            filter.SchoolYear,
            StaffOperationsClient.CompensationPageId,
            (client, cycle, year, token) =>
            {
                capturedCycle = cycle;
                capturedYear = year;
                return client.GetCompensationScreenAsync(
                    year,
                    filter.From,
                    filter.To,
                    filter.Section,
                    filter.Subject,
                    filter.TeacherName,
                    teacherId: null,
                    status: statusCode ?? MapDoneToStatus(filter.Done),
                    search: null,
                    page: filter.Page,
                    pageSize: filter.PageSize,
                    ct: token);
            },
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);

        if (capturedCycle is not null && capturedYear is not null)
        {
            if (seed)
            {
                if (postRefusal is not null)
                {
                    SetCachedPostRefusal(capturedCycle, capturedYear, postRefusal);
                }
            }
            else
            {
                postRefusal = GetCachedPostRefusal(capturedCycle, capturedYear);
            }
        }

        AcademicWriteDecision serverDecision = StaffOperationsPilotGateway.ToWriteDecision(response.WriteDecision);
        AcademicWriteDecision effectiveDecision = serverDecision.IsRefused
            ? serverDecision
            : postRefusal ?? AcademicWriteDecision.Allowed;

        return new CompensationScreenSnapshot(
            seedOutcome,
            response.FilterOptions,
            response.Stats,
            response.TopTeachers,
            response.TopSections,
            response.Page,
            effectiveDecision);
    }

    public async Task<CompensationSeedOutcome> SeedFromAttendanceAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken ct = default)
    {
        CompensationSeedResponse response = await SeedCoreAsync(
            _gateway.SessionState.CaptureScope().SchoolYear, from, through, ct).ConfigureAwait(false);
        ClearCachedPostRefusal();
        return response.Outcome;
    }

    public Task<CompensationSeedOutcome> SeedCalculatedSessionsAsync(
        string schoolYear,
        IReadOnlyList<CompensationSession> rows,
        CancellationToken ct = default) =>
        throw new NotSupportedException("Direct compensation candidate seeding is executed server-side in pilot mode.");

    public async Task<CompensationPage> QueryAsync(CompensationFilter filter, CancellationToken ct = default)
    {
        CompensationScreenSnapshot snapshot = await LoadScreenAsync(
            filter,
            MapDoneToStatus(filter.Done),
            seed: false,
            ct).ConfigureAwait(false);
        return snapshot.Page;
    }

    public async Task SetDoneAsync(IReadOnlyList<int> ids, bool done, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        string schoolYear = _gateway.SessionState.CaptureScope().SchoolYear ?? string.Empty;
        CompensationToggleRequest request = new(schoolYear, [.. ids], done);
        await _gateway.ExecuteWriteAsync(
            "staff.compensation.toggle",
            schoolYear,
            StaffOperationsClient.CompensationPageId,
            request,
            (client, _, operationId, _, token) => client.ToggleCompensationAsync(request, operationId, token),
            ct).ConfigureAwait(false);
        ClearCachedPostRefusal();
    }

    public async Task<CompensationStats> GetStatsAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken ct = default) =>
        (await LoadDefaultRangeAsync(from, through, ct).ConfigureAwait(false)).Stats;

    public async Task<IReadOnlyList<CompensationTopItem>> TopPendingTeachersAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken ct = default) =>
        (await LoadDefaultRangeAsync(from, through, ct).ConfigureAwait(false)).TopTeachers;

    public async Task<IReadOnlyList<CompensationTopItem>> TopPendingSectionsAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken ct = default) =>
        (await LoadDefaultRangeAsync(from, through, ct).ConfigureAwait(false)).TopSections;

    public async Task<CompensationFilterOptions> GetFilterOptionsAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken ct = default) =>
        (await LoadDefaultRangeAsync(from, through, ct).ConfigureAwait(false)).FilterOptions;

    private Task<CompensationSeedResponse> SeedCoreAsync(
        string? schoolYear,
        DateOnly from,
        DateOnly through,
        CancellationToken ct)
    {
        (DateOnly resolvedFrom, DateOnly resolvedTo) = ResolveRange(from, through);
        string resolvedYear = string.IsNullOrWhiteSpace(schoolYear)
            ? _gateway.SessionState.CaptureScope().SchoolYear ?? string.Empty
            : schoolYear.Trim();
        CompensationSeedRequest request = new(resolvedYear, resolvedFrom, resolvedTo);
        return _gateway.ExecuteWriteAsync(
            "staff.compensation.seed",
            resolvedYear,
            StaffOperationsClient.CompensationPageId,
            request,
            (client, year, operationId, _, token) => client.SeedCompensationAsync(
                request with { SchoolYear = year }, operationId, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct);
    }

    private Task<CompensationScreenResponse> LoadDefaultRangeAsync(
        DateOnly from,
        DateOnly through,
        CancellationToken ct)
    {
        string? schoolYear = _gateway.SessionState.CaptureScope().SchoolYear;
        (DateOnly resolvedFrom, DateOnly resolvedTo) = ResolveRange(from, through);
        return _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.CompensationPageId,
            (client, _, year, token) => client.GetCompensationScreenAsync(
                year,
                resolvedFrom,
                resolvedTo,
                ct: token),
            static r => (r.CycleCode, r.SchoolYear),
            ct);
    }

    private (DateOnly From, DateOnly Through) ResolveRange(DateOnly from, DateOnly through)
    {
        DateOnly today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        DateOnly resolvedFrom = from == default ? today.AddDays(-30) : from;
        DateOnly resolvedTo = through == default ? today : through;
        return (resolvedFrom, resolvedTo);
    }

    private static bool IsSeedingDisallowed(Pencil2ApiException ex)
    {
        if (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            return !string.Equals(ex.ErrorCode, AuthorizationErrorCodes.CycleRequired, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ex.ErrorCode, "CYCLE_FORBIDDEN", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(ex.ErrorCode, "PASSWORD_CHANGE_REQUIRED", StringComparison.OrdinalIgnoreCase);
        }

        if (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            return string.Equals(ex.ErrorCode, AcademicWriteGuardErrorCodes.YearClosed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(ex.ErrorCode, AcademicWriteGuardErrorCodes.NonCurrentYear, StringComparison.OrdinalIgnoreCase)
                || string.Equals(ex.ErrorCode, AcademicWriteGuardErrorCodes.TermClosed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(ex.ErrorCode, AcademicWriteGuardErrorCodes.DestinationSwitching, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static AcademicWriteDecision ToReadOnlyRefusal(Pencil2ApiException ex)
    {
        string code = string.IsNullOrWhiteSpace(ex.ErrorCode) ? AuthorizationErrorCodes.Forbidden : ex.ErrorCode;
        string reason = code switch
        {
            "LICENSE_EXPIRED" or "DirectorLicenseExpired" =>
                "وضع القراءة فقط: انتهت صلاحية الترخيص الشخصي ولا يمكن توليد أو تعديل الحصص.",
            _ when code.StartsWith("Subscription", StringComparison.OrdinalIgnoreCase) =>
                "وضع القراءة فقط: الاشتراك الحالي لا يسمح بتوليد أو تعديل الحصص.",
            _ => string.IsNullOrWhiteSpace(ex.Message) ? AcademicWriteGuard.DefaultForbiddenReason : ex.Message,
        };
        return AcademicWriteDecision.Refused(code, reason);
    }

    private void SetCachedPostRefusal(string cycleCode, string schoolYear, AcademicWriteDecision refusal)
    {
        lock (_refusalSync)
        {
            _cachedPostRefusal = (cycleCode.Trim(), schoolYear.Trim(), refusal);
        }
    }

    private AcademicWriteDecision? GetCachedPostRefusal(string cycleCode, string schoolYear)
    {
        lock (_refusalSync)
        {
            return _cachedPostRefusal is { } cached
                && string.Equals(cached.CycleCode, cycleCode.Trim(), StringComparison.Ordinal)
                && string.Equals(cached.SchoolYear, schoolYear.Trim(), StringComparison.Ordinal)
                    ? cached.Refusal
                    : null;
        }
    }

    private void ClearCachedPostRefusal()
    {
        lock (_refusalSync)
        {
            _cachedPostRefusal = null;
        }
    }

    private static string MapDoneToStatus(bool? done) => done switch
    {
        true => "done",
        false => "pending",
        null => "all",
    };
}

public sealed class PilotDailyReportService(StaffOperationsPilotGateway gateway) : IDailyReportService
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    public async Task<DailyReportDto> BuildAsync(
        DateOnly day,
        bool administrative = false,
        CancellationToken ct = default)
    {
        string? schoolYear = _gateway.SessionState.CaptureScope().SchoolYear;
        DailyReportScreenResponse response = await _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            (client, _, year, token) => client.GetDailyReportAsync(year, day, administrative, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);
        return response.Report;
    }
}

public sealed class PilotTagNoteService(StaffOperationsPilotGateway gateway) : ITagNoteService
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    internal const string CreateOperation = "staff.daily-report.notes.create";
    internal static DailyReportNoteSaveHttpRequest CreatePayload(string year, TagNoteSaveRequest request) =>
        new(year, request.Date, request.TagKey, request.EventTime, request.Title, request.NoteText);

    public Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string schoolYear = _gateway.SessionState.CaptureScope().SchoolYear ?? string.Empty;
        var httpRequest = CreatePayload(schoolYear, request);
        return _gateway.ExecuteWriteAsync(
            CreateOperation,
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            httpRequest,
            (client, _, operationId, _, token) => client.SaveDailyReportNoteAsync(httpRequest, operationId, token),
            ct);
    }

    public Task UpdateAsync(string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(noteGroup);
        ArgumentNullException.ThrowIfNull(request);
        string schoolYear = _gateway.SessionState.CaptureScope().SchoolYear ?? string.Empty;
        DailyReportNoteSaveHttpRequest httpRequest = new(
            schoolYear,
            request.Date,
            request.TagKey,
            request.EventTime,
            request.Title,
            request.NoteText);
        return _gateway.ExecuteWriteAsync(
            "staff.daily-report.notes.update",
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            new { NoteGroup = noteGroup, Request = httpRequest },
            (client, _, operationId, _, token) =>
                client.UpdateDailyReportNoteAsync(noteGroup, httpRequest, operationId, token),
            ct);
    }

    public Task DeleteAsync(string noteGroup, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(noteGroup);
        string schoolYear = _gateway.SessionState.CaptureScope().SchoolYear ?? string.Empty;
        return _gateway.ExecuteWriteAsync(
            "staff.daily-report.notes.delete",
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            new { SchoolYear = schoolYear, NoteGroup = noteGroup },
            (client, year, operationId, _, token) =>
                client.DeleteDailyReportNoteAsync(year, noteGroup, operationId, token),
            ct);
    }

    public async Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(DateOnly day, CancellationToken ct = default)
    {
        string? schoolYear = _gateway.SessionState.CaptureScope().SchoolYear;
        DailyReportScreenResponse response = await _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            (client, _, year, token) => client.GetDailyReportAsync(year, day, isAdministrative: true, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);

        return response.Report.Tags
            .Select(tag => new TagNoteGroup(
                tag.NoteGroup,
                tag.TagKey,
                tag.TagLabel,
                tag.EventTime,
                tag.Title,
                tag.NoteText,
                tag.Mentions))
            .ToArray();
    }
}

public sealed class PilotMentionIndex(StaffOperationsPilotGateway gateway) : IMentionIndex, IDailyReportMentionBatchSearcher
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    public async Task<IReadOnlyList<MentionCandidate>> SearchAsync(
        string query,
        string? type,
        int limit,
        CancellationToken ct = default)
    {
        string? schoolYear = _gateway.SessionState.CaptureScope().SchoolYear;
        DailyReportMentionsResponse response = await _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            (client, _, year, token) => client.GetDailyReportMentionsAsync(year, query, type, limit, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);
        return response.Candidates;
    }

    public async Task<IReadOnlyList<MentionCandidate>> SearchAllAsync(string query, CancellationToken ct = default)
    {
        string? schoolYear = _gateway.SessionState.CaptureScope().SchoolYear;
        DailyReportMentionsResponse response = await _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.DailyReportPageId,
            (client, _, year, token) => client.GetDailyReportMentionsAsync(year, query, type: null, limit: null, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);
        return response.Candidates;
    }

    public Task<IReadOnlyList<MentionCandidate>> ResolveAsync(string text, CancellationToken ct = default) =>
        throw new NotSupportedException("Mention resolution is executed server-side in pilot mode.");
}

public sealed class PilotWorkCertificatesGateway(StaffOperationsPilotGateway gateway) : IPilotWorkCertificatesGateway
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    public async Task<WorkCertificatesScreenData> LoadAsync(string schoolYear, CancellationToken ct = default)
    {
        WorkCertificatesScreenResponse response = await _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.WorkCertificatesPageId,
            (client, _, year, token) => client.GetWorkCertificatesScreenAsync(year, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);

        return new WorkCertificatesScreenData(
            response.Employees.Select(StaffOperationsPilotGateway.ToTeacher).ToArray(),
            response.Certificates,
            response.NextNumber,
            StaffOperationsPilotGateway.ToWriteDecision(response.WriteDecision));
    }

    public Task<WorkCertificate> IssueAsync(IssueWorkCertificateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        WorkCertificateIssueHttpRequest httpRequest = new(
            request.SchoolYear,
            request.TeacherId,
            request.Number,
            request.IssueDate,
            request.Language,
            request.FrenchDetails);
        return _gateway.ExecuteWriteAsync(
            "staff.work-certificates.issue",
            request.SchoolYear,
            StaffOperationsClient.WorkCertificatesPageId,
            httpRequest,
            (client, _, operationId, _, token) => client.IssueWorkCertificateAsync(httpRequest, operationId, token),
            ct);
    }

    public Task RemoveAsync(string schoolYear, IReadOnlyList<int> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        WorkCertificateRemoveHttpRequest httpRequest = new(schoolYear, [.. ids]);
        return _gateway.ExecuteWriteAsync(
            "staff.work-certificates.remove",
            schoolYear,
            StaffOperationsClient.WorkCertificatesPageId,
            httpRequest,
            (client, _, operationId, _, token) => client.RemoveWorkCertificatesAsync(httpRequest, operationId, token),
            ct);
    }
}

public sealed class PilotStaffMinutesGateway(StaffOperationsPilotGateway gateway) : IPilotStaffMinutesGateway
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

    public async Task<StaffMinutesScreenData> LoadAsync(string schoolYear, CancellationToken ct = default)
    {
        StaffMinutesScreenResponse response = await _gateway.ExecuteReadAsync(
            schoolYear,
            StaffOperationsClient.StaffMinutesPageId,
            (client, _, year, token) => client.GetStaffMinutesScreenAsync(year, kind: null, token),
            static r => (r.CycleCode, r.SchoolYear),
            ct).ConfigureAwait(false);

        return new StaffMinutesScreenData(
            response.Employees.Select(StaffOperationsPilotGateway.ToTeacher).ToArray(),
            response.Layouts,
            StaffOperationsPilotGateway.ToWriteDecision(response.WriteDecision));
    }

    public Task SaveLayoutAsync(
        string schoolYear,
        StaffMinutesKind kind,
        StaffMinutesLayout layout,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        StaffMinutesSaveLayoutHttpRequest httpRequest = new(schoolYear, kind, layout);
        return _gateway.ExecuteWriteAsync(
            "staff.minutes.layout.save",
            schoolYear,
            StaffOperationsClient.StaffMinutesPageId,
            httpRequest,
            (client, _, operationId, _, token) => client.SaveStaffMinutesLayoutAsync(httpRequest, operationId, token),
            ct);
    }
}

public sealed class PilotTeacherPerformanceService(
    StaffOperationsPilotGateway gateway,
    TimeProvider? clock = null) : ITeacherPerformanceService, IPerformanceScreenLoader
{
    private readonly StaffOperationsPilotGateway _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Task<TeacherPerformanceScreenResponse> LoadScreenAsync(
        PerformanceInputs inputs,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return _gateway.ExecuteReadAsync(
            inputs.SchoolYear,
            StaffOperationsClient.PerformancePageId,
            (client, _, year, token) => client.GetTeacherPerformanceAsync(
                year,
                inputs.Subject,
                inputs.Semester,
                inputs.TeacherKey,
                token),
            static r => (r.CycleCode, r.SchoolYear),
            ct);
    }

    public async Task<IReadOnlyList<string>> GetSubjectOptionsAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        (await LoadScreenAsync(new PerformanceInputs(schoolYear, cycleCode, null, null, null), ct).ConfigureAwait(false))
        .SubjectOptions;

    public async Task<IReadOnlyList<string>> GetSemesterOptionsAsync(
        string schoolYear,
        string cycleCode,
        string? subject,
        CancellationToken ct = default) =>
        (await LoadScreenAsync(new PerformanceInputs(schoolYear, cycleCode, subject, null, null), ct).ConfigureAwait(false))
        .SemesterOptions;

    public async Task<IReadOnlyList<PerformanceTeacherOption>> GetTeacherOptionsAsync(
        PerformanceInputs inputs,
        CancellationToken ct = default) =>
        (await LoadScreenAsync(inputs, ct).ConfigureAwait(false)).TeacherOptions;

    public async Task<PerformanceAnalysis> AnalyzeAsync(
        PerformanceInputs inputs,
        CancellationToken ct = default) =>
        (await LoadScreenAsync(inputs, ct).ConfigureAwait(false)).Analysis;

    public async Task<(string FileName, string Content)> ExportCsvAsync(
        PerformanceInputs inputs,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        PerformanceAnalysis analysis = await AnalyzeAsync(inputs, ct).ConfigureAwait(false);
        List<TeacherPerformanceRow> sorted = analysis.Rows
            .OrderByDescending(r => r.PassRate)
            .ThenByDescending(r => r.Average)
            .ToList();

        string[] headers = ["الأستاذ", "المادة", "الأقسام", "التلاميذ", "المعدل", "نسبة النجاح", "التصنيف", "فرق الدورتين"];
        StringBuilder builder = new();
        builder.Append('\uFEFF');
        builder.Append(string.Join(",", headers));
        foreach (TeacherPerformanceRow row in sorted)
        {
            builder.Append('\n');
            builder.Append(string.Join(",",
                CsvExporter.EscapeCell(row.TeacherName),
                CsvExporter.EscapeCell(row.Subject),
                row.Sections.Count,
                row.StudentsCount,
                row.Average.ToString("F2", CultureInfo.InvariantCulture),
                row.PassRate.ToString("F1", CultureInfo.InvariantCulture) + "%",
                CsvExporter.EscapeCell(row.Rating),
                row.SemesterDiff is { } diff ? diff.ToString("F2", CultureInfo.InvariantCulture) : "-"));
        }

        string fileName = $"tracking-teachers-performance-{_clock.GetUtcNow().UtcDateTime:yyyy-MM-dd}.csv";
        return (fileName, builder.ToString());
    }
}

public static class PilotStaffOperationsServiceCollectionExtensions
{
    /// <summary>
    /// Registers server-backed Pilot adapters for the five remaining Staff operations pages.
    /// Leaves <see cref="Application.Teachers.ITeacherRepository"/>,
    /// <see cref="Application.SettingsMin.ISettingsStore"/>, and
    /// <see cref="ITeachersStaffAttendanceScreenGateway"/> intact.
    /// </summary>
    public static IServiceCollection AddPilotStaffOperationsOverrides(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<StaffOperationsPilotGateway>();
        services.AddTransient<ICompensationService, PilotCompensationService>();
        services.AddTransient<IDailyReportService, PilotDailyReportService>();
        services.AddTransient<ITagNoteService, PilotTagNoteService>();
        services.AddTransient<IMentionIndex, PilotMentionIndex>();
        services.AddTransient<ITeacherPerformanceService, PilotTeacherPerformanceService>();
        services.AddTransient<IPilotWorkCertificatesGateway, PilotWorkCertificatesGateway>();
        services.AddTransient<IPilotStaffMinutesGateway, PilotStaffMinutesGateway>();
        return services;
    }
}
