using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Server-backed Pilot gateway for the 4 student management pages:
/// <c>students-register</c>, <c>students-movement</c>, <c>students-status</c>, and <c>students-files</c>.
/// Executes idempotent mutations and two-step confirmed historical corrections over HTTPS without touching SQLite.
/// </summary>
public interface IPilotStudentManagementGateway
{
    Task<StudentRegisterDetailResponse> GetRegisterDetailAsync(
        string schoolYear,
        long? studentId,
        string? code,
        CancellationToken ct = default);

    Task<StudentCodeIndexResponse> GetCodeIndexAsync(
        string schoolYear,
        string? studentCode = null,
        CancellationToken ct = default);

    Task<StudentCodeCycleLookupResponse> GetCodeCycleLookupAsync(
        string schoolYear,
        IReadOnlyCollection<string> studentCodes,
        CancellationToken ct = default);

    Task<StudentRegisterSaveResponse> SaveStudentAsync(
        string schoolYear,
        long? studentId,
        IReadOnlyDictionary<string, string?> fields,
        DateTime? expectedUpdatedAt,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct = default);

    Task<StudentRegisterDeleteResponse> DeleteStudentAsync(
        string schoolYear,
        long studentId,
        CancellationToken ct = default);

    Task<StudentMovementsResponse> GetMovementsAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetMovementSectionsAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task RecordMovementAsync(
        AddMovementRequest request,
        CancellationToken ct = default);

    Task<StudentMovementCorrectionSnapshotResponse?> GetMovementCorrectionSnapshotAsync(
        long movementId,
        string schoolYear,
        CancellationToken ct = default);

    Task CorrectMovementAsync(
        StudentMovementCorrectionRequest request,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct = default);

    Task<StudentsByStatusResult> QueryStatusAsync(
        string schoolYear,
        string status,
        string section,
        string searchTerm,
        CancellationToken ct = default);

    Task<int> BulkUpdateStatusAsync(
        string schoolYear,
        IReadOnlyList<(long StudentId, string Status)> items,
        CancellationToken ct = default);

    Task<StudentFilesResponse> GetFilesAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task ToggleFileAsync(
        string schoolYear,
        string studentCode,
        string docKey,
        bool isPresent,
        CancellationToken ct = default);

    Task<FilesBulkResult> BulkUpsertFilesAsync(
        string schoolYear,
        IReadOnlyList<FileUpsertItem> items,
        CancellationToken ct = default);

    Task<StudentFileCorrectionSnapshot?> GetFileCorrectionSnapshotAsync(
        string schoolYear,
        string studentCode,
        string docKey,
        CancellationToken ct = default);

    Task CorrectFileAsync(
        StudentFileCorrectionRequest request,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct = default);
}

/// <summary>
/// Default session-scoped <see cref="IPilotStudentManagementGateway"/> routing through <see cref="IStudentManagementClient"/>
/// and <see cref="PilotIdempotentOperationRunner"/>.
/// </summary>
public sealed class PilotStudentManagementGateway : IPilotStudentManagementGateway, IDisposable
{
    public const string RegisterSaveOperationKey = "students.register.save";
    public const string RegisterDeleteOperationKey = "students.register.delete";
    public const string MovementRecordOperationKey = "students.movements.record";
    public const string MovementCorrectOperationKey = "students.movements.correct";
    public const string StatusBulkUpdateOperationKey = "students.status.bulk-update";
    public const string FileToggleOperationKey = "students.files.toggle";
    public const string FileBulkOperationKey = "students.files.bulk";
    public const string FileCorrectOperationKey = "students.files.correct";

    private readonly PilotSessionState _sessionState;
    private readonly PilotIdempotentOperationRunner _idempotency;
    private readonly IStudentManagementClient? _injectedClient;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private IStudentManagementClient? _client;
    private Uri? _baseUri;
    private bool _disposed;

    [ActivatorUtilitiesConstructor]
    public PilotStudentManagementGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency)
        : this(sessionState, idempotency, injectedClient: null, httpClientFactory: null)
    {
    }

    public PilotStudentManagementGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IStudentManagementClient client)
        : this(sessionState, idempotency, client ?? throw new ArgumentNullException(nameof(client)), httpClientFactory: null)
    {
    }

    internal PilotStudentManagementGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        Func<Uri, HttpClient>? httpClientFactory)
        : this(sessionState, idempotency, injectedClient: null, httpClientFactory)
    {
    }

    private PilotStudentManagementGateway(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IStudentManagementClient? injectedClient,
        Func<Uri, HttpClient>? httpClientFactory)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _idempotency = idempotency ?? throw new ArgumentNullException(nameof(idempotency));
        _injectedClient = injectedClient;
        _httpClientFactory = httpClientFactory;
    }

    public Task<StudentRegisterDetailResponse> GetRegisterDetailAsync(
        string schoolYear,
        long? studentId,
        string? code,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.GetRegisterDetailAsync(year, studentId, code, scope, token),
            ct);
    }

    public Task<StudentCodeIndexResponse> GetCodeIndexAsync(
        string schoolYear,
        string? studentCode = null,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.GetCodeIndexAsync(year, studentCode, scope, token),
            ct);
    }

    public Task<StudentCodeCycleLookupResponse> GetCodeCycleLookupAsync(
        string schoolYear,
        IReadOnlyCollection<string> studentCodes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        string year = RequireYear(schoolYear);
        StudentCodeCycleLookupRequest request = new(year, studentCodes.ToArray());
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.GetCodeCycleLookupAsync(request, scope, token),
            ct);
    }

    public Task<StudentRegisterSaveResponse> SaveStudentAsync(
        string schoolYear,
        long? studentId,
        IReadOnlyDictionary<string, string?> fields,
        DateTime? expectedUpdatedAt,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        string year = RequireYear(schoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year);
        StudentManagementCallScope callScope = BuildCallScope(scope);

        if (confirmedCorrection is null)
        {
            StudentRegisterSaveRequest request = new(year, studentId, fields, expectedUpdatedAt, ConfirmedCorrection: null);
            return ExecuteIdempotentAsync(
                RegisterSaveOperationKey,
                scope,
                year,
                new { request, scope.Token },
                (client, operationId, token) => client.SaveStudentAsync(request, operationId, callScope, token),
                ct);
        }

        confirmedCorrection.RequireValid();
        CorrectionOperation operation = confirmedCorrection.Operation;
        string reason = confirmedCorrection.Reason.Trim();
        CorrectionPrepareRequest preparation = new(
            OperationName: operation.Name,
            SchoolYear: operation.SchoolYear,
            CycleCode: operation.CycleCode,
            CapabilityName: nameof(Capability.StudentsWrite),
            EntityType: operation.Target.EntityType,
            EntityId: operation.Target.EntityId,
            RelatedSection: operation.Target.RelatedSection,
            InputDigest: operation.Target.InputDigest,
            SectionSpecified: operation.Target.SectionSpecified,
            Reason: reason);

        return ExecutePreparedIdempotentAsync(
            RegisterSaveOperationKey,
            scope,
            year,
            new { year, studentId, fields, expectedUpdatedAt, operation, reason, scope.Token },
            (client, token) => client.PrepareCorrectionAsync(preparation, callScope, token),
            (client, prepared, operationId, token) => client.SaveStudentAsync(
                new StudentRegisterSaveRequest(
                    year,
                    studentId,
                    fields,
                    expectedUpdatedAt,
                    new ConfirmedCorrectionEnvelope(prepared.Token, reason)),
                operationId,
                callScope,
                token),
            ct);
    }

    public Task<StudentRegisterDeleteResponse> DeleteStudentAsync(
        string schoolYear,
        long studentId,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year);
        StudentManagementCallScope callScope = BuildCallScope(scope);
        StudentRegisterDeleteRequest request = new(year, studentId);

        return ExecuteIdempotentAsync(
            RegisterDeleteOperationKey,
            scope,
            year,
            new { request, scope.Token },
            (client, operationId, token) => client.DeleteStudentAsync(request, operationId, callScope, token),
            ct);
    }

    public Task<StudentMovementsResponse> GetMovementsAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.GetMovementsAsync(year, scope, token),
            ct);
    }

    public Task<IReadOnlyList<string>> GetMovementSectionsAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.GetMovementSectionsAsync(year, scope, token),
            ct);
    }

    internal static StudentMovementRecordRequest MovementPayload(AddMovementRequest request) => new(
        RequireYear(request.SchoolYear), request.StudentCode?.Trim() ?? string.Empty,
        request.MovementType?.Trim() ?? string.Empty, request.FromSection?.Trim(), request.ToSection?.Trim(),
        request.MovementDate?.Trim() ?? string.Empty, request.Notes?.Trim());

    public Task RecordMovementAsync(
        AddMovementRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string year = RequireYear(request.SchoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year);
        StudentManagementCallScope callScope = BuildCallScope(scope);

        StudentMovementRecordRequest payload = MovementPayload(request);

        return ExecuteIdempotentAsync(
            MovementRecordOperationKey,
            scope,
            year,
            new { payload, scope.Token },
            (client, operationId, token) => client.RecordMovementAsync(payload, operationId, callScope, token),
            ct);
    }

    public async Task<StudentMovementCorrectionSnapshotResponse?> GetMovementCorrectionSnapshotAsync(
        long movementId,
        string schoolYear,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        try
        {
            return await ExecuteReadAsync(
                year,
                (client, scope, token) => client.GetMovementCorrectionSnapshotAsync(movementId, year, scope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError) when (
            apiError.StatusCode == HttpStatusCode.NotFound
            || string.Equals(apiError.ErrorCode, "MOVEMENT_NOT_FOUND", StringComparison.Ordinal))
        {
            return null;
        }
    }

    public Task CorrectMovementAsync(
        StudentMovementCorrectionRequest request,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentMovementCorrection.Validate(request);

        ConfirmedCorrection confirmed = confirmedCorrection
            ?? throw new InvalidOperationException("Student movement correction requires a confirmed operation.");
        confirmed.RequireValid();

        string year = RequireYear(request.SchoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year, request.CycleCode);
        StudentManagementCallScope callScope = BuildCallScope(scope);

        CorrectionOperation operation = StudentMovementCorrection.For(request, request.CycleCode);
        if (!confirmed.Matches(operation))
        {
            throw new InvalidOperationException("The student movement correction does not match the confirmed operation.");
        }

        string reason = ResolveCorrectionReason(request.Reason, confirmed, "The student movement correction");
        CorrectionPrepareRequest preparation = new(
            OperationName: operation.Name,
            SchoolYear: operation.SchoolYear,
            CycleCode: operation.CycleCode,
            CapabilityName: nameof(Capability.StudentsWrite),
            EntityType: operation.Target.EntityType,
            EntityId: operation.Target.EntityId,
            RelatedSection: operation.Target.RelatedSection,
            InputDigest: operation.Target.InputDigest,
            SectionSpecified: operation.Target.SectionSpecified,
            Reason: reason);

        return ExecutePreparedIdempotentAsync(
            MovementCorrectOperationKey,
            scope,
            year,
            new { request, scope.Token },
            (client, token) => client.PrepareCorrectionAsync(preparation, callScope, token),
            (client, prepared, operationId, token) => client.CorrectMovementAsync(
                ToMovementHttpRequest(request, new ConfirmedCorrectionEnvelope(prepared.Token, reason)),
                operationId,
                callScope,
                token),
            ct);
    }

    public Task<StudentsByStatusResult> QueryStatusAsync(
        string schoolYear,
        string status,
        string section,
        string searchTerm,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.QueryStatusAsync(
                new StudentStatusQueryRequest(year, scope.CycleCode, status, section, searchTerm),
                scope,
                token),
            ct);
    }

    public async Task<int> BulkUpdateStatusAsync(
        string schoolYear,
        IReadOnlyList<(long StudentId, string Status)> items,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        string year = RequireYear(schoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year);
        StudentManagementCallScope callScope = BuildCallScope(scope);

        StudentStatusBulkUpdateRequest request = new(
            year,
            items.Select(i => new StudentStatusBulkItemDto(i.StudentId, i.Status)).ToList());

        StudentStatusBulkUpdateResponse response = await ExecuteIdempotentAsync(
            StatusBulkUpdateOperationKey,
            scope,
            year,
            new { request, scope.Token },
            (client, operationId, token) => client.BulkUpdateStatusAsync(request, operationId, callScope, token),
            ct).ConfigureAwait(false);
        return response.Updated;
    }

    public Task<StudentFilesResponse> GetFilesAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        return ExecuteReadAsync(
            year,
            (client, scope, token) => client.GetFilesAsync(year, scope, token),
            ct);
    }

    public Task ToggleFileAsync(
        string schoolYear,
        string studentCode,
        string docKey,
        bool isPresent,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year);
        StudentManagementCallScope callScope = BuildCallScope(scope);
        StudentFileToggleRequest request = new(year, studentCode, docKey, isPresent);

        return ExecuteIdempotentAsync(
            FileToggleOperationKey,
            scope,
            year,
            new { request, scope.Token },
            (client, operationId, token) => client.ToggleFileAsync(request, operationId, callScope, token),
            ct);
    }

    public Task<FilesBulkResult> BulkUpsertFilesAsync(
        string schoolYear,
        IReadOnlyList<FileUpsertItem> items,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        string year = RequireYear(schoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year);
        StudentManagementCallScope callScope = BuildCallScope(scope);
        StudentFileBulkUpsertRequest request = new(year, items);

        return ExecuteIdempotentAsync(
            FileBulkOperationKey,
            scope,
            year,
            new { request, scope.Token },
            (client, operationId, token) => client.BulkUpsertFilesAsync(request, operationId, callScope, token),
            ct);
    }

    public async Task<StudentFileCorrectionSnapshot?> GetFileCorrectionSnapshotAsync(
        string schoolYear,
        string studentCode,
        string docKey,
        CancellationToken ct = default)
    {
        string year = RequireYear(schoolYear);
        try
        {
            return await ExecuteReadAsync(
                year,
                (client, scope, token) => client.GetFileCorrectionSnapshotAsync(year, studentCode, docKey, scope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError) when (
            apiError.StatusCode == HttpStatusCode.NotFound
            || string.Equals(apiError.ErrorCode, "STUDENT_FILE_TARGET_NOT_FOUND", StringComparison.Ordinal))
        {
            return null;
        }
    }

    public Task CorrectFileAsync(
        StudentFileCorrectionRequest request,
        ConfirmedCorrection? confirmedCorrection,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        StudentFileCorrection.Validate(request);

        ConfirmedCorrection confirmed = confirmedCorrection
            ?? throw new InvalidOperationException("The student file correction must run inside a confirmed operation.");
        confirmed.RequireValid();

        string year = RequireYear(request.SchoolYear);
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, year, request.CycleCode);
        StudentManagementCallScope callScope = BuildCallScope(scope);

        CorrectionOperation operation = StudentFileCorrection.For(request, request.CycleCode);
        if (!confirmed.Matches(operation))
        {
            throw new InvalidOperationException("The student file correction does not match the confirmed operation.");
        }

        string reason = ResolveCorrectionReason(request.Reason, confirmed, "The student file correction");
        CorrectionPrepareRequest preparation = new(
            OperationName: operation.Name,
            SchoolYear: operation.SchoolYear,
            CycleCode: operation.CycleCode,
            CapabilityName: nameof(Capability.StudentFilesWrite),
            EntityType: operation.Target.EntityType,
            EntityId: operation.Target.EntityId,
            RelatedSection: operation.Target.RelatedSection,
            InputDigest: operation.Target.InputDigest,
            SectionSpecified: operation.Target.SectionSpecified,
            Reason: reason);

        return ExecutePreparedIdempotentAsync(
            FileCorrectOperationKey,
            scope,
            year,
            new { request, scope.Token },
            (client, token) => client.PrepareCorrectionAsync(preparation, callScope, token),
            (client, prepared, operationId, token) => client.CorrectFileAsync(
                new StudentFileCorrectHttpRequest(
                    request.StudentId,
                    request.StudentCode.Trim(),
                    year,
                    request.CycleCode,
                    request.DocKey.Trim(),
                    request.ProposedIsPresent,
                    request.ExpectedUpdatedAt,
                    request.ExpectedStateHash.Trim(),
                    new ConfirmedCorrectionEnvelope(prepared.Token, reason)),
                operationId,
                callScope,
                token),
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

    private async Task<TResult> ExecuteReadAsync<TResult>(
        string schoolYear,
        Func<IStudentManagementClient, StudentManagementCallScope, CancellationToken, Task<TResult>> action,
        CancellationToken ct)
    {
        PilotSessionState.RequestScope scope = PilotAcademicScope.Capture(_sessionState, schoolYear);
        StudentManagementCallScope callScope = BuildCallScope(scope);
        IStudentManagementClient client = GetClient();

        try
        {
            return await _sessionState.ExecuteAsync(
                scope,
                (_, token) => action(client, callScope, token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError)
        {
            throw TranslateApiException(apiError);
        }
        finally
        {
            PublishConfigVersion(client, scope);
        }
    }

    private async Task<TResult> ExecuteIdempotentAsync<TPayload, TResult>(
        string operationKey,
        PilotSessionState.RequestScope scope,
        string schoolYear,
        TPayload payload,
        Func<IStudentManagementClient, string, CancellationToken, Task<TResult>> action,
        CancellationToken ct)
    {
        IStudentManagementClient client = GetClient();
        try
        {
            return await _idempotency.ExecuteAsync(
                operationKey,
                scope.CycleCode ?? string.Empty,
                schoolYear,
                payload,
                (operationId, token) => _sessionState.ExecuteAsync(
                    scope,
                    (_, innerCt) => action(client, operationId, innerCt),
                    token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError)
        {
            throw TranslateApiException(apiError);
        }
        finally
        {
            PublishConfigVersion(client, scope);
        }
    }

    private async Task<TResult> ExecutePreparedIdempotentAsync<TPayload, TResult>(
        string operationKey,
        PilotSessionState.RequestScope scope,
        string schoolYear,
        TPayload payload,
        Func<IStudentManagementClient, CancellationToken, Task<CorrectionPrepareResponse>> prepareAsync,
        Func<IStudentManagementClient, CorrectionPrepareResponse, string, CancellationToken, Task<TResult>> sendAsync,
        CancellationToken ct)
    {
        IStudentManagementClient client = GetClient();
        try
        {
            return await _idempotency.ExecutePreparedAsync(
                operationKey,
                scope.CycleCode ?? string.Empty,
                schoolYear,
                payload,
                token => _sessionState.ExecuteAsync(scope, (_, innerCt) => prepareAsync(client, innerCt), token),
                (prepared, operationId, token) => _sessionState.ExecuteAsync(
                    scope,
                    (_, innerCt) => sendAsync(client, prepared, operationId, innerCt),
                    token),
                ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException apiError)
        {
            throw TranslateApiException(apiError);
        }
        finally
        {
            PublishConfigVersion(client, scope);
        }
    }

    private IStudentManagementClient GetClient()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_injectedClient is not null)
        {
            return _injectedClient;
        }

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
            _client = new StudentManagementClient(httpClient);
            return _client;
        }
    }

    private HttpClient CreateHttpClient(Uri baseUri) =>
        new(PilotTransport.CreateHandler(_sessionState.Options))
        {
            BaseAddress = baseUri,
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_sessionState.Options.RequestTimeoutSeconds, 5, 120)),
        };

    private void PublishConfigVersion(IStudentManagementClient client, PilotSessionState.RequestScope scope)
    {
        if (client.HasObservedConfigVersion)
        {
            _sessionState.ObserveConfigVersion(scope, client.LastObservedConfigVersion);
        }
    }

    private static StudentManagementCallScope BuildCallScope(PilotSessionState.RequestScope scope)
    {
        string appVersion = string.IsNullOrWhiteSpace(scope.Client.AppVersion)
            ? ServerPilotOptions.ResolveClientAppVersion()
            : scope.Client.AppVersion.Trim();
        return new StudentManagementCallScope(scope.Token, scope.CycleCode, scope.SchoolYear, appVersion)
        {
            SchoolCode = scope.SchoolCode,
        };
    }

    private static string RequireYear(string schoolYear)
    {
        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        }

        return schoolYear.Trim();
    }

    private static string ResolveCorrectionReason(
        string? requestReason, ConfirmedCorrection confirmed, string correctionName)
    {
        confirmed.RequireValid();
        string confirmedReason = confirmed.Reason.Trim();
        if (string.IsNullOrWhiteSpace(confirmedReason))
        {
            throw new InvalidOperationException("A non-empty correction reason is required.");
        }

        if (!string.IsNullOrWhiteSpace(requestReason)
            && !string.Equals(requestReason.Trim(), confirmedReason, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{correctionName} reason does not match the confirmation.");
        }

        return confirmedReason;
    }

    private static Exception TranslateApiException(Pencil2ApiException apiError)
    {
        if (string.Equals(apiError.ErrorCode, "CONCURRENT_CHANGE", StringComparison.Ordinal))
        {
            return new BusinessRuleException(apiError.Message, "CONCURRENT_CHANGE", apiError);
        }

        if (string.Equals(apiError.ErrorCode, RosterArchiveCodes.IdentityConflict, StringComparison.Ordinal))
        {
            long matchId = apiError.Data[StudentManagementClient.ArchiveMatchIdDataKey] is long id ? id : 0;
            DateTime? archivedAt = apiError.Data[StudentManagementClient.ArchiveTimestampDataKey] as DateTime?;
            return new RosterArchiveException(apiError.Message, matchId, archivedAt);
        }

        if (apiError.StatusCode == HttpStatusCode.Forbidden)
        {
            string code = string.IsNullOrWhiteSpace(apiError.ErrorCode)
                ? AuthorizationErrorCodes.Forbidden
                : apiError.ErrorCode;
            return new AuthorizationException(code, apiError.Message, apiError);
        }

        if (apiError.StatusCode == HttpStatusCode.UnprocessableEntity
            && string.Equals(apiError.FailureKind, "Validation", StringComparison.Ordinal))
        {
            return string.IsNullOrWhiteSpace(apiError.ErrorCode)
                ? new StudentValidationException(apiError.Message)
                : new StudentValidationException(apiError.Message, apiError.ErrorCode);
        }

        return apiError;
    }

    private static StudentMovementCorrectHttpRequest ToMovementHttpRequest(
        StudentMovementCorrectionRequest request,
        ConfirmedCorrectionEnvelope envelope) =>
        new(
            request.MovementId,
            request.StudentId,
            request.StudentCode.Trim(),
            request.SchoolYear.Trim(),
            request.CycleCode,
            request.ExpectedMovementType,
            request.ExpectedFromSection,
            request.ExpectedToSection,
            request.ExpectedMovementDate,
            request.ExpectedNotes,
            request.ExpectedMovementUpdatedAt,
            request.ProposedMovementType,
            request.ProposedFromSection,
            request.ProposedToSection,
            request.ProposedMovementDate,
            request.ProposedNotes,
            request.ExpectedStudentSection,
            request.ExpectedStudentStatus,
            request.ExpectedStudentUpdatedAt,
            request.ProposedStudentSection,
            request.ProposedStudentStatus,
            request.EnrollmentExplicitlyReviewed,
            request.ExpectedTimelineHash.Trim(),
            request.ExpectedMovementHash.Trim(),
            request.ExpectedStudentHash.Trim(),
            envelope);
}

/// <summary>
/// Server-backed <see cref="IStudentMovementCorrectionStore"/> for Pilot mode.
/// </summary>
public sealed class PilotStudentMovementCorrectionStore : IStudentMovementCorrectionStore
{
    private readonly PilotSessionState _sessionState;
    private readonly IPilotStudentManagementGateway _gateway;

    [ActivatorUtilitiesConstructor]
    public PilotStudentMovementCorrectionStore(
        PilotSessionState sessionState,
        IPilotStudentManagementGateway gateway)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public PilotStudentMovementCorrectionStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IStudentManagementClient client)
        : this(sessionState, new PilotStudentManagementGateway(sessionState, idempotency, client))
    {
    }

    public async Task<StudentMovementCorrectionSnapshot?> ReadSnapshotAsync(
        int movementId, CancellationToken ct = default)
    {
        if (movementId <= 0)
        {
            return null;
        }

        PilotSessionState.RequestScope scope = _sessionState.CaptureScope();
        if (string.IsNullOrWhiteSpace(scope.SchoolYear))
        {
            throw new BusinessRuleException(AcademicWriteGuard.DefaultYearRequiredReason, "SCHOOL_YEAR_REQUIRED");
        }

        StudentMovementCorrectionSnapshotResponse? response = await _gateway
            .GetMovementCorrectionSnapshotAsync(movementId, scope.SchoolYear, ct)
            .ConfigureAwait(false);
        return response?.Snapshot;
    }

    public Task<IReadOnlyList<string>> ListCanonicalSectionsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _gateway.GetMovementSectionsAsync(schoolYear, ct);
    }

    public Task CorrectAsync(StudentMovementCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _gateway.CorrectMovementAsync(request, ConfirmedCorrection.Current, ct);
    }
}

/// <summary>
/// Server-backed <see cref="IStudentFileCorrectionStore"/> for Pilot mode.
/// </summary>
public sealed class PilotStudentFileCorrectionStore : IStudentFileCorrectionStore
{
    private readonly PilotSessionState _sessionState;
    private readonly IPilotStudentManagementGateway _gateway;

    [ActivatorUtilitiesConstructor]
    public PilotStudentFileCorrectionStore(
        PilotSessionState sessionState,
        IPilotStudentManagementGateway gateway)
    {
        _sessionState = sessionState ?? throw new ArgumentNullException(nameof(sessionState));
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
    }

    public PilotStudentFileCorrectionStore(
        PilotSessionState sessionState,
        PilotIdempotentOperationRunner idempotency,
        IStudentManagementClient client)
        : this(sessionState, new PilotStudentManagementGateway(sessionState, idempotency, client))
    {
    }

    public Task<StudentFileCorrectionSnapshot?> ReadSnapshotAsync(
        string studentCode, string schoolYear, string cycleCode, string docKey, CancellationToken ct = default)
    {
        PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        return _gateway.GetFileCorrectionSnapshotAsync(schoolYear, studentCode, docKey, ct);
    }

    public async Task<IReadOnlyList<string>> ListPersistedDocKeysAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        PilotAcademicScope.Capture(_sessionState, schoolYear, cycleCode);
        StudentFilesResponse response = await _gateway.GetFilesAsync(schoolYear, ct).ConfigureAwait(false);
        return response.Rows
            .SelectMany(row => row.Docs.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToList();
    }

    public Task CorrectAsync(StudentFileCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _gateway.CorrectFileAsync(request, ConfirmedCorrection.Current, ct);
    }
}
