using System.Net.Http.Json;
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
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public ClassCouncilOverviewHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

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
        request.Content = JsonContent.Create(payload, options: Pencil2ClientHttp.JsonOptions);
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

    private async Task<TResponse> SendGetAsync<TResponse>(
        string relativePath,
        ClassCouncilOverviewCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, scope, operationId: null);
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
        HttpMethod method, string relativePath, ClassCouncilOverviewCallScope scope, string? operationId) =>
        Pencil2ClientHttp.CreateRequest(
            method,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId,
            scope.SchoolCode);

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, configVersionChanged: null);
}
