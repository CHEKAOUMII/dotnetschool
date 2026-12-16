using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Security;

namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// An authenticated school identity as approved by an
/// <see cref="IFirstSetupProgressAuthorizer"/>. The store re-verifies inside
/// the target school database that this user is still an enabled
/// <c>directeur</c> before any read/write is allowed.
/// </summary>
public sealed record FirstSetupProgressPrincipal(long UserId, string UserName, string Role)
{
    /// <summary>
    /// Tenant the approved session was issued for, when the authorizer knows
    /// it. Wave-10 bound-session mode (<see cref="FirstSetupProgressOptions.SessionBindingEnabled"/>)
    /// requires this to equal the resolved destination tenant exactly (a
    /// missing binding is rejected); the legacy wave-9 session tier ignores
    /// it, so existing authorizers keep their behaviour literally.
    /// </summary>
    public Guid? TenantId { get; init; }
}

/// <summary>Context handed to a session authorizer. The session token is passed for validation only and must never be logged.</summary>
public sealed record FirstSetupProgressAuthorizationContext(
    Guid TenantId,
    string LoginCodeNormalized,
    InvitationTenantDestination Destination,
    bool IsWrite,
    string? SessionToken,
    IReadOnlyList<string> RecordedOperationIds);

/// <summary>
/// Optional session tier for the progress endpoints. When an authorizer is
/// registered by the host composition, a session token is REQUIRED for every
/// progress read (of an existing row) and write, and the authorizer must
/// approve it; the activation-marker tier then no longer applies. When no
/// authorizer is registered, the store falls back to the activation-bound
/// tier (see <see cref="DbFirstSetupProgressStore"/>), which matches the
/// current desktop client that sends no session token to this pre-session
/// endpoint. Registering an authorizer without teaching the client to send
/// <c>X-Session-Token</c> therefore fails closed (403), never open. Wave-10
/// exception: with <see cref="FirstSetupProgressOptions.SessionBindingEnabled"/>
/// explicitly true, a token-less call keeps the activation-proof tier and a
/// presented token is strict (bound to this tenant, no fallback); see
/// <see cref="DbFirstSetupProgressStore"/>.
/// </summary>
public interface IFirstSetupProgressAuthorizer
{
    Task<FirstSetupProgressPrincipal?> AuthorizeAsync(
        FirstSetupProgressAuthorizationContext context, CancellationToken ct);
}

/// <summary>
/// Production session authorizer for the progress endpoints (wave 10): validates
/// the presented opaque token through the host's
/// <see cref="IOpaqueSessionStore"/> <b>without touching</b> its sliding expiry
/// (this pre-session endpoint must never extend a session's life; ordinary
/// authenticated activity touches through the normal pipeline), then requires
/// the session to be bound to the exact destination tenant and to carry the
/// <c>directeur</c> role. The store additionally re-verifies inside the target
/// school database that the account is still an enabled directeur, so a
/// session for another account (or a since-disabled directeur) is rejected
/// even when the token itself is valid. Unknown, revoked, expired and
/// foreign-bound tokens all return <see langword="null"/>; any session-store
/// failure (including a tenant-bound store used outside an entered tenant
/// operation) also fails closed as <see langword="null"/> rather than throwing
/// or falling back. The token is never logged.
/// </summary>
/// <remarks>
/// Composition note for the coordinator: in hosts whose
/// <see cref="IOpaqueSessionStore"/> is tenant-operation-bound
/// (<c>AddTenantSchoolPersistence</c>), validation requires an entered
/// <c>TenantOperationScope</c>; this endpoint resolves its invitation
/// destination without entering one, so such a host must compose this
/// authorizer with a session store that can validate for the resolved
/// destination (or enter the operation around the progress call) — until
/// then the bound-session tier fails closed 403 for presented tokens and the
/// activation-proof tier remains the working pre-sign-in path.
/// </remarks>
public sealed class OpaqueSessionFirstSetupProgressAuthorizer : IFirstSetupProgressAuthorizer
{
    private readonly IOpaqueSessionStore _sessions;

    public OpaqueSessionFirstSetupProgressAuthorizer(IOpaqueSessionStore sessions) =>
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));

    public async Task<FirstSetupProgressPrincipal?> AuthorizeAsync(
        FirstSetupProgressAuthorizationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(context.SessionToken))
        {
            return null;
        }

        OpaqueSessionRecord? session;
        try
        {
            session = await _sessions.ValidateWithoutTouchAsync(
                context.SessionToken.Trim(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Fail closed: an unavailable or mis-composed session store must
            // never approve progress access. No token or store detail is logged.
            return null;
        }

        if (session is null
            || session.TenantId != context.TenantId
            || !string.Equals(
                Roles.Normalize(session.Role), Roles.Directeur, StringComparison.Ordinal))
        {
            return null;
        }

        return new FirstSetupProgressPrincipal(session.UserId, session.UserName, Roles.Directeur)
        {
            TenantId = session.TenantId,
        };
    }
}

/// <summary>Expected revision carried by a PUT (parsed from <c>If-Match</c> by the endpoints).</summary>
public readonly record struct FirstSetupProgressExpectedRevision(bool HasValue, bool RequireExists, long Revision)
{
    public static FirstSetupProgressExpectedRevision None => new(HasValue: false, RequireExists: false, Revision: 0);

    public static FirstSetupProgressExpectedRevision Star => new(HasValue: true, RequireExists: true, Revision: 0);

    public static FirstSetupProgressExpectedRevision Exact(long revision) =>
        new(HasValue: true, RequireExists: false, Revision: revision);
}

/// <summary>Outcome of a progress load/save. HTTP mapping lives in the endpoints.</summary>
public enum FirstSetupProgressOutcome
{
    Found,
    Saved,
    NotFound,
    SchoolMismatch,
    Conflict,
    Forbidden,
    Invalid,
    Unavailable,
}

/// <summary>Store result: the canonical stored wire and its monotonic revision when applicable.</summary>
public sealed record FirstSetupProgressResult(
    FirstSetupProgressOutcome Outcome,
    FirstSetupProgressWire? Progress = null,
    long Revision = 0);

/// <summary>
/// Persistence seam for first-setup progress. Implementations resolve the
/// school solely from the normalized login code, verify the tenant pin
/// (requested tenant id + login code) against that school, and load/save
/// exactly one progress row inside that school's own database.
/// </summary>
public interface IFirstSetupProgressCutoverGuard
{
    Task<bool> IsClosedByCutoverAsync(
        string normalizedLoginCode,
        Guid? tenantId,
        long? ownerUserId,
        CancellationToken ct);
}

public interface IFirstSetupProgressStore
{
    Task<FirstSetupProgressResult> LoadAsync(
        string normalizedLoginCode, Guid tenantId, string? sessionToken, CancellationToken ct);

    Task<FirstSetupProgressResult> SaveAsync(
        string normalizedLoginCode, FirstSetupProgressWire wire,
        FirstSetupProgressExpectedRevision expectedRevision, string? sessionToken, CancellationToken ct);
}

/// <summary>
/// Durable first-setup progress store inside the TARGET school database.
/// </summary>
/// <remarks>
/// <para>
/// Storage: the canonical wire JSON, a monotonic revision and the owner user
/// id live in the school database's existing settings table under
/// <c>first_setup.progress</c> keys — the same key/value mechanism the
/// activation flow already uses for its school-effect markers. No schema or
/// EF snapshot change is needed, the row is covered by the school's own
/// backup/restore, and no other school's database is ever touched: the
/// destination comes only from <see cref="IInvitationTenantDestinationResolver"/>
/// (registry routing by normalized login code + verified school identity +
/// exact migration set), never from client-supplied data.
/// </para>
/// <para>
/// Identity isolation (per-school pin, per-user permission): the tenant id
/// and normalized login code of every request must match the resolved
/// destination, and the stored row's pin must match too, otherwise
/// <see cref="FirstSetupProgressOutcome.SchoolMismatch"/> and the stored row
/// stands unchanged. Writes additionally require the activated-directeur
/// proof: by default the payload's recorded operation ids must contain the
/// activation operation id stored in this school at activation time
/// (<c>first_directeur.operation_id:{userId}</c> of an enabled directeur) —
/// the wizard records exactly that id before its first save. When the host
/// registers an <see cref="IFirstSetupProgressAuthorizer"/>, a valid approved
/// session for an enabled directeur of this same school is required instead
/// (this also covers a directeur handover mid-setup). The owner user id is
/// recorded with every revision. Wave-10 bound-session mode
/// (<see cref="FirstSetupProgressOptions.SessionBindingEnabled"/>, absent =
/// false = the preceding paragraph literally) chooses the tier per request:
/// no token keeps the activation-proof tier above, while a presented token
/// is strict — approved for this exact tenant
/// (<see cref="FirstSetupProgressPrincipal.TenantId"/> must match) and an
/// enabled directeur of this school — with no fallback to the activation
/// proof when the token is rejected for any reason.
/// </para>
/// <para>
/// Concurrency: writes run in a READ COMMITTED transaction that takes the
/// account advisory lock (the activation-flow precedent) before any read,
/// so concurrent writers serialize per school and each writer re-reads the
/// latest committed revision after acquiring the lock. (SERIALIZABLE was
/// tried first and rejected by measurement: its snapshot predates the lock
/// wait, so concurrent writers read stale revisions and failed on save.)
/// Optimistic concurrency uses the monotonic revision:
/// callers may send <c>If-Match: "v{revision}"</c> (see endpoints); a stale
/// expectation is <see cref="FirstSetupProgressOutcome.Conflict"/> with the
/// stored row unchanged. Since wave 10 the desktop
/// <c>FirstSetupProgressHttpStore</c> tracks the last ETag it observed (from
/// GET or PUT, revision 0 after an empty GET) and sends it as If-Match on
/// PUT; a client that sends none keeps the serialized last-write-wins
/// behaviour under the lock — pin- and permission-safe, but not
/// optimistic-checked.
/// </para>
/// <para>
/// Fail closed everywhere: unknown destinations, corrupt stored payloads,
/// malformed revisions and database failures surface as
/// <see cref="FirstSetupProgressOutcome.Unavailable"/> without details; no
/// fallback to memory, local files or another school exists.
/// </para>
/// </remarks>
public sealed class DbFirstSetupProgressStore(
    IInvitationTenantDestinationResolver? resolver,
    TimeProvider clock,
    IFirstSetupProgressAuthorizer? authorizer = null,
    FirstSetupProgressOptions? options = null,
    IFirstSetupProgressCutoverGuard? cutoverGuard = null) : IFirstSetupProgressStore
{
    internal const string PayloadSettingKey = "first_setup.progress";
    internal const string RevisionSettingKey = "first_setup.progress.revision";
    internal const string OwnerSettingKey = "first_setup.progress.owner_user_id";

    // Same marker format the invitation activation adapter writes into the
    // school settings at activation time (parity documented there).
    private const string ActivationMarkerPrefix = "first_directeur.operation_id:";
    private const string AuditReason = "first-setup-progress-saved";

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    // Null resolver (host enabled the feature without wiring the limited
    // invitation destination) fails closed as Unavailable on every call.
    private readonly IInvitationTenantDestinationResolver? _resolver = resolver;
    private readonly TimeProvider _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    private readonly IFirstSetupProgressAuthorizer? _authorizer = authorizer;
    private readonly IFirstSetupProgressCutoverGuard? _cutoverGuard = cutoverGuard;

    // Wave-10 bound-session switch. Absent options (direct construction in
    // older compositions/tests) mean false: the wave-9 tier selection below
    // is preserved literally in that case.
    private readonly bool _sessionBindingEnabled = options?.SessionBindingEnabled ?? false;

    public async Task<FirstSetupProgressResult> LoadAsync(
        string normalizedLoginCode, Guid tenantId, string? sessionToken, CancellationToken ct)
    {
        if (_resolver is null)
        {
            return Unavailable();
        }

        InvitationTenantDestination? destination =
            await _resolver.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
        if (destination is null)
        {
            return Unavailable();
        }

        if (_cutoverGuard is not null
            && await _cutoverGuard.IsClosedByCutoverAsync(
                destination.LoginCodeNormalized,
                destination.TenantId,
                ownerUserId: null,
                ct).ConfigureAwait(false))
        {
            return Forbidden();
        }

        // Wave-9 by-code variant: Guid.Empty means the caller knows only the
        // login code (pre-sign-in resume); the header-resolved destination
        // is then the pin, and the stored row is still verified against it
        // below. A non-empty tenantId must match exactly, as before.
        if (tenantId != Guid.Empty && destination.TenantId != tenantId)
        {
            return Mismatch();
        }

        try
        {
            await using Pencil2DbContext db =
                await destination.SchoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using IDbContextTransaction transaction =
                await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false);

            // Wave-10 tier selection. Binding disabled/absent = wave 9
            // literally (registered authorizer => session tier for every
            // call; otherwise activation tier). Binding enabled chooses per
            // request: a presented token is strict session tier with no
            // fallback, no token keeps the activation tier (pre-sign-in).
            bool useSessionTier = _sessionBindingEnabled
                ? !string.IsNullOrWhiteSpace(sessionToken)
                : _authorizer is not null;
            long? principalUserId = null;
            if (useSessionTier)
            {
                FirstSetupProgressPrincipal? principal = await AuthorizeAsync(
                    destination, isWrite: false, sessionToken, [], ct).ConfigureAwait(false);
                if (principal is null
                    || (_sessionBindingEnabled && principal.TenantId != destination.TenantId)
                    || await FindEnabledDirecteurAsync(db, principal.UserId, ct).ConfigureAwait(false) is null)
                {
                    return Forbidden();
                }

                principalUserId = principal.UserId;
                if (_cutoverGuard is not null
                    && await _cutoverGuard.IsClosedByCutoverAsync(
                        destination.LoginCodeNormalized,
                        destination.TenantId,
                        principalUserId,
                        ct).ConfigureAwait(false))
                {
                    return Forbidden();
                }
            }

            StoredProgress? stored = await ReadStoredAsync(db, ct).ConfigureAwait(false);
            if (stored is null)
            {
                return new FirstSetupProgressResult(FirstSetupProgressOutcome.NotFound);
            }

            if (stored.Wire.TenantId != destination.TenantId
                || !string.Equals(stored.Wire.LoginCode, destination.LoginCodeNormalized, StringComparison.Ordinal))
            {
                return Mismatch();
            }

            if (!useSessionTier)
            {
                UserAccount? proof = await FindActivationProofAsync(db, ct).ConfigureAwait(false);
                if (proof is null)
                {
                    return Forbidden();
                }

                if (_cutoverGuard is not null
                    && await _cutoverGuard.IsClosedByCutoverAsync(
                        destination.LoginCodeNormalized,
                        destination.TenantId,
                        proof.Id,
                        ct).ConfigureAwait(false))
                {
                    return Forbidden();
                }
            }

            if (string.Equals(stored.Wire.CurrentStep, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                return Forbidden();
            }

            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return new FirstSetupProgressResult(FirstSetupProgressOutcome.Found, stored.Wire, stored.Revision);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or DbUpdateException)
        {
            return Unavailable();
        }
    }

    public async Task<FirstSetupProgressResult> SaveAsync(
        string normalizedLoginCode, FirstSetupProgressWire wire,
        FirstSetupProgressExpectedRevision expectedRevision, string? sessionToken, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(wire);

        if (_resolver is null)
        {
            return Unavailable();
        }

        InvitationTenantDestination? destination =
            await _resolver.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
        if (destination is null)
        {
            return Unavailable();
        }

        if (_cutoverGuard is not null
            && await _cutoverGuard.IsClosedByCutoverAsync(
                destination.LoginCodeNormalized,
                destination.TenantId,
                ownerUserId: null,
                ct).ConfigureAwait(false))
        {
            return Forbidden();
        }

        // Pin first: the body's tenant/login code must be exactly the
        // header-resolved school. A foreign pin never reaches the database.
        if (wire.TenantId != destination.TenantId
            || !TryNormalize(wire.LoginCode, out string wireCode)
            || !string.Equals(wireCode, destination.LoginCodeNormalized, StringComparison.Ordinal))
        {
            return Mismatch();
        }

        if (!FirstSetupProgressWireValidator.TryCanonicalize(
                wire, destination.LoginCodeNormalized, _clock, out FirstSetupProgressWire canonical))
        {
            return new FirstSetupProgressResult(FirstSetupProgressOutcome.Invalid);
        }

        try
        {
            await using Pencil2DbContext db =
                await destination.SchoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            await using IDbContextTransaction transaction =
                await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false);
            try
            {
                await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);

                StoredProgress? stored = await ReadStoredAsync(db, ct).ConfigureAwait(false);
                if (stored is not null
                    && (stored.Wire.TenantId != destination.TenantId
                        || !string.Equals(stored.Wire.LoginCode, destination.LoginCodeNormalized, StringComparison.Ordinal)))
                {
                    await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                    return Mismatch();
                }

                if (stored is not null
                    && string.Equals(stored.Wire.CurrentStep, "Completed", StringComparison.OrdinalIgnoreCase))
                {
                    await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                    return Forbidden();
                }

                // Same wave-10 tier selection as LoadAsync: binding mode
                // spends a presented token only on the strict session tier
                // (no activation fallback on rejection); token-less calls
                // keep the activation-proof tier for the pre-sign-in path.
                bool useSessionTier = _sessionBindingEnabled
                    ? !string.IsNullOrWhiteSpace(sessionToken)
                    : _authorizer is not null;
                long ownerUserId;
                if (useSessionTier)
                {
                    FirstSetupProgressPrincipal? principal = await AuthorizeAsync(
                        destination, isWrite: true, sessionToken, canonical.RecordedOperationIds, ct)
                        .ConfigureAwait(false);
                    UserAccount? directeur = principal is null
                        ? null
                        : await FindEnabledDirecteurAsync(db, principal.UserId, ct).ConfigureAwait(false);
                    if (directeur is null
                        || (_sessionBindingEnabled && principal!.TenantId != destination.TenantId))
                    {
                        await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                        return Forbidden();
                    }

                    ownerUserId = directeur.Id;
                }
                else
                {
                    UserAccount? proof = await FindActivationProofAsync(
                        db, ct, canonical.RecordedOperationIds).ConfigureAwait(false);
                    if (proof is null)
                    {
                        await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                        return Forbidden();
                    }

                    ownerUserId = proof.Id;
                }

                if (_cutoverGuard is not null
                    && await _cutoverGuard.IsClosedByCutoverAsync(
                        destination.LoginCodeNormalized,
                        destination.TenantId,
                        ownerUserId,
                        ct).ConfigureAwait(false))
                {
                    await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                    return Forbidden();
                }

                long currentRevision = stored?.Revision ?? 0;
                if (expectedRevision.HasValue
                    && (expectedRevision.RequireExists
                        ? stored is null
                        : expectedRevision.Revision != currentRevision))
                {
                    await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                    return new FirstSetupProgressResult(FirstSetupProgressOutcome.Conflict);
                }

                long nextRevision = currentRevision + 1;
                string payloadJson = JsonSerializer.Serialize(canonical, WebJson);
                await UpsertSettingAsync(db, PayloadSettingKey, payloadJson, ct).ConfigureAwait(false);
                await UpsertSettingAsync(
                    db, RevisionSettingKey,
                    nextRevision.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                await UpsertSettingAsync(
                    db, OwnerSettingKey,
                    ownerUserId.ToString(CultureInfo.InvariantCulture), ct).ConfigureAwait(false);
                using (AuditSaveChangesInterceptor.WithReason(AuditReason))
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return new FirstSetupProgressResult(
                    FirstSetupProgressOutcome.Saved, canonical, nextRevision);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                throw;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Optimistic-concurrency failure under concurrent writers; the
            // stored row stands unchanged by this attempt.
            return new FirstSetupProgressResult(FirstSetupProgressOutcome.Conflict);
        }
        catch (Exception ex) when (IsSerializationFailure(ex))
        {
            // Serialization failure/deadlock under concurrent writers: retry
            // against the new revision is the caller's optimistic path.
            return new FirstSetupProgressResult(FirstSetupProgressOutcome.Conflict);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or DbUpdateException)
        {
            return Unavailable();
        }
    }

    private async Task<FirstSetupProgressPrincipal?> AuthorizeAsync(
        InvitationTenantDestination destination, bool isWrite, string? sessionToken,
        IReadOnlyList<string> recordedOperationIds, CancellationToken ct)
    {
        // Session tier: registered authorizer => token required, approval required.
        if (string.IsNullOrWhiteSpace(sessionToken) || _authorizer is null)
        {
            return null;
        }

        return await _authorizer.AuthorizeAsync(
            new FirstSetupProgressAuthorizationContext(
                destination.TenantId,
                destination.LoginCodeNormalized,
                destination,
                isWrite,
                sessionToken.Trim(),
                recordedOperationIds),
            ct).ConfigureAwait(false);
    }

    private static async Task<UserAccount?> FindEnabledDirecteurAsync(
        Pencil2DbContext db, long userId, CancellationToken ct)
    {
        UserAccount? user = await db.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct).ConfigureAwait(false);
        return user is not null
            && !user.Disabled
            && string.Equals(Roles.Normalize(user.Role), Roles.Directeur, StringComparison.Ordinal)
                ? user
                : null;
    }

    /// <summary>
    /// Finds the enabled directeur carrying an activation marker in this
    /// school. For writes the marker operation id must be recorded in the
    /// payload; for reads any non-empty marker proves activation happened.
    /// </summary>
    private static async Task<UserAccount?> FindActivationProofAsync(
        Pencil2DbContext db, CancellationToken ct, IReadOnlyList<string>? recordedOperationIds = null)
    {
        List<UserAccount> candidates = await db.Users.AsNoTracking()
            .Where(u => !u.Disabled)
            .ToListAsync(ct).ConfigureAwait(false);
        List<UserAccount> directeurs = candidates
            .Where(u => string.Equals(Roles.Normalize(u.Role), Roles.Directeur, StringComparison.Ordinal))
            .ToList();
        if (directeurs.Count == 0)
        {
            return null;
        }

        List<SettingRow> markers = await db.Settings.AsNoTracking()
            .Where(s => s.Key.StartsWith(ActivationMarkerPrefix))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (UserAccount directeur in directeurs)
        {
            string key = ActivationMarkerPrefix + directeur.Id.ToString(CultureInfo.InvariantCulture);
            SettingRow? marker = markers.FirstOrDefault(
                m => string.Equals(m.Key, key, StringComparison.Ordinal));
            string? operationId = marker?.Value?.Trim();
            if (string.IsNullOrEmpty(operationId))
            {
                continue;
            }

            if (recordedOperationIds is null
                || recordedOperationIds.Contains(operationId, StringComparer.Ordinal))
            {
                return directeur;
            }
        }

        return null;
    }

    private sealed record StoredProgress(FirstSetupProgressWire Wire, long Revision);

    private static async Task<StoredProgress?> ReadStoredAsync(Pencil2DbContext db, CancellationToken ct)
    {
        List<SettingRow> rows = await db.Settings.AsNoTracking()
            .Where(s => s.Key == PayloadSettingKey || s.Key == RevisionSettingKey)
            .ToListAsync(ct).ConfigureAwait(false);
        string? payload = rows.FirstOrDefault(r => r.Key == PayloadSettingKey)?.Value;
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        FirstSetupProgressWire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<FirstSetupProgressWire>(payload, WebJson);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("Stored first-setup progress is unreadable.");
        }

        string? revisionText = rows.FirstOrDefault(r => r.Key == RevisionSettingKey)?.Value;
        if (wire is null
            || !long.TryParse(revisionText, NumberStyles.None, CultureInfo.InvariantCulture, out long revision)
            || revision < 1)
        {
            throw new InvalidOperationException("Stored first-setup progress revision is unreadable.");
        }

        return new StoredProgress(wire, revision);
    }

    private static async Task UpsertSettingAsync(
        Pencil2DbContext db, string key, string value, CancellationToken ct)
    {
        SettingRow? row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            db.Settings.Add(new SettingRow { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }
    }

    private static bool IsSerializationFailure(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is NpgsqlException { SqlState: "40001" or "40P01" })
            {
                return true;
            }
        }

        return false;
    }

    private static async Task RollbackQuietlyAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The original outcome is the one to surface; disposal discards the rest.
        }
    }

    private static bool TryNormalize(string? loginCode, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(loginCode))
        {
            return false;
        }

        try
        {
            normalized = LoginCode.Normalize(loginCode);
            return true;
        }
        catch (ArgumentException)
        {
            normalized = string.Empty;
            return false;
        }
    }

    private static FirstSetupProgressResult Mismatch() =>
        new(FirstSetupProgressOutcome.SchoolMismatch);

    private static FirstSetupProgressResult Forbidden() =>
        new(FirstSetupProgressOutcome.Forbidden);

    private static FirstSetupProgressResult Unavailable() =>
        new(FirstSetupProgressOutcome.Unavailable);
}

/// <summary>
/// Fail-closed canonicalization and bounds for incoming progress wires.
/// Anything the desktop wizard could not have produced (unknown step names,
/// oversized lists, control characters, invalid school-year shape, a team
/// member with the directeur role) is rejected before any database contact
/// beyond destination resolution.
/// </summary>
internal static class FirstSetupProgressWireValidator
{
    internal const int MaxTextLength = 512;
    internal const int MaxOperationIdLength = 128;
    internal const int MaxUserNameLength = 128;
    internal const int MaxFullNameLength = 256;
    internal const int MaxRecordedOperationIds = 1024;
    internal const int MaxTeamMembers = 128;
    internal const int MaxSelectedCycleCodes = 32;
    internal const int MaxPayloadBytes = 256 * 1024;

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static bool TryCanonicalize(
        FirstSetupProgressWire wire, string normalizedLoginCode, TimeProvider clock,
        out FirstSetupProgressWire canonical)
    {
        canonical = wire;
        if (wire.TenantId == Guid.Empty
            || wire.CurrentStep is null
            || !FirstSetupProgressSteps.All.Contains(wire.CurrentStep)
            || !TryCanonicalizeSteps(wire.CompletedSteps, out IReadOnlyList<string> completed)
            || !TryCanonicalizeOperationIds(wire.RecordedOperationIds, out IReadOnlyList<string> recorded)
            || !TryCanonicalizeTeamMembers(wire.TeamMembers, out IReadOnlyList<FirstSetupProgressWireTeamMember> team)
            || !TryCanonicalizeText(wire.DocumentAcademy, MaxTextLength, out string academy)
            || !TryCanonicalizeText(wire.DocumentDirectorate, MaxTextLength, out string directorate)
            || !TryCanonicalizeText(wire.DocumentSchoolName, MaxTextLength, out string schoolName)
            || string.Equals(schoolName, Pencil2.Contracts.InvitationConstants.UnspecifiedDocumentSchoolName, StringComparison.Ordinal)
            || !TryCanonicalizeText(wire.DocumentCommune, MaxTextLength, out string commune)
            || !TryCanonicalizeText(wire.DocumentDirectorName, MaxTextLength, out string directorName)
            || !TryCanonicalizeSchoolYear(wire.CurrentSchoolYear, out string schoolYear)
            || !TryCanonicalizeCycleCodes(wire.SelectedCycleCodes, out IReadOnlyList<string> cycles))
        {
            return false;
        }

        DateTimeOffset updatedAt = wire.UpdatedAtUtc;
        if (updatedAt == default)
        {
            updatedAt = clock.GetUtcNow().ToUniversalTime();
        }

        canonical = new FirstSetupProgressWire(
            wire.TenantId,
            normalizedLoginCode,
            wire.CurrentStep,
            completed,
            recorded,
            wire.ImportDeferred,
            team,
            academy,
            directorate,
            schoolName,
            commune,
            directorName,
            schoolYear,
            cycles,
            updatedAt);

        string json = JsonSerializer.Serialize(canonical, WebJson);
        return Encoding.UTF8.GetByteCount(json) <= MaxPayloadBytes;
    }

    private static bool TryCanonicalizeSteps(IReadOnlyList<string>? steps, out IReadOnlyList<string> canonical)
    {
        canonical = [];
        if (steps is null)
        {
            return true;
        }

        if (steps.Count > FirstSetupProgressSteps.All.Count)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (string? step in steps)
        {
            if (step is null || !FirstSetupProgressSteps.All.Contains(step))
            {
                return false;
            }

            if (seen.Add(step))
            {
                result.Add(step);
            }
        }

        canonical = result;
        return true;
    }

    private static bool TryCanonicalizeOperationIds(
        IReadOnlyList<string>? ids, out IReadOnlyList<string> canonical)
    {
        canonical = [];
        if (ids is null)
        {
            return true;
        }

        if (ids.Count > MaxRecordedOperationIds)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (string? raw in ids)
        {
            if (!TryCanonicalizeOperationId(raw, out string id))
            {
                return false;
            }

            if (seen.Add(id))
            {
                result.Add(id);
            }
        }

        canonical = result;
        return true;
    }

    private static bool TryCanonicalizeTeamMembers(
        IReadOnlyList<FirstSetupProgressWireTeamMember>? members,
        out IReadOnlyList<FirstSetupProgressWireTeamMember> canonical)
    {
        canonical = [];
        if (members is null)
        {
            return true;
        }

        if (members.Count > MaxTeamMembers)
        {
            return false;
        }

        var seenOperationIds = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<FirstSetupProgressWireTeamMember>();
        foreach (FirstSetupProgressWireTeamMember? member in members)
        {
            if (member is null
                || !TryCanonicalizeText(member.FullName, MaxFullNameLength, out string fullName)
                || fullName.Length == 0
                || !TryCanonicalizeText(member.UserName, MaxUserNameLength, out string userName)
                || userName.Length == 0
                || !TryCanonicalizeOperationId(member.OperationId, out string operationId))
            {
                return false;
            }

            string? role = Roles.Normalize(member.Role);
            if (role is null || string.Equals(role, Roles.Directeur, StringComparison.Ordinal))
            {
                return false;
            }

            if (seenOperationIds.Add(operationId))
            {
                result.Add(new FirstSetupProgressWireTeamMember(fullName, userName, role, operationId));
            }
        }

        canonical = result;
        return true;
    }

    private static bool TryCanonicalizeCycleCodes(
        IReadOnlyList<string>? codes, out IReadOnlyList<string> canonical)
    {
        canonical = [];
        if (codes is null)
        {
            return true;
        }

        if (codes.Count > MaxSelectedCycleCodes)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (string? raw in codes)
        {
            if (!TryCanonicalizeText(raw, 32, out string code) || code.Length == 0)
            {
                return false;
            }

            if (seen.Add(code))
            {
                result.Add(code);
            }
        }

        canonical = result;
        return true;
    }

    private static bool TryCanonicalizeSchoolYear(string? value, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        string trimmed = NormalizeDigits(value.Trim());
        if (trimmed.Length != 9 || trimmed[4] != '/'
            || !trimmed[..4].All(char.IsAsciiDigit)
            || !trimmed[5..].All(char.IsAsciiDigit))
        {
            return false;
        }

        canonical = trimmed;
        return true;
    }

    private static bool TryCanonicalizeOperationId(string? raw, out string canonical)
    {
        canonical = string.Empty;
        if (!TryCanonicalizeText(raw, MaxOperationIdLength, out string trimmed) || trimmed.Length == 0)
        {
            return false;
        }

        canonical = trimmed;
        return true;
    }

    private static bool TryCanonicalizeText(string? value, int maxLength, out string canonical)
    {
        canonical = (value ?? string.Empty).Trim();
        return canonical.Length <= maxLength && !canonical.Any(char.IsControl);
    }

    private static string NormalizeDigits(string value)
    {
        char[] chars = value.ToCharArray();
        for (int index = 0; index < chars.Length; index++)
        {
            char current = chars[index];
            if (current is >= '٠' and <= '٩')
            {
                chars[index] = (char)('0' + (current - '٠'));
            }
            else if (current is >= '۰' and <= '۹')
            {
                chars[index] = (char)('0' + (current - '۰'));
            }
        }

        return new string(chars);
    }
}
