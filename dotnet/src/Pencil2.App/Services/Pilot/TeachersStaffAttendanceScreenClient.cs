using System.Globalization;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Companion HTTP client for the read-only teachers list and staff attendance facades.
/// It is not <see cref="IPencil2PilotClient"/>; session token, education cycle, and session school year
/// are copied from the signed-in pilot client before each call.
/// </summary>
public interface ITeachersStaffAttendanceScreenClient
{
    string? SessionToken { get; set; }

    string? ActiveCycleCode { get; set; }

    string? SelectedSchoolYear { get; set; }

    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.
    /// Default member keeps existing implementations compiling unchanged.</summary>
    string? SchoolCode
    {
        get => null;
        set { }
    }

    string AppVersion { get; set; }

    Task<TeachersListPageResponse> GetTeachersListAsync(
        string schoolYear,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default);

    Task<StaffAttendanceScreenResponse> GetStaffAttendanceScreenAsync(
        string schoolYear,
        DateOnly attendanceDate,
        CancellationToken ct = default);
}

/// <summary>HTTPS companion for <c>GET /api/v1/teachers/list</c> and <c>GET /api/v1/staff/attendance-screen</c>.</summary>
public sealed class TeachersStaffAttendanceScreenClient : ITeachersStaffAttendanceScreenClient, IDisposable
{
    public const string TeachersListPageId = "teachers-list";
    public const string StaffAttendancePageId = "staff-attendance";
    public const int MaxPageSize = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly Lock _scopeSync = new();
    private string? _activeCycleCode;
    private string? _selectedSchoolYear;
    private string? _schoolCode;

    public TeachersStaffAttendanceScreenClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public string? SessionToken { get; set; }

    public string? ActiveCycleCode
    {
        get { lock (_scopeSync) { return _activeCycleCode; } }
        set { lock (_scopeSync) { _activeCycleCode = value; } }
    }

    public string? SelectedSchoolYear
    {
        get { lock (_scopeSync) { return _selectedSchoolYear; } }
        set { lock (_scopeSync) { _selectedSchoolYear = value; } }
    }

    public string? SchoolCode
    {
        get { lock (_scopeSync) { return _schoolCode; } }
        set { lock (_scopeSync) { _schoolCode = value; } }
    }

    public string AppVersion { get; set; } = Pencil2.App.Services.ServerPilotOptions.ResolveClientAppVersion();

    public Task<TeachersListPageResponse> GetTeachersListAsync(
        string schoolYear,
        string? search,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        int resolvedPage = Math.Max(1, page);
        int resolvedPageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        string path =
            $"/api/v1/teachers/list?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}&page={resolvedPage.ToString(CultureInfo.InvariantCulture)}&pageSize={resolvedPageSize.ToString(CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(search))
        {
            path += "&search=" + Uri.EscapeDataString(search.Trim());
        }

        return SendGetAsync<TeachersListPageResponse>(path, ct);
    }

    public Task<StaffAttendanceScreenResponse> GetStaffAttendanceScreenAsync(
        string schoolYear,
        DateOnly attendanceDate,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string dateText = attendanceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string path =
            $"/api/v1/staff/attendance-screen?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}&date={Uri.EscapeDataString(dateText)}";
        return SendGetAsync<StaffAttendanceScreenResponse>(path, ct);
    }

    public void Dispose() => _httpClient.Dispose();

    private async Task<TResponse> SendGetAsync<TResponse>(string relativePath, CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(relativePath);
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

    private HttpRequestMessage CreateRequest(string relativePath)
    {
        HttpRequestMessage request = new(HttpMethod.Get, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, SessionToken);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolCode, SchoolCode);
        lock (_scopeSync)
        {
            AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, _activeCycleCode);
            AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, _selectedSchoolYear);
        }

        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, AppVersion);
        return request;
    }

    private static void AttachOptionalHeader(HttpRequestMessage request, string name, string? value)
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
                    return new Pencil2ApiException(
                        response.StatusCode,
                        code,
                        message,
                        apiError.FailureKind,
                        apiError.TraceId,
                        passwordChangeReference: apiError.PasswordChangeReference);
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
