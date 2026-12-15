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
/// Identity of the session a single HTTP request was sent under, captured from the
/// request headers at send time. Config-version observations are only applied while
/// this identity is still the latest one registered on the client, so a late response
/// from a previous school/session can neither advance the reused client's counter
/// nor suppress the new school's lower version sequence.
/// </summary>
internal readonly record struct ConfigVersionRequestIdentity(string? SessionToken, string? SchoolCode);

/// <summary>
/// Per-client <c>X-Config-Version</c> observation state. Each scoped client owns one
/// instance, so version advancement stays independent per client. Registration of a
/// new request identity (a later sign-in on the reused client) resets the baseline;
/// observations whose identity is no longer the latest registered one are discarded.
/// </summary>
internal sealed class ConfigVersionTracker
{
    private readonly Lock _gate = new();
    private string? _identityToken;
    private string? _identitySchoolCode;
    private bool _hasIdentity;
    private long _lastObservedConfigVersion;
    private bool _hasObservedConfigVersion;

    internal long LastObservedConfigVersion
    {
        get { lock (_gate) { return _lastObservedConfigVersion; } }
    }

    internal bool HasObservedConfigVersion
    {
        get { lock (_gate) { return _hasObservedConfigVersion; } }
    }

    /// <summary>
    /// Captures the session identity actually sent on <paramref name="request"/>.
    /// </summary>
    internal static ConfigVersionRequestIdentity CaptureRequestIdentity(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(
            HeaderValue(request, Pencil2HttpHeaders.SessionToken),
            HeaderValue(request, Pencil2HttpHeaders.SchoolCode));
    }

    /// <summary>
    /// Registers the identity of a request about to be sent. A different identity
    /// than the previously registered one (new sign-in on this reused client) resets
    /// the observed baseline so the new school's versions are not suppressed by the
    /// previous school's counter. An unauthenticated probe (no token and no school
    /// code) never resets an authenticated baseline.
    /// </summary>
    internal void RegisterRequest(ConfigVersionRequestIdentity identity)
    {
        string? token = Normalize(identity.SessionToken);
        string? schoolCode = Normalize(identity.SchoolCode);
        lock (_gate)
        {
            if (token is null && schoolCode is null && _hasIdentity)
            {
                return;
            }

            if (_hasIdentity && IdentityEquals(_identityToken, _identitySchoolCode, token, schoolCode))
            {
                return;
            }

            _identityToken = token;
            _identitySchoolCode = schoolCode;
            _hasIdentity = true;
            _lastObservedConfigVersion = 0;
            _hasObservedConfigVersion = false;
        }
    }

    /// <summary>
    /// Monotonically advances the observed version from <c>X-Config-Version</c> values,
    /// but only when <paramref name="identity"/> is still the latest registered
    /// request identity. A late response sent under a previous session is ignored
    /// entirely: it does not advance the counter and does not fire the callback.
    /// </summary>
    internal void Observe(
        HttpResponseMessage response,
        ConfigVersionRequestIdentity identity,
        Action<long>? configVersionChanged)
    {
        if (!response.Headers.TryGetValues(Pencil2HttpHeaders.ConfigVersion, out IEnumerable<string>? values))
        {
            return;
        }

        List<long> versions = [];
        foreach (string rawValue in values)
        {
            if (long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long version))
            {
                versions.Add(version);
            }
        }

        if (versions.Count == 0)
        {
            return;
        }

        string? token = Normalize(identity.SessionToken);
        string? schoolCode = Normalize(identity.SchoolCode);
        List<long> advanced = [];
        lock (_gate)
        {
            if (!_hasIdentity)
            {
                _identityToken = token;
                _identitySchoolCode = schoolCode;
                _hasIdentity = true;
            }
            else if (!IdentityEquals(_identityToken, _identitySchoolCode, token, schoolCode))
            {
                return;
            }

            foreach (long version in versions)
            {
                _hasObservedConfigVersion = true;
                if (version > _lastObservedConfigVersion)
                {
                    _lastObservedConfigVersion = version;
                    advanced.Add(version);
                }
            }
        }

        foreach (long version in advanced)
        {
            configVersionChanged?.Invoke(version);
        }
    }

    private static string? HeaderValue(HttpRequestMessage request, string name)
    {
        if (!request.Headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            return null;
        }

        foreach (string value in values)
        {
            return value;
        }

        return null;
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IdentityEquals(string? leftToken, string? leftSchoolCode, string? rightToken, string? rightSchoolCode) =>
        string.Equals(leftToken, rightToken, StringComparison.Ordinal)
        && string.Equals(leftSchoolCode, rightSchoolCode, StringComparison.OrdinalIgnoreCase);
}
