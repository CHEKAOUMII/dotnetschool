using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Migrator.Schools.Invitations;

/// <summary>Stored lifecycle states of a registry invitation (batch 14, feature 14).</summary>
public enum RegistryInvitationStatus
{
    Issued = 0,
    Reserved = 1,
    Consumed = 2,
    Revoked = 3,
    Superseded = 4,

    /// <summary>Effective-only view once <see cref="RegistryInvitationRecord.ExpiresAtUtc"/> passes; never stored.</summary>
    Expired = 5,
}

public enum RegistryInvitationReserveOutcome
{
    Reserved = 0,
    AlreadyReservedBySameOperation = 1,
    AlreadyConsumedBySameOperation = 2,

    /// <summary>Uniform rejection: unknown, expired, revoked, superseded, wrong tenant or conflicting operation.</summary>
    Rejected = 3,
}

public enum RegistryInvitationConsumeOutcome
{
    Consumed = 0,
    AlreadyConsumedBySameOperation = 1,

    /// <summary>Uniform rejection: no matching reservation, wrong operation, wrong trace or expired.</summary>
    Rejected = 2,
}

public enum RegistryInvitationRevokeOutcome
{
    Revoked = 0,
    RevokedWhileReservedRequiresResolution = 1,
    AlreadyRevoked = 2,
    Rejected = 3,
}

/// <summary>
/// The only invitation shape read back from the registry: it carries the
/// token fingerprint, never the plaintext token. Mirrors the isolated
/// candidate record (<see cref="IsolatedInvitationRecord"/>) with one
/// deliberate difference — expiry is data, not a constant: the lifetime is
/// the explicit issuance parameter (see <see cref="RegistryInvitationStore.IssueAsync"/>).
/// </summary>
public sealed record RegistryInvitationRecord(
    Guid InvitationId,
    Guid TenantId,
    string LoginCodeNormalized,
    string SchoolDisplayName,
    string DelegatorReference,
    string Purpose,
    string TokenFingerprintHex,
    RegistryInvitationStatus Status,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    string? ReservationOperationId,
    DateTimeOffset? ReservedAtUtc,
    string? ConsumedOperationId,
    DateTimeOffset? ConsumedAtUtc,
    string? AccountCreationTraceId,
    bool HasUnresolvedRevocationConflict)
{
    public bool IsExpiredAt(DateTimeOffset nowUtc) =>
        IsolatedInvitationTokenFingerprint.IsExpired(ExpiresAtUtc, nowUtc);

    public RegistryInvitationStatus GetEffectiveStatusAt(DateTimeOffset nowUtc) =>
        (Status is RegistryInvitationStatus.Issued or RegistryInvitationStatus.Reserved)
        && IsExpiredAt(nowUtc)
            ? RegistryInvitationStatus.Expired
            : Status;

    /// <summary>Constant-time candidate check against the stored fingerprint only.</summary>
    public bool MatchesCandidateToken(string? candidateTokenText) =>
        IsolatedInvitationTokenFingerprint.MatchesToken(candidateTokenText, TokenFingerprintHex);
}

/// <summary>School identity shown for review before any account exists (preview never writes school data).</summary>
public sealed record RegistryInvitationPreview(
    Guid TenantId,
    string LoginCodeNormalized,
    string SchoolDisplayName,
    Guid InvitationId,
    DateTimeOffset ExpiresAtUtc);

/// <summary>Uniform preview verdict: every invalid presentation looks identical.</summary>
public sealed record RegistryInvitationPreviewResult(
    bool IsValid,
    RegistryInvitationPreview? Preview)
{
    public static RegistryInvitationPreviewResult Invalid { get; } = new(false, null);
}

/// <summary>
/// One issuance hand-off. The plaintext token exists only here, in memory,
/// for the single delivery to the verified delegate; <see cref="ToString"/>
/// is redacted so a log line cannot leak it.
/// </summary>
public sealed class RegistryInvitationIssuance
{
    public RegistryInvitationIssuance(RegistryInvitationRecord invitation, string plaintextToken)
    {
        ArgumentNullException.ThrowIfNull(invitation);
        ArgumentException.ThrowIfNullOrWhiteSpace(plaintextToken);
        if (!invitation.MatchesCandidateToken(plaintextToken))
        {
            throw new ArgumentException(
                "The presented plaintext token does not match the stored fingerprint.",
                nameof(plaintextToken));
        }

        Invitation = invitation;
        PlaintextToken = plaintextToken;
    }

    public RegistryInvitationRecord Invitation { get; }

    /// <summary>Channel-facing only: deliver once, then drop. Never persist or log.</summary>
    public string PlaintextToken { get; }

    public override string ToString() =>
        $"RegistryInvitationIssuance(Invitation={Invitation.InvitationId:D}, Tenant={Invitation.TenantId:D}, " +
        $"LoginCode={Invitation.LoginCodeNormalized}, ExpiresAtUtc={Invitation.ExpiresAtUtc:O}, Token=<redacted>)";
}

/// <summary>
/// Registry-side invitation store on real PostgreSQL (batch 14 wiring of the
/// isolated candidate in <see cref="IsolatedInvitationStateService"/>).
/// Fingerprint-only storage with constant-time candidate checks, atomic
/// conditional-update reservation, consumption only after a matching
/// school-database account effect (presented by the caller as the account
/// creation trace), and the <c>AwaitingActivation → Active</c> tenant
/// transition in the same registry transaction as consumption. Every state
/// change and every rejected attempt appends one row to the append-only
/// <c>registry.audit_events</c> table; no audit reason, actor or error code
/// ever carries a token, a password or a connection value.
/// </summary>
/// <remarks>
/// Expiry policy mirrors the isolated candidate: expiry gates preview,
/// reservation <em>and</em> consumption. Whether expiry should also block
/// consumption of an already-reserved invitation is recorded as an open
/// policy decision in the wave-6 follow-up; it is not silently changed here.
/// The connection belongs to the limited activation role (see
/// <c>registry-invitations-migration.sql.txt</c>): it may reserve/consume
/// invitations and flip <c>AwaitingActivation → Active</c>, but it cannot
/// change destinations, credentials or any other tenant.
/// </remarks>
public sealed class RegistryInvitationStore
{
    internal const string InvalidInvitationErrorCode = "invitation-invalid";
    private const string Reason = "first-director-invitation";
    private const string PreviewActor = "invitation-preview";
    private const int MaxOperationIdLength = 128;
    private const int MaxTraceLength = 256;

    private readonly string _registryConnectionString;

    /// <param name="registryConnectionString">Registry connection for the limited activation role.</param>
    public RegistryInvitationStore(string registryConnectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registryConnectionString);
        _registryConnectionString = registryConnectionString;
    }

    /// <summary>
    /// Applies the invitations schema (idempotent). The identical SQL body
    /// ships as <c>registry-invitations-migration.sql.txt</c> for the
    /// coordinator to apply through operator tooling; keep the two in step.
    /// </summary>
    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var command = new NpgsqlCommand(MigrationSql, connection, transaction))
        {
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Issues a new invitation for the tenant, immediately superseding any
    /// outstanding (Issued/Reserved) predecessor. Superseding a reserved
    /// invitation leaves an unresolved revocation conflict that blocks the
    /// school until <see cref="ResolveRevocationConflictAsync"/> records the
    /// delegation decision — activation never silently routes around it.
    /// </summary>
    /// <param name="lifetime">
    /// Explicit token lifetime. The 24-hour value proposed in the spec is an
    /// UNAPPROVED contract value (no D-decision adopts it); the caller must
    /// pass the lifetime consciously instead of inheriting a hidden default.
    /// </param>
    public async Task<RegistryInvitationIssuance> IssueAsync(
        Guid tenantId,
        string schoolDisplayName,
        string delegatorReference,
        string purpose,
        TimeSpan lifetime,
        DateTimeOffset nowUtc,
        string operationId,
        string actor,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolDisplayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(delegatorReference);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(lifetime, TimeSpan.Zero);
        string operation = RequireOperationId(operationId);
        string auditActor = RequireText(actor, nameof(actor), 256);
        DateTimeOffset issuedAtUtc = nowUtc.ToUniversalTime();
        DateTimeOffset expiresAtUtc = issuedAtUtc.Add(lifetime);

        byte[] tokenBytes = IsolatedInvitationTokenFingerprint.GenerateTokenBytes();
        string tokenText = IsolatedInvitationTokenFingerprint.EncodeTokenText(tokenBytes);
        string fingerprintHex = IsolatedInvitationTokenFingerprint.ComputeFingerprintHex(tokenBytes);
        Guid invitationId = Guid.NewGuid();

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        string loginCode = await LockTenantLoginCodeAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        RegistryInvitationRecord? previous = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: false, ct).ConfigureAwait(false);
        if (previous is not null
            && previous.Status is RegistryInvitationStatus.Issued or RegistryInvitationStatus.Reserved)
        {
            bool conflict = previous.Status == RegistryInvitationStatus.Reserved
                || previous.HasUnresolvedRevocationConflict;
            await using var supersede = new NpgsqlCommand("""
                UPDATE registry.invitations
                SET status = 'Superseded',
                    has_unresolved_revocation_conflict = @conflict
                WHERE invitation_id = @invitation_id
                  AND status IN ('Issued', 'Reserved')
                """, connection, transaction);
            supersede.Parameters.Add(new NpgsqlParameter("conflict", NpgsqlDbType.Boolean) { Value = conflict });
            supersede.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = previous.InvitationId });
            await supersede.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                "invitation.superseded", Reason, "succeeded", null, issuedAtUtc, ct).ConfigureAwait(false);
        }

        await using var insert = new NpgsqlCommand("""
            INSERT INTO registry.invitations (
                invitation_id, tenant_id, login_code_normalized, school_display_name,
                delegator_reference, purpose, token_fingerprint_hex, status,
                issued_at_utc, expires_at_utc)
            VALUES (
                @invitation_id, @tenant_id, @login_code, @display_name,
                @delegator, @purpose, @fingerprint, 'Issued',
                @issued_at, @expires_at)
            """, connection, transaction);
        insert.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = invitationId });
        insert.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        insert.Parameters.Add(new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCode });
        insert.Parameters.Add(new NpgsqlParameter("display_name", NpgsqlDbType.Text) { Value = schoolDisplayName.Trim() });
        insert.Parameters.Add(new NpgsqlParameter("delegator", NpgsqlDbType.Text) { Value = delegatorReference.Trim() });
        insert.Parameters.Add(new NpgsqlParameter("purpose", NpgsqlDbType.Text) { Value = purpose.Trim() });
        insert.Parameters.Add(new NpgsqlParameter("fingerprint", NpgsqlDbType.Text) { Value = fingerprintHex });
        insert.Parameters.Add(new NpgsqlParameter("issued_at", NpgsqlDbType.TimestampTz) { Value = issuedAtUtc });
        insert.Parameters.Add(new NpgsqlParameter("expires_at", NpgsqlDbType.TimestampTz) { Value = expiresAtUtc });
        await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
            "invitation.issued", Reason, "succeeded", null, issuedAtUtc, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        var record = new RegistryInvitationRecord(
            invitationId, tenantId, loginCode, schoolDisplayName.Trim(), delegatorReference.Trim(),
            purpose.Trim(), fingerprintHex, RegistryInvitationStatus.Issued, issuedAtUtc, expiresAtUtc,
            ReservationOperationId: null, ReservedAtUtc: null, ConsumedOperationId: null,
            ConsumedAtUtc: null, AccountCreationTraceId: null, HasUnresolvedRevocationConflict: false);
        return new RegistryInvitationIssuance(record, tokenText);
    }

    /// <summary>
    /// Identity preview before any account exists. A valid, still-Issued
    /// token reveals only the target school identity (login code + display
    /// name). Preview never reserves or consumes; only an audit row is
    /// appended. The HTTP layer must apply the source rate limit before this
    /// call touches the registry.
    /// </summary>
    public async Task<RegistryInvitationPreviewResult> TryPreviewAsync(
        Guid tenantId,
        string? candidateTokenText,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        DateTimeOffset now = nowUtc.ToUniversalTime();
        Guid auditOperation = Guid.NewGuid();

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        string? loginCode = await ReadTenantLoginCodeAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        RegistryInvitationRecord? current = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: false, ct).ConfigureAwait(false);
        bool conflict = await HasUnresolvedConflictAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);

        bool valid = loginCode is not null
            && current is not null
            && current.Status == RegistryInvitationStatus.Issued
            && !current.IsExpiredAt(now)
            && !conflict
            && current.MatchesCandidateToken(candidateTokenText);

        await InsertAuditAsync(connection, transaction, auditOperation, tenantId, PreviewActor,
            "invitation.previewed", Reason, valid ? "succeeded" : "failed",
            valid ? null : InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return valid
            ? new RegistryInvitationPreviewResult(
                true,
                new RegistryInvitationPreview(
                    tenantId, loginCode!, current!.SchoolDisplayName,
                    current.InvitationId, current.ExpiresAtUtc))
            : RegistryInvitationPreviewResult.Invalid;
    }

    /// <summary>
    /// Atomically reserves the invitation for one operation via a
    /// conditional update on the expected status. Repeating the call with
    /// the same operation id (resume after interruption) is idempotent and
    /// changes nothing; any other operation id is rejected while the first
    /// reservation stands. The tenant must still be
    /// <c>AwaitingActivation</c> for a fresh reservation.
    /// </summary>
    public async Task<RegistryInvitationReserveOutcome> TryReserveAsync(
        Guid tenantId,
        string? candidateTokenText,
        string operationId,
        string actor,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        string operation = RequireOperationId(operationId);
        string auditActor = RequireText(actor, nameof(actor), 256);
        DateTimeOffset now = nowUtc.ToUniversalTime();

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        RegistryInvitationRecord? current = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: true, ct).ConfigureAwait(false);
        string? tenantStatus = await ReadTenantStatusAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        bool conflict = await HasUnresolvedConflictAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);

        if (current is null
            || conflict
            || current.IsExpiredAt(now)
            || !current.MatchesCandidateToken(candidateTokenText))
        {
            return await RejectReserveAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                .ConfigureAwait(false);
        }

        switch (current.Status)
        {
            case RegistryInvitationStatus.Issued:
                if (!string.Equals(tenantStatus, "AwaitingActivation", StringComparison.Ordinal))
                {
                    return await RejectReserveAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                        .ConfigureAwait(false);
                }

                await using (var reserve = new NpgsqlCommand("""
                    UPDATE registry.invitations
                    SET status = 'Reserved',
                        reservation_operation_id = @operation_id,
                        reserved_at_utc = @reserved_at
                    WHERE invitation_id = @invitation_id
                      AND tenant_id = @tenant_id
                      AND status = 'Issued'
                    """, connection, transaction))
                {
                    reserve.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Text) { Value = operation });
                    reserve.Parameters.Add(new NpgsqlParameter("reserved_at", NpgsqlDbType.TimestampTz) { Value = now });
                    reserve.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = current.InvitationId });
                    reserve.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                    int updated = await reserve.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    if (updated != 1)
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        return await RejectReserveAloneAsync(tenantId, auditActor, operation, now, ct)
                            .ConfigureAwait(false);
                    }
                }

                await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                    "invitation.reserved", Reason, "succeeded", null, now, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return RegistryInvitationReserveOutcome.Reserved;

            case RegistryInvitationStatus.Reserved:
                if (string.Equals(current.ReservationOperationId, operation, StringComparison.Ordinal))
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return RegistryInvitationReserveOutcome.AlreadyReservedBySameOperation;
                }

                return await RejectReserveAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                    .ConfigureAwait(false);

            case RegistryInvitationStatus.Consumed:
                if (string.Equals(current.ConsumedOperationId, operation, StringComparison.Ordinal))
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return RegistryInvitationReserveOutcome.AlreadyConsumedBySameOperation;
                }

                return await RejectReserveAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                    .ConfigureAwait(false);

            default:
                return await RejectReserveAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                    .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Consumes the reservation once the caller presents the trace of the
    /// account created inside the school database for the same operation,
    /// and moves the tenant <c>AwaitingActivation → Active</c> in the same
    /// registry transaction. Consumption therefore happens only after the
    /// matching school effect, and the tenant never becomes routable before
    /// that match. Repeating the confirmation with the same operation and
    /// trace is idempotent (including repairing a still-awaiting tenant).
    /// </summary>
    public async Task<RegistryInvitationConsumeOutcome> ConfirmAccountCreatedAndConsumeAsync(
        Guid tenantId,
        string? candidateTokenText,
        string operationId,
        string accountCreationTraceId,
        string actor,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        string operation = RequireOperationId(operationId);
        string trace = RequireText(accountCreationTraceId, nameof(accountCreationTraceId), MaxTraceLength);
        string auditActor = RequireText(actor, nameof(actor), 256);
        DateTimeOffset now = nowUtc.ToUniversalTime();

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        RegistryInvitationRecord? current = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: true, ct).ConfigureAwait(false);
        string? tenantStatus = await ReadTenantStatusAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
        bool conflict = await HasUnresolvedConflictAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);

        if (current is null
            || conflict
            || current.IsExpiredAt(now)
            || !current.MatchesCandidateToken(candidateTokenText))
        {
            return await RejectConsumeAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                .ConfigureAwait(false);
        }

        switch (current.Status)
        {
            case RegistryInvitationStatus.Reserved
                when string.Equals(current.ReservationOperationId, operation, StringComparison.Ordinal):
                // Decide the tenant side before writing, so a rejection never
                // needs a rollback-and-reaudit path. 'Active' is accepted:
                // the manual activation path may have won the race, and the
                // school effect matched by trace is already routable.
                if (tenantStatus is not ("AwaitingActivation" or "Active"))
                {
                    return await RejectConsumeAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                        .ConfigureAwait(false);
                }

                await using (var consume = new NpgsqlCommand("""
                    UPDATE registry.invitations
                    SET status = 'Consumed',
                        consumed_operation_id = @operation_id,
                        consumed_at_utc = @consumed_at,
                        account_creation_trace_id = @trace_id
                    WHERE invitation_id = @invitation_id
                      AND tenant_id = @tenant_id
                      AND status = 'Reserved'
                      AND reservation_operation_id = @operation_id
                    """, connection, transaction))
                {
                    consume.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Text) { Value = operation });
                    consume.Parameters.Add(new NpgsqlParameter("consumed_at", NpgsqlDbType.TimestampTz) { Value = now });
                    consume.Parameters.Add(new NpgsqlParameter("trace_id", NpgsqlDbType.Text) { Value = trace });
                    consume.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = current.InvitationId });
                    consume.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                    int updated = await consume.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    if (updated != 1)
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        return await RejectConsumeAloneAsync(tenantId, auditActor, operation, now, ct)
                            .ConfigureAwait(false);
                    }
                }

                bool activated = await ActivateTenantAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                    "invitation.consumed", Reason, "succeeded", null, now, ct).ConfigureAwait(false);
                if (activated)
                {
                    await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                        "tenant.activated", Reason, "succeeded", null, now, ct).ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return RegistryInvitationConsumeOutcome.Consumed;

            case RegistryInvitationStatus.Consumed
                when string.Equals(current.ConsumedOperationId, operation, StringComparison.Ordinal)
                    && string.Equals(current.AccountCreationTraceId, trace, StringComparison.Ordinal):
                if (tenantStatus == "AwaitingActivation")
                {
                    bool repairedActivation = await ActivateTenantAsync(connection, transaction, tenantId, ct).ConfigureAwait(false);
                    if (repairedActivation)
                    {
                        await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                            "tenant.activated", Reason, "succeeded", null, now, ct).ConfigureAwait(false);
                    }
                }
                else if (tenantStatus != "Active")
                {
                    return await RejectConsumeAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                        .ConfigureAwait(false);
                }

                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return RegistryInvitationConsumeOutcome.AlreadyConsumedBySameOperation;

            default:
                return await RejectConsumeAsync(connection, transaction, tenantId, auditActor, operation, now, ct)
                    .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Revokes the current invitation. Revoking a reserved invitation leaves
    /// the school blocked (unresolved conflict) until the delegation outcome
    /// is recorded; it never silently opens or strands the pending operation.
    /// </summary>
    public async Task<RegistryInvitationRevokeOutcome> RevokeAsync(
        Guid tenantId,
        string operationId,
        string actor,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        string operation = RequireOperationId(operationId);
        string auditActor = RequireText(actor, nameof(actor), 256);
        DateTimeOffset now = nowUtc.ToUniversalTime();

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        RegistryInvitationRecord? current = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: true, ct).ConfigureAwait(false);
        if (current is null)
        {
            await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                "invitation.revoked", Reason, "failed", InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return RegistryInvitationRevokeOutcome.Rejected;
        }

        switch (current.Status)
        {
            case RegistryInvitationStatus.Issued:
            case RegistryInvitationStatus.Reserved:
            {
                bool whileReserved = current.Status == RegistryInvitationStatus.Reserved;
                await using var revoke = new NpgsqlCommand("""
                    UPDATE registry.invitations
                    SET status = 'Revoked',
                        has_unresolved_revocation_conflict = @conflict
                    WHERE invitation_id = @invitation_id
                      AND status = @expected_status
                    """, connection, transaction);
                revoke.Parameters.Add(new NpgsqlParameter("conflict", NpgsqlDbType.Boolean)
                {
                    Value = whileReserved || current.HasUnresolvedRevocationConflict,
                });
                revoke.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = current.InvitationId });
                revoke.Parameters.Add(new NpgsqlParameter("expected_status", NpgsqlDbType.Text)
                {
                    Value = whileReserved ? "Reserved" : "Issued",
                });
                int updated = await revoke.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                    "invitation.revoked", Reason, updated == 1 ? "succeeded" : "failed",
                    updated == 1 ? null : InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return updated != 1
                    ? RegistryInvitationRevokeOutcome.Rejected
                    : whileReserved
                        ? RegistryInvitationRevokeOutcome.RevokedWhileReservedRequiresResolution
                        : RegistryInvitationRevokeOutcome.Revoked;
            }

            case RegistryInvitationStatus.Revoked:
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return RegistryInvitationRevokeOutcome.AlreadyRevoked;

            default:
                await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                    "invitation.revoked", Reason, "failed", InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return RegistryInvitationRevokeOutcome.Rejected;
        }
    }

    /// <summary>
    /// Records the documented resolution of a revocation/supersession
    /// conflict. Clearing the flag only unblocks the school for a fresh,
    /// valid invitation — it never activates anything and never revives a
    /// revoked token.
    /// </summary>
    public async Task<bool> ResolveRevocationConflictAsync(
        Guid tenantId,
        string delegationDecisionReference,
        string operationId,
        string actor,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        string reference = RequireText(delegationDecisionReference, nameof(delegationDecisionReference), 512);
        string operation = RequireOperationId(operationId);
        string auditActor = RequireText(actor, nameof(actor), 256);
        DateTimeOffset now = nowUtc.ToUniversalTime();

        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var clear = new NpgsqlCommand("""
            UPDATE registry.invitations
            SET has_unresolved_revocation_conflict = false
            WHERE tenant_id = @tenant_id
              AND has_unresolved_revocation_conflict
            """, connection, transaction);
        clear.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        int updated = await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        if (updated > 0)
        {
            await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, auditActor,
                "invitation.revocation-conflict-resolved", reference, "succeeded", null, now, ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return updated > 0;
    }

    /// <summary>Current invitation snapshot for the tenant (fingerprint only), or null when none exists.</summary>
    public async Task<RegistryInvitationRecord?> GetCurrentAsync(Guid tenantId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(tenantId, Guid.Empty);
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        RegistryInvitationRecord? record = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: false, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return record;
    }

    /// <summary>Invitation snapshot by id (fingerprint only), or null when absent.</summary>
    public async Task<RegistryInvitationRecord?> GetAsync(Guid invitationId, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(invitationId, Guid.Empty);
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            InvitationSelect + " WHERE invitation_id = @invitation_id", connection);
        command.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = invitationId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(_registryConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    private static async Task<RegistryInvitationReserveOutcome> RejectReserveAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId,
        string actor, string operation, DateTimeOffset now, CancellationToken ct)
    {
        await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, actor,
            "invitation.reserved", Reason, "failed", InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return RegistryInvitationReserveOutcome.Rejected;
    }

    private async Task<RegistryInvitationReserveOutcome> RejectReserveAloneAsync(
        Guid tenantId, string actor, string operation, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, actor,
            "invitation.reserved", Reason, "failed", InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return RegistryInvitationReserveOutcome.Rejected;
    }

    private static async Task<RegistryInvitationConsumeOutcome> RejectConsumeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId,
        string actor, string operation, DateTimeOffset now, CancellationToken ct)
    {
        await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, actor,
            "invitation.consumed", Reason, "failed", InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return RegistryInvitationConsumeOutcome.Rejected;
    }

    private async Task<RegistryInvitationConsumeOutcome> RejectConsumeAloneAsync(
        Guid tenantId, string actor, string operation, DateTimeOffset now, CancellationToken ct)
    {
        await using NpgsqlConnection connection = await OpenAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, AuditOperationId(operation), tenantId, actor,
            "invitation.consumed", Reason, "failed", InvalidInvitationErrorCode, now, ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return RegistryInvitationConsumeOutcome.Rejected;
    }

    private static async Task<bool> ActivateTenantAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            UPDATE registry.tenants
            SET status = 'Active'
            WHERE tenant_id = @tenant_id
              AND status = 'AwaitingActivation'
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) == 1;
    }

    private static async Task<string> LockTenantLoginCodeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT login_code_normalized
            FROM registry.tenants
            WHERE tenant_id = @tenant_id
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string
            ?? throw new InvalidOperationException("The tenant does not exist in the registry; issuance is refused.");
    }

    private static async Task<string?> ReadTenantLoginCodeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT login_code_normalized FROM registry.tenants WHERE tenant_id = @tenant_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private static async Task<string?> ReadTenantStatusAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private static async Task<bool> HasUnresolvedConflictAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM registry.invitations
                WHERE tenant_id = @tenant_id
                  AND has_unresolved_revocation_conflict)
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is true;
    }

    private static async Task<RegistryInvitationRecord?> ReadCurrentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, bool forUpdate, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            InvitationSelect
            + " WHERE tenant_id = @tenant_id ORDER BY issued_at_utc DESC, invitation_id DESC LIMIT 1"
            + (forUpdate ? " FOR UPDATE" : string.Empty),
            connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadRecord(reader) : null;
    }

    private static RegistryInvitationRecord ReadRecord(NpgsqlDataReader reader)
    {
        static RegistryInvitationStatus ParseStatus(string value) => value switch
        {
            "Issued" => RegistryInvitationStatus.Issued,
            "Reserved" => RegistryInvitationStatus.Reserved,
            "Consumed" => RegistryInvitationStatus.Consumed,
            "Revoked" => RegistryInvitationStatus.Revoked,
            "Superseded" => RegistryInvitationStatus.Superseded,
            _ => throw new InvalidOperationException("The registry returned an unknown invitation status."),
        };

        return new RegistryInvitationRecord(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            ParseStatus(reader.GetString(7)),
            reader.GetFieldValue<DateTimeOffset>(8),
            reader.GetFieldValue<DateTimeOffset>(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetFieldValue<DateTimeOffset>(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.IsDBNull(13) ? null : reader.GetFieldValue<DateTimeOffset>(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.GetBoolean(15));
    }

    private static async Task InsertAuditAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid operationId,
        Guid tenantId,
        string actor,
        string action,
        string reason,
        string outcome,
        string? errorCode,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.audit_events (
                operation_id, tenant_id, actor, action, reason, outcome, error_code, occurred_at_utc)
            VALUES (
                @operation_id, @tenant_id, @actor, @action, @reason, @outcome, @error_code, @occurred_at)
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Text) { Value = actor });
        command.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Text) { Value = action });
        command.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Text) { Value = reason });
        command.Parameters.Add(new NpgsqlParameter("outcome", NpgsqlDbType.Text) { Value = outcome });
        command.Parameters.Add(new NpgsqlParameter("error_code", NpgsqlDbType.Text)
        {
            Value = (object?)errorCode ?? DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("occurred_at", NpgsqlDbType.TimestampTz) { Value = nowUtc });
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Audit correlation id for a caller operation string: the GUID itself
    /// when the caller supplied one, otherwise a deterministic derivation so
    /// resume attempts stay correlatable without inventing a second identity.
    /// </summary>
    private static Guid AuditOperationId(string operationId)
    {
        if (Guid.TryParse(operationId, out Guid parsed))
        {
            return parsed;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(operationId));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static string RequireOperationId(string? operationId) =>
        RequireText(operationId, nameof(operationId), MaxOperationIdLength);

    private static string RequireText(string? value, string paramName, int maxLength)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > maxLength || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("A non-empty value within the allowed length is required.", paramName);
        }

        return trimmed;
    }

    private const string InvitationSelect = """
        SELECT invitation_id, tenant_id, login_code_normalized, school_display_name,
               delegator_reference, purpose, token_fingerprint_hex, status,
               issued_at_utc, expires_at_utc, reservation_operation_id, reserved_at_utc,
               consumed_operation_id, consumed_at_utc, account_creation_trace_id,
               has_unresolved_revocation_conflict
        FROM registry.invitations
        """;

    // Identical body to registry-invitations-migration.sql.txt; keep in step.
    private const string MigrationSql = """
        SELECT pg_advisory_xact_lock(134546, 3002);

        CREATE TABLE IF NOT EXISTS registry.invitations (
            invitation_id uuid NOT NULL,
            tenant_id uuid NOT NULL,
            login_code_normalized text NOT NULL,
            school_display_name text NOT NULL,
            delegator_reference text NOT NULL,
            purpose text NOT NULL,
            token_fingerprint_hex text NOT NULL,
            status text NOT NULL DEFAULT 'Issued',
            issued_at_utc timestamptz NOT NULL,
            expires_at_utc timestamptz NOT NULL,
            reservation_operation_id text NULL,
            reserved_at_utc timestamptz NULL,
            consumed_operation_id text NULL,
            consumed_at_utc timestamptz NULL,
            account_creation_trace_id text NULL,
            has_unresolved_revocation_conflict boolean NOT NULL DEFAULT false,
            CONSTRAINT pk_invitations PRIMARY KEY (invitation_id),
            CONSTRAINT ck_invitations_fingerprint
                CHECK (token_fingerprint_hex ~ '^[0-9a-f]{64}$'),
            CONSTRAINT ck_invitations_status
                CHECK (status IN ('Issued', 'Reserved', 'Consumed', 'Revoked', 'Superseded')),
            CONSTRAINT ck_invitations_lifetime
                CHECK (expires_at_utc > issued_at_utc),
            CONSTRAINT ck_invitations_reserved_shape
                CHECK (status <> 'Reserved'
                    OR (reservation_operation_id IS NOT NULL AND reserved_at_utc IS NOT NULL)),
            CONSTRAINT ck_invitations_consumed_shape
                CHECK (status <> 'Consumed'
                    OR (consumed_operation_id IS NOT NULL AND consumed_at_utc IS NOT NULL
                        AND account_creation_trace_id IS NOT NULL))
        );

        CREATE INDEX IF NOT EXISTS ix_invitations_tenant_issued
            ON registry.invitations (tenant_id, issued_at_utc DESC);

        CREATE UNIQUE INDEX IF NOT EXISTS ux_invitations_one_outstanding_per_tenant
            ON registry.invitations (tenant_id)
            WHERE status IN ('Issued', 'Reserved');

        REVOKE ALL ON registry.invitations FROM PUBLIC;
        """;
}
