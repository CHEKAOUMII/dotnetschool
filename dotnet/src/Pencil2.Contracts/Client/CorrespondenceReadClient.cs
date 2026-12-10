using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Domain.Absences;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Read-only correspondence listing client. Kept off <see cref="IPencil2PilotClient"/>
/// so the shared pilot contract stays owned by the composition root.
/// </summary>
public interface ICorrespondenceReadClient
{
    Task<CorrespondenceListResponse> ListLettersAsync(
        string schoolYear,
        CorrespondenceCallScope scope,
        CancellationToken ct = default);

    Task<SaveCorrespondenceLetterResponse> SaveLetterAsync(
        CorrespondenceLetter letter,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<SaveCorrespondenceBatchResponse> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<bool> MarkPrintedAsync(
        long id,
        string schoolYear,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<bool> MarkPrintedBatchAsync(
        MarkCorrespondencePrintedBatchRequest request,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) => throw new NotSupportedException();
}

/// <summary>HTTP implementation of <see cref="ICorrespondenceReadClient"/>.</summary>
public sealed class CorrespondenceReadHttpClient : ICorrespondenceReadClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    public CorrespondenceReadHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

    public event Action<long>? ConfigVersionChanged;

    public Task<CorrespondenceListResponse> ListLettersAsync(
        string schoolYear,
        CorrespondenceCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "api/v1/correspondence/letters?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync(path, scope, ct);
    }

    public Task<SaveCorrespondenceLetterResponse> SaveLetterAsync(
        CorrespondenceLetter letter,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<CorrespondenceLetter, SaveCorrespondenceLetterResponse>(
            "api/v1/correspondence/letters", letter, scope, operationId, ct);

    public Task<SaveCorrespondenceBatchResponse> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<IReadOnlyList<CorrespondenceLetter>, SaveCorrespondenceBatchResponse>(
            "api/v1/correspondence/letters/batch", letters, scope, operationId, ct);

    public Task<bool> MarkPrintedAsync(
        long id,
        string schoolYear,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<object, bool>(
            $"api/v1/correspondence/letters/{id.ToString(CultureInfo.InvariantCulture)}/mark-printed?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}",
            new { },
            scope,
            operationId,
            ct);

    public Task<bool> MarkPrintedBatchAsync(
        MarkCorrespondencePrintedBatchRequest request,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<MarkCorrespondencePrintedBatchRequest, bool>(
            "api/v1/correspondence/letters/mark-printed-batch", request, scope, operationId, ct);

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        CorrespondenceCallScope scope,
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

    private async Task<CorrespondenceListResponse> SendGetAsync(
        string relativePath,
        CorrespondenceCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, scope, operationId: null);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        CorrespondenceListResponse? result = await response.Content
            .ReadFromJsonAsync<CorrespondenceListResponse>(JsonOptions, ct)
            .ConfigureAwait(false);
        return result ?? throw new Pencil2ApiException(
            response.StatusCode,
            "EMPTY_RESPONSE",
            "Server returned an empty JSON response.");
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method, string relativePath, CorrespondenceCallScope scope, string? operationId)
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
            bool updated = false;
            while (true)
            {
                long observed = Volatile.Read(ref _lastObservedConfigVersion);
                if (version <= observed)
                {
                    break;
                }

                if (Interlocked.CompareExchange(ref _lastObservedConfigVersion, version, observed) == observed)
                {
                    updated = true;
                    break;
                }
            }

            if (updated)
            {
                ConfigVersionChanged?.Invoke(version);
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
