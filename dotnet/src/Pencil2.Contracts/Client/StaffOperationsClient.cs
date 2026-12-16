using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using Pencil2.Application.Staff;

namespace Pencil2.Contracts.Client;

/// <summary>
/// HTTP client contract for the five server-backed Staff operations pages:
/// compensation tracking, daily report, work certificates, staff minutes, and teacher performance.
/// Kept separate from <see cref="IPencil2PilotClient"/> so shared pilot client ownership stays clean.
/// </summary>
public interface IStaffOperationsClient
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

    event Action<long>? ConfigVersionChanged;

    Task<CompensationScreenResponse> GetCompensationScreenAsync(
        string schoolYear,
        DateOnly from,
        DateOnly through,
        string? section = null,
        string? subject = null,
        string? teacherName = null,
        int? teacherId = null,
        string? status = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default);

    Task<CompensationSeedResponse> SeedCompensationAsync(
        CompensationSeedRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<CompensationToggleResponse> ToggleCompensationAsync(
        CompensationToggleRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<DailyReportScreenResponse> GetDailyReportAsync(
        string schoolYear,
        DateOnly reportDate,
        bool isAdministrative = false,
        CancellationToken ct = default);

    Task<DailyReportMentionsResponse> GetDailyReportMentionsAsync(
        string schoolYear,
        string? query,
        string? type = null,
        int? limit = null,
        CancellationToken ct = default);

    Task<DailyReportNoteOperationResponse> SaveDailyReportNoteAsync(
        DailyReportNoteSaveHttpRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<DailyReportNoteOperationResponse> UpdateDailyReportNoteAsync(
        string noteKey,
        DailyReportNoteSaveHttpRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<DailyReportNoteOperationResponse> DeleteDailyReportNoteAsync(
        string schoolYear,
        string noteKey,
        string operationId,
        CancellationToken ct = default);

    Task<WorkCertificatesScreenResponse> GetWorkCertificatesScreenAsync(
        string schoolYear,
        CancellationToken ct = default);

    Task<Domain.Staff.WorkCertificate> IssueWorkCertificateAsync(
        WorkCertificateIssueHttpRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<WorkCertificateRemoveResponse> RemoveWorkCertificatesAsync(
        WorkCertificateRemoveHttpRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<StaffMinutesScreenResponse> GetStaffMinutesScreenAsync(
        string schoolYear,
        StaffMinutesKind? kind = null,
        CancellationToken ct = default);

    Task<StaffMinutesLayout> SaveStaffMinutesLayoutAsync(
        StaffMinutesSaveLayoutHttpRequest request,
        string operationId,
        CancellationToken ct = default);

    Task<TeacherPerformanceScreenResponse> GetTeacherPerformanceAsync(
        string schoolYear,
        string? subject = null,
        string? semester = null,
        string? teacherKey = null,
        CancellationToken ct = default);
}

public sealed class StaffOperationsClient : IStaffOperationsClient, IDisposable
{
    public const string CompensationPageId = "compensation-tracking";
    public const string DailyReportPageId = "staff-daily-report";
    public const string WorkCertificatesPageId = "staff-work-certificates";
    public const string StaffMinutesPageId = "staff-minutes";
    public const string PerformancePageId = "tracking-teachers-performance";

    private readonly HttpClient _httpClient;
    private readonly Lock _scopeSync = new();
    private string? _activeCycleCode;
    private string? _selectedSchoolYear;
    private string? _schoolCode;
    private readonly ConfigVersionTracker _configVersions = new();

    public StaffOperationsClient(HttpClient httpClient)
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

    public string AppVersion { get; set; } = Pencil2HttpPilotClient.CurrentAppVersion;

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public Task<CompensationScreenResponse> GetCompensationScreenAsync(
        string schoolYear,
        DateOnly from,
        DateOnly through,
        string? section = null,
        string? subject = null,
        string? teacherName = null,
        int? teacherId = null,
        string? status = null,
        string? search = null,
        int page = 1,
        int pageSize = 20,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        StringBuilder path = new("/api/v1/staff/compensation?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        path.Append("&from=").Append(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        path.Append("&to=").Append(through.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        path.Append("&page=").Append(Math.Max(1, page).ToString(CultureInfo.InvariantCulture));
        path.Append("&pageSize=").Append(Math.Clamp(pageSize, 1, 200).ToString(CultureInfo.InvariantCulture));
        AppendOptionalQuery(path, "section", section);
        AppendOptionalQuery(path, "subject", subject);
        AppendOptionalQuery(path, "teacherName", teacherName);
        if (teacherId is > 0)
        {
            path.Append("&teacherId=").Append(teacherId.Value.ToString(CultureInfo.InvariantCulture));
        }

        AppendOptionalQuery(path, "status", status);
        AppendOptionalQuery(path, "search", search);
        return SendAsync<CompensationScreenResponse>(HttpMethod.Get, path.ToString(), body: null, operationId: null, ct);
    }

    public Task<CompensationSeedResponse> SeedCompensationAsync(
        CompensationSeedRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return SendAsync<CompensationSeedResponse>(
            HttpMethod.Post,
            "/api/v1/staff/compensation/seed",
            request,
            operationId,
            ct);
    }

    public Task<CompensationToggleResponse> ToggleCompensationAsync(
        CompensationToggleRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return SendAsync<CompensationToggleResponse>(
            HttpMethod.Post,
            "/api/v1/staff/compensation/toggle",
            request,
            operationId,
            ct);
    }

    public Task<DailyReportScreenResponse> GetDailyReportAsync(
        string schoolYear,
        DateOnly reportDate,
        bool isAdministrative = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string path = $"/api/v1/staff/daily-report?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}" +
                      $"&date={reportDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}" +
                      $"&isAdministrative={(isAdministrative ? "true" : "false")}";
        return SendAsync<DailyReportScreenResponse>(HttpMethod.Get, path, body: null, operationId: null, ct);
    }

    public Task<DailyReportMentionsResponse> GetDailyReportMentionsAsync(
        string schoolYear,
        string? query,
        string? type = null,
        int? limit = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        StringBuilder path = new("/api/v1/staff/daily-report/mentions?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        AppendOptionalQuery(path, "query", query);
        AppendOptionalQuery(path, "type", type);
        if (limit.HasValue)
        {
            path.Append("&limit=").Append(limit.Value.ToString(CultureInfo.InvariantCulture));
        }

        return SendAsync<DailyReportMentionsResponse>(HttpMethod.Get, path.ToString(), body: null, operationId: null, ct);
    }

    public Task<DailyReportNoteOperationResponse> SaveDailyReportNoteAsync(
        DailyReportNoteSaveHttpRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return SendAsync<DailyReportNoteOperationResponse>(
            HttpMethod.Post,
            "/api/v1/staff/daily-report/notes",
            request,
            operationId,
            ct);
    }

    public Task<DailyReportNoteOperationResponse> UpdateDailyReportNoteAsync(
        string noteKey,
        DailyReportNoteSaveHttpRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(noteKey);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        string path = $"/api/v1/staff/daily-report/notes/{Uri.EscapeDataString(noteKey.Trim())}";
        return SendAsync<DailyReportNoteOperationResponse>(
            HttpMethod.Put,
            path,
            request,
            operationId,
            ct);
    }

    public Task<DailyReportNoteOperationResponse> DeleteDailyReportNoteAsync(
        string schoolYear,
        string noteKey,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(noteKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        string path =
            $"/api/v1/staff/daily-report/notes/{Uri.EscapeDataString(noteKey.Trim())}?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}";
        return SendAsync<DailyReportNoteOperationResponse>(
            HttpMethod.Delete,
            path,
            body: null,
            operationId,
            ct);
    }

    public Task<WorkCertificatesScreenResponse> GetWorkCertificatesScreenAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        string path = $"/api/v1/staff/work-certificates?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}";
        return SendAsync<WorkCertificatesScreenResponse>(HttpMethod.Get, path, body: null, operationId: null, ct);
    }

    public Task<Domain.Staff.WorkCertificate> IssueWorkCertificateAsync(
        WorkCertificateIssueHttpRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return SendAsync<Domain.Staff.WorkCertificate>(
            HttpMethod.Post,
            "/api/v1/staff/work-certificates/issue",
            request,
            operationId,
            ct);
    }

    public Task<WorkCertificateRemoveResponse> RemoveWorkCertificatesAsync(
        WorkCertificateRemoveHttpRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return SendAsync<WorkCertificateRemoveResponse>(
            HttpMethod.Post,
            "/api/v1/staff/work-certificates/remove",
            request,
            operationId,
            ct);
    }

    public Task<StaffMinutesScreenResponse> GetStaffMinutesScreenAsync(
        string schoolYear,
        StaffMinutesKind? kind = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        StringBuilder path = new("/api/v1/staff/minutes?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        if (kind.HasValue)
        {
            path.Append("&kind=").Append(Uri.EscapeDataString(kind.Value.ToString()));
        }

        return SendAsync<StaffMinutesScreenResponse>(HttpMethod.Get, path.ToString(), body: null, operationId: null, ct);
    }

    public Task<StaffMinutesLayout> SaveStaffMinutesLayoutAsync(
        StaffMinutesSaveLayoutHttpRequest request,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        return SendAsync<StaffMinutesLayout>(
            HttpMethod.Put,
            "/api/v1/staff/minutes/layout",
            request,
            operationId,
            ct);
    }

    public Task<TeacherPerformanceScreenResponse> GetTeacherPerformanceAsync(
        string schoolYear,
        string? subject = null,
        string? semester = null,
        string? teacherKey = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        StringBuilder path = new("/api/v1/staff/teacher-performance?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        AppendOptionalQuery(path, "subject", subject);
        AppendOptionalQuery(path, "semester", semester);
        AppendOptionalQuery(path, "teacherKey", teacherKey);
        return SendAsync<TeacherPerformanceScreenResponse>(HttpMethod.Get, path.ToString(), body: null, operationId: null, ct);
    }

    public void Dispose() => _httpClient.Dispose();

    private async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(method, relativePath, body, operationId);
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);
        if (!response.IsSuccessStatusCode)
        {
            throw await Pencil2ClientHttp.CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await Pencil2ClientHttp.ReadJsonAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        Pencil2ClientHttp.AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, SessionToken);
        Pencil2ClientHttp.AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolCode, SchoolCode);
        lock (_scopeSync)
        {
            Pencil2ClientHttp.AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, _activeCycleCode);
            Pencil2ClientHttp.AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, _selectedSchoolYear);
        }

        Pencil2ClientHttp.AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, AppVersion);
        Pencil2ClientHttp.AttachOptionalHeader(request, Pencil2HttpHeaders.OperationId, operationId);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Pencil2ClientHttp.JsonOptions);
        }

        return request;
    }

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, version => ConfigVersionChanged?.Invoke(version));

    private static void AppendOptionalQuery(StringBuilder builder, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            builder.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value.Trim()));
        }
    }
}
