using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.App.Services;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;

namespace Pencil2.App.DirectorLicensing;

/// <summary>
/// HTTP implementation over the same hardened transport as school sign-in
/// (<see cref="PilotTransport.CreateHandler"/>: no redirects, no cookies,
/// platform TLS plus configured SPKI pins) and the same authorized-origin
/// validation (<see cref="ServerPilotOptions.TryValidateAuthorizedBaseUrl"/>),
/// so a director credential can only ever go to the configured central
/// server. Personal endpoints never send <c>X-School-Code</c>: they are not
/// scoped to a school database. The factory seam mirrors
/// <c>OfficeDeviceBindingClient</c> and exists for stubbed-transport tests.
/// </summary>
internal sealed class DirectorLicensingHttpClient(
    ServerPilotOptions options,
    Func<Uri, HttpClient>? httpClientFactory = null,
    DirectorDeviceKeyStore? deviceKeys = null) : IDirectorLicensingClient
{
    private readonly DirectorDeviceKeyStore _deviceKeys = deviceKeys ?? new();
    private (Uri Server, string Contact, Guid Id)? _signedInDevice;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string CapabilitiesPath = "api/v1/capabilities";
    private const string AccountsPath = "api/v1/director/accounts";
    private const string VerifyPath = "api/v1/director/verify";
    private const string LoginPath = "api/v1/director/login";
    private const string SchoolRequestsPath = "api/v1/director/school-requests";
    private const string SubscriptionRequestsPath = "api/v1/director/subscription-requests";
    private const string InvitationsRedeemPath = "api/v1/director/invitations/redeem";
    private const string TransfersPath = "api/v1/director/transfers";
    private const string TrialReviewsPath = "api/v1/director/trial-reviews";
    private const string AuthMePath = "api/v1/auth/me";

    private readonly ServerPilotOptions _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly Func<Uri, HttpClient>? _httpClientFactory = httpClientFactory;

    public async Task<DirectorCapabilitiesResponse> GetCapabilitiesAsync(Uri serverUri, CancellationToken ct = default)
    {
        Uri authorizedUri = ValidateServerUri(serverUri);
        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(CapabilitiesPath, UriKind.Relative));
        AttachAppVersion(request);

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // An older server without the capabilities route simply does not support the feature.
            return new DirectorCapabilitiesResponse();
        }

        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            return new DirectorCapabilitiesResponse();
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(rawBody);
            bool supported = document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("directorLicensing", out JsonElement flag)
                && flag.ValueKind == JsonValueKind.True;
            return new DirectorCapabilitiesResponse
            {
                DirectorLicensing = supported,
                TrialSchoolSessions = supported &&
                    document.RootElement.TryGetProperty("trialSchoolSessions", out JsonElement trial) &&
                    trial.ValueKind == JsonValueKind.True,
            };
        }
        catch (JsonException)
        {
            return new DirectorCapabilitiesResponse();
        }
    }

    public Task<DirectorAccountAcknowledgement> RegisterAccountAsync(
        Uri serverUri, string fullName, string contact, string password, CancellationToken ct = default) =>
        PostAsync<DirectorAccountRegisterRequest, DirectorAccountAcknowledgement>(
            serverUri,
            AccountsPath,
            new DirectorAccountRegisterRequest(fullName, contact, password),
            bearerToken: null,
            idempotencyKey: null,
            ct);

    public Task<DirectorAccountAcknowledgement> VerifyContactAsync(
        Uri serverUri, string contact, string code, CancellationToken ct = default) =>
        PostAsync<DirectorVerifyRequest, DirectorAccountAcknowledgement>(
            serverUri,
            VerifyPath,
            new DirectorVerifyRequest(contact, code),
            bearerToken: null,
            idempotencyKey: null,
            ct);

    public async Task<DirectorLoginResponse> LoginAsync(
        Uri serverUri, string contact, string password, CancellationToken ct = default)
    {
        Uri origin = ValidateServerUri(serverUri);
        string? key = _deviceKeys.Read(origin, contact);
        DirectorLoginResponse response;
        try
        {
            response = await PostAsync<DirectorLoginRequest, DirectorLoginResponse>(
                serverUri, LoginPath, new DirectorLoginRequest(contact, password, key, Environment.MachineName),
                bearerToken: null, idempotencyKey: null, ct).ConfigureAwait(false);
        }
        catch (Pencil2ApiException ex) when (key is not null && ex.ErrorCode is "DEVICE_REVOKED" or "DEVICE_KEY_INVALID")
        {
            _deviceKeys.Delete(origin, contact);
            throw;
        }

        _signedInDevice = response.DeviceId is Guid id ? (origin, contact, id) : null;
        if (!string.IsNullOrWhiteSpace(response.EffectiveToken) && !string.IsNullOrWhiteSpace(response.DeviceKey))
        {
            _deviceKeys.Save(origin, contact, response.DeviceKey);
        }
        return response with { DeviceKey = null };
    }

    public Task LogoutAsync(Uri serverUri, string directorToken, CancellationToken ct = default) =>
        PostWithoutBodyAsync<DirectorAccountAcknowledgement>(serverUri, "api/v1/director/logout", directorToken, null, ct);

    public Task RequestRecoveryAsync(Uri serverUri, string contact, bool manual, CancellationToken ct = default) =>
        PostAsync<object, DirectorAccountAcknowledgement>(serverUri,
            manual ? "api/v1/director/recovery/manual" : "api/v1/director/recovery/start",
            new { contact }, null, null, ct);

    public async Task CompleteRecoveryAsync(Uri serverUri, string contact, string code, string newPassword, CancellationToken ct = default)
    {
        await PostAsync<object, DirectorAccountAcknowledgement>(serverUri, "api/v1/director/recovery/complete",
            new { contact, code, newPassword }, null, null, ct).ConfigureAwait(false);
        _deviceKeys.Delete(ValidateServerUri(serverUri), contact);
    }

    public async Task<IReadOnlyList<DirectorPersonalDevice>> ListDevicesAsync(
        Uri serverUri, string directorToken, CancellationToken ct = default) =>
        await GetAsync<List<DirectorPersonalDevice>>(serverUri, "api/v1/director/devices", directorToken, ct).ConfigureAwait(false);

    public async Task RevokeDeviceAsync(Uri serverUri, string directorToken, Guid deviceId, CancellationToken ct = default)
    {
        await PostWithoutBodyAsync<DirectorAccountAcknowledgement>(serverUri, $"api/v1/director/devices/{deviceId:D}/revoke",
            directorToken, null, ct).ConfigureAwait(false);
        if (_signedInDevice is { } device && device.Id == deviceId && device.Server == ValidateServerUri(serverUri))
        {
            _deviceKeys.Delete(device.Server, device.Contact);
            _signedInDevice = null;
        }
    }

    public Task RequestClosureAsync(Uri serverUri, string directorToken, string password, CancellationToken ct = default) =>
        PostAsync<object, DirectorAccountAcknowledgement>(serverUri, "api/v1/director/account/close",
            new { password }, directorToken, null, ct);

    public Task<DirectorSchoolRequestCreatedResponse> ResubmitSchoolAsync(Uri serverUri, string directorToken,
        Guid id, long revision, DirectorSchoolRequestCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return PostAsync<object, DirectorSchoolRequestCreatedResponse>(serverUri, $"{SchoolRequestsPath}/{id:D}/resubmit",
            new { revision, request.Kind, request.SchoolCode, request.SchoolName, request.Academy,
                request.Directorate, request.Commune, request.Cycles }, directorToken, null, ct);
    }

    public Task<DirectorSubscriptionRequestCreatedResponse> ResubmitSubscriptionAsync(Uri serverUri, string directorToken,
        Guid id, long revision, CancellationToken ct = default) =>
        PostAsync<object, DirectorSubscriptionRequestCreatedResponse>(serverUri,
            $"{SubscriptionRequestsPath}/{id:D}/resubmit", new { revision }, directorToken, null, ct);

    public Task<DirectorSchoolRequestCreatedResponse> CreateSchoolRequestAsync(
        Uri serverUri,
        string directorToken,
        DirectorSchoolRequestCreateRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return PostAsync<DirectorSchoolRequestCreateRequest, DirectorSchoolRequestCreatedResponse>(
            serverUri,
            SchoolRequestsPath,
            request,
            bearerToken: directorToken,
            idempotencyKey: null,
            ct);
    }

    public Task<DirectorSubscriptionRequestCreatedResponse> CreateSubscriptionRequestAsync(
        Uri serverUri, string directorToken, string kind, string idempotencyKey, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        return PostAsync<DirectorSubscriptionRequestCreateRequest, DirectorSubscriptionRequestCreatedResponse>(
            serverUri,
            SubscriptionRequestsPath,
            new DirectorSubscriptionRequestCreateRequest(kind),
            bearerToken: directorToken,
            idempotencyKey: idempotencyKey,
            ct);
    }

    public Task<DirectorSubscriptionListResponse> ListSubscriptionRequestsAsync(
        Uri serverUri, string directorToken, CancellationToken ct = default) =>
        GetAsync<DirectorSubscriptionListResponse>(serverUri, SubscriptionRequestsPath, directorToken, ct);

    public Task<DirectorInvitationRedeemResponse> RedeemInvitationAsync(
        Uri serverUri, string directorToken, string code, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return PostAsync<DirectorInvitationRedeemRequest, DirectorInvitationRedeemResponse>(
            serverUri,
            InvitationsRedeemPath,
            new DirectorInvitationRedeemRequest(code.Trim()),
            bearerToken: directorToken,
            idempotencyKey: null,
            ct);
    }

    public Task<DirectorAssignmentList> ListAssignmentsAsync(Uri serverUri, string directorToken, CancellationToken ct = default) =>
        GetAsync<DirectorAssignmentList>(serverUri, "api/v1/director/assignments", directorToken, ct);

    public Task<DirectorSchoolRequestDetailResponse> GetSchoolRequestAsync(
        Uri serverUri, string directorToken, Guid schoolRequestId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(schoolRequestId, Guid.Empty);
        return GetAsync<DirectorSchoolRequestDetailResponse>(
            serverUri, $"{SchoolRequestsPath}/{schoolRequestId:D}", directorToken, ct);
    }

    public Task<DirectorAssignmentOpenResponse> OpenAssignmentAsync(
        Uri serverUri, string directorToken, Guid assignmentId, string? officeBindingHeader = null, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        // No body and deliberately no X-School-Code: the tenant comes only from the
        // server-side assignment row. The office binding, when forwarded for a bound
        // workstation, is validated by the server against that tenant before minting.
        return PostWithoutBodyAsync<DirectorAssignmentOpenResponse>(
            serverUri,
            $"api/v1/director/assignments/{assignmentId:D}/open",
            bearerToken: directorToken,
            officeBindingHeader: officeBindingHeader,
            ct);
    }

    public async Task<SessionInfoDto> GetSchoolSessionInfoAsync(
        Uri serverUri, string schoolSessionToken, string schoolCode, string? officeBindingHeader = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolSessionToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolCode);
        Uri authorizedUri = ValidateServerUri(serverUri);
        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(AuthMePath, UriKind.Relative));
        AttachAppVersion(request);
        // School-session presentation (never the director bearer): the opaque token
        // minted by assignment open plus the server-returned school code. The
        // identity returned by /auth/me is matched against the open response by the
        // caller before any pilot session is established.
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, schoolSessionToken.Trim());
        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, schoolCode.Trim());
        AttachOfficeBinding(request, officeBindingHeader);

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<SessionInfoDto>(rawBody, JsonOptions)
            ?? throw new Pencil2ApiException(
                response.StatusCode, "EMPTY_RESPONSE", "Server returned an empty session response.");
    }

    public Task<DirectorTransferCreatedResponse> CreateTransferAsync(
        Uri serverUri, string directorToken, DirectorTransferCreateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.AssignmentId is not { } assignmentId || assignmentId == Guid.Empty)
        {
            throw new ArgumentException("A source assignment id is required for a transfer request.", nameof(request));
        }

        return PostAsync<DirectorTransferCreateRequest, DirectorTransferCreatedResponse>(
            serverUri,
            TransfersPath,
            request,
            bearerToken: directorToken,
            idempotencyKey: null,
            ct);
    }

    public Task<DirectorTransferDetailResponse> GetTransferAsync(
        Uri serverUri, string directorToken, Guid transferId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(transferId, Guid.Empty);
        return GetAsync<DirectorTransferDetailResponse>(
            serverUri, $"{TransfersPath}/{transferId:D}", directorToken, ct);
    }

    public Task<DirectorTrialWorkspaceOpenResponse> AllocateTrialAsync(
        Uri serverUri, string directorToken, Guid assignmentId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(assignmentId, Guid.Empty);
        return PostWithoutBodyAsync<DirectorTrialWorkspaceOpenResponse>(
            serverUri, $"api/v1/director/assignments/{assignmentId:D}/trial", directorToken, null, ct);
    }

    public Task<DirectorTrialWorkspaceOpenResponse> OpenTrialWorkspaceAsync(
        Uri serverUri, string directorToken, Guid workspaceId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(workspaceId, Guid.Empty);
        return PostWithoutBodyAsync<DirectorTrialWorkspaceOpenResponse>(
            serverUri,
            $"api/v1/director/trial-workspaces/{workspaceId:D}/open",
            bearerToken: directorToken,
            officeBindingHeader: null,
            ct);
    }

    public Task<DirectorTrialReviewResponse> CreateTrialReviewAsync(
        Uri serverUri, string directorToken, Guid? tenantId, string reason, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return PostAsync<DirectorTrialReviewCreateRequest, DirectorTrialReviewResponse>(
            serverUri,
            TrialReviewsPath,
            new DirectorTrialReviewCreateRequest(
                tenantId is { } tenant && tenant != Guid.Empty ? tenant : null,
                reason.Trim()),
            bearerToken: directorToken,
            idempotencyKey: null,
            ct);
    }

    public Task<DirectorTrialReviewResponse> GetTrialReviewAsync(
        Uri serverUri, string directorToken, Guid reviewId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(reviewId, Guid.Empty);
        return GetAsync<DirectorTrialReviewResponse>(
            serverUri, $"{TrialReviewsPath}/{reviewId:D}", directorToken, ct);
    }

    public Task<DirectorTrialWorkspaceDiscoveryResponse> GetTrialWorkspaceAsync(
        Uri serverUri, string directorToken, CancellationToken ct = default) =>
        GetAsync<DirectorTrialWorkspaceDiscoveryResponse>(
            serverUri, "api/v1/director/trial-workspace", directorToken, ct);

    public Task<DirectorTrialMergePreviewResponse> PreviewTrialMergeAsync(
        Uri serverUri, string directorToken, Guid workspaceId, Guid? destinationTenantId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(workspaceId, Guid.Empty);
        return PostAsync<DirectorTrialMergePreviewRequest, DirectorTrialMergePreviewResponse>(
            serverUri,
            $"api/v1/director/trial-workspaces/{workspaceId:D}/merge-preview",
            new DirectorTrialMergePreviewRequest(
                destinationTenantId is { } tenant && tenant != Guid.Empty ? tenant : null),
            bearerToken: directorToken,
            idempotencyKey: null,
            ct);
    }

    public Task<DirectorTrialMergeCommitResponse> CommitTrialMergeAsync(
        Uri serverUri, string directorToken, Guid workspaceId, DirectorTrialMergeCommitRequest request, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(workspaceId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfEqual(request.PreviewId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(request.OperationId, Guid.Empty);
        ArgumentNullException.ThrowIfNull(request.Resolutions);
        return PostAsync<DirectorTrialMergeCommitRequest, DirectorTrialMergeCommitResponse>(
            serverUri,
            $"api/v1/director/trial-workspaces/{workspaceId:D}/merge-commit",
            request,
            bearerToken: directorToken,
            idempotencyKey: null,
            ct);
    }

    private async Task<TResponse> PostAsync<TRequest, TResponse>(
        Uri serverUri,
        string relativePath,
        TRequest payload,
        string? bearerToken,
        string? idempotencyKey,
        CancellationToken ct)
        where TResponse : class, new()
    {
        Uri authorizedUri = ValidateServerUri(serverUri);
        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(relativePath, UriKind.Relative))
        {
            Content = JsonContent.Create(payload, options: JsonOptions),
        };
        AttachAppVersion(request);
        AttachBearer(request, bearerToken);
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey.Trim());
        }

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await ReadBodyAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> PostWithoutBodyAsync<TResponse>(
        Uri serverUri,
        string relativePath,
        string? bearerToken,
        string? officeBindingHeader,
        CancellationToken ct)
        where TResponse : class, new()
    {
        Uri authorizedUri = ValidateServerUri(serverUri);
        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri(relativePath, UriKind.Relative));
        AttachAppVersion(request);
        AttachBearer(request, bearerToken);
        AttachOfficeBinding(request, officeBindingHeader);

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await ReadBodyAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private async Task<TResponse> GetAsync<TResponse>(
        Uri serverUri, string relativePath, string? bearerToken, CancellationToken ct)
        where TResponse : class, new()
    {
        Uri authorizedUri = ValidateServerUri(serverUri);
        using HttpClient client = CreateClient(authorizedUri);
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(relativePath, UriKind.Relative));
        AttachAppVersion(request);
        AttachBearer(request, bearerToken);

        using HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateApiExceptionAsync(response, ct).ConfigureAwait(false);
        }

        return await ReadBodyAsync<TResponse>(response, ct).ConfigureAwait(false);
    }

    private static async Task<TResponse> ReadBodyAsync<TResponse>(HttpResponseMessage response, CancellationToken ct)
        where TResponse : class, new()
    {
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            // Acknowledgements may legitimately be empty (201/204); required-field
            // responses (login token) are validated by the caller.
            return new TResponse();
        }

        return JsonSerializer.Deserialize<TResponse>(rawBody, JsonOptions) ?? new TResponse();
    }

    private Uri ValidateServerUri(Uri serverUri)
    {
        ArgumentNullException.ThrowIfNull(serverUri);
        if (!_options.IsAuthorizedServerUri(serverUri)
            || !ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                serverUri.AbsoluteUri, _options, out Uri? authorizedUri, out _)
            || authorizedUri is null)
        {
            throw new ArgumentException("The server address is outside the configured transport policy.", nameof(serverUri));
        }

        return authorizedUri;
    }

    private HttpClient CreateClient(Uri authorizedUri) =>
        _httpClientFactory?.Invoke(authorizedUri)
        ?? new HttpClient(PilotTransport.CreateHandler(_options))
        {
            BaseAddress = authorizedUri,
            Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds),
        };

    private void AttachAppVersion(HttpRequestMessage request) =>
        request.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion,
            _options.EffectiveClientAppVersion);

    private static void AttachBearer(HttpRequestMessage request, string? bearerToken)
    {
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken.Trim());
        }
    }

    private static void AttachOfficeBinding(HttpRequestMessage request, string? officeBindingHeader)
    {
        if (!string.IsNullOrWhiteSpace(officeBindingHeader))
        {
            request.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.OfficeBinding, officeBindingHeader.Trim());
        }
    }

    private static async Task<Pencil2ApiException> CreateApiExceptionAsync(
        HttpResponseMessage response,
        CancellationToken ct)
    {
        string fallbackCode = "HTTP_" + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        string fallbackMessage = $"API request failed with status {(int)response.StatusCode}.";
        string rawBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                // Director-licensing slices use three error spellings: the shared
                // {code,message} ApiErrorResponse, {error} field bodies (invitation
                // redeem, transfers, school requests) and {code} plus state fields
                // (trial open). Extract whichever machine code is present so callers
                // can map it; a missing message never discards the code.
                using JsonDocument document = JsonDocument.Parse(rawBody);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    string? code =
                        ReadStringProperty(document.RootElement, "code")
                        ?? ReadStringProperty(document.RootElement, "error");
                    string? message = ReadStringProperty(document.RootElement, "message");
                    string? failureKind = ReadStringProperty(document.RootElement, "failureKind");
                    string? traceId = ReadStringProperty(document.RootElement, "traceId");
                    string? passwordChangeReference =
                        ReadStringProperty(document.RootElement, "passwordChangeReference");
                    if (!string.IsNullOrWhiteSpace(code) || !string.IsNullOrWhiteSpace(message))
                    {
                        return new Pencil2ApiException(
                            response.StatusCode,
                            string.IsNullOrWhiteSpace(code) ? fallbackCode : code,
                            string.IsNullOrWhiteSpace(message) ? fallbackMessage : message,
                            failureKind,
                            traceId,
                            passwordChangeReference: passwordChangeReference);
                    }
                }
            }
            catch (JsonException)
            {
                // A reverse proxy may return non-JSON content.
            }
        }

        return new Pencil2ApiException(response.StatusCode, fallbackCode, fallbackMessage);
    }

    private static string? ReadStringProperty(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
