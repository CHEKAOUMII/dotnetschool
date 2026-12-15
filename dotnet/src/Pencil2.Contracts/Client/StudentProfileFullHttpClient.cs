using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Issuance;

namespace Pencil2.Contracts.Client;

public sealed class StudentProfileFullHttpClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public StudentProfileFullHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public Task<StudentProfileFullResponse> GetProfileAsync(
        string studentCode,
        string schoolYear,
        DateOnly? referenceDate,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "/api/v1/student-profile/full?studentCode="
            + Uri.EscapeDataString(studentCode.Trim())
            + "&schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        if (referenceDate is { } date)
        {
            path += "&referenceDate=" + Uri.EscapeDataString(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return SendGetAsync<StudentProfileFullResponse>(path, scope, ct);
    }

    public Task<StudentProfileTabsResponse> GetTabsAsync(
        string studentCode,
        string schoolYear,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "/api/v1/student-profile/tabs?studentCode="
            + Uri.EscapeDataString(studentCode.Trim())
            + "&schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync<StudentProfileTabsResponse>(path, scope, ct);
    }

    public Task<StudentProfileSaveTabResponse> SaveTabAsync(
        StudentProfileSaveTabRequest request,
        StudentProfileFullCallScope scope,
        string operationId,
        CancellationToken ct = default) =>
        SendPostAsync<StudentProfileSaveTabRequest, StudentProfileSaveTabResponse>(
            "/api/v1/student-profile/tabs/save", request, scope, operationId, ct);

    public Task<bool> SaveRiskSnapshotAsync(
        StudentProfileRiskSnapshotRequest request,
        StudentProfileFullCallScope scope,
        string operationId,
        CancellationToken ct = default) =>
        SendPostAsync<StudentProfileRiskSnapshotRequest, bool>(
            "/api/v1/student-profile/risk-snapshot", request, scope, operationId, ct);

    public async Task<RuleSetPayload?> GetActiveRulesAsync(
        string schoolYear,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default)
    {
        StudentProfileStageRulesResponse response = await SendGetAsync<StudentProfileStageRulesResponse>(
            "/api/v1/student-profile/stage-rules/active?schoolYear="
                + Uri.EscapeDataString(schoolYear.Trim()),
            scope,
            ct).ConfigureAwait(false);
        return response.Rules;
    }

    public Task<RuleSetPayload?> GetCalculationRulesAsync(
        string schoolYear,
        DateOnly referenceDate,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default) =>
        GetRulesAsync("calculation", schoolYear, referenceDate, scope, ct);

    public Task<RuleSetPayload?> GetPreviewRulesAsync(
        string schoolYear,
        DateOnly referenceDate,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default) =>
        GetRulesAsync("preview", schoolYear, referenceDate, scope, ct);

    public Task<CalculationIssuanceRecord> PrepareIssuanceAsync(
        StudentProfilePrepareIssuanceRequest request,
        StudentProfileFullCallScope scope,
        string operationId,
        CancellationToken ct = default) =>
        SendPostAsync<StudentProfilePrepareIssuanceRequest, CalculationIssuanceRecord>(
            "/api/v1/student-profile/issuance/prepare", request, scope, operationId, ct);

    /// <summary>
    /// Legacy source-compatible overload kept for existing callers. It sends the
    /// record without a preview token, so the server rejects it with the precise
    /// <c>CALCULATION_PREVIEW_REQUIRED</c> error; new callers should use the
    /// <see cref="StudentProfilePrepareIssuanceRequest"/> overload with the token
    /// carried by <see cref="StudentProfileFullResponse.PreviewToken"/>.
    /// </summary>
    public Task<CalculationIssuanceRecord> PrepareIssuanceAsync(
        CalculationIssuanceRecord request,
        StudentProfileFullCallScope scope,
        string operationId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return PrepareIssuanceAsync(
            new StudentProfilePrepareIssuanceRequest(request, string.Empty), scope, operationId, ct);
    }

    public Task<CalculationIssuanceRecord> MarkIssuanceSubmittedAsync(
        int id,
        string? destination,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default) =>
        SendPostAsync<StudentProfileIssuanceSubmittedRequest, CalculationIssuanceRecord>(
            $"/api/v1/student-profile/issuance/{id.ToString(CultureInfo.InvariantCulture)}/submitted",
            new StudentProfileIssuanceSubmittedRequest(destination),
            scope,
            operationId: null,
            ct);

    public Task<CalculationIssuanceRecord> MarkIssuanceCancelledAsync(
        int id,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default) =>
        SendPostWithoutPayloadAsync<CalculationIssuanceRecord>(
            $"/api/v1/student-profile/issuance/{id.ToString(CultureInfo.InvariantCulture)}/cancelled",
            scope,
            ct);

    public Task<CalculationIssuanceRecord> MarkIssuanceFailedAsync(
        int id,
        string failureReason,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default) =>
        SendPostAsync<StudentProfileIssuanceFailedRequest, CalculationIssuanceRecord>(
            $"/api/v1/student-profile/issuance/{id.ToString(CultureInfo.InvariantCulture)}/failed",
            new StudentProfileIssuanceFailedRequest(failureReason),
            scope,
            operationId: null,
            ct);

    public Task<CalculationIssuanceRecord?> GetIssuanceByIdAsync(
        int id,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default) =>
        SendOptionalGetAsync<CalculationIssuanceRecord>(
            $"/api/v1/student-profile/issuance/{id.ToString(CultureInfo.InvariantCulture)}",
            scope,
            ct);

    public Task<CalculationIssuanceRecord?> GetIssuanceByKeyAsync(
        string issuanceKey,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(issuanceKey);
        string path = "/api/v1/student-profile/issuance/by-key?key="
            + Uri.EscapeDataString(issuanceKey.Trim());
        return SendOptionalGetAsync<CalculationIssuanceRecord>(path, scope, ct);
    }

    public Task<IReadOnlyList<CalculationIssuanceRecord>> ListIssuancesAsync(
        string studentCode,
        string documentSchoolYear,
        StudentProfileFullCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(studentCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentSchoolYear);
        string path = "/api/v1/student-profile/issuance/student?studentCode="
            + Uri.EscapeDataString(studentCode.Trim())
            + "&documentSchoolYear="
            + Uri.EscapeDataString(documentSchoolYear.Trim());
        return SendGetAsync<IReadOnlyList<CalculationIssuanceRecord>>(path, scope, ct);
    }

    private async Task<RuleSetPayload?> GetRulesAsync(
        string operation,
        string schoolYear,
        DateOnly referenceDate,
        StudentProfileFullCallScope scope,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        StudentProfileStageRulesResponse response = await SendGetAsync<StudentProfileStageRulesResponse>(
            "/api/v1/student-profile/stage-rules/"
                + operation
                + "?schoolYear="
                + Uri.EscapeDataString(schoolYear.Trim())
                + "&referenceDate="
                + Uri.EscapeDataString(referenceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            scope,
            ct).ConfigureAwait(false);
        return response.Rules;
    }

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        StudentProfileFullCallScope scope,
        string? operationId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(payload);
        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, relativePath, scope, operationId);
        request.Content = JsonContent.Create(payload, options: Pencil2ClientHttp.JsonOptions);
        return await SendAsync<TResponse>(request, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendPostWithoutPayloadAsync<TResponse>(
        string relativePath,
        StudentProfileFullCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, relativePath, scope, operationId: null);
        return await SendAsync<TResponse>(request, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendGetAsync<TResponse>(
        string relativePath,
        StudentProfileFullCallScope scope,
        CancellationToken ct)
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, scope, operationId: null);
        return await SendAsync<TResponse>(request, ct).ConfigureAwait(false);
    }

    private async Task<TResponse?> SendOptionalGetAsync<TResponse>(
        string relativePath,
        StudentProfileFullCallScope scope,
        CancellationToken ct)
        where TResponse : class
    {
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, relativePath, scope, operationId: null);
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(request);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await Pencil2ClientHttp.CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await response.Content.ReadFromJsonAsync<TResponse>(Pencil2ClientHttp.JsonOptions, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendAsync<TResponse>(HttpRequestMessage request, CancellationToken ct)
    {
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
        StudentProfileFullCallScope scope,
        string? operationId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Pencil2ClientHttp.CreateRequest(
            method,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId,
            scope.SchoolCode);
    }

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, configVersionChanged: null);
}
