using System.Globalization;
using System.Net;
using System.Net.Http;
using Pencil2.App.StudentProfile;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Application.Profile;
using Pencil2.Application.StageRules;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Issuance;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Owns the session-bound HTTPS client used by the complete student profile pilot adapters.
/// </summary>
public sealed class PilotStudentProfileFullGateway : IDisposable
{
    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _operations;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private StudentProfileFullHttpClient? _client;
    private Uri? _baseUri;
    private bool _disposed;

    public PilotStudentProfileFullGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner? operations = null)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _operations = operations ?? new PilotIdempotentOperationRunner();
    }

    internal bool SupportsFullProfile => _sessionState.Bootstrap?.SupportsFullStudentProfile == true;

    public Task<StudentProfileDto> GetProfileAsync(
        string studentCode,
        string schoolYear,
        DateOnly? referenceDate,
        CancellationToken ct = default) =>
        ExecuteReadAsync(schoolYear, cycleCode: null, async (client, scope, token) =>
        {
            StudentProfileFullResponse response = await client
                .GetProfileAsync(studentCode, schoolYear, referenceDate, scope, token)
                .ConfigureAwait(false);
            ValidateResponseScope(response.CycleCode, response.SchoolYear, scope, schoolYear);
            if (!string.Equals(response.StudentCode, studentCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException(
                    "استجابة الخادم لا تطابق رمز التلميذ المطلوب.",
                    "PILOT_SCOPE_MISMATCH");
            }

            return AttachCalculationPreview(response);
        }, ct);

    internal static StudentProfileDto AttachCalculationPreview(StudentProfileFullResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        CalculationPreview? calculationPreview =
            string.IsNullOrWhiteSpace(response.PreviewToken) || response.PreviewExpiresAtUtc is null
                ? null
                : new CalculationPreview(response.PreviewToken.Trim(), response.PreviewExpiresAtUtc.Value);
        return response.Profile with { CalculationPreview = calculationPreview };
    }

    public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        ExecuteReadAsync(schoolYear, cycleCode, async (client, scope, token) =>
        {
            StudentProfileTabsResponse response = await client
                .GetTabsAsync(studentCode, schoolYear, scope, token)
                .ConfigureAwait(false);
            ValidateResponseScope(response.CycleCode, response.SchoolYear, scope, schoolYear);
            if (!string.Equals(response.StudentCode, studentCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new BusinessRuleException(
                    "استجابة الخادم لا تطابق رمز التلميذ المطلوب.",
                    "PILOT_SCOPE_MISMATCH");
            }

            return response.Tabs;
        }, ct);

    public Task<StudentProfileSaveTabResponse> SaveTabAsync(
        StudentProfileSaveTabRequest request,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "student-profile.tabs.save",
            request.SchoolYear,
            cycleCode,
            request,
            static (client, command, scope, operationId, token) =>
                client.SaveTabAsync(command, scope, operationId, token),
            ct);
    }

    public Task<bool> SaveRiskSnapshotAsync(
        StudentProfileRiskSnapshotRequest request,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ExecuteWriteAsync(
            "student-profile.risk-snapshot",
            request.SchoolYear,
            cycleCode,
            request,
            static (client, command, scope, operationId, token) =>
                client.SaveRiskSnapshotAsync(command, scope, operationId, token),
            ct);
    }

    public Task<RuleSetPayload?> GetActiveRulesAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        ExecuteReadAsync(schoolYear, cycleCode, (client, scope, token) =>
            client.GetActiveRulesAsync(schoolYear, scope, token), ct);

    public Task<RuleSetPayload?> GetCalculationRulesAsync(
        string schoolYear,
        string cycleCode,
        DateOnly referenceDate,
        CancellationToken ct = default) =>
        ExecuteReadAsync(schoolYear, cycleCode, (client, scope, token) =>
            client.GetCalculationRulesAsync(schoolYear, referenceDate, scope, token), ct);

    public Task<RuleSetPayload?> GetPreviewRulesAsync(
        string schoolYear,
        string cycleCode,
        DateOnly referenceDate,
        CancellationToken ct = default) =>
        ExecuteReadAsync(schoolYear, cycleCode, (client, scope, token) =>
            client.GetPreviewRulesAsync(schoolYear, referenceDate, scope, token), ct);

    public Task<CalculationIssuanceRecord> PrepareIssuanceAsync(
        CalculationIssuanceRecord record,
        string previewToken,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(previewToken);
        return ExecuteWriteAsync(
            "student-profile.issuance.prepare",
            record.DocumentSchoolYear,
            record.CycleCode,
            new StudentProfilePrepareIssuanceRequest(record, previewToken),
            static (client, command, scope, operationId, token) =>
                client.PrepareIssuanceAsync(command, scope, operationId, token),
            ct);
    }

    public Task<CalculationIssuanceRecord> MarkIssuanceSubmittedAsync(
        int id,
        string? destination,
        CancellationToken ct = default) =>
        ExecuteCurrentReadAsync(
            (client, scope, token) => client.MarkIssuanceSubmittedAsync(id, destination, scope, token),
            ct);

    public Task<CalculationIssuanceRecord> MarkIssuanceCancelledAsync(
        int id,
        CancellationToken ct = default) =>
        ExecuteCurrentReadAsync(
            (client, scope, token) => client.MarkIssuanceCancelledAsync(id, scope, token),
            ct);

    public Task<CalculationIssuanceRecord> MarkIssuanceFailedAsync(
        int id,
        string failureReason,
        CancellationToken ct = default) =>
        ExecuteCurrentReadAsync(
            (client, scope, token) => client.MarkIssuanceFailedAsync(id, failureReason, scope, token),
            ct);

    public Task<CalculationIssuanceRecord?> GetIssuanceByIdAsync(
        int id,
        CancellationToken ct = default) =>
        ExecuteCurrentReadAsync(
            (client, scope, token) => client.GetIssuanceByIdAsync(id, scope, token),
            ct);

    public Task<CalculationIssuanceRecord?> GetIssuanceByKeyAsync(
        string issuanceKey,
        CancellationToken ct = default) =>
        ExecuteCurrentReadAsync(
            (client, scope, token) => client.GetIssuanceByKeyAsync(issuanceKey, scope, token),
            ct);

    public Task<IReadOnlyList<CalculationIssuanceRecord>> ListIssuancesAsync(
        string studentCode,
        string documentSchoolYear,
        CancellationToken ct = default) =>
        ExecuteReadAsync(documentSchoolYear, cycleCode: null, (client, scope, token) =>
            client.ListIssuancesAsync(studentCode, documentSchoolYear, scope, token), ct);

    internal string RequireSessionSchoolYear()
    {
        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        return scope.SchoolYear?.Trim() ?? throw new BusinessRuleException(
            "اختر سنة الجلسة قبل فتح سجل الإصدارات.",
            "SCHOOL_YEAR_REQUIRED");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _httpClient?.Dispose();
            _httpClient = null;
            _client = null;
            _baseUri = null;
        }
    }

    private async Task<T> ExecuteCurrentReadAsync<T>(
        Func<StudentProfileFullHttpClient, StudentProfileFullCallScope, CancellationToken, Task<T>> call,
        CancellationToken ct)
    {
        PilotSessionState.RequestScope request = _sessionState.CaptureScope();
        string year = request.SchoolYear?.Trim() ?? throw new BusinessRuleException(
            "اختر سنة الجلسة قبل فتح ملف التلميذ.", "SCHOOL_YEAR_REQUIRED");
        return await ExecuteReadAsync(year, request.CycleCode, call, ct).ConfigureAwait(false);
    }

    private async Task<T> ExecuteReadAsync<T>(
        string schoolYear,
        string? cycleCode,
        Func<StudentProfileFullHttpClient, StudentProfileFullCallScope, CancellationToken, Task<T>> call,
        CancellationToken ct)
    {
        (StudentProfileFullHttpClient client, StudentProfileFullCallScope scope, PilotSessionState.RequestScope sessionScope) =
            CaptureVerifiedScope(schoolYear, cycleCode);
        try
        {
            return await call(client, scope, ct).ConfigureAwait(false);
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

    private Task<TResponse> ExecuteWriteAsync<TRequest, TResponse>(
        string operationKey,
        string schoolYear,
        string cycleCode,
        TRequest payload,
        Func<
            StudentProfileFullHttpClient,
            TRequest,
            StudentProfileFullCallScope,
            string,
            CancellationToken,
            Task<TResponse>> call,
        CancellationToken ct)
    {
        (StudentProfileFullHttpClient client, StudentProfileFullCallScope scope, PilotSessionState.RequestScope sessionScope) =
            CaptureVerifiedScope(schoolYear, cycleCode);
        return _operations.ExecuteAsync(
            operationKey,
            scope.CycleCode!,
            scope.SchoolYear,
            payload,
            async (operationId, token) =>
            {
                try
                {
                    return await call(client, payload, scope, operationId, token).ConfigureAwait(false);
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

    private (StudentProfileFullHttpClient Client, StudentProfileFullCallScope Scope, PilotSessionState.RequestScope SessionScope) CaptureVerifiedScope(
        string schoolYear,
        string? cycleCode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_sessionState.IsPilotMode)
        {
            throw new BusinessRuleException("وضع الخادم غير مفعّل.", "PILOT_DISABLED");
        }

        string year = schoolYear?.Trim() ?? string.Empty;
        if (year.Length == 0)
        {
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        }

        PilotSessionState.RequestScope requestScope = _sessionState.CaptureScope();
        string activeCycle = requestScope.CycleCode?.Trim() ?? throw new AuthorizationException(
            AuthorizationErrorCodes.CycleRequired,
            AcademicWriteGuard.DefaultCycleRequiredReason);
        string selectedYear = requestScope.SchoolYear?.Trim() ?? throw new BusinessRuleException(
            AcademicWriteGuard.DefaultYearRequiredReason,
            "SCHOOL_YEAR_REQUIRED");
        if (!string.Equals(selectedYear, year, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                "السنة الدراسية لا تطابق سنة الجلسة.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        if (!string.IsNullOrWhiteSpace(cycleCode)
            && !string.Equals(activeCycle, cycleCode.Trim(), StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "السلك التعليمي المطلوب لا يطابق السلك النشط.");
        }

        string appVersion = string.IsNullOrWhiteSpace(requestScope.Client.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : requestScope.Client.AppVersion.Trim();
        StudentProfileFullCallScope callScope = new(
            requestScope.Token,
            activeCycle,
            selectedYear,
            appVersion)
        {
            SchoolCode = requestScope.SchoolCode,
        };
        return (GetClient(), callScope, requestScope);
    }

    private StudentProfileFullHttpClient GetClient()
    {
        Uri baseUri = _sessionState.ServerBaseUri ?? throw new AuthorizationException(
            AuthorizationErrorCodes.AuthRequired,
            "عنوان خادم الوضع التجريبي غير متوفر.");
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null
                && _baseUri is not null
                && Uri.Compare(
                    _baseUri,
                    baseUri,
                    UriComponents.SchemeAndServer | UriComponents.Path,
                    UriFormat.SafeUnescaped,
                    StringComparison.OrdinalIgnoreCase) == 0)
            {
                return _client;
            }

            _httpClient?.Dispose();
            _httpClient = new HttpClient(PilotTransport.CreateHandler(_sessionState.Options))
            {
                BaseAddress = baseUri,
                Timeout = TimeSpan.FromSeconds(Math.Clamp(
                    _sessionState.Options.RequestTimeoutSeconds,
                    5,
                    120)),
            };
            _baseUri = baseUri;
            _client = new StudentProfileFullHttpClient(_httpClient);
            return _client;
        }
    }

    private void PublishConfigVersion(StudentProfileFullHttpClient client, PilotSessionState.RequestScope sessionScope)
    {
        if (client.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(sessionScope, client.LastObservedConfigVersion);
        }
    }

    private static void ValidateResponseScope(
        string responseCycle,
        string responseSchoolYear,
        StudentProfileFullCallScope expected,
        string expectedSchoolYear)
    {
        if (!string.Equals(responseCycle, expected.CycleCode, StringComparison.Ordinal)
            || !string.Equals(responseSchoolYear, expectedSchoolYear, StringComparison.Ordinal))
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

public sealed class PilotStudentProfileQuery(
    PilotStudentProfileFullGateway gateway) : IStudentProfileQuery
{
    private readonly PilotStudentProfileFullGateway _gateway =
        gateway ?? throw new ArgumentNullException(nameof(gateway));

    public Task<StudentProfileDto> BuildAsync(
        string studentCode,
        string schoolYear,
        CancellationToken ct = default) =>
        _gateway.GetProfileAsync(studentCode, schoolYear, referenceDate: null, ct);

    public Task<StudentProfileDto> BuildAsync(
        string studentCode,
        string schoolYear,
        DateOnly? referenceDate,
        CancellationToken ct = default) =>
        _gateway.GetProfileAsync(studentCode, schoolYear, referenceDate, ct);
}

public sealed class PilotProfileRepository(
    PilotStudentProfileFullGateway gateway) : IProfileRepository
{
    private readonly PilotStudentProfileFullGateway _gateway =
        gateway ?? throw new ArgumentNullException(nameof(gateway));

    internal bool SupportsFullProfile => _gateway.SupportsFullProfile;

    public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.ListTabsAsync(studentCode, schoolYear, cycleCode, ct);

    public async Task<SaveTabOutcome> SaveTabAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        string tabKey,
        string sanitizedDataJson,
        string? updatedBy,
        DateTime? expectedUpdatedAt = null,
        CancellationToken ct = default)
    {
        StudentProfileSaveTabResponse response = await _gateway.SaveTabAsync(
            new StudentProfileSaveTabRequest(
                studentCode,
                schoolYear,
                tabKey,
                sanitizedDataJson,
                updatedBy,
                expectedUpdatedAt),
            cycleCode,
            ct).ConfigureAwait(false);
        if (response.Ok)
        {
            return new SaveTabOutcome(SaveTabStatus.Saved, response.UpdatedAt);
        }

        SaveTabStatus status = response.Code switch
        {
            "CONCURRENT_CHANGE" => SaveTabStatus.Conflict,
            ProfileTabService.ScopeChangedCode => SaveTabStatus.ScopeChanged,
            _ => SaveTabStatus.UnknownStudent,
        };
        return new SaveTabOutcome(status, response.UpdatedAt);
    }

    public async Task SaveRiskSnapshotAsync(
        string studentCode,
        string schoolYear,
        string cycleCode,
        long? riskScore,
        string? riskLevel,
        string? updatedBy,
        CancellationToken ct = default)
    {
        await _gateway.SaveRiskSnapshotAsync(
            new StudentProfileRiskSnapshotRequest(
                studentCode,
                schoolYear,
                riskScore,
                riskLevel,
                updatedBy),
            cycleCode,
            ct).ConfigureAwait(false);
    }
}

public sealed class PilotStageRuleSetStore(
    PilotStudentProfileFullGateway gateway) : IStageRuleSetStore
{
    private readonly PilotStudentProfileFullGateway _gateway =
        gateway ?? throw new ArgumentNullException(nameof(gateway));

    public Task<RuleSetPayload?> GetActiveAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default) =>
        _gateway.GetActiveRulesAsync(schoolYear, cycleCode, ct);

    public Task<RuleSetPayload?> GetForCalculationAsync(
        string schoolYear,
        string cycleCode,
        DateOnly referenceDate,
        CancellationToken ct = default) =>
        _gateway.GetCalculationRulesAsync(schoolYear, cycleCode, referenceDate, ct);

    public Task<RuleSetPayload?> GetForPreviewAsync(
        string schoolYear,
        string cycleCode,
        DateOnly referenceDate,
        CancellationToken ct = default) =>
        _gateway.GetPreviewRulesAsync(schoolYear, cycleCode, referenceDate, ct);
}

public sealed class PilotCalculationIssuanceStore(
    PilotStudentProfileFullGateway gateway,
    IActorProvider actor) : ICalculationIssuanceStore, IAuthenticatedCalculationIssuanceStore
{
    private readonly PilotStudentProfileFullGateway _gateway =
        gateway ?? throw new ArgumentNullException(nameof(gateway));
    private readonly IActorProvider _actor =
        actor ?? throw new ArgumentNullException(nameof(actor));

    public Task<CalculationIssuanceRecord> PrepareAsync(
        CalculationIssuanceRecord record,
        CancellationToken ct = default) =>
        AuthorizedPrepareAsync(record, _actor.Current, ct);

    public Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
        CalculationIssuanceRecord record,
        ActorContext? actor,
        CancellationToken ct = default)
        => throw new InvalidOperationException(
            "Authenticated calculation issuance requires the preview token from the displayed full profile.");

    public Task<CalculationIssuanceRecord> AuthorizedPrepareAsync(
        CalculationIssuanceRecord record,
        string previewToken,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentException.ThrowIfNullOrWhiteSpace(previewToken);
        IssuanceEntitlement.RequireWrite(actor, record.CycleCode);
        record.ActorUserId = actor!.UserId.ToString(CultureInfo.InvariantCulture);
        record.ActorName = actor.Username;
        return _gateway.PrepareIssuanceAsync(record, previewToken, ct);
    }

    public Task<CalculationIssuanceRecord> MarkSubmittedAsync(
        int id,
        string? destination,
        CancellationToken ct = default) =>
        AuthorizedMarkSubmittedAsync(id, destination, _actor.Current, ct);

    public Task<CalculationIssuanceRecord> AuthorizedMarkSubmittedAsync(
        int id,
        string? destination,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        RequireCurrentIssuanceWrite(actor);
        return _gateway.MarkIssuanceSubmittedAsync(id, destination, ct);
    }

    public Task<CalculationIssuanceRecord> MarkCancelledAsync(int id, CancellationToken ct = default) =>
        AuthorizedMarkCancelledAsync(id, _actor.Current, ct);

    public Task<CalculationIssuanceRecord> AuthorizedMarkCancelledAsync(
        int id,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        RequireCurrentIssuanceWrite(actor);
        return _gateway.MarkIssuanceCancelledAsync(id, ct);
    }

    public Task<CalculationIssuanceRecord> MarkFailedAsync(
        int id,
        string failureReason,
        CancellationToken ct = default) =>
        AuthorizedMarkFailedAsync(id, failureReason, _actor.Current, ct);

    public Task<CalculationIssuanceRecord> AuthorizedMarkFailedAsync(
        int id,
        string failureReason,
        ActorContext? actor,
        CancellationToken ct = default)
    {
        RequireCurrentIssuanceWrite(actor);
        return _gateway.MarkIssuanceFailedAsync(id, failureReason, ct);
    }

    public Task<CalculationIssuanceRecord?> GetByIdAsync(
        int id,
        CancellationToken ct = default) =>
        AuthorizedGetByIdAsync(id, _actor.Current, _actor.Current.CycleCode, ct);

    public Task<CalculationIssuanceRecord?> GetByIdAsync(
        int id,
        string? cycleCode,
        CancellationToken ct = default) =>
        AuthorizedGetByIdAsync(id, _actor.Current, cycleCode, ct);

    public async Task<CalculationIssuanceRecord?> AuthorizedGetByIdAsync(
        int id,
        ActorContext? actor,
        string? expectedCycleCode = null,
        CancellationToken ct = default)
    {
        IssuanceEntitlement.RequireRead(actor, expectedCycleCode);
        CalculationIssuanceRecord? record = await _gateway
            .GetIssuanceByIdAsync(id, ct)
            .ConfigureAwait(false);
        return record is not null
            && string.Equals(record.CycleCode, actor!.CycleCode, StringComparison.Ordinal)
            ? record
            : null;
    }

    public Task<CalculationIssuanceRecord?> GetByKeyAsync(
        string issuanceKey,
        CancellationToken ct = default) =>
        AuthorizedGetByKeyAsync(issuanceKey, _actor.Current, _actor.Current.CycleCode, ct);

    public Task<CalculationIssuanceRecord?> GetByKeyAsync(
        string issuanceKey,
        string? cycleCode,
        CancellationToken ct = default) =>
        AuthorizedGetByKeyAsync(issuanceKey, _actor.Current, cycleCode, ct);

    public async Task<CalculationIssuanceRecord?> AuthorizedGetByKeyAsync(
        string issuanceKey,
        ActorContext? actor,
        string? expectedCycleCode = null,
        CancellationToken ct = default)
    {
        IssuanceEntitlement.RequireRead(actor, expectedCycleCode);
        CalculationIssuanceRecord? record = await _gateway
            .GetIssuanceByKeyAsync(issuanceKey, ct)
            .ConfigureAwait(false);
        return record is not null
            && string.Equals(record.CycleCode, actor!.CycleCode, StringComparison.Ordinal)
            ? record
            : null;
    }

    public Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
        string studentCode,
        string? documentSchoolYear = null,
        CancellationToken ct = default) =>
        AuthorizedListByStudentAsync(studentCode, _actor.Current, documentSchoolYear, ct);

    public async Task<IReadOnlyList<CalculationIssuanceRecord>> ListByStudentAsync(
        string studentCode,
        string? cycleCode,
        string? documentSchoolYear,
        CancellationToken ct = default)
    {
        IssuanceEntitlement.RequireRead(_actor.Current, cycleCode);
        return await AuthorizedListByStudentAsync(
            studentCode, _actor.Current, documentSchoolYear, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CalculationIssuanceRecord>> AuthorizedListByStudentAsync(
        string studentCode,
        ActorContext? actor,
        string? documentSchoolYear = null,
        CancellationToken ct = default)
    {
        IssuanceEntitlement.RequireRead(actor);
        string year = documentSchoolYear?.Trim() ?? RequireSessionSchoolYear();
        return _gateway.ListIssuancesAsync(studentCode, year, ct);
    }

    private void RequireCurrentIssuanceWrite(ActorContext? actor)
    {
        IssuanceEntitlement.RequireWrite(actor, actor?.CycleCode ?? string.Empty);
        if (!string.Equals(actor!.CycleCode, _actor.Current.CycleCode, StringComparison.Ordinal))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "السلك التعليمي المستخدم في العملية لا يطابق السلك النشط.");
        }
    }

    private string RequireSessionSchoolYear()
        => _gateway.RequireSessionSchoolYear();
}
