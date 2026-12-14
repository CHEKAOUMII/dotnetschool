using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Companion HTTP client for the read-only student dashboard summary and profile overview.
/// It is intentionally separate from <see cref="IPencil2PilotClient"/>.
/// </summary>
public sealed class StudentReadSliceHttpClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;

    public StudentReadSliceHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public string? SessionToken { get; set; }

    public string? ActiveCycleCode { get; set; }

    public string? SelectedSchoolYear { get; set; }

    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; set; }

    public string AppVersion { get; set; } = Pencil2HttpPilotClient.CurrentAppVersion;

    public Task<StudentDashboardSummaryResponse> GetDashboardSummaryAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string path = "/api/v1/students/dashboard-summary?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<StudentDashboardSummaryResponse>(path, ct);
    }

    public Task<StudentProfileOverviewResponse> GetProfileOverviewAsync(
        string studentCode,
        string schoolYear,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string path = "/api/v1/students/profile-overview?studentCode="
            + Uri.EscapeDataString(studentCode.Trim())
            + "&schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<StudentProfileOverviewResponse>(path, ct);
    }

    private async Task<TResponse> SendGetAsync<TResponse>(string relativePath, CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        Attach(request, Pencil2HttpHeaders.SessionToken, SessionToken);
        Attach(request, Pencil2HttpHeaders.SchoolCode, SchoolCode);
        Attach(request, Pencil2HttpHeaders.CycleCode, ActiveCycleCode);
        Attach(request, Pencil2HttpHeaders.SchoolYear, SelectedSchoolYear);
        Attach(request, Pencil2HttpHeaders.AppVersion, AppVersion);

        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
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

    private static void Attach(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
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
                    return new Pencil2ApiException(response.StatusCode, code, message, apiError.FailureKind, apiError.TraceId, passwordChangeReference: apiError.PasswordChangeReference);
                }
            }
            catch (JsonException)
            {
                // A proxy can return a non-JSON body.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }
}
