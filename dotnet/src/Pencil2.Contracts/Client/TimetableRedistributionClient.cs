using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pencil2.Contracts.Client;

/// <summary>
/// HTTP client contract for server-backed timetable redistribution workspace reads,
/// grade reassignment impact evaluation, and idempotent transactional saves.
/// </summary>
public interface ITimetableRedistributionClient
{
    Task<TimetableRedistributionWorkspaceResponse> GetWorkspaceAsync(
        string schoolYear,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default);

    Task<TimetableGradeImpactResponse> EvaluateGradeImpactAsync(
        TimetableGradeImpactRequest request,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default);

    Task<TimetableRedistributionSaveResponse> SaveAsync(
        TimetableRedistributionSaveRequest request,
        string operationId,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default);
}

/// <summary>HttpClient implementation of <see cref="ITimetableRedistributionClient"/>.</summary>
public sealed class TimetableRedistributionClient : ITimetableRedistributionClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    public TimetableRedistributionClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

    public event Action<long>? ConfigVersionChanged;

    public Task<TimetableRedistributionWorkspaceResponse> GetWorkspaceAsync(
        string schoolYear,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/timetable/redistribution/workspace?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());

        return SendAsync<TimetableRedistributionWorkspaceResponse>(
            HttpMethod.Get,
            path,
            body: null,
            operationId: null,
            scope,
            ct);
    }

    public Task<TimetableGradeImpactResponse> EvaluateGradeImpactAsync(
        TimetableGradeImpactRequest request,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);

        return SendAsync<TimetableGradeImpactResponse>(
            HttpMethod.Post,
            "/api/v1/timetable/redistribution/grade-impact",
            body: request,
            operationId: null,
            scope,
            ct);
    }

    public Task<TimetableRedistributionSaveResponse> SaveAsync(
        TimetableRedistributionSaveRequest request,
        string operationId,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendAsync<TimetableRedistributionSaveResponse>(
            HttpMethod.Post,
            "/api/v1/timetable/redistribution/save",
            body: request,
            operationId: operationId.Trim(),
            scope,
            ct);
    }

    private async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        TimetableRedistributionCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(method, relativePath, body, operationId, scope);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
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
        object? body,
        string? operationId,
        TimetableRedistributionCallScope scope)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, scope.SessionToken);
        AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, scope.CycleCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, scope.SchoolYear);
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, scope.AppVersion);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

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
                    ConfigVersionChanged?.Invoke(version);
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
                    return new Pencil2ApiException(
                        response.StatusCode,
                        code,
                        message,
                        apiError.FailureKind,
                        apiError.TraceId);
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
