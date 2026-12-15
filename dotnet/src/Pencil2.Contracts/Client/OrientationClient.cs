using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using Pencil2.Application.Profile;

namespace Pencil2.Contracts.Client;

/// <summary>HTTP implementation for <c>GET /api/v1/orientation/screen</c>.</summary>
public sealed class OrientationScreenHttpClient
{
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 200;

    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public OrientationScreenHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public Task<OrientationScreenResponse> GetScreenAsync(
        string schoolYear,
        OrientationCallScope scope,
        OrientationScreenQuery? query = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);

        OrientationScreenQuery resolved = query ?? new OrientationScreenQuery();
        int page = Math.Max(1, resolved.Page);
        int pageSize = Math.Clamp(resolved.PageSize, 1, MaxPageSize);

        StringBuilder path = new("/api/v1/orientation/screen?schoolYear=");
        path.Append(Uri.EscapeDataString(schoolYear.Trim()));
        path.Append("&page=").Append(page.ToString(CultureInfo.InvariantCulture));
        path.Append("&pageSize=").Append(pageSize.ToString(CultureInfo.InvariantCulture));

        AppendOptionalQuery(path, "search", resolved.Search);
        AppendOptionalQuery(path, "section", resolved.Section);
        AppendOptionalQuery(path, "finalStream", resolved.FinalStream);
        AppendOptionalQuery(path, "receivingInstitution", resolved.ReceivingInstitution);
        AppendOptionalQuery(path, "status", resolved.Status);
        if (resolved.TransferredOnly)
        {
            path.Append("&transferredOnly=true");
        }

        return SendGetAsync<OrientationScreenResponse>(path.ToString(), scope, ct);
    }

    public Task<OrientationOperationOutcome> SaveChoicesAsync(
        SaveOrientationChoicesRequest request,
        OrientationCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<SaveOrientationChoicesRequest, OrientationOperationOutcome>(
            "/api/v1/orientation/choices", request, scope, operationId, ct);

    public Task<OrientationOperationOutcome> ApproveDecisionAsync(
        ApproveOrientationDecisionRequest request,
        OrientationCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<ApproveOrientationDecisionRequest, OrientationOperationOutcome>(
            "/api/v1/orientation/approve", request, scope, operationId, ct);

    public Task<OrientationOperationOutcome> ReopenDecisionAsync(
        ReopenOrientationDecisionRequest request,
        OrientationCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<ReopenOrientationDecisionRequest, OrientationOperationOutcome>(
            "/api/v1/orientation/reopen", request, scope, operationId, ct);

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        OrientationCallScope scope,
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
        OrientationCallScope scope,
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
        HttpMethod method, string relativePath, OrientationCallScope scope, string? operationId) =>
        Pencil2ClientHttp.CreateRequest(
            method,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId,
            scope.SchoolCode);

    private static void AppendOptionalQuery(StringBuilder builder, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            builder.Append('&').Append(key).Append('=').Append(Uri.EscapeDataString(value.Trim()));
        }
    }

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, configVersionChanged: null);
}
