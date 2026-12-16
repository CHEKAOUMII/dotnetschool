using System.Data;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Migrator.Schools.DirectorLicenses.Discovery;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Cutover;

/// <summary>
/// Controlled per-tenant entitlement cutover for unit 17B (verification
/// V21/V22/V24/V25) over PostgreSQL 19. One call converts (or freezes, or
/// rolls back) exactly one tenant, inside a single transaction on the
/// registry connection — the database that also holds the shared
/// <c>director</c> schema of <c>Schema/00-core.sql</c>:
/// <list type="bullet">
/// <item>locks the tenant row, then the entitlement-source row, then any
/// personal licence/assignment rows (fixed order, no cycles);</item>
/// <item>re-reads the legacy subscription/ledger facts and rejects the call
/// when they no longer match the consumed 17A report (stale snapshot);</item>
/// <item>replays are idempotent: the same operation id with the same inputs
/// returns the recorded outcome without writing; a different operation that
/// already reached the target mode is likewise a no-op;</item>
/// <item>Personal with a dated legacy balance preserves the exact period
/// once as a Paid personal licence plus ledger row; an existing different
/// personal licence (for example a Trial) is a conflict, never an
/// overwrite;</item>
/// <item>every applied transition appends one immutable rollover marker and
/// stamps <c>entitlement_sources.migration_operation_id</c> in the same
/// transaction, so the legacy write path is locked exactly when the new
/// source becomes authoritative (the <c>17-guards.sql</c> triggers then
/// reject legacy renew/extend writes at the database level).</item>
/// </list>
/// The service never touches <c>registry.tenants.status</c>: operational
/// suspension and entitlement source are independent states, and a disabled
/// local director or suspended tenant keeps its state through linking.
/// Nothing here runs automatically: callers invoke one tenant at a time
/// after the documented manual matching gate. No live data is touched by
/// the synthetic tests that exercise this API.
/// </summary>
public static class DirectorLicensePostgresCutover
{
    /// <summary>
    /// Ensures the immutable rollover marker schema on an open registry
    /// connection, in its own transaction under the unit advisory lock.
    /// Safe to repeat. Core director/registry tables must already exist.
    /// </summary>
    /// <param name="connection">Open PostgreSQL 19 registry connection.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task EnsureCutoverSchemaAsync(NpgsqlConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        EnsureOpenOnPostgreSql19(connection);

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockCutoverAsync(connection, transaction, ct).ConfigureAwait(false);
        await RequireCoreTablesAsync(connection, transaction, ct).ConfigureAwait(false);
        await ExecuteAsync(
            connection, transaction, DirectorLicenseCutoverSchema.MarkerSchemaSql, ct)
            .ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Applies one cutover request without a fresh full-snapshot recheck.</summary>
    /// <param name="connection">Open PostgreSQL 19 registry connection.</param>
    /// <param name="report">The 17A discovery report the request was reviewed against.</param>
    /// <param name="request">Per-tenant cutover request (operation id is the idempotency key).</param>
    /// <param name="nowUtc">Switch instant stored in the sources row and marker; defaults to system UTC when unset.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Applied, AlreadyApplied, or Rejected with stable reason codes.</returns>
    public static Task<DirectorLicenseCutoverResult> CutoverAsync(
        NpgsqlConnection connection,
        DirectorLicenseDiscoveryReport report,
        DirectorLicenseCutoverRequest request,
        DateTimeOffset nowUtc = default,
        CancellationToken ct = default) =>
        CutoverAsync(connection, report, freshSnapshot: null, request, nowUtc, ct);

    /// <summary>
    /// Applies one cutover request. When <paramref name="freshSnapshot"/> is
    /// supplied, its fingerprint is recomputed with the 17A matcher and must
    /// equal the report fingerprint before anything is written; the
    /// per-tenant legacy re-read inside the transaction always runs.
    /// </summary>
    /// <param name="connection">Open PostgreSQL 19 registry connection.</param>
    /// <param name="report">The 17A discovery report the request was reviewed against.</param>
    /// <param name="freshSnapshot">
    /// Optional newly read legacy snapshot of all institutions, used only
    /// for its recomputed fingerprint.
    /// </param>
    /// <param name="request">Per-tenant cutover request (operation id is the idempotency key).</param>
    /// <param name="nowUtc">Switch instant stored in the sources row and marker; defaults to system UTC when unset.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Applied, AlreadyApplied, or Rejected with stable reason codes.</returns>
    public static async Task<DirectorLicenseCutoverResult> CutoverAsync(
        NpgsqlConnection connection,
        DirectorLicenseDiscoveryReport report,
        IReadOnlyList<DirectorLicenseLegacyInstitution>? freshSnapshot,
        DirectorLicenseCutoverRequest request,
        DateTimeOffset nowUtc = default,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(request);
        EnsureOpenOnPostgreSql19(connection);

        DirectorLicenseCutoverPlanResult planned =
            DirectorLicenseCutoverPlanner.Plan(report, request);
        if (!planned.IsValid)
        {
            return Rejected(request, effectiveModeAfter: null, planned.Reasons);
        }

        DirectorLicenseCutoverPlan plan = planned.Plan!;
        if (freshSnapshot is not null)
        {
            string recomputed =
                DirectorLicenseDiscoveryMatcher.Match(freshSnapshot).SnapshotFingerprint;
            if (!string.Equals(
                    DirectorLicenseCutoverPlanner.NormalizeFingerprint(recomputed),
                    plan.SnapshotFingerprint,
                    StringComparison.Ordinal))
            {
                return Rejected(
                    request,
                    effectiveModeAfter: null,
                    [DirectorLicenseCutoverRejectReasons.StaleSnapshotFingerprint]);
            }
        }

        DirectorLicenseDiscoveryInstitution row = report.Institutions
            .Single(institution => institution.TenantId == request.TenantId);
        DateTimeOffset now = nowUtc == default ? DateTimeOffset.UtcNow : nowUtc.ToUniversalTime();

        await using NpgsqlTransaction transaction =
            await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await LockCutoverAsync(connection, transaction, ct).ConfigureAwait(false);
        CorePresence presence =
            await RequireCoreTablesAsync(connection, transaction, ct).ConfigureAwait(false);
        await ExecuteAsync(
            connection, transaction, DirectorLicenseCutoverSchema.MarkerSchemaSql, ct)
            .ConfigureAwait(false);

        string? tenantStatus = await ReadTenantStatusForUpdateAsync(
            connection, transaction, request.TenantId, ct).ConfigureAwait(false);
        if (tenantStatus is null && !await TenantExistsAsync(
                connection, transaction, request.TenantId, ct).ConfigureAwait(false))
        {
            await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
            return Rejected(
                request,
                effectiveModeAfter: null,
                [DirectorLicenseCutoverRejectReasons.TenantNotFound]);
        }

        if (presence.LegacySubscriptions)
        {
            await LockLegacySubscriptionForUpdateAsync(
                connection, transaction, request.TenantId, ct).ConfigureAwait(false);
        }

        EntitlementSourceRow? source = await ReadSourceForUpdateAsync(
            connection, transaction, request.TenantId, ct).ConfigureAwait(false);
        DirectorLicenseEntitlementMode effectiveMode =
            source?.Mode ?? DirectorLicenseEntitlementMode.Legacy;

        RolloverRow? priorMarker = await ReadMarkerAsync(
            connection, transaction, request.OperationId, ct).ConfigureAwait(false);
        if (priorMarker is not null)
        {
            bool sameOperation = priorMarker.TenantId == request.TenantId
                && priorMarker.ToMode == plan.TargetMode
                && priorMarker.DirectorId == plan.DirectorId
                && priorMarker.LocalUserId == plan.LocalUserId
                && priorMarker.PeriodStart == plan.PeriodStartUtc
                && priorMarker.PeriodEnd == plan.PeriodEndUtc;
            if (sameOperation)
            {
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
            }
            return sameOperation
                ? AlreadyApplied(request, plan, effectiveMode)
                : Rejected(
                    request,
                    effectiveMode,
                    [DirectorLicenseCutoverRejectReasons.OperationIdReusedWithDifferentInput]);
        }

        if (effectiveMode == plan.TargetMode)
        {
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return AlreadyApplied(request, plan, effectiveMode);
        }

        string? transitionRejection = TransitionRejection(effectiveMode, plan.TargetMode);
        if (transitionRejection is not null)
        {
            await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
            return Rejected(request, effectiveMode, [transitionRejection]);
        }

        LegacyFacts legacy = await ReadLegacyFactsAsync(
            connection, transaction, presence, request.TenantId, ct).ConfigureAwait(false);
        if (IsStale(row, tenantStatus, legacy))
        {
            await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
            return Rejected(
                request,
                effectiveMode,
                [DirectorLicenseCutoverRejectReasons.StaleLegacyState]);
        }

        bool licensePreserved = false;
        bool assignmentLinked = false;
        if (plan.TargetMode == DirectorLicenseEntitlementMode.Personal)
        {
            string? accountRejection = await CheckDirectorAccountAsync(
                connection, transaction, plan.DirectorId!.Value, ct).ConfigureAwait(false);
            if (accountRejection is not null)
            {
                await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
                return Rejected(request, effectiveMode, [accountRejection]);
            }

            if (plan.PreserveLegacyBalanceAsPaid)
            {
                try
                {
                    (bool conflict, bool inserted) = await PreserveBalanceAsync(
                        connection, transaction, request, plan, now, ct).ConfigureAwait(false);
                    if (conflict)
                    {
                        await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
                        return Rejected(
                            request,
                            effectiveMode,
                            [DirectorLicenseCutoverRejectReasons.ExistingPersonalLicenseConflict]);
                    }

                    licensePreserved = inserted;
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
                    return Rejected(
                        request,
                        effectiveMode,
                        [DirectorLicenseCutoverRejectReasons.OperationIdReusedWithDifferentInput]);
                }
            }

            if (plan.AssignmentStatus is not null)
            {
                try
                {
                    (bool conflict, bool inserted) = await LinkAssignmentAsync(
                        connection, transaction, request, plan, now, ct).ConfigureAwait(false);
                if (conflict)
                    {
                        await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
                        return Rejected(
                            request,
                            effectiveMode,
                            [DirectorLicenseCutoverRejectReasons.ExistingAssignmentConflict]);
                    }

                    assignmentLinked = inserted;
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
                    return Rejected(
                        request,
                        effectiveMode,
                        [DirectorLicenseCutoverRejectReasons.ExistingAssignmentConflict]);
                }
            }
        }

        try
        {
            if (source is null)
            {
                await ExecuteAsync(
                    connection, transaction,
                    """
                    INSERT INTO director.entitlement_sources
                        (tenant_id, mode, revision, migration_operation_id, switched_at)
                    VALUES (@tenant_id, @mode, 1, @operation_id, @switched_at);
                    """,
                    ct,
                    command =>
                    {
                        AddUuid(command, "tenant_id", request.TenantId);
                        command.Parameters.AddWithValue("mode", DirectorLicenseEntitlementModes.ToStorage(plan.TargetMode));
                        AddUuid(command, "operation_id", request.OperationId);
                        AddTimestamp(command, "switched_at", now);
                    }).ConfigureAwait(false);
            }
            else
            {
                await ExecuteAsync(
                    connection, transaction,
                    """
                    UPDATE director.entitlement_sources
                    SET mode = @mode,
                        migration_operation_id = @operation_id,
                        switched_at = @switched_at,
                        revision = @revision
                    WHERE tenant_id = @tenant_id;
                    """,
                    ct,
                    command =>
                    {
                        command.Parameters.AddWithValue("mode", DirectorLicenseEntitlementModes.ToStorage(plan.TargetMode));
                        AddUuid(command, "operation_id", request.OperationId);
                        AddTimestamp(command, "switched_at", now);
                        command.Parameters.Add(new NpgsqlParameter("revision", NpgsqlDbType.Bigint) { Value = source.Revision + 1 });
                        AddUuid(command, "tenant_id", request.TenantId);
                    }).ConfigureAwait(false);
            }

            await ExecuteAsync(
                connection, transaction,
                """
                INSERT INTO director.entitlement_rollovers
                    (operation_id, tenant_id, from_mode, to_mode, director_id, local_user_id,
                     period_start, period_end, snapshot_fingerprint, actor, reason, switched_at)
                VALUES
                    (@operation_id, @tenant_id, @from_mode, @to_mode, @director_id, @local_user_id,
                     @period_start, @period_end, @fingerprint, @actor, @reason, @switched_at);
                """,
                ct,
                command =>
                {
                    AddUuid(command, "operation_id", request.OperationId);
                    AddUuid(command, "tenant_id", request.TenantId);
                    command.Parameters.AddWithValue("from_mode", DirectorLicenseEntitlementModes.ToStorage(effectiveMode));
                    command.Parameters.AddWithValue("to_mode", DirectorLicenseEntitlementModes.ToStorage(plan.TargetMode));
                    AddUuid(command, "director_id", plan.DirectorId);
                    AddBigint(command, "local_user_id", plan.LocalUserId);
                    AddTimestamp(command, "period_start", plan.PeriodStartUtc);
                    AddTimestamp(command, "period_end", plan.PeriodEndUtc);
                    command.Parameters.AddWithValue("fingerprint", plan.SnapshotFingerprint);
                    command.Parameters.AddWithValue("actor", request.Actor.Trim());
                    command.Parameters.AddWithValue("reason", request.Reason.Trim());
                    AddTimestamp(command, "switched_at", now);
                }).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            await RollbackQuietlyAsync(transaction, ct).ConfigureAwait(false);
            return Rejected(
                request,
                effectiveMode,
                [DirectorLicenseCutoverRejectReasons.OperationIdReusedWithDifferentInput]);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new DirectorLicenseCutoverResult(
            OperationId: request.OperationId,
            TenantId: request.TenantId,
            Outcome: DirectorLicenseCutoverOutcome.Applied,
            EffectiveModeAfter: plan.TargetMode,
            Reasons: [],
            LicensePreserved: licensePreserved,
            AssignmentLinked: assignmentLinked,
            PeriodStartUtc: plan.PreserveLegacyBalanceAsPaid ? plan.PeriodStartUtc : null,
            PeriodEndUtc: plan.PreserveLegacyBalanceAsPaid ? plan.PeriodEndUtc : null);
    }

    private static async Task LockCutoverAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT pg_advisory_xact_lock(134546, 3021);", connection, transaction);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<CorePresence> RequireCoreTablesAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT to_regclass('registry.tenants') IS NOT NULL,
                   to_regclass('director.accounts') IS NOT NULL,
                   to_regclass('director.licenses') IS NOT NULL,
                   to_regclass('director.license_ledger') IS NOT NULL,
                   to_regclass('director.assignments') IS NOT NULL,
                   to_regclass('director.entitlement_sources') IS NOT NULL,
                   to_regclass('registry.tenant_subscriptions') IS NOT NULL,
                   to_regclass('registry.subscription_ledger') IS NOT NULL;
            """,
            connection, transaction);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        var presence = new CorePresence(
            Tenants: reader.GetBoolean(0),
            Accounts: reader.GetBoolean(1),
            Licenses: reader.GetBoolean(2),
            LicenseLedger: reader.GetBoolean(3),
            Assignments: reader.GetBoolean(4),
            EntitlementSources: reader.GetBoolean(5),
            LegacySubscriptions: reader.GetBoolean(6),
            LegacyLedger: reader.GetBoolean(7));
        if (!presence.Tenants || !presence.Accounts || !presence.Licenses
            || !presence.LicenseLedger || !presence.Assignments || !presence.EntitlementSources)
        {
            throw new InvalidOperationException(
                "Director license cutover requires the registry schema and the shared director core schema "
                + "(Schema/00-core.sql: accounts, assignments, licenses, license_ledger, entitlement_sources) "
                + "to be applied first; see DirectorLicenseCutoverSchema.GuardsSql for the 17B marker/guards.");
        }

        return presence;
    }

    private static async Task<string?> ReadTenantStatusForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id FOR UPDATE;",
            connection, transaction);
        AddUuid(command, "tenant_id", tenantId);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value as string;
    }

    private static async Task<bool> TenantExistsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        // ReadTenantStatusForUpdateAsync returns null for both "no row" and a
        // (contractually impossible) NULL status; only the no-row case is a
        // tenant rejection. A NULL status fails the stale check instead.
        await using NpgsqlCommand command = new(
            "SELECT count(*)::bigint FROM registry.tenants WHERE tenant_id = @tenant_id;",
            connection, transaction);
        AddUuid(command, "tenant_id", tenantId);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture) > 0;
    }

    private static async Task LockLegacySubscriptionForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT 1 FROM registry.tenant_subscriptions WHERE tenant_id = @tenant_id FOR UPDATE;",
            connection, transaction);
        AddUuid(command, "tenant_id", tenantId);
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private sealed record EntitlementSourceRow(
        DirectorLicenseEntitlementMode Mode, long Revision);

    private static async Task<EntitlementSourceRow?> ReadSourceForUpdateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT mode, revision FROM director.entitlement_sources
            WHERE tenant_id = @tenant_id FOR UPDATE;
            """,
            connection, transaction);
        AddUuid(command, "tenant_id", tenantId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        string storedMode = reader.GetString(0);
        if (!DirectorLicenseEntitlementModes.TryParseStorage(storedMode, out DirectorLicenseEntitlementMode mode))
        {
            throw new InvalidOperationException(
                $"director.entitlement_sources holds an unknown mode '{storedMode}' for a tenant; cutover is refused.");
        }

        return new EntitlementSourceRow(mode, reader.GetInt64(1));
    }

    private sealed record RolloverRow(
        Guid TenantId,
        DirectorLicenseEntitlementMode ToMode,
        Guid? DirectorId,
        long? LocalUserId,
        DateTimeOffset? PeriodStart,
        DateTimeOffset? PeriodEnd);

    private static async Task<RolloverRow?> ReadMarkerAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, Guid operationId, CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT tenant_id, to_mode, director_id, local_user_id, period_start, period_end
            FROM director.entitlement_rollovers
            WHERE operation_id = @operation_id;
            """,
            connection, transaction);
        AddUuid(command, "operation_id", operationId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        string storedMode = reader.GetString(1);
        _ = DirectorLicenseEntitlementModes.TryParseStorage(storedMode, out DirectorLicenseEntitlementMode toMode);
        return new RolloverRow(
            TenantId: reader.GetGuid(0),
            ToMode: toMode,
            DirectorId: reader.IsDBNull(2) ? null : reader.GetGuid(2),
            LocalUserId: reader.IsDBNull(3) ? null : reader.GetInt64(3),
            PeriodStart: ReadTimestamp(reader, 4),
            PeriodEnd: ReadTimestamp(reader, 5));
    }

    private static string? TransitionRejection(
        DirectorLicenseEntitlementMode from, DirectorLicenseEntitlementMode to)
    {
        if (from == DirectorLicenseEntitlementMode.Legacy
            && to is DirectorLicenseEntitlementMode.Shadow or DirectorLicenseEntitlementMode.Frozen)
        {
            return null;
        }

        if (from == DirectorLicenseEntitlementMode.Shadow
            && to is (DirectorLicenseEntitlementMode.Personal
                or DirectorLicenseEntitlementMode.Legacy
                or DirectorLicenseEntitlementMode.Frozen))
        {
            return null;
        }

        if (from == DirectorLicenseEntitlementMode.Personal
            && to == DirectorLicenseEntitlementMode.Frozen)
        {
            return null;
        }

        if (from == DirectorLicenseEntitlementMode.Legacy
            && to == DirectorLicenseEntitlementMode.Personal)
        {
            return DirectorLicenseCutoverRejectReasons.ShadowStepRequired;
        }

        if (from == DirectorLicenseEntitlementMode.Frozen)
        {
            return DirectorLicenseCutoverRejectReasons.FrozenTenantTerminal;
        }

        if (from == DirectorLicenseEntitlementMode.Personal)
        {
            return DirectorLicenseCutoverRejectReasons.FinalCutoverCannotRegress;
        }

        return DirectorLicenseCutoverRejectReasons.TransitionNotAllowed;
    }

    private sealed record LegacyFacts(
        DateTimeOffset? PeriodStart,
        DateTimeOffset? PeriodEnd,
        long LedgerEntryCount,
        DateTimeOffset? LatestLedgerStart,
        DateTimeOffset? LatestLedgerEnd);

    private static async Task<LegacyFacts> ReadLegacyFactsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CorePresence presence,
        Guid tenantId,
        CancellationToken ct)
    {
        DateTimeOffset? periodStart = null;
        DateTimeOffset? periodEnd = null;
        if (presence.LegacySubscriptions)
        {
            await using NpgsqlCommand command = new(
                """
                SELECT period_start_utc, period_end_utc
                FROM registry.tenant_subscriptions
                WHERE tenant_id = @tenant_id
                FOR UPDATE;
                """,
                connection, transaction);
            AddUuid(command, "tenant_id", tenantId);
            await using NpgsqlDataReader reader =
                await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                periodStart = ReadTimestamp(reader, 0);
                periodEnd = ReadTimestamp(reader, 1);
            }
        }

        long ledgerCount = 0;
        DateTimeOffset? latestStart = null;
        DateTimeOffset? latestEnd = null;
        if (presence.LegacyLedger)
        {
            await using NpgsqlCommand countCommand = new(
                "SELECT count(*)::bigint FROM registry.subscription_ledger WHERE tenant_id = @tenant_id;",
                connection, transaction);
            AddUuid(countCommand, "tenant_id", tenantId);
            object? countValue = await countCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
            ledgerCount = Convert.ToInt64(countValue, CultureInfo.InvariantCulture);

            await using NpgsqlCommand latestCommand = new(
                """
                SELECT period_start_utc, period_end_utc
                FROM registry.subscription_ledger
                WHERE tenant_id = @tenant_id
                ORDER BY seq DESC
                LIMIT 1;
                """,
                connection, transaction);
            AddUuid(latestCommand, "tenant_id", tenantId);
            await using NpgsqlDataReader reader =
                await latestCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                latestStart = ReadTimestamp(reader, 0);
                latestEnd = ReadTimestamp(reader, 1);
            }
        }

        return new LegacyFacts(periodStart, periodEnd, ledgerCount, latestStart, latestEnd);
    }

    private static bool IsStale(
        DirectorLicenseDiscoveryInstitution row, string? tenantStatus, LegacyFacts legacy)
    {
        if (!string.Equals(
                tenantStatus?.Trim(),
                row.TenantStatus?.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (legacy.PeriodStart != row.PeriodStartUtc || legacy.PeriodEnd != row.PeriodEndUtc)
        {
            return true;
        }

        if (row.BalanceSource == DirectorLicenseBalanceSource.None && legacy.LedgerEntryCount != 0)
        {
            return true;
        }

        if (row.BalanceSource == DirectorLicenseBalanceSource.LedgerOnly && legacy.LedgerEntryCount == 0)
        {
            return true;
        }

        if (row.BalanceSource == DirectorLicenseBalanceSource.InstitutionalSubscription
            && legacy.PeriodStart is null)
        {
            return true;
        }

        if (legacy.PeriodStart is not null
            && legacy.LatestLedgerStart is not null
            && legacy.LatestLedgerEnd is not null
            && (legacy.LatestLedgerStart != legacy.PeriodStart
                || legacy.LatestLedgerEnd != legacy.PeriodEnd))
        {
            return true;
        }

        return false;
    }

    private static async Task<string?> CheckDirectorAccountAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid directorId,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT verified_at, status FROM director.accounts WHERE id = @director_id FOR SHARE;",
            connection, transaction);
        AddUuid(command, "director_id", directorId);
        await using NpgsqlDataReader reader =
            await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return DirectorLicenseCutoverRejectReasons.DirectorAccountNotFound;
        }

        if (reader.IsDBNull(0))
        {
            return DirectorLicenseCutoverRejectReasons.DirectorAccountUnverified;
        }

        string? status = reader.IsDBNull(1) ? null : reader.GetString(1);
        return string.Equals(status, "Closed", StringComparison.Ordinal)
            ? DirectorLicenseCutoverRejectReasons.DirectorAccountClosed
            : null;
    }

    private static async Task<(bool Conflict, bool Inserted)> PreserveBalanceAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorLicenseCutoverRequest request,
        DirectorLicenseCutoverPlan plan,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid directorId = plan.DirectorId!.Value;
        await using NpgsqlCommand read = new(
            """
            SELECT kind, starts_at, ends_at, operation_id
            FROM director.licenses
            WHERE director_id = @director_id FOR UPDATE;
            """,
            connection, transaction);
        AddUuid(read, "director_id", directorId);
        await using (NpgsqlDataReader reader =
            await read.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                string kind = reader.GetString(0);
                DateTimeOffset startsAt = reader.GetFieldValue<DateTimeOffset>(1);
                DateTimeOffset endsAt = reader.GetFieldValue<DateTimeOffset>(2);
                bool samePaidPeriod = string.Equals(kind, "Paid", StringComparison.Ordinal)
                    && startsAt == plan.PeriodStartUtc
                    && endsAt == plan.PeriodEndUtc;
                return samePaidPeriod ? (false, false) : (true, false);
            }
        }

        await ExecuteAsync(
            connection, transaction,
            """
            INSERT INTO director.licenses
                (director_id, kind, starts_at, ends_at, revision, operation_id)
            VALUES (@director_id, 'Paid', @starts_at, @ends_at, 1, @operation_id);
            """,
            ct,
            command =>
            {
                AddUuid(command, "director_id", directorId);
                AddTimestamp(command, "starts_at", plan.PeriodStartUtc!.Value);
                AddTimestamp(command, "ends_at", plan.PeriodEndUtc!.Value);
                AddUuid(command, "operation_id", request.OperationId);
            }).ConfigureAwait(false);
        await ExecuteAsync(
            connection, transaction,
            """
            INSERT INTO director.license_ledger
                (operation_id, director_id, request_id, kind, starts_at, ends_at, payment_ref, created_at)
            VALUES (@operation_id, @director_id, NULL, 'Paid', @starts_at, @ends_at, NULL, @created_at);
            """,
            ct,
            command =>
            {
                AddUuid(command, "operation_id", request.OperationId);
                AddUuid(command, "director_id", directorId);
                AddTimestamp(command, "starts_at", plan.PeriodStartUtc!.Value);
                AddTimestamp(command, "ends_at", plan.PeriodEndUtc!.Value);
                AddTimestamp(command, "created_at", now);
            }).ConfigureAwait(false);
        return (false, true);
    }

    private static async Task<(bool Conflict, bool Inserted)> LinkAssignmentAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        DirectorLicenseCutoverRequest request,
        DirectorLicenseCutoverPlan plan,
        DateTimeOffset now,
        CancellationToken ct)
    {
        Guid directorId = plan.DirectorId!.Value;
        var existing = new List<(long? LocalUserId, string Status)>();
        await using NpgsqlCommand read = new(
            """
            SELECT local_user_id, status
            FROM director.assignments
            WHERE director_id = @director_id AND tenant_id = @tenant_id
            FOR UPDATE;
            """,
            connection, transaction);
        AddUuid(read, "director_id", directorId);
        AddUuid(read, "tenant_id", request.TenantId);
        await using (NpgsqlDataReader reader =
            await read.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                existing.Add((
                    reader.IsDBNull(0) ? null : reader.GetInt64(0),
                    reader.GetString(1)));
            }
        }

        if (existing.Count > 0)
        {
            bool matching = existing.Any(item => item.LocalUserId == plan.LocalUserId);
            bool matchingUsable = existing
                .Where(item => item.LocalUserId == plan.LocalUserId)
                .All(item => item.Status is
                    DirectorLicenseCutoverAssignmentStatuses.Verified
                    or DirectorLicenseCutoverAssignmentStatuses.Active
                    or "Ending");
            return matching && matchingUsable ? (false, false) : (true, false);
        }

        await ExecuteAsync(
            connection, transaction,
            """
            INSERT INTO director.assignments
                (id, director_id, tenant_id, local_user_id, status, version, starts_at, ends_at)
            VALUES (@id, @director_id, @tenant_id, @local_user_id, @status, 1, @starts_at, NULL);
            """,
            ct,
            command =>
            {
                AddUuid(command, "id", Guid.NewGuid());
                AddUuid(command, "director_id", directorId);
                AddUuid(command, "tenant_id", request.TenantId);
                AddBigint(command, "local_user_id", plan.LocalUserId);
                command.Parameters.AddWithValue("status", plan.AssignmentStatus!);
                AddTimestamp(command, "starts_at", plan.PeriodStartUtc ?? now);
            }).ConfigureAwait(false);
        return (false, true);
    }

    private static DirectorLicenseCutoverResult AlreadyApplied(
        DirectorLicenseCutoverRequest request,
        DirectorLicenseCutoverPlan plan,
        DirectorLicenseEntitlementMode effectiveMode) =>
        new(
            OperationId: request.OperationId,
            TenantId: request.TenantId,
            Outcome: DirectorLicenseCutoverOutcome.AlreadyApplied,
            EffectiveModeAfter: effectiveMode,
            Reasons: [],
            LicensePreserved: false,
            AssignmentLinked: false,
            PeriodStartUtc: plan.PreserveLegacyBalanceAsPaid ? plan.PeriodStartUtc : null,
            PeriodEndUtc: plan.PreserveLegacyBalanceAsPaid ? plan.PeriodEndUtc : null);

    private static DirectorLicenseCutoverResult Rejected(
        DirectorLicenseCutoverRequest request,
        DirectorLicenseEntitlementMode? effectiveModeAfter,
        IReadOnlyList<string> reasons) =>
        new(
            OperationId: request.OperationId,
            TenantId: request.TenantId,
            Outcome: DirectorLicenseCutoverOutcome.Rejected,
            EffectiveModeAfter: effectiveModeAfter,
            Reasons: reasons,
            LicensePreserved: false,
            AssignmentLinked: false,
            PeriodStartUtc: null,
            PeriodEndUtc: null);

    private sealed record CorePresence(
        bool Tenants,
        bool Accounts,
        bool Licenses,
        bool LicenseLedger,
        bool Assignments,
        bool EntitlementSources,
        bool LegacySubscriptions,
        bool LegacyLedger);

    private static async Task ExecuteAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct,
        Action<NpgsqlCommand>? bind = null)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);
        bind?.Invoke(command);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task RollbackQuietlyAsync(NpgsqlTransaction transaction, CancellationToken ct)
    {
        try
        {
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Disposal rolls back as a fallback; the rejection is the result.
        }
    }

    private static DateTimeOffset? ReadTimestamp(NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    private static void AddUuid(NpgsqlCommand command, string name, Guid value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = value });

    private static void AddUuid(NpgsqlCommand command, string name, Guid? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Uuid)
        {
            Value = value.HasValue ? value.Value : DBNull.Value,
        });

    private static void AddBigint(NpgsqlCommand command, string name, long? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Bigint)
        {
            Value = value.HasValue ? value.Value : DBNull.Value,
        });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = value });

    private static void AddTimestamp(NpgsqlCommand command, string name, DateTimeOffset? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.TimestampTz)
        {
            Value = value.HasValue ? value.Value : DBNull.Value,
        });

    private static void EnsureOpenOnPostgreSql19(NpgsqlConnection connection)
    {
        if (connection.State != ConnectionState.Open)
        {
            throw new InvalidOperationException(
                "Director license cutover requires an open PostgreSQL 19 connection; open the connection before calling.");
        }

        if (connection.PostgreSqlVersion.Major != 19)
        {
            throw new InvalidOperationException(
                "Director license cutover requires PostgreSQL 19; the connected server is not PostgreSQL 19.");
        }
    }
}
