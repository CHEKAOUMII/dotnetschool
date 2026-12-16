using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Server.DirectorLicensing;

/// <summary>Request body of <c>POST /api/v1/director/invitations/redeem</c>.</summary>
internal sealed record DirectorInvitationRedeemRequest(string? Code);

/// <summary>Outcome of one redemption attempt. Only <see cref="Redeemed"/> and
/// <see cref="AlreadyRedeemedBySameDirector"/> carry an assignment id.</summary>
internal enum DirectorInvitationRedeemStatus
{
    Redeemed = 0,
    AlreadyRedeemedBySameDirector = 1,
    InvalidCode = 2,
    WrongDirector = 3,
    AccountNotVerified = 4,
    NotReady = 5,
    DirectorAssignedElsewhere = 6,
}

internal sealed record DirectorInvitationRedeemResult(
    DirectorInvitationRedeemStatus Status,
    Guid? AssignmentId);

/// <summary>
/// Unit 07 web slice: school provisioning is executed outside HTTP by the
/// trusted lifecycle provisioner (migrator); this module exposes only the
/// personal-session invitation redemption endpoint. It holds no DDL
/// privilege, creates no local password and creates no tenant database. The
/// parent host mounts it under its director session filter; the actor is
/// taken from that verified session item (falling back to
/// <see cref="IDirectorSessions"/>), never from request JSON.
/// </summary>
internal sealed class DirectorProvisioningModule : IDirectorModule
{
    public DirectorProvisioningModule()
    {
    }

    public void Register(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
    }

    public void Map(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        routes.MapPost("/api/v1/director/invitations/redeem", RedeemAsync);
    }

    private static async Task<IResult> RedeemAsync(
        HttpContext http, DirectorInvitationRedeemRequest? request, CancellationToken ct)
    {
        Guid? actor = await ResolveActorAsync(http, ct).ConfigureAwait(false);
        if (actor is null || actor.Value == Guid.Empty)
        {
            return Results.Json(new { error = "director-session-required" }, statusCode: 401);
        }

        // A missing/blank code is a field error; a well-formed but unknown,
        // expired, foreign or not-ready code is deliberately uniform (404)
        // so the endpoint cannot be used to probe other directors' codes.
        // The presented code itself is never logged or echoed.
        if (string.IsNullOrWhiteSpace(request?.Code))
        {
            return Results.Json(new { error = "invitation-code-required" }, statusCode: 422);
        }

        DirectorDatabase? database = http.RequestServices.GetService<DirectorDatabase>();
        if (database is null)
        {
            return Results.Json(new { error = "director-registry-unavailable" }, statusCode: 503);
        }

        TimeProvider clock = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        var redeemer = new DirectorInvitationRedeemer(database.Identity, clock);
        DirectorInvitationRedeemResult result;
        try
        {
            result = await redeemer.RedeemAsync(actor.Value, request.Code, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (NpgsqlException)
        {
            // Registry unreachable/misconfigured: retryable, secret-free.
            return Results.Json(new { error = "director-registry-unavailable" }, statusCode: 503);
        }

        return result.Status switch
        {
            DirectorInvitationRedeemStatus.Redeemed
                or DirectorInvitationRedeemStatus.AlreadyRedeemedBySameDirector
                => Results.Ok(new { assignmentId = result.AssignmentId }),
            DirectorInvitationRedeemStatus.AccountNotVerified
                => Results.Json(new { error = "director-account-not-verified" }, statusCode: 403),
            DirectorInvitationRedeemStatus.DirectorAssignedElsewhere
                => Results.Json(new { error = "director-already-assigned" }, statusCode: 409),
            _ => Results.Json(new { error = "invitation-not-found" }, statusCode: 404),
        };
    }

    private static async Task<Guid?> ResolveActorAsync(HttpContext http, CancellationToken ct)
    {
        // Same item key the parent's endpoint filter populates for
        // DirectorActor.Id(http); replicated here so a missing filter entry
        // degrades to the session service instead of throwing.
        if (http.Items[typeof(DirectorActor)] is Guid actor && actor != Guid.Empty)
        {
            return actor;
        }

        IDirectorSessions? sessions = http.RequestServices.GetService<IDirectorSessions>();
        return sessions is null
            ? null
            : await sessions.AuthenticateAsync(http, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Atomic redemption on the identity data source: locks the invitation,
/// school request and provisioning operation, verifies the invitation is
/// bound to this (verified) director and to an
/// <c>InvitationReady</c> request, then in one transaction consumes the
/// code, creates the single <c>Verified</c> assignment (no local password,
/// no local user id yet), completes the request and operation, and appends
/// the audit event. Re-presenting the same code by the same director after
/// a lost response returns the already-created assignment without creating
/// a second one; every other second presentation is rejected unchanged.
/// </summary>
internal sealed class DirectorInvitationRedeemer
{
    private readonly NpgsqlDataSource _identity;
    private readonly TimeProvider _clock;

    internal DirectorInvitationRedeemer(NpgsqlDataSource identity, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(identity);
        _identity = identity;
        _clock = clock ?? TimeProvider.System;
    }

    internal async Task<DirectorInvitationRedeemResult> RedeemAsync(
        Guid directorId, string? code, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(directorId, Guid.Empty);
        if (!DirectorInvitationCode.TryComputeFingerprintHex(code, out string? fingerprint)
            || fingerprint is null)
        {
            return new DirectorInvitationRedeemResult(DirectorInvitationRedeemStatus.InvalidCode, null);
        }

        DateTimeOffset now = _clock.GetUtcNow().ToUniversalTime();
        await using NpgsqlConnection connection = await _identity.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            DirectorInvitationRedeemResult result = await RedeemInTransactionAsync(
                connection, transaction, directorId, fingerprint, now, ct).ConfigureAwait(false);
            if (result.Status is DirectorInvitationRedeemStatus.Redeemed
                or DirectorInvitationRedeemStatus.AlreadyRedeemedBySameDirector)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            throw;
        }
        catch
        {
            await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<DirectorInvitationRedeemResult> RedeemInTransactionAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        string fingerprintHex,
        DateTimeOffset now,
        CancellationToken ct)
    {
        InvitationRow? invitation = await LoadInvitationByFingerprintAsync(
            connection, transaction, fingerprintHex, ct).ConfigureAwait(false);
        if (invitation is null)
        {
            return Failed(DirectorInvitationRedeemStatus.InvalidCode);
        }

        if (string.Equals(invitation.Status, "Consumed", StringComparison.Ordinal))
        {
            return await ReplayConsumedAsync(connection, transaction, invitation, directorId, ct)
                .ConfigureAwait(false);
        }

        if (!string.Equals(invitation.Status, "Issued", StringComparison.Ordinal)
            || DirectorInvitationCode.IsExpired(invitation.ExpiresAt, now)
            || invitation.ExpectedDirectorId != directorId)
        {
            return Failed(invitation.ExpectedDirectorId != directorId
                ? DirectorInvitationRedeemStatus.WrongDirector
                : DirectorInvitationRedeemStatus.InvalidCode);
        }

        // Serialize assignment creation per tenant so two different
        // invitations for one tenant (or a racing repeat) cannot both pass
        // the "no active assignment yet" check below.
        await using (var tenantLock = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", connection, transaction))
        {
            tenantLock.Parameters.Add(new NpgsqlParameter("key", NpgsqlDbType.Text)
            {
                Value = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"director.assignments.{invitation.TenantId:N}"),
            });
            await tenantLock.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        bool? verified = await LoadAccountVerifiedAsync(connection, transaction, directorId, ct)
            .ConfigureAwait(false);
        if (verified is null)
        {
            return Failed(DirectorInvitationRedeemStatus.WrongDirector);
        }

        if (verified.Value is false)
        {
            return Failed(DirectorInvitationRedeemStatus.AccountNotVerified);
        }

        SchoolRequestRow? request = await LoadSchoolRequestForUpdateAsync(
            connection, transaction, invitation.SchoolRequestId, ct).ConfigureAwait(false);
        if (request is null
            || request.DirectorId != directorId
            || request.TenantId != invitation.TenantId)
        {
            return Failed(DirectorInvitationRedeemStatus.InvalidCode);
        }

        string? operationStatus = await LoadProvisioningOperationStatusAsync(
            connection, transaction, invitation.ProvisioningOperationId, ct).ConfigureAwait(false);
        if (!string.Equals(request.Status, "InvitationReady", StringComparison.Ordinal)
            || !string.Equals(operationStatus, "InvitationReady", StringComparison.Ordinal))
        {
            // A code exists only after tenant-database identity verification,
            // so drift from InvitationReady means this code must not redeem.
            return Failed(DirectorInvitationRedeemStatus.NotReady);
        }

        Guid? tenantAssignment = await LoadActiveAssignmentIdAsync(
            connection, transaction, invitation.TenantId, directorId, ct).ConfigureAwait(false);
        // LoadActiveAssignmentIdAsync returns the tenant's active assignment
        // owned by this director, or Guid.Empty when another director owns
        // it, or null when the tenant has none yet. The sentinel is kept
        // explicit here because the empty Guid can never be a real row id.
        if (tenantAssignment == Guid.Empty)
        {
            return Failed(DirectorInvitationRedeemStatus.WrongDirector);
        }

        if (tenantAssignment is not null)
        {
            return await CompleteWithAssignmentAsync(
                connection, transaction, invitation, tenantAssignment.Value, directorId, now, ct)
                .ConfigureAwait(false);
        }

        bool assignedElsewhere = await DirectorAssignedElsewhereAsync(
            connection, transaction, directorId, invitation.TenantId, ct).ConfigureAwait(false);
        if (assignedElsewhere)
        {
            return Failed(DirectorInvitationRedeemStatus.DirectorAssignedElsewhere);
        }

        Guid assignmentId = Guid.NewGuid();
        await InsertAssignmentAsync(
            connection, transaction, assignmentId, directorId, invitation.TenantId, now, ct)
            .ConfigureAwait(false);
        return await CompleteWithAssignmentAsync(
            connection, transaction, invitation, assignmentId, directorId, now, ct)
            .ConfigureAwait(false);
    }

    private static async Task<DirectorInvitationRedeemResult> ReplayConsumedAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        InvitationRow invitation,
        Guid directorId,
        CancellationToken ct)
    {
        if (invitation.ConsumedBy != directorId || invitation.AssignmentId is null)
        {
            return Failed(DirectorInvitationRedeemStatus.WrongDirector);
        }

        (Guid AssignmentDirectorId, Guid AssignmentTenantId)? assignment =
            await LoadAssignmentOwnerAsync(connection, transaction, invitation.AssignmentId.Value, ct)
                .ConfigureAwait(false);
        if (assignment is null
            || assignment.Value.AssignmentDirectorId != directorId
            || assignment.Value.AssignmentTenantId != invitation.TenantId)
        {
            return Failed(DirectorInvitationRedeemStatus.InvalidCode);
        }

        // Lost-response replay: same director, same code, same assignment.
        // No second assignment, event or transition is written.
        return new DirectorInvitationRedeemResult(
            DirectorInvitationRedeemStatus.AlreadyRedeemedBySameDirector,
            invitation.AssignmentId.Value);
    }

    private static async Task<DirectorInvitationRedeemResult> CompleteWithAssignmentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        InvitationRow invitation,
        Guid assignmentId,
        Guid directorId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        int consumed = await ExecuteAsync(
            connection, transaction,
            """
            UPDATE director.invitations
            SET status = 'Consumed', consumed_by = @director_id,
                consumed_at = @consumed_at, assignment_id = @assignment_id
            WHERE id = @invitation_id AND status = 'Issued'
            """,
            ct,
            ("director_id", directorId),
            ("consumed_at", now),
            ("assignment_id", assignmentId),
            ("invitation_id", invitation.Id)).ConfigureAwait(false);
        if (consumed != 1)
        {
            return Failed(DirectorInvitationRedeemStatus.InvalidCode);
        }

        int requestCompleted = await ExecuteAsync(
            connection, transaction,
            """
            UPDATE director.school_requests
            SET status = 'Completed', revision = revision + 1
            WHERE id = @request_id AND status = 'InvitationReady'
            """,
            ct,
            ("request_id", invitation.SchoolRequestId)).ConfigureAwait(false);
        if (requestCompleted != 1)
        {
            return Failed(DirectorInvitationRedeemStatus.NotReady);
        }

        int operationCompleted = await ExecuteAsync(
            connection, transaction,
            """
            UPDATE director.provisioning_operations
            SET status = 'Completed', current_step = 'Completed',
                revision = revision + 1, updated_at = @now, last_error_code = NULL
            WHERE id = @operation_id AND status = 'InvitationReady'
            """,
            ct,
            ("now", now),
            ("operation_id", invitation.ProvisioningOperationId)).ConfigureAwait(false);
        if (operationCompleted != 1)
        {
            return Failed(DirectorInvitationRedeemStatus.NotReady);
        }

        await ExecuteAsync(
            connection, transaction,
            """
            INSERT INTO director.events (id, actor_id, resource_id, kind, occurred_at)
            VALUES (@event_id, @actor_id, @resource_id, 'director.invitation.redeemed', @occurred_at)
            """,
            ct,
            ("event_id", Guid.NewGuid()),
            ("actor_id", directorId),
            ("resource_id", assignmentId),
            ("occurred_at", now)).ConfigureAwait(false);

        return new DirectorInvitationRedeemResult(DirectorInvitationRedeemStatus.Redeemed, assignmentId);
    }

    private sealed record InvitationRow(
        Guid Id,
        Guid ProvisioningOperationId,
        Guid SchoolRequestId,
        Guid TenantId,
        Guid ExpectedDirectorId,
        string Status,
        DateTimeOffset ExpiresAt,
        Guid? ConsumedBy,
        Guid? AssignmentId);

    private sealed record SchoolRequestRow(Guid DirectorId, Guid? TenantId, string Status);

    private static async Task<InvitationRow?> LoadInvitationByFingerprintAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string fingerprintHex, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, provisioning_operation_id, school_request_id, tenant_id,
                   expected_director_id, status, expires_at, consumed_by, assignment_id
            FROM director.invitations
            WHERE code_fingerprint = @fingerprint
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("fingerprint", NpgsqlDbType.Text) { Value = fingerprintHex });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new InvitationRow(
            reader.GetGuid(0),
            reader.GetGuid(1),
            reader.GetGuid(2),
            reader.GetGuid(3),
            reader.GetGuid(4),
            reader.GetString(5),
            reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetGuid(7),
            reader.IsDBNull(8) ? null : reader.GetGuid(8));
    }

    private static async Task<bool?> LoadAccountVerifiedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid directorId, CancellationToken ct)
    {
        // The identity unit marks a verified account Active (status +
        // verified_at together); either alone is not a verified account.
        await using var command = new NpgsqlCommand("""
            SELECT status = 'Active' AND verified_at IS NOT NULL
            FROM director.accounts
            WHERE id = @director_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is bool verified ? verified : null;
    }

    private static async Task<SchoolRequestRow?> LoadSchoolRequestForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid requestId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT director_id, tenant_id, status
            FROM director.school_requests
            WHERE id = @request_id
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("request_id", NpgsqlDbType.Uuid) { Value = requestId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return new SchoolRequestRow(
            reader.GetGuid(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.GetString(2));
    }

    private static async Task<string?> LoadProvisioningOperationStatusAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT status
            FROM director.provisioning_operations
            WHERE id = @operation_id
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("operation_id", NpgsqlDbType.Uuid) { Value = operationId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar as string;
    }

    /// <summary>
    /// The tenant's active assignment: its id when owned by
    /// <paramref name="directorId"/>, <see cref="Guid.Empty"/> when another
    /// director owns the tenant's active assignment, null when none exists.
    /// </summary>
    private static async Task<Guid?> LoadActiveAssignmentIdAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid tenantId, Guid directorId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT id, director_id
            FROM director.assignments
            WHERE tenant_id = @tenant_id AND status IN ('Verified', 'Active', 'Ending')
            ORDER BY id
            LIMIT 1
            FOR UPDATE
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return reader.GetGuid(1) == directorId ? reader.GetGuid(0) : Guid.Empty;
    }

    private static async Task<(Guid AssignmentDirectorId, Guid AssignmentTenantId)?> LoadAssignmentOwnerAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid assignmentId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT director_id, tenant_id
            FROM director.assignments
            WHERE id = @assignment_id
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("assignment_id", NpgsqlDbType.Uuid) { Value = assignmentId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? (reader.GetGuid(0), reader.GetGuid(1))
            : null;
    }

    private static async Task<bool> DirectorAssignedElsewhereAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid directorId, Guid tenantId, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1 FROM director.assignments
                WHERE director_id = @director_id AND tenant_id <> @tenant_id
                  AND status IN ('Verified', 'Active', 'Ending'))
            """, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("director_id", NpgsqlDbType.Uuid) { Value = directorId });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        object? scalar = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return scalar is true;
    }

    private static async Task InsertAssignmentAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction,
        Guid assignmentId, Guid directorId, Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        // local_user_id stays null: linking the personal account to a local
        // school user is the school-session unit's job, and this unit must
        // not mint a local password that could bypass the assignment.
        await ExecuteAsync(
            connection, transaction,
            """
            INSERT INTO director.assignments
                (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES
                (@assignment_id, @director_id, @tenant_id, NULL, 'Verified', 1, @starts_at, NULL)
            """,
            ct,
            ("assignment_id", assignmentId),
            ("director_id", directorId),
            ("tenant_id", tenantId),
            ("starts_at", now)).ConfigureAwait(false);
    }

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct,
        params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter(name, value) { Value = value });
        }

        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static DirectorInvitationRedeemResult Failed(DirectorInvitationRedeemStatus status) =>
        new(status, null);

    private static async Task RollbackQuietlyAsync(NpgsqlTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Disposal discards the transaction; never mask the real outcome.
        }
    }
}
