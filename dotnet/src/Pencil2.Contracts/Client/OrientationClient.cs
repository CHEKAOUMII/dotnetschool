using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Pencil2.Application.Profile;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Read-only student orientation screen client. Kept off <see cref="IPencil2PilotClient"/>
/// so the shared pilot contract stays owned by the composition root.
/// </summary>
public interface IOrientationScreenClient
{
    Task<OrientationScreenResponse> GetScreenAsync(
        string schoolYear,
        OrientationScreenQuery? query = null,
        CancellationToken ct = default);
}

/// <summary>HTTP implementation for <c>GET /api/v1/orientation/screen</c>.</summary>
public sealed class OrientationScreenHttpClient
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    public OrientationScreenHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

    public Task<OrientationScreenResponse> GetScreenAsync(
        string schoolYear,
        OrientationCallScope scope,
        OrientationScreenQuery? query = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        OrientationScreenQuery resolved = query ?? new OrientationScreenQuery();
        int page = Math.Max(1, resolved.Page);
        int pageSize = Math.Clamp(resolved.PageSize, 1, MaxPageSize);

        StringBuilder path = new("/api/v1/orientation/screen?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        path.Append("&page=").Append(page.ToString(CultureInfo.InvariantCulture));
        path.Append("&pageSize=").Append(pageSize.ToString(CultureInfo.InvariantCulture));

        AppendOptionalQuery(path, "search", resolved.Search);
        AppendOptionalQuery(path, "section", resolved.Section);
        AppendOptionalQuery(path, "finalStream", resolved.FinalStream);
        AppendOptionalQuery(path, "receivingInstitution", resolved.ReceivingInstitution);
        AppendOptionalQuery(path, "status", resolved.Status);
        if (resolved.TransferredOnly)
        {
            path.Append("&transferredOnly=true");
        }

        return SendGetAsync<OrientationScreenResponse>(path.ToString(), scope, ct);
    }

    public Task<OrientationOperationOutcome> SaveChoicesAsync(
        SaveOrientationChoicesRequest request,
        OrientationCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<SaveOrientationChoicesRequest, OrientationOperationOutcome>(
            "/api/v1/orientation/choices", request, scope, operationId, ct);

    public Task<OrientationOperationOutcome> ApproveDecisionAsync(
        ApproveOrientationDecisionRequest request,
        OrientationCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<ApproveOrientationDecisionRequest, OrientationOperationOutcome>(
            "/api/v1/orientation/approve", request, scope, operationId, ct);

    public Task<OrientationOperationOutcome> ReopenDecisionAsync(
        ReopenOrientationDecisionRequest request,
        OrientationCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<ReopenOrientationDecisionRequest, OrientationOperationOutcome>(
            "/api/v1/orientation/reopen", request, scope, operationId, ct);

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        OrientationCallScope scope,
        string? operationId,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, relativePath, scope, operationId);
        request.Content = JsonContent.Create(payload, options: JsonOptions);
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

    private async Task<TResponse> SendGetAsync<TResponse>(
        string relativePath,
        OrientationCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, scope, operationId: null);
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
        HttpMethod method, string relativePath, OrientationCallScope scope, string? operationId)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, scope.SessionToken);
        AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, scope.CycleCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, scope.SchoolYear);
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, scope.AppVersion);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        return request;
    }

    private static void AppendOptionalQuery(StringBuilder builder, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            builder.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value.Trim()));
        }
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
