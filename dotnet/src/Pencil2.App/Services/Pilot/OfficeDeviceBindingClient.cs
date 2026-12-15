using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Pre-session HTTP client for binding a workstation to a school via either
/// a <c>directeur</c>'s credentials or a one-time enrollment token, and for
/// verifying/refreshing an existing workstation binding before login.
/// </summary>
internal sealed class OfficeDeviceBindingClient(
    ServerPilotOptions options,
    Func<Uri, HttpClient>? httpClientFactory = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ServerPilotOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly Func<Uri, HttpClient>? _httpClientFactory = httpClientFactory;

    public Task<OfficeBindingCredentialsResponse> BindWithDirecteurAsync(
        Uri serverUri,
        string schoolCode,
        string officeLabel,
        string userName,
        string password,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        string normalizedCode = LoginCode.Normalize(schoolCode);
        return PostAsync<BindDirecteurOfficeRequest, OfficeBindingCredentialsResponse>(
            serverUri,
            "api/v1/auth/office-bindings/bind-directeur",
            normalizedCode,
            new BindDirecteurOfficeRequest(officeLabel.Trim(), userName.Trim(), password),
            ct);
    }

    public Task<OfficeBindingCredentialsResponse> RedeemEnrollmentAsync(
        Uri serverUri,
        string schoolCode,
        string officeLabel,
        string enrollmentToken,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        string normalizedCode = LoginCode.Normalize(schoolCode);
        return PostAsync<RedeemOfficeBindingRequest, OfficeBindingCredentialsResponse>(
            serverUri,
            "api/v1/auth/office-bindings/redeem",
            normalizedCode,
            new RedeemOfficeBindingRequest(enrollmentToken.Trim(), officeLabel.Trim()),
            ct);
    }

    public async Task<OfficeBindingCurrentResponse> VerifyCurrentAsync(
        Uri serverUri,
        string schoolCode,
        string officeBindingHeader,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        Uri authorizedUri = ValidateServerUri(serverUri);
        string normalizedCode = LoginCode.Normalize(schoolCode);

        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri("api/v1/auth/office-bindings/current", UriKind.Relative));
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, normalizedCode);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OfficeBinding, officeBindingHeader);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, _options.EffectiveClientAppVersion);

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        OfficeBindingCurrentResponse? payload = await response.Content
            .ReadFromJsonAsync<OfficeBindingCurrentResponse>(JsonOptions, ct)
            .ConfigureAwait(false);
        return payload ?? throw new Pencil2ApiException(
            response.StatusCode,
            "EMPTY_RESPONSE",
            "Server returned an empty JSON response.");
    }

    private async Task<TResponse> PostAsync<TRequest, TResponse>(
        Uri serverUri,
        string relativePath,
        string normalizedCode,
        TRequest payload,
        CancellationToken ct)
    {
        Uri authorizedUri = ValidateServerUri(serverUri);
        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(relativePath, UriKind.Relative))
        {
            Content = JsonContent.Create(payload, options: JsonOptions),
        };
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, normalizedCode);
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, _options.EffectiveClientAppVersion);

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        TResponse? result = await response.Content
            .ReadFromJsonAsync<TResponse>(JsonOptions, ct)
            .ConfigureAwait(false);
        return result ?? throw new Pencil2ApiException(
            response.StatusCode,
            "EMPTY_RESPONSE",
            "Server returned an empty JSON response.");
    }

    private Uri ValidateServerUri(Uri serverUri)
    {
        if (!_options.IsAuthorizedServerUri(serverUri)
            || !ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                serverUri.AbsoluteUri, _options, out Uri? authorizedUri, out _)
            || authorizedUri is null)
        {
            throw new ArgumentException("The server address is outside the configured transport policy.", nameof(serverUri));
        }

        return authorizedUri;
    }

    private HttpClient CreateClient(Uri authorizedUri) =>
        _httpClientFactory?.Invoke(authorizedUri)
        ?? new HttpClient(PilotTransport.CreateHandler(_options))
        {
            BaseAddress = authorizedUri,
            Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds),
        };

    private static async Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        string fallbackCode = "HTTP_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        string fallbackMessage = $"API request failed with status {(int)response.StatusCode}.";
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                ApiErrorResponse? apiError = JsonSerializer.Deserialize<ApiErrorResponse>(rawBody, JsonOptions);
                if (apiError is not null)
                {
                    return new Pencil2ApiException(
                        response.StatusCode,
                        string.IsNullOrWhiteSpace(apiError.Code) ? fallbackCode : apiError.Code,
                        string.IsNullOrWhiteSpace(apiError.Message) ? fallbackMessage : apiError.Message,
                        apiError.FailureKind,
                        apiError.TraceId,
                        passwordChangeReference: apiError.PasswordChangeReference);
                }
            }
            catch (JsonException)
            {
                // Reverse proxies may return non-JSON content.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }
}
