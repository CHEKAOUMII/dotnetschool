// Wave 8, track 4 (feature 14 first-setup wizard): the contract-real progress
// store sitting above the invitation gateway. The wizard
// (FirstSetupWizardViewModel) already saves through IFirstSetupProgressStore
// BEFORE advancing local state and only ever applies progress whose tenant id
// + normalized login code match the pin; this file supplies the production
// transport implementation of that seam.
//
// REQUIRED SERVER POINT (not mapped today — owned by the coordinator plus the
// invitation/server track, deliberately not invented or implemented here):
//   GET  api/v1/auth/invitations/first-setup/progress?tenantId={guid}
//   PUT  api/v1/auth/invitations/first-setup/progress
// with the tenant selected ONLY by the exactly-one normalized X-School-Code
// header (the progress pin), X-App-Version, and the FirstSetupProgressWire
// body below. The server must resolve the tenant from that header, verify the
// tenant identity inside the TARGET school database, and load/save exactly one
// progress row keyed by that identity in that database only:
//   * GET  -> 200 wire / 404 when no progress exists for that school yet.
//   * PUT  -> 200 stored wire; 409 FIRST_SETUP_SCHOOL_MISMATCH when a row for
//             that tenant already exists under a different login code (the
//             stored row must stand unchanged).
//   * The request tenantId must match the header-resolved tenant, else the
//     same mismatch outcome. No client-supplied database name, connection or
//     path is ever accepted, and no other school's row is read or written.
// The authentication binding for this pre-session endpoint (activation-bound
// proof vs. an ordinary directeur session after sign-in) is a coordinator /
// server-track decision that must be settled before this store is wired or
// enabled; this client sends no invitation token, password or invented
// credential to it. Until that endpoint exists every call fails closed
// (FirstSetupProgressStoreUnavailableException / uniform rejection in the
// view-model): there is intentionally NO in-memory, local-file or
// other-school fallback, in production or by retry.
//
// Wave 10 (client): this store now (a) sends X-Session-Token when the
// optional session-token provider supplied at composition returns one for
// the request's normalized login code (see the constructor; the provider
// returns null when no session exists, e.g. before first sign-in, in which
// case the activation-proof tier applies server-side), (b) tracks the last
// ETag revision observed per (tenant, login code) — revision 0 after an
// empty GET — and sends it as If-Match on PUT, and (c) maps HTTP 409 by the
// server error code: FIRST_SETUP_SCHOOL_MISMATCH stays a pin mismatch while
// FIRST_SETUP_PROGRESS_CONFLICT (or any other/unreadable 409 from this
// endpoint) raises FirstSetupProgressStoreConflictException so the wizard
// can keep the user's local edits and surface the conflict distinctly.
//
// Wave 9 by-code load: LoadByLoginCodeAsync issues the same GET on the same
// path with the same headers but WITHOUT the tenantId query, for the
// pre-sign-in interruption where only the login code is still known locally.
// The server task must resolve the tenant from X-School-Code alone for this
// variant (and still answer 404 when no progress exists); if it instead
// requires tenantId, this call fails closed (400 -> unavailable) and the
// wizard keeps its uniform rejection. Coordinator: align the server task
// with this variant or drop the by-code resume entry before enabling.
//
// Feature 14 stays DISABLED BY DEFAULT: this type is not registered anywhere
// and is reachable only when the coordinator composes the wizard with
// ServerPilot:FirstSetupEnabled=true and the matching server gate.

using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;

namespace Pencil2.App.Services.Pilot;

/// <summary>
/// Wire shape of one school's first-setup progress: exactly the fields of
/// <see cref="FirstSetupProgress"/>, with steps as enum names. Carries no
/// secret (no invitation token, no password, no session): document-identity
/// text, the chosen school year/cycles, team full/user names with their
/// operation ids, and the recorded operation ids.
/// </summary>
public sealed record FirstSetupProgressWire(
    Guid TenantId,
    string LoginCode,
    string CurrentStep,
    IReadOnlyList<string> CompletedSteps,
    IReadOnlyList<string> RecordedOperationIds,
    bool ImportDeferred,
    IReadOnlyList<FirstSetupProgressWireTeamMember> TeamMembers,
    string DocumentAcademy,
    string DocumentDirectorate,
    string DocumentSchoolName,
    string DocumentCommune,
    string DocumentDirectorName,
    string CurrentSchoolYear,
    IReadOnlyList<string> SelectedCycleCodes,
    DateTimeOffset UpdatedAtUtc);

/// <summary>One recorded team member on the wire. No password by construction (see <see cref="FirstSetupTeamMember"/>).</summary>
public sealed record FirstSetupProgressWireTeamMember(string FullName, string UserName, string Role, string OperationId);

/// <summary>
/// Raised when the required progress endpoint is unreachable, answers an
/// unexpected status, or returns an unreadable/invalid payload. The message
/// is fixed: it never carries a server body, URL detail or any secret. The
/// wizard maps it to its uniform Arabic save/resume rejection and does not
/// advance.
/// </summary>
public sealed class FirstSetupProgressStoreUnavailableException : Exception
{
    public FirstSetupProgressStoreUnavailableException()
        : base("تعذر الوصول إلى مخزن تقدم الإعداد.")
    {
    }

    public static string Code => "FIRST_SETUP_PROGRESS_UNAVAILABLE";
}

/// <summary>
/// HTTP <see cref="IFirstSetupProgressStore"/> over the pilot transport, for
/// the REQUIRED server point documented at the top of this file. The pin rule
/// is enforced on the client before and after the network: the requested /
/// saved tenant id + normalized login code must match what the server echoes
/// back, a foreign or malformed payload is rejected as
/// <see cref="FirstSetupProgressStoreMismatchException"/> /
/// <see cref="FirstSetupProgressStoreUnavailableException"/> and is never
/// returned to the caller as usable progress. Invalid requested codes return
/// "no progress" without any network call, so no school database can be
/// probed without a routable code. Failure bodies are discarded unread
/// except the stable 409 error code used for the mismatch/conflict split.
/// Since wave 10 the store also tracks the last observed ETag revision per
/// pin and sends it as <c>If-Match</c> on PUT, and sends
/// <c>X-Session-Token</c> when the optional session-token provider returns
/// a token for the request's school.
/// </summary>
public sealed class FirstSetupProgressHttpStore : IFirstSetupProgressStore, IDisposable
{
    /// <summary>Required (not yet server-mapped) progress resource. See the file header for the full required contract.</summary>
    public const string RequiredProgressPath = "api/v1/auth/invitations/first-setup/progress";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ServerPilotOptions _options;
    private readonly Uri _baseUri;
    private readonly Func<Uri, HttpClient>? _httpClientFactory;
    private readonly Func<string, string?>? _sessionTokenProvider;
    private readonly Dictionary<(Guid TenantId, string LoginCode), long> _revisions = [];
    private readonly Lock _sync = new();
    private HttpClient? _httpClient;
    private bool _disposed;

    /// <summary>
    /// Creates the store. <paramref name="sessionTokenProvider"/> (wave 10,
    /// optional) receives the request's normalized login code and returns the
    /// current session token <b>for that school</b>, or <see langword="null"/>
    /// when no session exists (before first sign-in, or for another school).
    /// The coordinator composes it from the pilot session snapshot
    /// (identity + token captured together); this store sends the returned
    /// token as <c>X-Session-Token</c> and never retains or logs it. Absent a
    /// provider no token is sent and the server's activation-proof tier
    /// applies, exactly as before.
    /// </summary>
    public FirstSetupProgressHttpStore(
        ServerPilotOptions options,
        Uri serverBaseUri,
        Func<string, string?>? sessionTokenProvider = null)
        : this(options, serverBaseUri, httpClientFactory: null, sessionTokenProvider)
    {
    }

    internal FirstSetupProgressHttpStore(
        ServerPilotOptions options,
        Uri serverBaseUri,
        Func<Uri, HttpClient>? httpClientFactory,
        Func<string, string?>? sessionTokenProvider = null)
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
        _sessionTokenProvider = sessionTokenProvider;
    }

    public async Task<FirstSetupProgress?> LoadAsync(Guid tenantId, string loginCode, CancellationToken ct = default)
    {
        if (tenantId == Guid.Empty)
        {
            return null;
        }

        string? normalized = TryNormalize(loginCode);
        if (normalized is null)
        {
            return null; // No routable code: no network call, no school probe.
        }

        using HttpRequestMessage message = new(
            HttpMethod.Get,
            new Uri($"{RequiredProgressPath}?tenantId={tenantId:D}", UriKind.Relative));
        AttachHeaders(message, normalized);

        HttpResponseMessage response;
        try
        {
            response = await GetClient().SendAsync(message, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                // Revision 0 is now known for this pin: the first PUT sends
                // If-Match "v0", so a second creator conflicts instead of
                // silently overwriting the first creator's row.
                TrackRevision(tenantId, normalized, 0);
                return null; // No progress stored for this school yet.
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                await ThrowForConflictAsync(response, tenantId, ct).ConfigureAwait(false);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new FirstSetupProgressStoreUnavailableException();
            }

            FirstSetupProgressWire? wire = await ReadWireAsync(response, ct).ConfigureAwait(false);
            EnsureMatches(wire, tenantId, normalized);
            TrackRevisionFromETag(response, tenantId, normalized);
            return ToProgress(wire!);
        }
    }

    /// <summary>
    /// By-code load for the pre-sign-in interruption (see the wave-9 note in
    /// the file header): same GET path and pinned-code headers as
    /// <see cref="LoadAsync"/> but no tenantId query, because the tenant id
    /// from the lost preview is not known locally. The returned wire must
    /// carry exactly the requested normalized code and a non-empty tenant
    /// id, which becomes the caller's pin; anything else fails closed.
    /// </summary>
    public async Task<FirstSetupProgress?> LoadByLoginCodeAsync(string loginCode, CancellationToken ct = default)
    {
        string? normalized = TryNormalize(loginCode);
        if (normalized is null)
        {
            return null; // No routable code: no network call, no school probe.
        }

        using HttpRequestMessage message = new(HttpMethod.Get, new Uri(RequiredProgressPath, UriKind.Relative));
        AttachHeaders(message, normalized);

        HttpResponseMessage response;
        try
        {
            response = await GetClient().SendAsync(message, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null; // No progress stored for this school yet.
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                await ThrowForConflictAsync(response, Guid.Empty, ct).ConfigureAwait(false);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new FirstSetupProgressStoreUnavailableException();
            }

            FirstSetupProgressWire? wire = await ReadWireAsync(response, ct).ConfigureAwait(false);
            if (wire is null || wire.TenantId == Guid.Empty)
            {
                throw new FirstSetupProgressStoreUnavailableException();
            }

            string? wireCode = string.IsNullOrWhiteSpace(wire.LoginCode) ? null : TryNormalize(wire.LoginCode);
            if (!string.Equals(wireCode, normalized, StringComparison.Ordinal))
            {
                throw new FirstSetupProgressStoreMismatchException(wire.TenantId);
            }

            TrackRevisionFromETag(response, wire.TenantId, normalized);
            return ToProgress(wire);
        }
    }

    public async Task<FirstSetupProgress> SaveAsync(FirstSetupProgress progress, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        string normalized;
        try
        {
            normalized = LoginCode.Normalize(progress.LoginCode);
        }
        catch (ArgumentException)
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }

        using HttpRequestMessage message = new(
            HttpMethod.Put,
            new Uri(RequiredProgressPath, UriKind.Relative))
        {
            Content = JsonContent.Create(ToWire(progress, normalized), options: JsonOptions),
        };
        AttachHeaders(message, normalized);
        if (TryGetTrackedRevision(progress.TenantId, normalized, out long trackedRevision))
        {
            message.Headers.TryAddWithoutValidation(
                "If-Match",
                $"\"v{trackedRevision.ToString(CultureInfo.InvariantCulture)}\"");
        }

        HttpResponseMessage response;
        try
        {
            response = await GetClient().SendAsync(message, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransportFailure(ex, ct))
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                // Distinct 409 mapping by server code: pin mismatch vs
                // optimistic-concurrency conflict. Either way the stored row
                // stands and this client's edit is NOT saved — the conflict
                // exception keeps it visible to the wizard, which preserves
                // the local edits instead of advancing.
                await ThrowForConflictAsync(response, progress.TenantId, ct).ConfigureAwait(false);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new FirstSetupProgressStoreUnavailableException();
            }

            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return progress; // Tolerated: the required contract answers 200 with the stored wire.
            }

            FirstSetupProgressWire? wire = await ReadWireAsync(response, ct).ConfigureAwait(false);
            EnsureMatches(wire, progress.TenantId, normalized);
            TrackRevisionFromETag(response, progress.TenantId, normalized);
            return ToProgress(wire!);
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

    private void AttachHeaders(HttpRequestMessage message, string normalizedLoginCode)
    {
        message.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, normalizedLoginCode);
        message.Headers.TryAddWithoutValidation(
            Pencil2HttpHeaders.AppVersion,
            _options.EffectiveClientAppVersion);
        string? sessionToken = TryGetSessionToken(normalizedLoginCode);
        if (!string.IsNullOrWhiteSpace(sessionToken))
        {
            message.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.SessionToken, sessionToken.Trim());
        }
    }

    private string? TryGetSessionToken(string normalizedLoginCode)
    {
        if (_sessionTokenProvider is null)
        {
            return null;
        }

        try
        {
            return _sessionTokenProvider(normalizedLoginCode);
        }
        catch (Exception)
        {
            // Provider contract: return null when no session is available for
            // this school. A throwing provider (e.g. a signed-out session
            // accessor) is treated the same — never crash the pre-sign-in
            // activation-tier save and never send a partial token.
            return null;
        }
    }

    private void TrackRevision(Guid tenantId, string normalizedLoginCode, long revision)
    {
        lock (_sync)
        {
            _revisions[(tenantId, normalizedLoginCode)] = revision;
        }
    }

    private void TrackRevisionFromETag(HttpResponseMessage response, Guid tenantId, string normalizedLoginCode)
    {
        if (ParseRevision(response.Headers.ETag?.Tag) is { } revision)
        {
            TrackRevision(tenantId, normalizedLoginCode, revision);
        }
    }

    private bool TryGetTrackedRevision(Guid tenantId, string normalizedLoginCode, out long revision)
    {
        lock (_sync)
        {
            return _revisions.TryGetValue((tenantId, normalizedLoginCode), out revision);
        }
    }

    private static long? ParseRevision(string? etagTag)
    {
        if (string.IsNullOrWhiteSpace(etagTag))
        {
            return null;
        }

        string value = etagTag.Trim();
        if (value.StartsWith("W/", StringComparison.Ordinal))
        {
            value = value[2..].Trim();
        }

        value = value.Trim('"');
        if (value.StartsWith('v'))
        {
            value = value[1..];
        }

        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            && revision >= 0
                ? revision
                : null;
    }

    /// <summary>
    /// Maps an HTTP 409 response by its stable server error code. The body
    /// message is discarded unread (only the code token is interpreted);
    /// <c>FIRST_SETUP_SCHOOL_MISMATCH</c> stays a pin mismatch, while
    /// <c>FIRST_SETUP_PROGRESS_CONFLICT</c> and any other or unreadable 409
    /// from this endpoint become a distinct optimistic-concurrency conflict
    /// (this endpoint has no other 409 outcome). Always throws.
    /// </summary>
    private static async Task ThrowForConflictAsync(HttpResponseMessage response, Guid tenantId, CancellationToken ct)
    {
        string? code = await ReadErrorCodeAsync(response, ct).ConfigureAwait(false);
        if (string.Equals(code, "FIRST_SETUP_SCHOOL_MISMATCH", StringComparison.Ordinal))
        {
            throw new FirstSetupProgressStoreMismatchException(tenantId);
        }

        throw new FirstSetupProgressStoreConflictException(tenantId);
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // The real server serializes web-default camelCase ("code"); test
            // doubles may serialize default PascalCase ("Code"). Accept both.
            foreach (string name in new[] { "code", "Code" })
            {
                if (document.RootElement.TryGetProperty(name, out JsonElement value)
                    && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<FirstSetupProgressWire?> ReadWireAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<FirstSetupProgressWire>(JsonOptions, ct)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }
    }

    private static void EnsureMatches(FirstSetupProgressWire? wire, Guid tenantId, string normalizedLoginCode)
    {
        if (wire is null)
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }

        string? wireCode = string.IsNullOrWhiteSpace(wire.LoginCode) ? null : TryNormalize(wire.LoginCode);
        if (wire.TenantId != tenantId
            || !string.Equals(wireCode, normalizedLoginCode, StringComparison.Ordinal))
        {
            throw new FirstSetupProgressStoreMismatchException(tenantId);
        }
    }

    private static FirstSetupProgressWire ToWire(FirstSetupProgress progress, string normalizedLoginCode) => new(
        progress.TenantId,
        normalizedLoginCode,
        progress.CurrentStep.ToString(),
        progress.CompletedSteps.Select(static step => step.ToString()).ToArray(),
        progress.RecordedOperationIds.ToArray(),
        progress.ImportDeferred,
        progress.TeamMembers
            .Select(member => new FirstSetupProgressWireTeamMember(
                member.FullName, member.UserName, member.Role, member.OperationId))
            .ToArray(),
        progress.DocumentAcademy,
        progress.DocumentDirectorate,
        InvitationConstants.NormalizeOptionalDocumentSchoolName(progress.DocumentSchoolName) ?? string.Empty,
        progress.DocumentCommune,
        progress.DocumentDirectorName,
        progress.CurrentSchoolYear,
        progress.SelectedCycleCodes.ToArray(),
        progress.UpdatedAtUtc);

    private static FirstSetupProgress ToProgress(FirstSetupProgressWire wire)
    {
        // Fail closed on any step name this client does not know: partial or
        // foreign progress must never be applied by the wizard.
        FirstSetupProgress progress = new(
            wire.TenantId,
            wire.LoginCode,
            ParseStep(wire.CurrentStep),
            (wire.CompletedSteps ?? []).Select(ParseStep).ToArray(),
            wire.RecordedOperationIds ?? [],
            wire.ImportDeferred,
            (wire.TeamMembers ?? [])
                .Select(member => new FirstSetupTeamMember(
                    member.FullName ?? string.Empty,
                    member.UserName ?? string.Empty,
                    member.Role ?? string.Empty,
                    member.OperationId ?? string.Empty))
                .ToArray(),
            wire.UpdatedAtUtc);
        return progress with
        {
            DocumentAcademy = wire.DocumentAcademy ?? string.Empty,
            DocumentDirectorate = wire.DocumentDirectorate ?? string.Empty,
            DocumentSchoolName = InvitationConstants.NormalizeOptionalDocumentSchoolName(wire.DocumentSchoolName) ?? string.Empty,
            DocumentCommune = wire.DocumentCommune ?? string.Empty,
            DocumentDirectorName = wire.DocumentDirectorName ?? string.Empty,
            CurrentSchoolYear = wire.CurrentSchoolYear ?? string.Empty,
            SelectedCycleCodes = (wire.SelectedCycleCodes ?? [])
                .Select(static code => (code ?? string.Empty).Trim())
                .Where(static code => code.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
        };
    }

    private static FirstSetupStep ParseStep(string? name)
    {
        if (name is null
            || !Enum.TryParse<FirstSetupStep>(name, ignoreCase: false, out FirstSetupStep step)
            || !Enum.IsDefined(step))
        {
            throw new FirstSetupProgressStoreUnavailableException();
        }

        return step;
    }

    private static bool IsTransportFailure(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException
        || ex is TaskCanceledException && !ct.IsCancellationRequested;

    private static string? TryNormalize(string? loginCode)
    {
        try
        {
            return string.IsNullOrWhiteSpace(loginCode) ? null : LoginCode.Normalize(loginCode);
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
