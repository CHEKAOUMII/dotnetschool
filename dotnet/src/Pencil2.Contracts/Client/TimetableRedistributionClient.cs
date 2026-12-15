using System.Net.Http.Json;

namespace Pencil2.Contracts.Client;

/// <summary>
/// HTTP client contract for server-backed timetable redistribution workspace reads,
/// grade reassignment impact evaluation, and idempotent transactional saves.
/// </summary>
public interface ITimetableRedistributionClient
{
    Task<TimetableRedistributionWorkspaceResponse> GetWorkspaceAsync(
        string schoolYear,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default);

    Task<TimetableGradeImpactResponse> EvaluateGradeImpactAsync(
        TimetableGradeImpactRequest request,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default);

    Task<TimetableRedistributionSaveResponse> SaveAsync(
        TimetableRedistributionSaveRequest request,
        string operationId,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default);
}

/// <summary>HttpClient implementation of <see cref="ITimetableRedistributionClient"/>.</summary>
public sealed class TimetableRedistributionClient : ITimetableRedistributionClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public TimetableRedistributionClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public Task<TimetableRedistributionWorkspaceResponse> GetWorkspaceAsync(
        string schoolYear,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/timetable/redistribution/workspace?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());

        return SendAsync<TimetableRedistributionWorkspaceResponse>(
            HttpMethod.Get,
            path,
            body: null,
            operationId: null,
            scope,
            ct);
    }

    public Task<TimetableGradeImpactResponse> EvaluateGradeImpactAsync(
        TimetableGradeImpactRequest request,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(scope);

        return SendAsync<TimetableGradeImpactResponse>(
            HttpMethod.Post,
            "/api/v1/timetable/redistribution/grade-impact",
            body: request,
            operationId: null,
            scope,
            ct);
    }

    public Task<TimetableRedistributionSaveResponse> SaveAsync(
        TimetableRedistributionSaveRequest request,
        string operationId,
        TimetableRedistributionCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        return SendAsync<TimetableRedistributionSaveResponse>(
            HttpMethod.Post,
            "/api/v1/timetable/redistribution/save",
            body: request,
            operationId: operationId.Trim(),
            scope,
            ct);
    }

    private async Task<TResponse> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        TimetableRedistributionCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(method, relativePath, body, operationId, scope);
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

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        object? body,
        string? operationId,
        TimetableRedistributionCallScope scope)
    {
        HttpRequestMessage request = Pencil2ClientHttp.CreateRequest(
            method,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId,
            scope.SchoolCode);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Pencil2ClientHttp.JsonOptions);
        }

        return request;
    }

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, version => ConfigVersionChanged?.Invoke(version));
}
