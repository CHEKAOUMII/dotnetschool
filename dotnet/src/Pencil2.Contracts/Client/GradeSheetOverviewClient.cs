using System.Globalization;
using System.Net.Http.Json;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Read-only grade-sheet overview client. Kept off <see cref="IPencil2PilotClient"/>
/// so the shared pilot contract stays owned by the composition root.
/// </summary>
public interface IGradeSheetOverviewClient
{
    Task<GradeSheetOverviewScopeResponse> GetScopeAsync(string schoolYear, CancellationToken ct = default);

    Task<GradesSheetOverviewResponse> GetOverviewAsync(
        string schoolYear,
        string section,
        int semester,
        string? subject,
        CancellationToken ct = default);
}

/// <summary>HTTP implementation of <see cref="IGradeSheetOverviewClient"/>.</summary>
public sealed class GradeSheetOverviewHttpClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public GradeSheetOverviewHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public Task<GradeSheetOverviewScopeResponse> GetScopeAsync(
        string schoolYear,
        GradeSheetOverviewCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "/api/v1/grades/sheet-overview/scope?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<GradeSheetOverviewScopeResponse>(path, scope, ct);
    }

    public Task<GradesSheetOverviewResponse> GetOverviewAsync(
        string schoolYear,
        string section,
        int semester,
        string? subject,
        GradeSheetOverviewCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(section);
        ArgumentNullException.ThrowIfNull(scope);
        if (semester is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(semester), "Semester must be 1 or 2.");
        }

        string path =
            "/api/v1/grades/sheet-overview?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim())
            + "&section=" + Uri.EscapeDataString(section.Trim())
            + "&semester=" + semester.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(subject))
        {
            path += "&subject=" + Uri.EscapeDataString(subject.Trim());
        }

        return SendGetAsync<GradesSheetOverviewResponse>(path, scope, ct);
    }

    private async Task<TResponse> SendGetAsync<TResponse>(
        string relativePath,
        GradeSheetOverviewCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(relativePath, scope);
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

    private static HttpRequestMessage CreateRequest(string relativePath, GradeSheetOverviewCallScope scope) =>
        Pencil2ClientHttp.CreateRequest(
            HttpMethod.Get,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId: null,
            scope.SchoolCode);

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, configVersionChanged: null);
}
