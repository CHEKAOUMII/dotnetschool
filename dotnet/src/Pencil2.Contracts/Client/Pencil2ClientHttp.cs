using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pencil2.Contracts.Client;

/// <summary>Shared HTTP transport helpers for the scoped Pencil2 clients in this folder.</summary>
internal static class Pencil2ClientHttp
{
    internal static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    internal static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        string? sessionToken,
        string? cycleCode,
        string? schoolYear,
        string? appVersion,
        string? operationId,
        string? schoolCode = null)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, sessionToken);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolCode, schoolCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, cycleCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, schoolYear);
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, appVersion);
        AttachOptionalHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        return request;
    }

    internal static void AttachOptionalHeader(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
        }
    }

    internal static Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct) =>
        CreateApiExceptionAsync(response, enrichApiError: null, ct);

    internal static async Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        Action<Pencil2ApiException, string>? enrichApiError,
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
                        apiError.TraceId,
                        passwordChangeReference: apiError.PasswordChangeReference);
                    enrichApiError?.Invoke(apiException, rawBody);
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

    internal static async Task<TResponse> ReadJsonAsync<TResponse>(HttpResponseMessage response, CancellationToken ct)
    {
        TResponse? result = await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, ct).ConfigureAwait(false);
        return result ?? throw new Pencil2ApiException(
            response.StatusCode,
            "EMPTY_RESPONSE",
            "Server returned an empty JSON response.");
    }
}

/// <summary>
/// Per-client <c>X-Config-Version</c> observation state. Each scoped client owns one
/// instance, so version advancement stays independent per client.
/// </summary>
internal sealed class ConfigVersionTracker
{
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    internal long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    internal bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

    /// <summary>
    /// Monotonically advances the observed version from <c>X-Config-Version</c> values.
    /// </summary>
    internal void Observe(
        HttpResponseMessage response,
        Action<long>? configVersionChanged)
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
                    configVersionChanged?.Invoke(version);
                    break;
                }
            }
        }
    }
}
