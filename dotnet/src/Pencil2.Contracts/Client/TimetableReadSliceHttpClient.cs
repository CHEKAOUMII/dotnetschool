using System.Net.Http.Json;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Read-only timetable screen client kept separate from <see cref="IPencil2PilotClient"/>
/// so the shared pilot contract stays untouched.
/// </summary>
public interface ITimetableReadSliceClient
{
    Task<TimetableReadScreenResponse> GetScreenAsync(
        string schoolYear,
        string viewKind,
        string? key,
        TimetableReadSliceCallScope scope,
        bool autoSelectDefault = false,
        CancellationToken ct = default);
}

/// <summary>HTTP implementation of <see cref="ITimetableReadSliceClient"/>.</summary>
public sealed class TimetableReadSliceHttpClient : ITimetableReadSliceClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public TimetableReadSliceHttpClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public Task<TimetableReadScreenResponse> GetScreenAsync(
        string schoolYear,
        string viewKind,
        string? key,
        TimetableReadSliceCallScope scope,
        bool autoSelectDefault = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(viewKind);
        ArgumentNullException.ThrowIfNull(scope);

        string path = "/api/v1/timetable/screen?schoolYear="
            + Uri.EscapeDataString(schoolYear.Trim())
            + "&viewKind="
            + Uri.EscapeDataString(viewKind.Trim());

        if (!string.IsNullOrWhiteSpace(key))
        {
            path += "&key=" + Uri.EscapeDataString(key.Trim());
        }

        if (autoSelectDefault)
        {
            path += "&autoSelect=true";
        }

        return SendGetAsync<TimetableReadScreenResponse>(path, scope, ct);
    }

    private async Task<TResponse> SendGetAsync<TResponse>(
        string relativePath,
        TimetableReadSliceCallScope scope,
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

    private static HttpRequestMessage CreateRequest(string relativePath, TimetableReadSliceCallScope scope) =>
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
        _configVersions.Observe(response, identity, version => ConfigVersionChanged?.Invoke(version));
}
