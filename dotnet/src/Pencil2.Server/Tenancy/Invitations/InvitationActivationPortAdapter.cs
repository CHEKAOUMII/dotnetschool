using System.Collections.Frozen;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.PostgreSql;
using Pencil2.Server.Tenancy.Routing;

namespace Pencil2.Server.Tenancy.Invitations;

/// <summary>
/// Wave-8 restricted destination for the invitation flow: the tenant the
/// normalized login code resolved to, its verified school-database factory,
/// and the tenant-bound emptiness proof verifying that the school database
/// holds no accounts or school records yet (never supplied by the client).
/// </summary>
public sealed record InvitationTenantDestination(
    Guid TenantId,
    string LoginCodeNormalized,
    IDbContextFactory<Pencil2DbContext> SchoolFactory,
    bool SchoolDatabaseVerifiedEmpty)
{
    public InvitationEmptinessProof? EmptinessProof { get; init; }
}

/// <summary>
/// Resolves a normalized login code for invitation preview/activation only.
/// Unlike <c>TenantRouter</c> this deliberately accepts
/// <c>AwaitingActivation</c> tenants (and <c>Active</c>, for same-operation
/// resume after completion) because activation is the path that makes a
/// tenant routable. It still verifies the physical destination (exact
/// database name, singleton school identity, exact migration set) and
/// fails closed with <c>null</c> for unknown codes, other statuses and any
/// mismatch. No client-supplied destination data is ever accepted.
/// </summary>
public interface IInvitationTenantDestinationResolver
{
    Task<InvitationTenantDestination?> ResolveAsync(string normalizedLoginCode, CancellationToken ct);
}

/// <summary>
/// Live destination resolver for the invitation flow, reading
/// <c>registry.routing</c> through the supplied registry source and the
/// school credential through the trusted
/// <see cref="ITenantCredentialResolver"/>. The registry source needs only
/// <c>SELECT</c> on the routing view here; the activation store writes go
/// through the activation-role source held by the port adapter (the
/// coordinator may supply the same least-privilege source to both — see the
/// wave-8 report grant list). A registry or credential failure resolves to
/// <c>null</c> (uniform invalid, fail closed) rather than leaking an oracle.
/// </summary>
public sealed class LimitedInvitationDestinationResolver : IInvitationTenantDestinationResolver
{
    private static readonly FrozenSet<string> ExpectedPostgreSqlMigrationIds =
        LoadExpectedPostgreSqlMigrationIds().ToFrozenSet(StringComparer.Ordinal);

    private readonly NpgsqlDataSource _registryRoutingSource;
    private readonly ITenantCredentialResolver _credentials;
    private readonly Func<Guid, CancellationToken, Task<bool>>? _schoolDatabaseVerifiedEmptyProvider;
    private readonly ISchoolDatabaseEmptinessProofProvider? _emptinessProofProvider;

    public LimitedInvitationDestinationResolver(
        NpgsqlDataSource registryRoutingSource,
        ITenantCredentialResolver credentials,
        Func<Guid, CancellationToken, Task<bool>>? schoolDatabaseVerifiedEmptyProvider = null)
    {
        _registryRoutingSource = registryRoutingSource ?? throw new ArgumentNullException(nameof(registryRoutingSource));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _schoolDatabaseVerifiedEmptyProvider = schoolDatabaseVerifiedEmptyProvider;
    }

    public LimitedInvitationDestinationResolver(
        NpgsqlDataSource registryRoutingSource,
        ITenantCredentialResolver credentials,
        ISchoolDatabaseEmptinessProofProvider emptinessProofProvider)
    {
        _registryRoutingSource = registryRoutingSource ?? throw new ArgumentNullException(nameof(registryRoutingSource));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _emptinessProofProvider = emptinessProofProvider ?? throw new ArgumentNullException(nameof(emptinessProofProvider));
    }

    public async Task<InvitationTenantDestination?> ResolveAsync(
        string normalizedLoginCode, CancellationToken ct)
    {
        string normalized;
        try
        {
            normalized = LoginCode.Normalize(normalizedLoginCode);
        }
        catch (ArgumentException)
        {
            return null;
        }

        RoutingRow? row;
        try
        {
            await using NpgsqlConnection connection =
                await _registryRoutingSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
                       credential_ref, credential_version, tenant_kind
                FROM registry.routing
                WHERE login_code_normalized = @login_code_normalized
                """, connection);
            command.Parameters.Add(new NpgsqlParameter("login_code_normalized", NpgsqlDbType.Text)
            {
                Value = normalized,
            });
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }

            row = new RoutingRow(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetInt64(6), reader.GetString(7));
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return null;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            return null;
        }

        if (!string.Equals(row.LoginCodeNormalized, normalized, StringComparison.Ordinal)
            || row.TenantKind is not ("Production" or "Trial" or "Training" or "Demo")
            || string.IsNullOrWhiteSpace(row.ClusterId)
            || string.IsNullOrWhiteSpace(row.DatabaseName)
            || string.IsNullOrWhiteSpace(row.CredentialRef)
            || row.CredentialVersion < 1
            || row.Status is not ("AwaitingActivation" or "Active"))
        {
            return null;
        }

        string connectionString;
        try
        {
            connectionString = await _credentials.ResolveAsync(
                row.ClusterId, row.CredentialRef, row.CredentialVersion, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }
        catch (Exception)
        {
            // Resolver failures may embed credentials; never surface them.
            return null;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        if (!await VerifyDestinationAsync(connectionString, row, ct).ConfigureAwait(false))
        {
            return null;
        }

        IDbContextFactory<Pencil2DbContext> schoolFactory =
            Pencil2DbContextFactory.CreatePostgreSql(connectionString);
        InvitationEmptinessProof? emptinessProof = null;
        if (_emptinessProofProvider is not null)
        {
            try
            {
                emptinessProof = await _emptinessProofProvider.VerifyEmptyAsync(
                    new InvitationEmptinessVerificationContext(
                        row.TenantId, row.LoginCodeNormalized, row.Status, row.DatabaseName, schoolFactory),
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                emptinessProof = null;
            }
        }
        else if (_schoolDatabaseVerifiedEmptyProvider is not null)
        {
            bool attested = false;
            try
            {
                attested = await _schoolDatabaseVerifiedEmptyProvider(row.TenantId, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                attested = false;
            }

            if (attested)
            {
                var verifier = new LiveSchoolDatabaseEmptinessProofProvider(
                    InvitationEmptinessProofAuthority.ProcessDefault);
                emptinessProof = await verifier.VerifyEmptyAsync(
                    new InvitationEmptinessVerificationContext(
                        row.TenantId, row.LoginCodeNormalized, row.Status, row.DatabaseName, schoolFactory),
                    ct).ConfigureAwait(false);
            }
        }

        return new InvitationTenantDestination(
            row.TenantId,
            row.LoginCodeNormalized,
            schoolFactory,
            emptinessProof is not null)
        {
            EmptinessProof = emptinessProof,
        };
    }

    private static async Task<bool> VerifyDestinationAsync(
        string connectionString, RoutingRow row, CancellationToken ct)
    {
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connectionString)
            {
                SearchPath = "public",
                PersistSecurityInfo = false,
                IncludeErrorDetail = false,
            };
            await using var connection = new NpgsqlConnection(settings.ConnectionString);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("""
                SELECT current_database(),
                       ARRAY(SELECT tenant_id FROM school_identity.identity LIMIT 2),
                       ARRAY(SELECT "MigrationId" FROM public."__EFMigrationsHistory")
                """, connection);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                return false;
            }

            Guid[] identities = reader.GetFieldValue<Guid[]>(1);
            string[] migrations = reader.GetFieldValue<string[]>(2);
            return string.Equals(reader.GetString(0), row.DatabaseName, StringComparison.Ordinal)
                && identities.Length == 1
                && identities[0] == row.TenantId
                && migrations.Length == ExpectedPostgreSqlMigrationIds.Count
                && ExpectedPostgreSqlMigrationIds.SetEquals(migrations);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static HashSet<string> LoadExpectedPostgreSqlMigrationIds()
    {
        HashSet<string> ids = new(StringComparer.Ordinal);
        foreach (Type type in typeof(PostgreSqlMigrationMarker).Assembly.GetTypes())
        {
            MigrationAttribute? attribute = type.GetCustomAttribute<MigrationAttribute>(inherit: false);
            if (attribute is not null && !string.IsNullOrEmpty(attribute.Id))
            {
                ids.Add(attribute.Id);
            }
        }

        return ids;
    }

    private sealed record RoutingRow(
        Guid TenantId,
        string LoginCodeNormalized,
        string Status,
        string ClusterId,
        string DatabaseName,
        string CredentialRef,
        long CredentialVersion,
        string TenantKind);
}

/// <summary>
/// Real wave-8 <see cref="IInvitationActivationPort"/> implementation:
/// limited destination resolution, then the same registry reservation /
/// school-effect / consumption protocol the migrator store and service
/// implement (fingerprint-only storage, atomic conditional updates, one
/// winner under concurrency, same-operation resume without touching the
/// winner's password, append-only audit with secret-free reasons).
/// </summary>
/// <remarks>
/// Interim duplication note (wave-8): <c>Pencil2.Server</c> cannot reference
/// the migrator executable that owns <c>RegistryInvitationStore</c> and
/// <c>FirstDirectorActivationService</c>, so this adapter carries the store
/// and school-effect SQL in this file against the identical schema. The
/// coordinator extraction patch documented in the wave-8 agent-3 report
/// moves those types into <c>Pencil2.Infrastructure.PostgreSql</c> (already
/// referenced by both Server and Migrator) and rewires this adapter to
/// delegate; the SQL below is the behaviour that delegation must preserve.
/// </remarks>
public sealed class InvitationActivationPortAdapter : IInvitationActivationPort
{
    internal const string DefaultActor = "invitation-activation";
    internal const string DefaultReason = "first-directeur-invitation-activated";
    private const string TracePrefix = "invitation-activation:";
    private const string InvalidInvitationErrorCode = "invitation-invalid";
    private const string StoreReason = "first-director-invitation";
    private const string PreviewActor = "invitation-preview";
    private const int MaxOperationIdLength = 128;
    private const int MaxReferenceLength = 256;
    private const int MaxReasonLength = 512;
    private const int MaxTraceLength = 256;
    private const int MinPasswordLength = 8;

    private readonly IInvitationTenantDestinationResolver _resolver;
    private readonly NpgsqlDataSource _registryActivation;
    private readonly IPasswordHasher _hasher;
    private readonly TimeProvider _clock;
    private readonly InvitationEmptinessProofAuthority _proofAuthority;
    private readonly string _actor;
    private readonly string _reason;

    public InvitationActivationPortAdapter(
        IInvitationTenantDestinationResolver resolver,
        NpgsqlDataSource registryActivationSource,
        IPasswordHasher hasher,
        TimeProvider clock,
        string? actor = null,
        string? reason = null,
        InvitationEmptinessProofAuthority? proofAuthority = null)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _registryActivation = registryActivationSource
            ?? throw new ArgumentNullException(nameof(registryActivationSource));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _proofAuthority = proofAuthority ?? InvitationEmptinessProofAuthority.ProcessDefault;
        _actor = RequireReference(actor ?? DefaultActor, nameof(actor), MaxReferenceLength);
        _reason = RequireReference(reason ?? DefaultReason, nameof(reason), MaxReasonLength);
    }

    public async Task<InvitationPreviewResponse?> PreviewAsync(
        string normalizedLoginCode, string invitationToken, CancellationToken ct)
    {
        InvitationTenantDestination? destination =
            await _resolver.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
        if (destination is null)
        {
            return null;
        }

        try
        {
            return await PreviewCoreAsync(
                destination, invitationToken, _clock.GetUtcNow().ToUniversalTime(), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            return null;
        }
    }

    public async Task<InvitationActivationResponse?> ActivateAsync(
        string normalizedLoginCode, InvitationActivationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        InvitationTenantDestination? destination =
            await _resolver.ResolveAsync(normalizedLoginCode, ct).ConfigureAwait(false);
        if (destination is null)
        {
            return null;
        }

        try
        {
            string operationId = RequireReference(
                request.OperationId, nameof(request.OperationId), MaxOperationIdLength);
            string userName = RequireReference(
                request.UserName, nameof(request.UserName), AccountIdentifier.MaxLength);
            string fullName = NormalizeFullName(request.FullName, userName);
            string? email = NormalizeEmail(request.Email);
            string? documentSchoolName = NormalizeOptionalDocumentSchoolName(request.DocumentSchoolName);
            if (string.IsNullOrWhiteSpace(request.InvitationToken)
                || request.NewPassword is null
                || request.NewPassword.Length < MinPasswordLength)
            {
                return null;
            }

            string trace = TracePrefix + operationId;
            DateTimeOffset nowUtc = _clock.GetUtcNow().ToUniversalTime();

            ReserveOutcome reserve = await ReserveCoreAsync(
                destination.TenantId, request.InvitationToken, operationId, _actor, nowUtc, ct)
                .ConfigureAwait(false);
            if (reserve == ReserveOutcome.Rejected)
            {
                return null;
            }

            if (reserve == ReserveOutcome.AlreadyConsumedBySameOperation)
            {
                SchoolEffect existing = await VerifySchoolEffectAsync(
                    destination, userName, operationId, trace, ct).ConfigureAwait(false);
                if (!existing.Matches)
                {
                    return null;
                }

                ConsumeOutcome consumed = await ConsumeCoreAsync(
                    destination.TenantId, request.InvitationToken, operationId, trace, _actor,
                    _clock.GetUtcNow().ToUniversalTime(), ct).ConfigureAwait(false);
                return consumed == ConsumeOutcome.Rejected
                    ? null
                    : Receipt(destination, existing.UserId, userName);
            }

            SchoolEffect effect = await ApplySchoolEffectAsync(
                destination, request.NewPassword, operationId, userName, fullName, email,
                documentSchoolName, trace, ct)
                .ConfigureAwait(false);
            if (!effect.Matches)
            {
                return null;
            }

            ConsumeOutcome confirmation = await ConsumeCoreAsync(
                destination.TenantId, request.InvitationToken, operationId, trace, _actor,
                _clock.GetUtcNow().ToUniversalTime(), ct).ConfigureAwait(false);
            return confirmation == ConsumeOutcome.Rejected
                ? null
                : Receipt(destination, effect.UserId, userName);
        }
        catch (ArgumentException)
        {
            return null;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            return null;
        }
    }

    private static InvitationActivationResponse Receipt(
        InvitationTenantDestination destination, long userId, string userName) =>
        new(destination.TenantId, destination.LoginCodeNormalized,
            InvitationTenantStatuses.Active, userId, userName);

    // ---- Registry store core (same schema/SQL as RegistryInvitationStore) ----

    private enum ReserveOutcome
    {
        Reserved,
        AlreadyReservedBySameOperation,
        AlreadyConsumedBySameOperation,
        Rejected,
    }

    private enum ConsumeOutcome
    {
        Consumed,
        AlreadyConsumedBySameOperation,
        Rejected,
    }

    private sealed record InvitationRow(
        Guid InvitationId,
        string SchoolDisplayName,
        string TokenFingerprintHex,
        string Status,
        DateTimeOffset ExpiresAtUtc,
        string? ReservationOperationId,
        string? ConsumedOperationId,
        string? AccountCreationTraceId);

    private async Task<InvitationPreviewResponse?> PreviewCoreAsync(
        InvitationTenantDestination destination, string? candidateTokenText,
        DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await _registryActivation.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        InvitationRow? current = await ReadCurrentAsync(
            connection, transaction, destination.TenantId, forUpdate: false, ct).ConfigureAwait(false);
        bool conflict = await HasUnresolvedConflictAsync(
            connection, transaction, destination.TenantId, ct).ConfigureAwait(false);

        bool valid = current is not null
            && string.Equals(current.Status, "Issued", StringComparison.Ordinal)
            && nowUtc < current.ExpiresAtUtc
            && !conflict
            && MatchesToken(candidateTokenText, current.TokenFingerprintHex);

        await InsertAuditAsync(connection, transaction, Guid.NewGuid(), destination.TenantId,
            PreviewActor, "invitation.previewed", StoreReason,
            valid ? "succeeded" : "failed", valid ? null : InvalidInvitationErrorCode, nowUtc, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return valid
            ? new InvitationPreviewResponse(
                destination.TenantId, destination.LoginCodeNormalized,
                current!.SchoolDisplayName, current.InvitationId, current.ExpiresAtUtc)
            : null;
    }

    private async Task<ReserveOutcome> ReserveCoreAsync(
        Guid tenantId, string? candidateTokenText, string operationId, string actor,
        DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await _registryActivation.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        InvitationRow? current = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: true, ct).ConfigureAwait(false);
        string? tenantStatus = await ReadTenantStatusAsync(
            connection, transaction, tenantId, ct).ConfigureAwait(false);
        bool conflict = await HasUnresolvedConflictAsync(
            connection, transaction, tenantId, ct).ConfigureAwait(false);

        if (current is null
            || conflict
            || nowUtc >= current.ExpiresAtUtc
            || !MatchesToken(candidateTokenText, current.TokenFingerprintHex))
        {
            return await RejectReserveAsync(
                connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);
        }

        switch (current.Status)
        {
            case "Issued":
            {
                if (!string.Equals(tenantStatus, "AwaitingActivation", StringComparison.Ordinal))
                {
                    return await RejectReserveAsync(
                        connection, transaction, tenantId, actor, operationId, nowUtc, ct)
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
                    reserve.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Text) { Value = operationId });
                    reserve.Parameters.Add(new NpgsqlParameter("reserved_at", NpgsqlDbType.TimestampTz) { Value = nowUtc });
                    reserve.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = current.InvitationId });
                    reserve.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                    int updated = await reserve.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    if (updated != 1)
                    {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                        return await RejectReserveAloneAsync(tenantId, actor, operationId, nowUtc, ct)
                            .ConfigureAwait(false);
                    }
                }

                await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
                    actor, "invitation.reserved", StoreReason, "succeeded", null, nowUtc, ct)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
                return ReserveOutcome.Reserved;
            }

            case "Reserved":
                if (string.Equals(current.ReservationOperationId, operationId, StringComparison.Ordinal))
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return ReserveOutcome.AlreadyReservedBySameOperation;
                }

                return await RejectReserveAsync(
                    connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);

            case "Consumed":
                if (string.Equals(current.ConsumedOperationId, operationId, StringComparison.Ordinal))
                {
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                    return ReserveOutcome.AlreadyConsumedBySameOperation;
                }

                return await RejectReserveAsync(
                    connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);

            default:
                return await RejectReserveAsync(
                    connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);
        }
    }

    private async Task<ConsumeOutcome> ConsumeCoreAsync(
        Guid tenantId, string? candidateTokenText, string operationId, string trace,
        string actor, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await _registryActivation.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        InvitationRow? current = await ReadCurrentAsync(
            connection, transaction, tenantId, forUpdate: true, ct).ConfigureAwait(false);
        string? tenantStatus = await ReadTenantStatusAsync(
            connection, transaction, tenantId, ct).ConfigureAwait(false);
        bool conflict = await HasUnresolvedConflictAsync(
            connection, transaction, tenantId, ct).ConfigureAwait(false);

        if (current is null
            || conflict
            || nowUtc >= current.ExpiresAtUtc
            || !MatchesToken(candidateTokenText, current.TokenFingerprintHex))
        {
            return await RejectConsumeAsync(
                connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);
        }

        if (string.Equals(current.Status, "Reserved", StringComparison.Ordinal)
            && string.Equals(current.ReservationOperationId, operationId, StringComparison.Ordinal))
        {
            if (tenantStatus is not ("AwaitingActivation" or "Active"))
            {
                return await RejectConsumeAsync(
                    connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);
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
                consume.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Text) { Value = operationId });
                consume.Parameters.Add(new NpgsqlParameter("consumed_at", NpgsqlDbType.TimestampTz) { Value = nowUtc });
                consume.Parameters.Add(new NpgsqlParameter("trace_id", NpgsqlDbType.Text) { Value = trace });
                consume.Parameters.Add(new NpgsqlParameter("invitation_id", NpgsqlDbType.Uuid) { Value = current.InvitationId });
                consume.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                int updated = await consume.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (updated != 1)
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    return await RejectConsumeAloneAsync(tenantId, actor, operationId, nowUtc, ct)
                        .ConfigureAwait(false);
                }
            }

            bool activated = await ActivateTenantAsync(connection, transaction, tenantId, ct)
                .ConfigureAwait(false);
            await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
                actor, "invitation.consumed", StoreReason, "succeeded", null, nowUtc, ct)
                .ConfigureAwait(false);
            if (activated)
            {
                await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
                    actor, "tenant.activated", StoreReason, "succeeded", null, nowUtc, ct)
                    .ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return ConsumeOutcome.Consumed;
        }

        if (string.Equals(current.Status, "Consumed", StringComparison.Ordinal)
            && string.Equals(current.ConsumedOperationId, operationId, StringComparison.Ordinal)
            && string.Equals(current.AccountCreationTraceId, trace, StringComparison.Ordinal))
        {
            if (tenantStatus == "AwaitingActivation")
            {
                bool repaired = await ActivateTenantAsync(connection, transaction, tenantId, ct)
                    .ConfigureAwait(false);
                if (repaired)
                {
                    await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
                        actor, "tenant.activated", StoreReason, "succeeded", null, nowUtc, ct)
                        .ConfigureAwait(false);
                }
            }
            else if (tenantStatus != "Active")
            {
                return await RejectConsumeAsync(
                    connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return ConsumeOutcome.AlreadyConsumedBySameOperation;
        }

        return await RejectConsumeAsync(
            connection, transaction, tenantId, actor, operationId, nowUtc, ct).ConfigureAwait(false);
    }

    private static async Task<ReserveOutcome> RejectReserveAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId,
        string actor, string operationId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
            actor, "invitation.reserved", StoreReason, "failed", InvalidInvitationErrorCode, nowUtc, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return ReserveOutcome.Rejected;
    }

    private async Task<ReserveOutcome> RejectReserveAloneAsync(
        Guid tenantId, string actor, string operationId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await _registryActivation.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
            actor, "invitation.reserved", StoreReason, "failed", InvalidInvitationErrorCode, nowUtc, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return ReserveOutcome.Rejected;
    }

    private static async Task<ConsumeOutcome> RejectConsumeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId,
        string actor, string operationId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
            actor, "invitation.consumed", StoreReason, "failed", InvalidInvitationErrorCode, nowUtc, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return ConsumeOutcome.Rejected;
    }

    private async Task<ConsumeOutcome> RejectConsumeAloneAsync(
        Guid tenantId, string actor, string operationId, DateTimeOffset nowUtc, CancellationToken ct)
    {
        await using NpgsqlConnection connection =
            await _registryActivation.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, AuditOperationId(operationId), tenantId,
            actor, "invitation.consumed", StoreReason, "failed", InvalidInvitationErrorCode, nowUtc, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return ConsumeOutcome.Rejected;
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

    private static async Task<string?> ReadTenantStatusAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id", connection, transaction);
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
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is true;
    }

    private static async Task<InvitationRow?> ReadCurrentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId,
        bool forUpdate, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT invitation_id, school_display_name, token_fingerprint_hex, status,
                   expires_at_utc, reservation_operation_id, consumed_operation_id,
                   account_creation_trace_id
            FROM registry.invitations
            WHERE tenant_id = @tenant_id
            ORDER BY issued_at_utc DESC, invitation_id DESC
            LIMIT 1
            """ + (forUpdate ? " FOR UPDATE" : string.Empty), connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new InvitationRow(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetFieldValue<DateTimeOffset>(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7))
            : null;
    }

    private static async Task InsertAuditAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId,
        Guid tenantId, string actor, string action, string reason, string outcome,
        string? errorCode, DateTimeOffset nowUtc, CancellationToken ct)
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

    // ---- School effect core (same markers as FirstDirectorActivationService) ----

    private sealed record SchoolEffect(bool Matches, bool Created, long UserId);

    private async Task<SchoolEffect> ApplySchoolEffectAsync(
        InvitationTenantDestination destination, string newPassword, string operationId,
        string userName, string fullName, string? email, string? documentSchoolName, string trace,
        CancellationToken ct)
    {
        await using Pencil2DbContext db =
            await destination.SchoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        try
        {
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
            await RequireTenantIdentityAsync(db, destination.TenantId, ct).ConfigureAwait(false);

            List<UserAccount> users = await db.Users.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            SchoolEffect result;
            if (users.Count == 0)
            {
                bool verifiedInTx = destination.SchoolDatabaseVerifiedEmpty
                    && await SchoolDatabaseEmptinessInTxVerifier.VerifyProofAndEmptinessInTransactionAsync(
                        db,
                        destination.TenantId,
                        destination.LoginCodeNormalized,
                        destination.EmptinessProof,
                        _proofAuthority,
                        ct).ConfigureAwait(false);
                if (!verifiedInTx)
                {
                    await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                    return new SchoolEffect(false, false, 0);
                }

                var user = new UserAccount
                {
                    Name = userName,
                    FullName = fullName,
                    Email = email,
                    Role = Roles.Directeur,
                    TemporaryPasswordExpiresAtUtc = null,
                    PasswordHash = _hasher.Hash(newPassword),
                    Disabled = false,
                    MustChangePassword = false,
                    Revision = 0,
                };
                db.Users.Add(user);
                using (AuditSaveChangesInterceptor.WithReason(_reason))
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                await UpsertSettingAsync(db, OperationIdSettingKey(user.Id), operationId, ct)
                    .ConfigureAwait(false);
                await UpsertSettingAsync(db, InvitationTraceSettingKey(user.Id), trace, ct)
                    .ConfigureAwait(false);
                if (documentSchoolName is not null)
                {
                    await UpsertSchoolIdentityAsync(db, SchoolIdentityKeys.SchoolName, documentSchoolName, ct)
                        .ConfigureAwait(false);
                    await UpsertSchoolIdentityAsync(db, SchoolIdentityKeys.SchoolNameProvisional, "true", ct)
                        .ConfigureAwait(false);
                }

                using (AuditSaveChangesInterceptor.WithReason(DefaultReason))
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                result = new SchoolEffect(true, true, user.Id);
            }
            else if (users.Count == 1)
            {
                result = await MatchExistingAsync(db, users[0], userName, operationId, trace, ct)
                    .ConfigureAwait(false);
            }
            else
            {
                result = new SchoolEffect(false, false, 0);
            }

            if (result.Matches)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            }

            return result;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<SchoolEffect> VerifySchoolEffectAsync(
        InvitationTenantDestination destination, string userName, string operationId,
        string trace, CancellationToken ct)
    {
        await using Pencil2DbContext db =
            await destination.SchoolFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using IDbContextTransaction transaction =
            await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct).ConfigureAwait(false);
        try
        {
            await PostgresAdvisoryLocks.AcquireAccountLockAsync(db, ct).ConfigureAwait(false);
            await RequireTenantIdentityAsync(db, destination.TenantId, ct).ConfigureAwait(false);

            List<UserAccount> users = await db.Users.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
            SchoolEffect result = users.Count == 1
                ? await MatchExistingAsync(db, users[0], userName, operationId, trace, ct)
                    .ConfigureAwait(false)
                : new SchoolEffect(false, false, 0);

            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<SchoolEffect> MatchExistingAsync(
        Pencil2DbContext db, UserAccount existing, string userName,
        string operationId, string trace, CancellationToken ct)
    {
        string? marker = await ReadSettingAsync(db, OperationIdSettingKey(existing.Id), ct)
            .ConfigureAwait(false);
        string? storedTrace = await ReadSettingAsync(db, InvitationTraceSettingKey(existing.Id), ct)
            .ConfigureAwait(false);
        bool matches = IsMatchingAccount(existing, userName)
            && string.Equals(marker, operationId, StringComparison.Ordinal)
            && string.Equals(storedTrace, trace, StringComparison.Ordinal);
        return new SchoolEffect(matches, false, matches ? existing.Id : 0);
    }

    private static bool IsMatchingAccount(UserAccount user, string userName) =>
        !user.Disabled
        && string.Equals(Roles.Normalize(user.Role), Roles.Directeur, StringComparison.Ordinal)
        && string.Equals(user.Name.Trim(), userName, StringComparison.OrdinalIgnoreCase);

    private static string OperationIdSettingKey(long userId) =>
        string.Create(CultureInfo.InvariantCulture, $"first_directeur.operation_id:{userId}");

    private static string InvitationTraceSettingKey(long userId) =>
        string.Create(CultureInfo.InvariantCulture, $"first_directeur.invitation_trace:{userId}");

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Fixed SELECT text against the tenant identity table; no caller value is interpolated.")]
    private static async Task RequireTenantIdentityAsync(
        Pencil2DbContext db, Guid tenantId, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql())
        {
            return;
        }

        List<string> present = await db.Database
            .SqlQuery<string>($"SELECT COALESCE(to_regclass('school_identity.identity')::text, '') AS \"Value\"")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (present.Count == 0 || string.IsNullOrEmpty(present[0]))
        {
            throw new InvalidOperationException(
                "The school database tenant identity has not been fixed yet; activation cannot continue.");
        }

        List<Guid> rows = await db.Database
            .SqlQuery<Guid>($"SELECT tenant_id AS \"Value\" FROM school_identity.identity LIMIT 2")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (rows.Count != 1 || rows[0] != tenantId)
        {
            throw new InvalidOperationException(
                "The school database tenant identity does not match the registry tenant; activation is refused.");
        }
    }

    private static async Task UpsertSchoolIdentityAsync(
        Pencil2DbContext db, string key, string value, CancellationToken ct)
    {
        SchoolIdentityRow? row = await db.SchoolIdentity.FirstOrDefaultAsync(s => s.Key == key, ct)
            .ConfigureAwait(false);
        if (row is null)
        {
            db.SchoolIdentity.Add(new SchoolIdentityRow { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }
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

    private static async Task<string?> ReadSettingAsync(
        Pencil2DbContext db, string key, CancellationToken ct)
    {
        SettingRow? row = await db.Settings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == key, ct)
            .ConfigureAwait(false);
        return row?.Value;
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

    // ---- Token fingerprint helpers (same encoding as the migrator store) ----

    private static bool TryDecodeTokenText(string? tokenText, out byte[]? tokenBytes)
    {
        tokenBytes = null;
        if (string.IsNullOrWhiteSpace(tokenText) || tokenText.Length != 43)
        {
            return false;
        }

        string base64 = tokenText.Trim().Replace('-', '+').Replace('_', '/');
        switch (base64.Length % 4)
        {
            case 0:
                break;
            case 2:
                base64 += "==";
                break;
            case 3:
                base64 += "=";
                break;
            default:
                return false;
        }

        try
        {
            byte[] decoded = Convert.FromBase64String(base64);
            if (decoded.Length != 32)
            {
                return false;
            }

            string canonical = Convert.ToBase64String(decoded)
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (!string.Equals(canonical, tokenText.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            tokenBytes = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool MatchesToken(string? candidateTokenText, string? storedFingerprintHex)
    {
        if (storedFingerprintHex is null || storedFingerprintHex.Length != 64)
        {
            return false;
        }

        foreach (char c in storedFingerprintHex)
        {
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!isHex)
            {
                return false;
            }
        }

        if (!TryDecodeTokenText(candidateTokenText, out byte[]? candidateBytes) || candidateBytes is null)
        {
            return false;
        }

        byte[] candidateHash = SHA256.HashData(candidateBytes);
        byte[] storedHash = Convert.FromHexString(storedFingerprintHex);
        return CryptographicOperations.FixedTimeEquals(candidateHash, storedHash);
    }

    // ---- Shared validation helpers ----

    private static Guid AuditOperationId(string operationId)
    {
        if (Guid.TryParse(operationId, out Guid parsed))
        {
            return parsed;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(operationId));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static string RequireReference(string? value, string paramName, int maxLength)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > maxLength || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("A non-empty value within the allowed length is required.", paramName);
        }

        return trimmed;
    }

    private static string NormalizeFullName(string? value, string userName)
    {
        string trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return userName;
        }

        if (trimmed.Length > 512 || trimmed.Any(char.IsControl))
        {
            throw new ArgumentException("The display name exceeds the allowed length.", nameof(value));
        }

        return trimmed;
    }

    private static string? NormalizeEmail(string? value)
    {
        string? normalized = AccountIdentifier.NormalizeOptional(value);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length > 512 || normalized.Any(char.IsControl))
        {
            throw new ArgumentException("The email exceeds the allowed length.", nameof(value));
        }

        return normalized;
    }

    private static string? NormalizeOptionalDocumentSchoolName(string? value)
    {
        string? normalized = InvitationConstants.NormalizeOptionalDocumentSchoolName(value);
        if (normalized is null)
        {
            return null;
        }

        if (normalized.Length > 512 || normalized.Any(char.IsControl))
        {
            throw new ArgumentException("The document school name exceeds the allowed length.", nameof(value));
        }

        return normalized;
    }
}
