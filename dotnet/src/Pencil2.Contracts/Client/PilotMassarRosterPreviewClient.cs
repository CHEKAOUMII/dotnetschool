using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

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

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private long _lastObservedConfigVersion;
    private int _hasObservedConfigVersion;

    public PilotMassarRosterPreviewClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => Volatile.Read(ref _lastObservedConfigVersion);

    public bool HasObservedConfigVersion => Volatile.Read(ref _hasObservedConfigVersion) == 1;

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
            options: JsonOptions);

        return await SendAsync<MassarRosterStagedPreviewResponse>(previewRequest, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> SendAsync<TResponse>(HttpRequestMessage request, CancellationToken ct)
    {
        using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        ObserveConfigVersion(response);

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

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string relativePath,
        PilotMassarRosterPreviewScope scope)
    {
        HttpRequestMessage request = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative));
        AttachOptionalHeader(request, Pencil2HttpHeaders.SessionToken, scope.SessionToken);
        AttachOptionalHeader(request, Pencil2HttpHeaders.CycleCode, scope.CycleCode);
        AttachOptionalHeader(request, Pencil2HttpHeaders.SchoolYear, scope.SchoolYear);
        AttachOptionalHeader(request, Pencil2HttpHeaders.AppVersion, scope.AppVersion);
        return request;
    }

    private static void AttachOptionalHeader(HttpRequestMessage request, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            request.Headers.TryAddWithoutValidation(name, value.Trim());
        }
    }

    private void ObserveConfigVersion(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues(Pencil2HttpHeaders.ConfigVersion, out IEnumerable<string>? values))
        {
            return;
        }

        foreach (string rawValue in values)
        {
            if (!long.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out long version))
            {
                continue;
            }

            Volatile.Write(ref _hasObservedConfigVersion, 1);
            bool updated = false;
            while (true)
            {
                long observed = Volatile.Read(ref _lastObservedConfigVersion);
                if (version <= observed)
                {
                    break;
                }

                if (Interlocked.CompareExchange(ref _lastObservedConfigVersion, version, observed) == observed)
                {
                    updated = true;
                    break;
                }
            }

            if (updated)
            {
                ConfigVersionChanged?.Invoke(version);
            }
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
                        apiError.TraceId);
                }
            }
            catch (JsonException)
            {
                // Reverse proxies can return arbitrary content instead of a structured API error.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }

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
