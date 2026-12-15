using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pencil2.Contracts.Client;

public interface ITimetableAndImportExtrasHttpClient
{
    Task<TimetableDataDocumentDto?> GetDocumentAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<TimetableDataDocumentDto>> ListDocumentsAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task<TimetableDataDocumentDto> UpsertDocumentAsync(
        TimetableDataUpsertRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task DeleteDocumentAsync(
        string schoolYear,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task RecordAuditAsync(
        TimetableAuditRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<SubjectAliasDto>> ListSubjectAliasesAsync(
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task UpsertSubjectAliasAsync(
        SubjectAliasUpsertRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<SectionDto>> ListSectionsAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<SectionAliasDto>> ListSectionAliasesAsync(
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task<IReadOnlyList<FetSectionMappingDto>> ListSectionMappingsAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);

    Task UpsertSectionMappingAsync(
        FetSectionMappingUpsertRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default);
}

public sealed class TimetableAndImportExtrasHttpClient : ITimetableAndImportExtrasHttpClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private bool _disposed;

    public TimetableAndImportExtrasHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public async Task<TimetableDataDocumentDto?> GetDocumentAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Get,
            "/api/v1/timetable/store/document?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim()),
            body: null,
            operationId: null,
            scope);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        return await ReadRequiredAsync<TimetableDataDocumentDto>(response, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TimetableDataDocumentDto>> ListDocumentsAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        return await SendAsync<IReadOnlyList<TimetableDataDocumentDto>>(
            HttpMethod.Get,
            "/api/v1/timetable/store/documents?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim()),
            body: null,
            operationId: null,
            scope,
            ct).ConfigureAwait(false);
    }

    public Task<TimetableDataDocumentDto> UpsertDocumentAsync(
        TimetableDataUpsertRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync<TimetableDataDocumentDto>(
            HttpMethod.Put,
            "/api/v1/timetable/store/document",
            request,
            RequireOperationId(operationId),
            scope,
            ct);
    }

    public Task DeleteDocumentAsync(
        string schoolYear,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return SendNoContentAsync(
            HttpMethod.Delete,
            "/api/v1/timetable/store/document?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim()),
            body: null,
            RequireOperationId(operationId),
            scope,
            ct);
    }

    public Task RecordAuditAsync(
        TimetableAuditRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendNoContentAsync(
            HttpMethod.Post,
            "/api/v1/timetable/store/audit",
            request,
            RequireOperationId(operationId),
            scope,
            ct);
    }

    public Task<IReadOnlyList<SubjectAliasDto>> ListSubjectAliasesAsync(
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<SubjectAliasDto>>(
            HttpMethod.Get,
            "/api/v1/imports/fet-mappings/subject-aliases",
            body: null,
            operationId: null,
            scope,
            ct);

    public Task UpsertSubjectAliasAsync(
        SubjectAliasUpsertRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendNoContentAsync(
            HttpMethod.Put,
            "/api/v1/imports/fet-mappings/subject-aliases",
            request,
            RequireOperationId(operationId),
            scope,
            ct);
    }

    public Task<IReadOnlyList<SectionDto>> ListSectionsAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return SendAsync<IReadOnlyList<SectionDto>>(
            HttpMethod.Get,
            "/api/v1/imports/fet-mappings/sections?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim()),
            body: null,
            operationId: null,
            scope,
            ct);
    }

    public Task<IReadOnlyList<SectionAliasDto>> ListSectionAliasesAsync(
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default) =>
        SendAsync<IReadOnlyList<SectionAliasDto>>(
            HttpMethod.Get,
            "/api/v1/imports/fet-mappings/section-aliases",
            body: null,
            operationId: null,
            scope,
            ct);

    public Task<IReadOnlyList<FetSectionMappingDto>> ListSectionMappingsAsync(
        string schoolYear,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        return SendAsync<IReadOnlyList<FetSectionMappingDto>>(
            HttpMethod.Get,
            "/api/v1/imports/fet-mappings/section-mappings?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim()),
            body: null,
            operationId: null,
            scope,
            ct);
    }

    public Task UpsertSectionMappingAsync(
        FetSectionMappingUpsertRequest request,
        string operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendNoContentAsync(
            HttpMethod.Put,
            "/api/v1/imports/fet-mappings/section-mappings",
            request,
            RequireOperationId(operationId),
            scope,
            ct);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
    }

    private async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using HttpRequestMessage request = CreateRequest(method, relativePath, body, operationId, scope);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        return await ReadRequiredAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private async Task SendNoContentAsync(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        TimetableAndImportExtrasCallScope scope,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using HttpRequestMessage request = CreateRequest(method, relativePath, body, operationId, scope);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        TimetableAndImportExtrasCallScope scope)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachHeader(request, Pencil2HttpHeaders.SessionToken, scope.SessionToken);
        AttachHeader(request, Pencil2HttpHeaders.SchoolCode, scope.SchoolCode);
        AttachHeader(request, Pencil2HttpHeaders.CycleCode, scope.CycleCode);
        AttachHeader(request, Pencil2HttpHeaders.SchoolYear, scope.SchoolYear);
        AttachHeader(request, Pencil2HttpHeaders.AppVersion, scope.AppVersion);
        AttachHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static string RequireOperationId(string operationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return operationId.Trim();
    }

    private static void AttachHeader(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
        }
    }

    private static async Task<TResponse> ReadRequiredAsync<TResponse>(
        HttpResponseMessage response,
        CancellationToken ct)
    {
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
                if (apiError is not null && (!string.IsNullOrWhiteSpace(apiError.Code)
                    || !string.IsNullOrWhiteSpace(apiError.Message)))
                {
                    return new Pencil2ApiException(
                        response.StatusCode,
                        string.IsNullOrWhiteSpace(apiError.Code) ? fallbackCode : apiError.Code,
                        (int)response.StatusCode >= 500 || string.IsNullOrWhiteSpace(apiError.Message)
                            ? fallbackMessage
                            : apiError.Message,
                        apiError.FailureKind,
                        apiError.TraceId);
                }
            }
            catch (JsonException)
            {
                // Reverse proxies can return arbitrary non-JSON error bodies.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }
}
