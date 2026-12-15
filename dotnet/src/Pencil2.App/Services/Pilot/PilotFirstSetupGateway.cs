// Feature 14 (first-setup wizard) pilot gateway — DISABLED BY DEFAULT, not wired
// into production composition. The coordinator owns the login entry point, the
// ServerPilot:FirstSetupEnabled option (default false) and the real
// school-database progress endpoint (required contract documented in
// FirstSetupProgressHttpStore.cs); this file only carries the desktop side of
// the invitation contract plus the persistence seam the wizard saves through.
//
// Contract shape: bound to the Track-4-owned Pencil2.Contracts
// InvitationContracts (InvitationPreviewRequest/Response,
// InvitationActivationRequest/Response) and the server routes
// POST /api/v1/auth/invitations/preview|activate:
//   preview  : InvitationPreviewRequest { invitationToken } with
//              X-School-Code = entered login code. 200 -> school identity for
//              review (tenant id, login code, school display name, expiry).
//              Anything else is one uniform rejection (no preview).
//   activate : InvitationActivationRequest { invitationToken, operationId,
//              userName, fullName, email, newPassword } with
//              X-School-Code = pinned login code (the same operation id is
//              also mirrored as X-Operation-Id per pilot convention; the body
//              id is authoritative). 200 receipt with Status=Active means the
//              activation succeeded — including a same-operation replay, which
//              the server answers with the same receipt, so the HTTP path
//              never distinguishes Activated from
//              AlreadyConsumedBySameOperation. Every other failure (401
//              INVITATION_INVALID, 400 INVALID_INPUT, 503
//              INVITATION_UNAVAILABLE, transport) is the same uniform
//              rejection. Token and password are never echoed.

using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Common;

namespace Pencil2.App.Services.Pilot;

/// <summary>School identity returned by a successful invitation preview, shown for review before any account exists.</summary>
public sealed record FirstSetupPreview(
    Guid TenantId,
    string LoginCode,
    string TenantDisplayName,
    DateTimeOffset? ExpiresAtUtc,
    Guid? InvitationId = null);

/// <summary>Uniform activation verdicts. <see cref="Rejected"/> covers unknown, expired, revoked, already-consumed-by-another-operation and wrong-school alike.</summary>
public enum FirstSetupActivationOutcome
{
    Activated = 0,
    AlreadyConsumedBySameOperation = 1,
    Rejected = 2,
}

/// <summary>Activation result. Tenant/login code are echoed only for a confirmed activation and must match the pinned preview.</summary>
public sealed record FirstSetupActivationResult(
    FirstSetupActivationOutcome Outcome,
    Guid? TenantId,
    string? LoginCode);

/// <summary>Credentials the invited <c>directeur</c> chooses during activation. The password is never printed.</summary>
public sealed record FirstSetupCredentials(
    string UserName,
    string Password,
    string? Email = null,
    string? FullName = null,
    string? DocumentSchoolName = null)
{
    public override string ToString() =>
        $"FirstSetupCredentials(UserName={UserName}, Password=<redacted>, Email={(Email is null ? "<null>" : "<set>")}, FullName={(FullName is null ? "<null>" : "<set>")})";
}

/// <summary>One activation attempt. The same <see cref="OperationId"/> must be reused for every retry of this activation.</summary>
public sealed record FirstSetupActivationRequest(
    string Token,
    string LoginCode,
    FirstSetupCredentials Credentials,
    string OperationId)
{
    public override string ToString() =>
        $"FirstSetupActivationRequest(Token=<redacted>, LoginCode={LoginCode}, OperationId={OperationId}, Credentials=<redacted>)";
}

/// <summary>
/// Raised when the invitation endpoint cannot be reached at all (transport
/// failure or HTTP 503): an availability signal only. It deliberately
/// carries no invitation verdict, so callers can say "server unavailable,
/// retry" instead of the uniform "invitation invalid" — without weakening
/// the uniform rejection for every actually-answered invalid presentation
/// (401/404/410/403 keep collapsing to the same rejection in this class).
/// Wave-11 proposal pending D08 owner review; see patch 01 header.
/// </summary>
public sealed class FirstSetupGatewayUnavailableException : Exception
{
    public FirstSetupGatewayUnavailableException()
        : base("The invitation endpoint is unavailable.") { }
}

/// <summary>
/// Desktop seam for invitation preview/activation. Implementations must return
/// one uniform rejection for every invalid presentation and must never surface
/// the presented token or password in results, errors or logs.
/// </summary>
public interface IFirstSetupGateway
{
    /// <summary>Returns the school identity for review, or <see langword="null"/> for every invalid/unknown/expired presentation.</summary>
    Task<FirstSetupPreview?> PreviewAsync(string invitationToken, string loginCode, CancellationToken ct = default);

    /// <summary>Activates the invited school exactly once per <see cref="FirstSetupActivationRequest.OperationId"/>.</summary>
    Task<FirstSetupActivationResult> ActivateAsync(FirstSetupActivationRequest request, CancellationToken ct = default);
}

/// <summary>One wizard step in display order. Verification/activation gates every later step.</summary>
public enum FirstSetupStep
{
    VerifyAndActivate = 0,
    DocumentIdentity = 1,
    CalendarAndCycles = 2,
    Team = 3,
    Import = 4,
    FinalVerification = 5,
    Completed = 6,
}

/// <summary>One team member recorded by the wizard. Carries no password: team credentials are set later through user administration.</summary>
public sealed record FirstSetupTeamMember(string FullName, string UserName, string Role, string OperationId)
{
    public string DisplayText => $"{FullName} ({UserName})";
}

/// <summary>
/// Wizard progress pinned to exactly one school (tenant id + normalized login
/// code). This is the persistence seam record: the real endpoint (Track 4 /
/// coordinator) must store it inside the target school database only, keyed by
/// tenant, and must reject a save whose login code differs from the stored pin.
/// Progress of one school must never be applied to another (P14-W02).
/// </summary>
public sealed record FirstSetupProgress
{
    public FirstSetupProgress(
        Guid tenantId,
        string loginCode,
        FirstSetupStep currentStep,
        IEnumerable<FirstSetupStep>? completedSteps,
        IEnumerable<string>? recordedOperationIds,
        bool importDeferred,
        IEnumerable<FirstSetupTeamMember>? teamMembers,
        DateTimeOffset updatedAtUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A tenant id is required.", nameof(tenantId));
        }

        TenantId = tenantId;
        LoginCode = Pencil2.Contracts.Tenancy.LoginCode.Normalize(loginCode);
        CurrentStep = currentStep;
        CompletedSteps = (completedSteps ?? []).Distinct().Order().ToArray();
        RecordedOperationIds = (recordedOperationIds ?? [])
            .Select(id => id.Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        ImportDeferred = importDeferred;
        TeamMembers = (teamMembers ?? []).GroupBy(member => member.OperationId, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        UpdatedAtUtc = updatedAtUtc;
    }

    public Guid TenantId { get; init; }

    /// <summary>Normalized login (routing) code, pinned for the whole wizard run.</summary>
    public string LoginCode { get; init; }

    public FirstSetupStep CurrentStep { get; init; }

    public IReadOnlyList<FirstSetupStep> CompletedSteps { get; init; }

    /// <summary>Every operation id already recorded for this school; replaying one is a no-op.</summary>
    public IReadOnlyList<string> RecordedOperationIds { get; init; }

    /// <summary>True only after an explicit defer of the import step; no import is approved by deferring.</summary>
    public bool ImportDeferred { get; init; }

    public IReadOnlyList<FirstSetupTeamMember> TeamMembers { get; init; }

    public DateTimeOffset UpdatedAtUtc { get; init; }

    // Resumable document-identity / calendar field snapshot (real endpoint persists the same fields).
    public string DocumentAcademy { get; init; } = string.Empty;
    public string DocumentDirectorate { get; init; } = string.Empty;
    public string DocumentSchoolName { get; init; } = string.Empty;
    public string DocumentCommune { get; init; } = string.Empty;
    public string DocumentDirectorName { get; init; } = string.Empty;
    public string CurrentSchoolYear { get; init; } = string.Empty;
    public IReadOnlyList<string> SelectedCycleCodes { get; init; } = [];

    public bool IsStepCompleted(FirstSetupStep step) => CompletedSteps.Contains(step);

    public bool HasRecordedOperation(string operationId) =>
        RecordedOperationIds.Contains(operationId.Trim(), StringComparer.Ordinal);

    public bool BelongsTo(Guid tenantId, string loginCode)
    {
        string normalized;
        try
        {
            normalized = Pencil2.Contracts.Tenancy.LoginCode.Normalize(loginCode);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return TenantId == tenantId && string.Equals(LoginCode, normalized, StringComparison.Ordinal);
    }

    public override string ToString() =>
        $"FirstSetupProgress(TenantId={TenantId:D}, LoginCode={LoginCode}, CurrentStep={CurrentStep}, " +
        $"Completed={CompletedSteps.Count}, ImportDeferred={ImportDeferred}, TeamMembers={TeamMembers.Count})";
}

/// <summary>
/// Persistence seam for wizard progress. The production implementation is the
/// Track-4/coordinator school-database endpoint: it must load and save only
/// inside the target school, enforce the tenant/login-code pin in that
/// database, and reject a mismatched save with
/// <see cref="FirstSetupProgressStoreMismatchException"/> (or a
/// <see cref="BusinessRuleException"/> carrying code
/// <c>FIRST_SETUP_SCHOOL_MISMATCH</c>) without changing the stored progress.
/// </summary>
public interface IFirstSetupProgressStore
{
    /// <summary>Returns the stored progress for exactly this tenant + login code, or <see langword="null"/> when none exists.</summary>
    Task<FirstSetupProgress?> LoadAsync(Guid tenantId, string loginCode, CancellationToken ct = default);

    /// <summary>
    /// Wave 9: returns the stored progress for exactly this normalized login
    /// code when the tenant id is not known locally (pre-sign-in interruption;
    /// the preview tenant id lived only in the previous wizard instance).
    /// Implementations resolve the school from the login code alone and fail
    /// closed (<see langword="null"/> or a store-unavailable failure) when
    /// they cannot. The default implementation returns <see langword="null"/>
    /// so existing stores keep compiling and stay fail-closed; only stores
    /// that support the by-code load override it.
    /// </summary>
    Task<FirstSetupProgress?> LoadByLoginCodeAsync(string loginCode, CancellationToken ct = default) =>
        Task.FromResult<FirstSetupProgress?>(null);

    /// <summary>Saves candidate progress for its pinned school only; a foreign pin is rejected without altering stored progress.</summary>
    Task<FirstSetupProgress> SaveAsync(FirstSetupProgress progress, CancellationToken ct = default);
}

/// <summary>
/// Raised by a progress store when the server reports an optimistic-concurrency
/// conflict (<c>FIRST_SETUP_PROGRESS_CONFLICT</c>, HTTP 409): the stored
/// progress moved past the revision this client based its edit on. Distinct
/// from <see cref="FirstSetupProgressStoreMismatchException"/> (foreign pin):
/// the wizard keeps the user's local edits on screen, does not advance, and
/// surfaces this error instead of silently overwriting or swallowing it.
/// Carries no school data beyond the attempted tenant id.
/// </summary>
public sealed class FirstSetupProgressStoreConflictException : BusinessRuleException
{
    public FirstSetupProgressStoreConflictException(Guid tenantId)
        : base("تغيّر تقدم الإعداد من مصدر آخر قبل الحفظ.", "FIRST_SETUP_PROGRESS_CONFLICT") =>
        TenantId = tenantId;

    public Guid TenantId { get; }
}

/// <summary>Raised by a progress store when a save would overwrite another school's pin. Carries no school data beyond the attempted tenant id.</summary>
public sealed class FirstSetupProgressStoreMismatchException : BusinessRuleException
{
    public FirstSetupProgressStoreMismatchException(Guid tenantId)
        : base("تقدم الإعداد يخص مؤسسة أخرى.", "FIRST_SETUP_SCHOOL_MISMATCH") =>
        TenantId = tenantId;

    public Guid TenantId { get; }
}

/// <summary>
/// In-memory fake progress store for tests and the unwired wizard shell only.
/// Production composition must use <see cref="FirstSetupProgressHttpStore"/>
/// (once the coordinator maps its required server point) and never this type:
/// it loses everything on process exit and cannot survive a restart.
/// It enforces the same pin rule as the isolated wizard state service
/// (wave 6): a save for a tenant whose stored login code differs is rejected
/// and the stored progress stands.
/// </summary>
public sealed class InMemoryFirstSetupProgressStore : IFirstSetupProgressStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, FirstSetupProgress> _byTenant = [];

    public Task<FirstSetupProgress?> LoadAsync(Guid tenantId, string loginCode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            FirstSetupProgress? stored = _byTenant.TryGetValue(tenantId, out FirstSetupProgress? progress)
                && progress.BelongsTo(tenantId, loginCode)
                    ? progress
                    : null;
            return Task.FromResult(stored);
        }
    }

    public Task<FirstSetupProgress> SaveAsync(FirstSetupProgress progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_byTenant.TryGetValue(progress.TenantId, out FirstSetupProgress? existing)
                && !existing.BelongsTo(progress.TenantId, progress.LoginCode))
            {
                throw new FirstSetupProgressStoreMismatchException(progress.TenantId);
            }

            _byTenant[progress.TenantId] = progress;
            return Task.FromResult(progress);
        }
    }

    public Task<FirstSetupProgress?> LoadByLoginCodeAsync(string loginCode, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string normalized;
        try
        {
            normalized = Pencil2.Contracts.Tenancy.LoginCode.Normalize(loginCode);
        }
        catch (ArgumentException)
        {
            return Task.FromResult<FirstSetupProgress?>(null);
        }

        lock (_gate)
        {
            // Exactly one tenant may match the code; ambiguity fails closed.
            FirstSetupProgress? match = null;
            foreach (FirstSetupProgress progress in _byTenant.Values)
            {
                if (!string.Equals(progress.LoginCode, normalized, StringComparison.Ordinal))
                {
                    continue;
                }

                if (match is not null)
                {
                    return Task.FromResult<FirstSetupProgress?>(null);
                }

                match = progress;
            }

            return Task.FromResult(match);
        }
    }
}

/// <summary>
/// HTTP <see cref="IFirstSetupGateway"/> over the pilot transport patterns
/// (<see cref="PilotTransport"/>, <c>X-School-Code</c>/<c>X-App-Version</c>
/// headers, failure bodies discarded unread): the authorized origin is
/// validated before anything is sent, the entered login code is normalized
/// before the network, and the response identity must match the code that was
/// sent — a mismatched or malformed response is the same uniform rejection as
/// an invalid invitation. The presented token/password stay in the request
/// body only; no message, result or log line in this class carries them.
/// </summary>
public sealed class PilotFirstSetupGateway : IFirstSetupGateway, IDisposable
{
    // Confirmed against the Track-4 server routes (InvitationEndpoints):
    // POST /api/v1/auth/invitations/preview and /activate.
    public const string PreviewPath = "/api/v1/auth/invitations/preview";
    public const string ActivatePath = "/api/v1/auth/invitations/activate";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ServerPilotOptions _options;
    private readonly Uri _baseUri;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private bool _disposed;

    public PilotFirstSetupGateway(ServerPilotOptions options, Uri serverBaseUri)
        : this(options, serverBaseUri, httpClientFactory: null)
    {
    }

    internal PilotFirstSetupGateway(
        ServerPilotOptions options,
        Uri serverBaseUri,
        Func<Uri, HttpClient>? httpClientFactory)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentNullException.ThrowIfNull(serverBaseUri);
        if (!ServerPilotOptions.TryValidateAuthorizedBaseUrl(
                serverBaseUri.AbsoluteUri, options, out Uri? authorizedUri, out _)
            || authorizedUri is null)
        {
            throw new ArgumentException("The server address is outside the configured transport policy.", nameof(serverBaseUri));
        }

        _baseUri = authorizedUri;
        _httpClientFactory = httpClientFactory;
    }

    public async Task<FirstSetupPreview?> PreviewAsync(string invitationToken, string loginCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(invitationToken);
        string expectedCode = LoginCode.Normalize(loginCode);

        InvitationPreviewResponse? wire;
        try
        {
            wire = await SendAsync<InvitationPreviewRequest, InvitationPreviewResponse>(
                HttpMethod.Post,
                PreviewPath,
                new InvitationPreviewRequest(invitationToken.Trim()),
                expectedCode,
                operationId: null,
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsUniformTransportFailure(ex, ct))
        {
            throw new FirstSetupGatewayUnavailableException();
        }

        if (wire is null
            || wire.TenantId == Guid.Empty
            || string.IsNullOrWhiteSpace(wire.SchoolDisplayName)
            || string.IsNullOrWhiteSpace(wire.LoginCode))
        {
            return null;
        }

        string? responseCode = TryNormalize(wire.LoginCode);
        if (!string.Equals(responseCode, expectedCode, StringComparison.Ordinal))
        {
            return null;
        }

        return new FirstSetupPreview(
            wire.TenantId,
            expectedCode,
            wire.SchoolDisplayName.Trim(),
            wire.ExpiresAtUtc,
            wire.InvitationId == Guid.Empty ? null : wire.InvitationId);
    }

    public async Task<FirstSetupActivationResult> ActivateAsync(FirstSetupActivationRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Token);
        ArgumentNullException.ThrowIfNull(request.Credentials);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.OperationId);
        string expectedCode = LoginCode.Normalize(request.LoginCode);

        try
        {
            InvitationActivationResponse? wire = await SendActivateAsync(
                new InvitationActivationRequest(
                    request.Token.Trim(),
                    request.OperationId.Trim(),
                    request.Credentials.UserName.Trim(),
                    string.IsNullOrWhiteSpace(request.Credentials.FullName) ? null : request.Credentials.FullName.Trim(),
                    string.IsNullOrWhiteSpace(request.Credentials.Email) ? null : request.Credentials.Email.Trim(),
                    request.Credentials.Password,
                    InvitationConstants.NormalizeOptionalDocumentSchoolName(request.Credentials.DocumentSchoolName)),
                expectedCode,
                request.OperationId.Trim(),
                ct).ConfigureAwait(false);
            if (wire is null)
            {
                return UniformRejected(expectedCode);
            }

            return MapActivation(wire, expectedCode);
        }
        catch (Exception ex) when (IsUniformTransportFailure(ex, ct))
        {
            // Availability, not a verdict: the caller retries with the same
            // OperationId, which the server guarantees one effect per operation.
            throw new FirstSetupGatewayUnavailableException();
        }
    }

    public void Dispose()
    {
        HttpClient? httpClient;
        lock (_sync)
        {
            _disposed = true;
            httpClient = _httpClient;
            _httpClient = null;
        }

        httpClient?.Dispose();
    }

    private async Task<InvitationActivationResponse?> SendActivateAsync(
        InvitationActivationRequest payload,
        string loginCode,
        string operationId,
        CancellationToken ct)
    {
        using HttpRequestMessage message = new(HttpMethod.Post, new Uri(ActivatePath.TrimStart('/'), UriKind.Relative))
        {
            Content = JsonContent.Create(payload, options: JsonOptions),
        };
        message.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, loginCode);
        message.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion,
            _options.EffectiveClientAppVersion);
        // Mirror of the body OperationId per pilot convention; the body id is authoritative.
        message.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId);

        HttpClient httpClient = GetClient();
        using HttpResponseMessage response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new FirstSetupGatewayUnavailableException();
        }

        if (!response.IsSuccessStatusCode)
        {
            return null; // 401/400 collapse to the uniform rejection; 503 handled above as unavailable.
        }

        return await response.Content.ReadFromJsonAsync<InvitationActivationResponse>(JsonOptions, ct)
            .ConfigureAwait(false);
    }

    private async Task<TResponse?> SendAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        string loginCode,
        string? operationId,
        CancellationToken ct)
        where TResponse : class
    {
        using HttpRequestMessage message = new(method, new Uri(relativePath.TrimStart('/'), UriKind.Relative))
        {
            Content = JsonContent.Create(payload, options: JsonOptions),
        };
        message.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, loginCode);
        message.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion,
            _options.EffectiveClientAppVersion);
        if (!string.IsNullOrWhiteSpace(operationId))
        {
            message.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId.Trim());
        }

        HttpClient httpClient = GetClient();
        using HttpResponseMessage response = await httpClient.SendAsync(message, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new FirstSetupGatewayUnavailableException();
        }

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadFromJsonAsync<TResponse>(JsonOptions, ct).ConfigureAwait(false);
    }

    private static FirstSetupActivationResult MapActivation(InvitationActivationResponse wire, string expectedCode)
    {
        string? responseCode = string.IsNullOrWhiteSpace(wire.LoginCode) ? null : TryNormalize(wire.LoginCode);
        if (wire.TenantId == Guid.Empty
            || !string.Equals(responseCode, expectedCode, StringComparison.Ordinal)
            || !string.Equals(wire.Status?.Trim(), InvitationTenantStatuses.Active, StringComparison.Ordinal))
        {
            return UniformRejected(expectedCode);
        }

        // A same-operation replay returns the same 200 Active receipt, so the
        // HTTP path reports Activated for both first success and replay; the
        // view-model treats both identically (advance once, no second account).
        return new FirstSetupActivationResult(
            FirstSetupActivationOutcome.Activated,
            wire.TenantId,
            expectedCode);
    }

    private static FirstSetupActivationResult UniformRejected(string loginCode) =>
        new(FirstSetupActivationOutcome.Rejected, TenantId: null, LoginCode: loginCode);

    private static bool IsUniformTransportFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException
        || ex is TaskCanceledException && !ct.IsCancellationRequested;

    private static string? TryNormalize(string loginCode)
    {
        try
        {
            return LoginCode.Normalize(loginCode);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private HttpClient GetClient()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_httpClient is not null)
            {
                return _httpClient;
            }

            HttpClient httpClient = _httpClientFactory?.Invoke(_baseUri) ?? CreateHttpClient(_baseUri);
            httpClient.BaseAddress ??= _baseUri;
            _httpClient = httpClient;
            return _httpClient;
        }
    }

    private HttpClient CreateHttpClient(Uri baseUri) => new(
        PilotTransport.CreateHandler(_options))
    {
        BaseAddress = baseUri,
        Timeout = TimeSpan.FromSeconds(_options.RequestTimeoutSeconds),
    };
}
