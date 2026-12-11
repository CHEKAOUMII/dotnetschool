using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Students;

namespace Pencil2.Contracts.Client;

/// <summary>
/// HTTP client contract for server-backed Student Management operations across
/// <c>students-register</c>, <c>students-movement</c>, <c>students-status</c>, and <c>students-files</c>.
/// </summary>
public interface IStudentManagementClient
{
    long LastObservedConfigVersion { get; }

    bool HasObservedConfigVersion { get; }

    Task<StudentRegisterDetailResponse> GetRegisterDetailAsync(
        string schoolYear,
        long? studentId,
        string? code,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentCodeIndexResponse> GetCodeIndexAsync(
        string schoolYear,
        string? studentCode,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentCodeCycleLookupResponse> GetCodeCycleLookupAsync(
        StudentCodeCycleLookupRequest request,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentRegisterSaveResponse> SaveStudentAsync(
        StudentRegisterSaveRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentRegisterDeleteResponse> DeleteStudentAsync(
        StudentRegisterDeleteRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentMovementsResponse> GetMovementsAsync(
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> GetMovementSectionsAsync(
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentMovementRecordResponse> RecordMovementAsync(
        StudentMovementRecordRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentMovementCorrectionSnapshotResponse> GetMovementCorrectionSnapshotAsync(
        long movementId,
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentMovementCorrectResponse> CorrectMovementAsync(
        StudentMovementCorrectHttpRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentsByStatusResult> QueryStatusAsync(
        StudentStatusQueryRequest request,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentStatusBulkUpdateResponse> BulkUpdateStatusAsync(
        StudentStatusBulkUpdateRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentFilesResponse> GetFilesAsync(
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentFileMutationResponse> ToggleFileAsync(
        StudentFileToggleRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<FilesBulkResult> BulkUpsertFilesAsync(
        StudentFileBulkUpsertRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentFileCorrectionSnapshot> GetFileCorrectionSnapshotAsync(
        string schoolYear,
        string studentCode,
        string docKey,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<StudentFileMutationResponse> CorrectFileAsync(
        StudentFileCorrectHttpRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default);

    Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
        CorrectionPrepareRequest request,
        StudentManagementCallScope scope,
        CancellationToken ct = default);
}

/// <summary>
/// <see cref="HttpClient"/> implementation of <see cref="IStudentManagementClient"/>.
/// </summary>
public sealed class StudentManagementClient : IStudentManagementClient
{
    public const string ArchiveMatchIdDataKey = "ArchiveMatchId";
    public const string ArchiveTimestampDataKey = "ArchiveTimestampUtc";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    public StudentManagementClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

    public Task<StudentRegisterDetailResponse> GetRegisterDetailAsync(
        string schoolYear,
        long? studentId,
        string? code,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        StringBuilder path = new("/api/v1/students/register/detail?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        if (studentId.HasValue)
        {
            path.Append("&studentId=").Append(studentId.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            path.Append("&code=").Append(Uri.EscapeDataString(code.Trim()));
        }

        return SendGetAsync<StudentRegisterDetailResponse>(path.ToString(), scope, ct);
    }

    public Task<StudentCodeIndexResponse> GetCodeIndexAsync(
        string schoolYear,
        string? studentCode,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        StringBuilder path = new("/api/v1/students/register/code-index?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        if (!string.IsNullOrWhiteSpace(studentCode))
        {
            path.Append("&studentCode=").Append(Uri.EscapeDataString(studentCode.Trim()));
        }

        return SendGetAsync<StudentCodeIndexResponse>(path.ToString(), scope, ct);
    }

    public Task<StudentCodeCycleLookupResponse> GetCodeCycleLookupAsync(
        StudentCodeCycleLookupRequest request,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);
        return SendPostAsync<StudentCodeCycleLookupRequest, StudentCodeCycleLookupResponse>(
            "/api/v1/students/register/code-cycle-lookup",
            request,
            operationId: null,
            scope,
            ct);
    }

    public Task<StudentRegisterSaveResponse> SaveStudentAsync(
        StudentRegisterSaveRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentRegisterSaveRequest, StudentRegisterSaveResponse>(
            "/api/v1/students/register/save",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<StudentRegisterDeleteResponse> DeleteStudentAsync(
        StudentRegisterDeleteRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentRegisterDeleteRequest, StudentRegisterDeleteResponse>(
            "/api/v1/students/register/delete",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<StudentMovementsResponse> GetMovementsAsync(
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/students/movements?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<StudentMovementsResponse>(path, scope, ct);
    }

    public Task<IReadOnlyList<string>> GetMovementSectionsAsync(
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/students/movements/sections?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<IReadOnlyList<string>>(path, scope, ct);
    }

    public Task<StudentMovementRecordResponse> RecordMovementAsync(
        StudentMovementRecordRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentMovementRecordRequest, StudentMovementRecordResponse>(
            "/api/v1/students/movements/record",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<StudentMovementCorrectionSnapshotResponse> GetMovementCorrectionSnapshotAsync(
        long movementId,
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = $"/api/v1/students/movements/{movementId.ToString(CultureInfo.InvariantCulture)}/correction-snapshot?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}";
        return SendGetAsync<StudentMovementCorrectionSnapshotResponse>(path, scope, ct);
    }

    public Task<StudentMovementCorrectResponse> CorrectMovementAsync(
        StudentMovementCorrectHttpRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentMovementCorrectHttpRequest, StudentMovementCorrectResponse>(
            "/api/v1/students/movements/correct",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<StudentsByStatusResult> QueryStatusAsync(
        StudentStatusQueryRequest request,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentStatusQueryRequest, StudentsByStatusResult>(
            "/api/v1/students/status/query",
            request,
            operationId: null,
            scope,
            ct);
    }

    public Task<StudentStatusBulkUpdateResponse> BulkUpdateStatusAsync(
        StudentStatusBulkUpdateRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentStatusBulkUpdateRequest, StudentStatusBulkUpdateResponse>(
            "/api/v1/students/status/bulk-update",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<StudentFilesResponse> GetFilesAsync(
        string schoolYear,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/students/files?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<StudentFilesResponse>(path, scope, ct);
    }

    public Task<StudentFileMutationResponse> ToggleFileAsync(
        StudentFileToggleRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentFileToggleRequest, StudentFileMutationResponse>(
            "/api/v1/students/files/toggle",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<FilesBulkResult> BulkUpsertFilesAsync(
        StudentFileBulkUpsertRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentFileBulkUpsertRequest, FilesBulkResult>(
            "/api/v1/students/files/bulk",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<StudentFileCorrectionSnapshot> GetFileCorrectionSnapshotAsync(
        string schoolYear,
        string studentCode,
        string docKey,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(docKey);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/students/files/correction-snapshot?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim())
            + "&studentCode="
            + Uri.EscapeDataString(studentCode.Trim())
            + "&docKey="
            + Uri.EscapeDataString(docKey.Trim());
        return SendGetAsync<StudentFileCorrectionSnapshot>(path, scope, ct);
    }

    public Task<StudentFileMutationResponse> CorrectFileAsync(
        StudentFileCorrectHttpRequest request,
        string operationId,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<StudentFileCorrectHttpRequest, StudentFileMutationResponse>(
            "/api/v1/students/files/correct",
            request,
            operationId,
            scope,
            ct);
    }

    public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
        CorrectionPrepareRequest request,
        StudentManagementCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);

        return SendPostAsync<CorrectionPrepareRequest, CorrectionPrepareResponse>(
            "/api/v1/corrections/prepare",
            request,
            operationId: null,
            scope,
            ct);
    }

    private async Task<TResponse> SendGetAsync<TResponse>(
        string relativePath,
        StudentManagementCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, scope, operationId: null);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        return await ReadResponseAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        string? operationId,
        StudentManagementCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, relativePath, scope, operationId);
        request.Content = JsonContent.Create(payload, options: JsonOptions);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        return await ReadResponseAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> ReadResponseAsync<TResponse>(HttpResponseMessage response, CancellationToken ct)
    {
        ObserveConfigVersion(response);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        TResponse? result = await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, ct).ConfigureAwait(false);
        return result ?? throw new Pencil2ApiException(
            response.StatusCode,
            "EMPTY_RESPONSE",
            "Server returned an empty JSON response.");
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        StudentManagementCallScope scope,
        string? operationId)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, scope.SessionToken);
        AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, scope.CycleCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, scope.SchoolYear);
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, scope.AppVersion);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        return request;
    }

    private static void AttachOptionalHeader(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
        }
    }

    private void ObserveConfigVersion(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(Pencil2HttpHeaders.ConfigVersion, out IEnumerable<string>? values))
        {
            return;
        }

        foreach (string rawValue in values)
        {
            if (!long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long version))
            {
                continue;
            }

            Volatile.Write(ref _hasObservedConfigVersion, 1);
            while (true)
            {
                long observed = Volatile.Read(ref _lastObservedConfigVersion);
                if (version <= observed)
                {
                    break;
                }

                if (Interlocked.CompareExchange(ref _lastObservedConfigVersion, version, observed) == observed)
                {
                    break;
                }
            }
        }
    }

    private static async Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        string fallbackCode = "HTTP_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        string fallbackMessage = $"API request failed with status {(int)response.StatusCode}.";

        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                ApiErrorResponse? apiError = JsonSerializer.Deserialize<ApiErrorResponse>(rawBody, JsonOptions);
                if (apiError is not null
                    && (!string.IsNullOrWhiteSpace(apiError.Code) || !string.IsNullOrWhiteSpace(apiError.Message)))
                {
                    string code = string.IsNullOrWhiteSpace(apiError.Code) ? fallbackCode : apiError.Code;
                    string message = (int)response.StatusCode >= 500 || string.IsNullOrWhiteSpace(apiError.Message)
                        ? fallbackMessage
                        : apiError.Message;
                    Pencil2ApiException apiException = new(
                        response.StatusCode,
                        code,
                        message,
                        apiError.FailureKind,
                        apiError.TraceId);

                    if (string.Equals(code, RosterArchiveCodes.IdentityConflict, StringComparison.Ordinal))
                    {
                        StudentArchiveConflictError? conflict =
                            JsonSerializer.Deserialize<StudentArchiveConflictError>(rawBody, JsonOptions);
                        if (conflict is not null)
                        {
                            apiException.Data[ArchiveMatchIdDataKey] = conflict.MatchId;
                            apiException.Data[ArchiveTimestampDataKey] = conflict.ArchivedAt;
                        }
                    }

                    return apiException;
                }
            }
            catch (JsonException)
            {
                // Reverse proxies can return arbitrary content instead of a structured API error.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }
}
