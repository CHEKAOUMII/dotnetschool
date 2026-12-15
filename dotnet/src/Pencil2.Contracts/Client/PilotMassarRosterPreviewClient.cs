using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Read-only Massar roster import preview client for the WPF pilot.
/// Kept separate from <see cref="IPencil2PilotClient"/> so the shared pilot contract stays untouched.
/// </summary>
public interface IPilotMassarRosterPreviewClient
{
    Task<MassarRosterStagedPreviewResponse> PreviewAsync(
        Stream content,
        string fileName,
        PilotMassarRosterPreviewScope scope,
        CancellationToken ct = default);
}

/// <summary>
/// Explicit per-request session headers copied from the active pilot session for Massar roster preview.
/// </summary>
public sealed record PilotMassarRosterPreviewScope(
    string SessionToken,
    string CycleCode,
    string SchoolYear,
    string AppVersion)
{
    /// <summary>Normalized tenant login code (<c>X-School-Code</c>); null in single-school mode.</summary>
    public string? SchoolCode { get; init; }

    public string? InstitutionCode { get; init; }
    public string? InstitutionName { get; init; }
}

/// <summary>
/// HTTP implementation of <see cref="IPilotMassarRosterPreviewClient"/> using
/// <c>POST /api/v1/imports/stage</c> and <c>POST /api/v1/imports/massar-roster/preview</c>.
/// </summary>
public sealed class PilotMassarRosterPreviewClient : IPilotMassarRosterPreviewClient
{
    public const string TargetKind = "massar-roster";

    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public PilotMassarRosterPreviewClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public async Task<MassarRosterStagedPreviewResponse> PreviewAsync(
        Stream content,
        string fileName,
        PilotMassarRosterPreviewScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!content.CanRead)
        {
            throw new ArgumentException("The upload stream must be readable.", nameof(content));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(scope);
        ct.ThrowIfCancellationRequested();

        string trimmedFileName = fileName.Trim();
        string stagePath =
            "/api/v1/imports/stage?targetKind="
            + Uri.EscapeDataString(TargetKind)
            + "&fileName="
            + Uri.EscapeDataString(trimmedFileName);

        ImportStagedUploadResponse staged;
        using (HttpRequestMessage stageRequest = CreateRequest(HttpMethod.Post, stagePath, scope))
        {
            UploadContent stageContent = new(content);
            stageRequest.Content = stageContent;
            stageContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            staged = await SendAsync<ImportStagedUploadResponse>(stageRequest, ct).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(staged.UploadId))
        {
            throw new Pencil2ApiException(
                HttpStatusCode.InternalServerError,
                "INVALID_STAGE_RESPONSE",
                "Server returned a staged upload response without an uploadId.");
        }

        ct.ThrowIfCancellationRequested();

        using HttpRequestMessage previewRequest = CreateRequest(
            HttpMethod.Post,
            "/api/v1/imports/massar-roster/preview",
            scope);
        previewRequest.Content = JsonContent.Create(
            new MassarRosterStagedPreviewRequest(staged.UploadId, scope.InstitutionCode, scope.InstitutionName),
            options: Pencil2ClientHttp.JsonOptions);

        return await SendAsync<MassarRosterStagedPreviewResponse>(previewRequest, ct).ConfigureAwait(false);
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
        PilotMassarRosterPreviewScope scope) =>
        Pencil2ClientHttp.CreateRequest(
            method,
            relativePath,
            scope.SessionToken,
            scope.CycleCode,
            scope.SchoolYear,
            scope.AppVersion,
            operationId: null,
            scope.SchoolCode);

    private void ObserveConfigVersion(HttpResponseMessage response, ConfigVersionRequestIdentity identity) =>
        _configVersions.Observe(response, identity, version => ConfigVersionChanged?.Invoke(version));

    private sealed class UploadContent(Stream source) : HttpContent
    {
        // HttpContent does not own the file stream selected by the caller.
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            source.CopyToAsync(stream);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            source.CopyToAsync(stream, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = source.CanSeek ? source.Length - source.Position : 0;
            return source.CanSeek;
        }
    }
}
