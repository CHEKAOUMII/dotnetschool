using System.Globalization;
using System.Net.Http.Json;
using Pencil2.Domain.Absences;

namespace Pencil2.Contracts.Client;

/// <summary>HTTP implementation for the correspondence endpoints.</summary>
public sealed class CorrespondenceReadHttpClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public CorrespondenceReadHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public Task<CorrespondenceListResponse> ListLettersAsync(
        string schoolYear,
        CorrespondenceCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "api/v1/correspondence/letters?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        return SendGetAsync(path, scope, ct);
    }

    public Task<SaveCorrespondenceLetterResponse> SaveLetterAsync(
        CorrespondenceLetter letter,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<CorrespondenceLetter, SaveCorrespondenceLetterResponse>(
            "api/v1/correspondence/letters", letter, scope, operationId, ct);

    public Task<SaveCorrespondenceBatchResponse> SaveBatchAsync(
        IReadOnlyList<CorrespondenceLetter> letters,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<IReadOnlyList<CorrespondenceLetter>, SaveCorrespondenceBatchResponse>(
            "api/v1/correspondence/letters/batch", letters, scope, operationId, ct);

    public Task<bool> MarkPrintedAsync(
        long id,
        string schoolYear,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<object, bool>(
            $"api/v1/correspondence/letters/{id.ToString(CultureInfo.InvariantCulture)}/mark-printed?schoolYear={Uri.EscapeDataString(schoolYear.Trim())}",
            new { },
            scope,
            operationId,
            ct);

    public Task<bool> MarkPrintedBatchAsync(
        MarkCorrespondencePrintedBatchRequest request,
        CorrespondenceCallScope scope,
        string? operationId = null,
        CancellationToken ct = default) =>
        SendPostAsync<MarkCorrespondencePrintedBatchRequest, bool>(
            "api/v1/correspondence/letters/mark-printed-batch", request, scope, operationId, ct);

    private async Task<TResponse> SendPostAsync<TRequest, TResponse>(
        string relativePath,
        TRequest payload,
        CorrespondenceCallScope scope,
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

    private async Task<CorrespondenceListResponse> SendGetAsync(
        string relativePath,
        CorrespondenceCallScope scope,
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

        return await Pencil2ClientHttp.ReadJsonAsync<CorrespondenceListResponse>(response, ct).ConfigureAwait(false);
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method, string relativePath, CorrespondenceCallScope scope, string? operationId) =>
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
        _configVersions.Observe(response, identity, version => ConfigVersionChanged?.Invoke(version));
}
