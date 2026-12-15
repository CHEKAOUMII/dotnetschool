using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Application.ImportCenter;

namespace Pencil2.Contracts.Client;

/// <summary>
/// Explicit per-request session scope headers for server Import Center endpoints.
/// </summary>
public sealed record PilotImportCallScope(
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
/// Typed HTTP client contract for server-backed Import Center and staged preview commit workflows.
/// Kept separate from <see cref="IPencil2PilotClient"/> so the shared pilot contract stays untouched.
/// </summary>
public interface IImportCenterPilotClient
{
    Task<ImportCenterStateResponse> GetStateAsync(
        string schoolYear,
        PilotImportCallScope scope,
        CancellationToken ct = default);

    Task<ImportCenterPreviewOutcome> TryPreviewAsync(
        Stream content,
        string fileName,
        ImportKind kind,
        PilotImportCallScope scope,
        CancellationToken ct = default);

    Task<ImportCenterCommitOutcome> TryCommitAsync(
        ImportCenterCommitRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default);

    Task<ImportCenterCommitOutcome> TryCommitMassarRosterAsync(
        MassarRosterStagedCommitRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default);

    Task<GradeUndoResult> UndoGradeImportAsync(
        int batchId,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default);

    Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
        ImportDepartedStatusRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default);

    Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
        string schoolYear,
        CalendarYearTransitionRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default);
}

/// <summary>
/// Default <see cref="IImportCenterPilotClient"/> using <see cref="HttpClient"/> over
/// <c>/api/v1/imports/*</c> and <c>/api/v1/calendar/years/{year}/transition</c>.
/// </summary>
public sealed class ImportCenterPilotClient : IImportCenterPilotClient
{
    private readonly HttpClient _httpClient;
    private readonly ConfigVersionTracker _configVersions = new();

    public ImportCenterPilotClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
    }

    public long LastObservedConfigVersion => _configVersions.LastObservedConfigVersion;

    public bool HasObservedConfigVersion => _configVersions.HasObservedConfigVersion;

    public event Action<long>? ConfigVersionChanged;

    public async Task<ImportCenterStateResponse> GetStateAsync(
        string schoolYear,
        PilotImportCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(scope);
        string path = "/api/v1/imports/state?schoolYear=" + Uri.EscapeDataString(schoolYear.Trim());
        using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path, scope, operationId: null);
        return await SendAsync<ImportCenterStateResponse>(request, ct).ConfigureAwait(false);
    }

    public async Task<ImportCenterPreviewOutcome> TryPreviewAsync(
        Stream content,
        string fileName,
        ImportKind kind,
        PilotImportCallScope scope,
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

        string targetKind = ImportTargetKinds.ForKind(kind);
        string trimmedFileName = fileName.Trim();
        string stagePath =
            "/api/v1/imports/stage?targetKind="
            + Uri.EscapeDataString(targetKind)
            + "&fileName="
            + Uri.EscapeDataString(trimmedFileName);

        ImportStagedUploadResponse staged;
        using (HttpRequestMessage stageRequest = CreateRequest(HttpMethod.Post, stagePath, scope, operationId: null))
        {
            UploadContent stageContent = new(content);
            stageRequest.Content = stageContent;
            stageContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            ConfigVersionRequestIdentity stageIdentity = ConfigVersionTracker.CaptureRequestIdentity(stageRequest);
            _configVersions.RegisterRequest(stageIdentity);
            using HttpResponseMessage stageResponse = await _httpClient.SendAsync(stageRequest, ct).ConfigureAwait(false);
            ObserveConfigVersion(stageResponse, stageIdentity);
            if (!stageResponse.IsSuccessStatusCode)
            {
                throw await Pencil2ClientHttp.CreateApiExceptionAsync(stageResponse, ct).ConfigureAwait(false);
            }

            staged = await Pencil2ClientHttp.ReadJsonAsync<ImportStagedUploadResponse>(stageResponse, ct)
                .ConfigureAwait(false);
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
            "/api/v1/imports/preview",
            scope,
            operationId: null);
        previewRequest.Content = JsonContent.Create(
            new ImportCenterStagedPreviewRequest(
                staged.UploadId,
                kind,
                scope.InstitutionCode,
                scope.InstitutionName,
                scope.SchoolYear,
                scope.CycleCode),
            options: Pencil2ClientHttp.JsonOptions);

        ConfigVersionRequestIdentity previewIdentity = ConfigVersionTracker.CaptureRequestIdentity(previewRequest);
        _configVersions.RegisterRequest(previewIdentity);
        using HttpResponseMessage response = await _httpClient.SendAsync(previewRequest, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, previewIdentity);

        if (response.IsSuccessStatusCode)
        {
            ImportCenterStagedPreviewResponse preview = await Pencil2ClientHttp
                .ReadJsonAsync<ImportCenterStagedPreviewResponse>(response, ct)
                .ConfigureAwait(false);
            return new ImportCenterPreviewOutcome(preview, null);
        }

        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            ImportFailure? failure = await TryReadImportFailureAsync(response, ct).ConfigureAwait(false);
            if (failure is not null)
            {
                return new ImportCenterPreviewOutcome(null, failure);
            }
        }

        throw await Pencil2ClientHttp.CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
    }

    public async Task<ImportCenterCommitOutcome> TryCommitAsync(
        ImportCenterCommitRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        using HttpRequestMessage httpRequest = CreateRequest(
            HttpMethod.Post,
            "/api/v1/imports/commit",
            scope,
            operationId);
        httpRequest.Content = JsonContent.Create(request, options: Pencil2ClientHttp.JsonOptions);

        return await SendCommitAsync(httpRequest, ct).ConfigureAwait(false);
    }

    public async Task<ImportCenterCommitOutcome> TryCommitMassarRosterAsync(
        MassarRosterStagedCommitRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        using HttpRequestMessage httpRequest = CreateRequest(
            HttpMethod.Post,
            "/api/v1/imports/massar-roster/commit",
            scope,
            operationId);
        httpRequest.Content = JsonContent.Create(request, options: Pencil2ClientHttp.JsonOptions);

        return await SendCommitAsync(httpRequest, ct).ConfigureAwait(false);
    }

    public async Task<GradeUndoResult> UndoGradeImportAsync(
        int batchId,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchId);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        string path = $"/api/v1/imports/grades/{batchId.ToString(CultureInfo.InvariantCulture)}/undo";
        using HttpRequestMessage request = CreateRequest(HttpMethod.Post, path, scope, operationId);
        return await SendAsync<GradeUndoResult>(request, ct).ConfigureAwait(false);
    }

    public async Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
        ImportDepartedStatusRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        using HttpRequestMessage httpRequest = CreateRequest(
            HttpMethod.Post,
            "/api/v1/imports/departed-status",
            scope,
            operationId);
        httpRequest.Content = JsonContent.Create(request, options: Pencil2ClientHttp.JsonOptions);
        return await SendAsync<ImportDepartedStatusResponse>(httpRequest, ct).ConfigureAwait(false);
    }

    public async Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
        string schoolYear,
        CalendarYearTransitionRequest request,
        string operationId,
        PilotImportCallScope scope,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationId);
        ArgumentNullException.ThrowIfNull(scope);

        string path = $"/api/v1/calendar/years/{Uri.EscapeDataString(schoolYear.Trim())}/transition";
        using HttpRequestMessage httpRequest = CreateRequest(HttpMethod.Post, path, scope, operationId);
        httpRequest.Content = JsonContent.Create(request, options: Pencil2ClientHttp.JsonOptions);
        return await SendAsync<CalendarYearTransitionResponse>(httpRequest, ct).ConfigureAwait(false);
    }

    private async Task<ImportCenterCommitOutcome> SendCommitAsync(
        HttpRequestMessage httpRequest,
        CancellationToken ct)
    {
        ConfigVersionRequestIdentity identity = ConfigVersionTracker.CaptureRequestIdentity(httpRequest);
        _configVersions.RegisterRequest(identity);
        using HttpResponseMessage response = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
        ObserveConfigVersion(response, identity);

        if (response.IsSuccessStatusCode)
        {
            ImportCenterCommitResponse commit = await Pencil2ClientHttp
                .ReadJsonAsync<ImportCenterCommitResponse>(response, ct)
                .ConfigureAwait(false);
            return new ImportCenterCommitOutcome(commit, null);
        }

        if (response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            ImportFailure? failure = await TryReadImportFailureAsync(response, ct).ConfigureAwait(false);
            if (failure is not null)
            {
                return new ImportCenterCommitOutcome(null, failure);
            }
        }

        throw await Pencil2ClientHttp.CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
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
        PilotImportCallScope scope,
        string? operationId) =>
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

    private static async Task<ImportFailure?> TryReadImportFailureAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return null;
        }

        try
        {
            ImportFailureApiErrorResponse? payload =
                JsonSerializer.Deserialize<ImportFailureApiErrorResponse>(rawBody, Pencil2ClientHttp.JsonOptions);
            if (payload?.Failure is not null)
            {
                return payload.Failure;
            }

            if (payload is not null && !string.IsNullOrWhiteSpace(payload.Code))
            {
                return new ImportFailure(
                    payload.Code,
                    ImportSaveState.NoneSaved,
                    null,
                    string.IsNullOrWhiteSpace(payload.Message) ? [] : [payload.Message]);
            }
        }
        catch (JsonException)
        {
            // Fall through to standard API error parsing.
        }

        return null;
    }

    private sealed class UploadContent(Stream source) : HttpContent
    {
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
