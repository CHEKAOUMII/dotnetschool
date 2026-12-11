using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Application.Councils;
using Pencil2.Domain.Councils;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Read-only class council overview client. Kept off <see cref="IPencil2PilotClient"/>
/// so the shared pilot contract stays owned by the composition root.
/// </summary>
public interface IClassCouncilOverviewClient
{
    bool SupportsWrites => false;

    Task<ClassCouncilOverviewScopeResponse> GetScopeAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task<ClassCouncilOverviewResponse> GetOverviewAsync(
        string schoolYear,
        string termCode,
        string sectionCode,
        string? referenceDateText = null,
        CancellationToken ct = default);

    Task<ClassCouncilDecision> SaveDraftReviewAsync(
        SaveClassCouncilReviewRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<ApproveClassCouncilResult> ApproveDecisionsAsync(
        ApproveClassCouncilRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<ClassCouncilDecision> CreateRevisionAsync(
        ReviseClassCouncilDecisionRequest request,
        CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>
/// HTTP implementation for the scoped read-only class council overview endpoints
/// (<c>GET /api/v1/councils/class-council/scope</c> and <c>/overview</c>).
/// </summary>
public sealed class ClassCouncilOverviewHttpClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    public ClassCouncilOverviewHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

    public Task<ClassCouncilOverviewScopeResponse> GetScopeAsync(
        string schoolYear,
        ClassCouncilOverviewCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "/api/v1/councils/class-council/scope?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<ClassCouncilOverviewScopeResponse>(path, scope, ct);
    }

    public Task<ClassCouncilOverviewResponse> GetOverviewAsync(
        string schoolYear,
        string termCode,
        string sectionCode,
        string? referenceDateText,
        ClassCouncilOverviewCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(termCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionCode);
        ArgumentNullException.ThrowIfNull(scope);

        string path =
            "/api/v1/councils/class-council/overview?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim())
            + "&termCode=" + Uri.EscapeDataString(termCode.Trim())
            + "&sectionCode=" + Uri.EscapeDataString(sectionCode.Trim());
        if (!string.IsNullOrWhiteSpace(referenceDateText))
        {
            path += "&referenceDateText=" + Uri.EscapeDataString(referenceDateText.Trim());
        }

        return SendGetAsync<ClassCouncilOverviewResponse>(path, scope, ct);
    }

    public Task<ClassCouncilDecision> SaveDraftReviewAsync(
        SaveClassCouncilReviewRequest request,
        ClassCouncilOverviewCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<SaveClassCouncilReviewRequest, ClassCouncilDecision>(
            "/api/v1/councils/class-council/review", request, scope, operationId, ct);

    public Task<ApproveClassCouncilResult> ApproveDecisionsAsync(
        ApproveClassCouncilRequest request,
        ClassCouncilOverviewCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<ApproveClassCouncilRequest, ApproveClassCouncilResult>(
            "/api/v1/councils/class-council/approve", request, scope, operationId, ct);

    public Task<ClassCouncilDecision> CreateRevisionAsync(
        ReviseClassCouncilDecisionRequest request,
        ClassCouncilOverviewCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<ReviseClassCouncilDecisionRequest, ClassCouncilDecision>(
            "/api/v1/councils/class-council/revise", request, scope, operationId, ct);

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        ClassCouncilOverviewCallScope scope,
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
        ClassCouncilOverviewCallScope scope,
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
        HttpMethod method, string relativePath, ClassCouncilOverviewCallScope scope, string? operationId)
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
