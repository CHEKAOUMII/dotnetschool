using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.DirectorLicensing;
using Pencil2.Server.Realtime;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy;

/// <summary>Live-authorization seam for one office-watch tick (page capability plus live account state).</summary>
public interface IOfficeWatchLiveAuthorization
{
    Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct);
}

/// <summary>
/// One revalidation tick of an office subscription. In tenant mode every tick
/// re-reads the registry live (zero grace, no cached decision): it resolves the
/// pinned tenant by id, refuses a changed access generation or destination,
/// enters that tenant's operation scope, validates the opaque session inside
/// that tenant's own database (so a session issued by another school is simply
/// unknown there, T24), re-checks the live account and page capability, and only
/// then reads the revision fingerprint from the same scoped connection. Any
/// routing, suspension, credential or verification failure ends the stream with
/// the generic watch denial; the client must subscribe anew after re-login
/// (T17/T19). Without a tenant router the gate preserves the original
/// single-school behavior exactly (no school header required, no fallback
/// destination involved).
/// </summary>
public sealed class OfficeWatchGate
{
    private const string DeniedMessage = "Office watch access expired.";

    private readonly IOpaqueSessionStore _sessions;
    private readonly IDbContextFactory<Pencil2DbContext> _database;
    private readonly OfficeRevisionReader _revisions;
    private readonly ITenantOfficeWatchRouter? _tenantRouter;
    private readonly TenantOperationScope? _tenantScope;
    private readonly IOfficeWatchLiveAuthorization? _liveAuthorization;
    private readonly Func<OfficeWatch, string, string, CancellationToken, Task<string>>? _revisionReader;
    private readonly ISchoolSessionAssignmentValidator? _assignmentValidator;

    public OfficeWatchGate(
        IOpaqueSessionStore sessions,
        IDbContextFactory<Pencil2DbContext> database,
        OfficeRevisionReader revisions,
        ITenantOfficeWatchRouter? tenantRouter = null,
        TenantOperationScope? tenantScope = null,
        IOfficeWatchLiveAuthorization? liveAuthorization = null,
        Func<OfficeWatch, string, string, CancellationToken, Task<string>>? revisionReader = null,
        ISchoolSessionAssignmentValidator? assignmentValidator = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _revisions = revisions ?? throw new ArgumentNullException(nameof(revisions));
        _tenantRouter = tenantRouter;
        _tenantScope = tenantScope;
        _liveAuthorization = liveAuthorization;
        _revisionReader = revisionReader;
        // Optional stage-11 seam: absent (every legacy host) preserves the
        // original gate exactly. The hub composition passes the validator
        // when director licensing is wired (parent integration hook).
        _assignmentValidator = assignmentValidator;
    }

    /// <summary>
    /// Validates the pinned tenant (tenant mode) or the single school (single
    /// mode) and returns the current revision fingerprint plus the pin to carry
    /// into the next tick. Throws a generic <see cref="HubException"/> whenever
    /// access is no longer live; cancellation of the stream itself propagates.
    /// </summary>
    public async Task<(string Revision, TenantOfficeWatchPin? Pin)> TickAsync(
        OfficeWatch target,
        string token,
        string cycle,
        string page,
        string year,
        string? loginCodeNormalized,
        TenantOfficeWatchPin? pinned,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycle);
        ArgumentException.ThrowIfNullOrWhiteSpace(page);
        ArgumentException.ThrowIfNullOrWhiteSpace(year);

        if (_tenantRouter is null)
        {
            await RequireLiveAsync(token, cycle, page, ct).ConfigureAwait(false);
            return (await ReadRevisionAsync(target, year, cycle, ct).ConfigureAwait(false), null);
        }

        // Budget for an in-flight tick and the next registry check within the
        // synthetic five-second closure target. Bound the wait even if a driver
        // takes longer to unwind cancellation. Never publish a late revision.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var result = await TenantTickAsync(_tenantRouter, target, token, cycle, page, year,
                loginCodeNormalized, pinned, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new HubException(DeniedMessage);
        }
    }

    private async Task<(string Revision, TenantOfficeWatchPin Pin)> TenantTickAsync(
        ITenantOfficeWatchRouter router, OfficeWatch target, string token, string cycle,
        string page, string year, string? loginCodeNormalized, TenantOfficeWatchPin? pinned,
        CancellationToken ct)
    {
        // Fail closed on a miscomposed tenant host: routing without the operation
        // scope must never fall back to the single-school factories (T01/T19).
        TenantOperationScope tenantScope = _tenantScope
            ?? throw new HubException(DeniedMessage);

        TenantDestination destination;
        TenantOfficeWatchPin pin;
        try
        {
            if (pinned is null)
            {
                string normalizedLoginCode = RequireLoginCode(loginCodeNormalized);
                destination = await router.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
                pin = TenantOfficeWatchPin.FromDestination(destination, normalizedLoginCode);
            }
            else
            {
                destination = await router.ResolveAsync(pinned.TenantId, ct).ConfigureAwait(false);
                pin = pinned;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRoutingFailure(ex))
        {
            throw new HubException(DeniedMessage);
        }

        if (pinned is not null && !pinned.Matches(destination))
        {
            if (!destination.IsSharedSource)
            {
                await DisposeQuietlyAsync(destination.DataSource).ConfigureAwait(false);
            }

            throw new HubException(DeniedMessage);
        }

        try
        {
            using var operation = tenantScope.Enter(destination, ct);
            await RequireLiveAsync(token, cycle, page, ct, destination.TenantId, destination.AccessGeneration)
                .ConfigureAwait(false);
            string revision = await ReadRevisionAsync(target, year, cycle, ct).ConfigureAwait(false);
            return (revision, pin);
        }
        catch (HubException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Registry/scope/session-store failures inside a tenant tick end the
            // stream generically; details (which may name another tenant's
            // infrastructure) never reach the subscribing client.
            throw new HubException(DeniedMessage);
        }
        finally
        {
            if (!destination.IsSharedSource)
            {
                await DisposeQuietlyAsync(destination.DataSource).ConfigureAwait(false);
            }
        }
    }

    private async Task RequireLiveAsync(
        string token, string cycle, string page, CancellationToken ct,
        Guid? tenantId = null, long? accessGeneration = null)
    {
        OpaqueSessionRecord? session = await _sessions.ValidateWithoutTouchAsync(token, ct).ConfigureAwait(false);
        if (session is null)
        {
            throw new HubException(DeniedMessage);
        }

        bool live = _liveAuthorization is not null
            ? await _liveAuthorization.IsLiveAsync(session, cycle, page, ct).ConfigureAwait(false)
            : await IsLiveAsync(session, cycle, page, ct).ConfigureAwait(false);
        if (!live)
        {
            throw new HubException(DeniedMessage);
        }

        // Stage 11: every tenant tick (at most the hub's periodic interval,
        // with no grace and no cached catalogue decision) also re-checks the
        // director assignment live. Legacy/Shadow tenants pass through; an
        // ended/stale assignment, a frozen tenant or an unverifiable
        // registry ends the stream generically within one tick. An expired
        // licence keeps the read-shaped watch alive (reads stay permitted).
        if (_assignmentValidator is not null && tenantId is { } scopedTenant && accessGeneration is { } scopedGeneration)
        {
            SchoolSessionDecision decision = await _assignmentValidator.ValidateAsync(
                session, scopedTenant, scopedGeneration, ct).ConfigureAwait(false);
            if (decision.Kind is SchoolSessionDecisionKind.Denied
                or SchoolSessionDecisionKind.NotFound
                or SchoolSessionDecisionKind.Unavailable)
            {
                throw new HubException(DeniedMessage);
            }
        }
    }

    private async Task<bool> IsLiveAsync(OpaqueSessionRecord session, string cycle, string page, CancellationToken ct)
    {
        ServerContextMiddleware.LiveAuthorization live =
            await ServerContextMiddleware.RefreshLiveAuthorizationAsync(_database, session, ct).ConfigureAwait(false);
        return live.Session is { } user
            && user.AllowedCycles.Contains(cycle, StringComparer.Ordinal)
            && RoleCapabilities.CanViewPage(user.Role, page);
    }

    private Task<string> ReadRevisionAsync(OfficeWatch target, string year, string cycle, CancellationToken ct) =>
        _revisionReader is not null
            ? _revisionReader(target, year, cycle, ct)
            : _revisions.ReadAsync(target, year, cycle, ct);

    private static string RequireLoginCode(string? loginCodeNormalized)
    {
        if (string.IsNullOrWhiteSpace(loginCodeNormalized))
        {
            throw new HubException(DeniedMessage);
        }

        try
        {
            return LoginCode.Normalize(loginCodeNormalized);
        }
        catch (ArgumentException)
        {
            throw new HubException(DeniedMessage);
        }
    }

    private static bool IsRoutingFailure(Exception exception) =>
        exception is TenantNotFoundException
            or TenantNotActiveException
            or TenantRegistryUnavailableException
            or TenantCredentialResolutionException
            or TenantDestinationVerificationException;

    private static async Task DisposeQuietlyAsync(Npgsql.NpgsqlDataSource dataSource)
    {
        try
        {
            await dataSource.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal on a denial path must never mask the denial itself.
        }
    }

    /// <summary>Production adapter over the live fail-closed tenant router.</summary>
    internal sealed class TenantRouterAdapter(TenantRouter router) : ITenantOfficeWatchRouter
    {
        public Task<TenantDestination> ResolveAsync(string loginCode, CancellationToken ct = default) =>
            router.ResolveAsync(loginCode, ct);

        public Task<TenantDestination> ResolveAsync(Guid tenantId, CancellationToken ct = default) =>
            router.ResolveAsync(tenantId, ct);
    }
}
