using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using NpgsqlTypes;

namespace Pencil2.Migrator.Schools.DirectorLicenses.Recovery;

/// <summary>Per-tenant outcome of verifying a restored PostgreSQL snapshot against the external signed ledger.</summary>
public sealed record DirectorLicenseTenantRestoreReport(
    Guid TenantId,
    string TenantStatus,
    long RestoredAccessGeneration,
    long ArchiveGeneration,
    string? ArchiveStatus,
    DirectorLicenseRestoreVerdict Verdict);

/// <summary>Overall outcome of verifying a restored registry (and optional school databases) against the external signed ledger.</summary>
public sealed record DirectorLicensePostgresRestoreReport(
    bool LedgerValid,
    IReadOnlyList<string> LedgerBlockers,
    long LedgerLastSequence,
    IReadOnlyList<DirectorLicenseTenantRestoreReport> Tenants)
{
    public bool AllTenantsAllowed =>
        LedgerValid && Tenants.All(static t => t.Verdict.IsUserAccessAllowed);
}

/// <summary>
/// Integrates <see cref="DirectorLicenseExternalLedgerFileStore"/> and
/// <see cref="DirectorLicenseRestoreGate"/> with real PostgreSQL registry
/// (and optional school) snapshots (A2, V19/V22/V31). Never opens school data
/// for users; fails closed when the external ledger or its OpenSSL-compatible
/// detached signature is missing, tampered, or gapped.
/// </summary>
public static class DirectorLicensePostgresRestoreVerifier
{
    public static async Task<DirectorLicensePostgresRestoreReport> VerifyAsync(
        NpgsqlDataSource registry,
        string ledgerPath,
        string publicKeyPemPath,
        Guid? tenantFilter = null,
        IReadOnlyDictionary<Guid, NpgsqlDataSource>? schoolDatabases = null,
        byte[]? hmacAuthenticationKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registry);

        DirectorLicenseExternalLedgerLoadResult loaded =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, publicKeyPemPath, hmacAuthenticationKey);
        if (!loaded.IsValid)
        {
            return new DirectorLicensePostgresRestoreReport(
                LedgerValid: false,
                LedgerBlockers: loaded.Verification.Blockers,
                LedgerLastSequence: loaded.Verification.LastSequence,
                Tenants: []);
        }

        IReadOnlyList<DirectorLicenseExternalLedgerEntry> ledgerEntries = loaded.Entries!;
        await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        List<RestoredTenantState> states = await LoadRestoredTenantStatesAsync(
            connection, tenantFilter, schoolDatabases, ct).ConfigureAwait(false);

        var reports = new List<DirectorLicenseTenantRestoreReport>(states.Count);
        foreach (RestoredTenantState state in states)
        {
            long archiveGeneration = state.LatestArchiveGeneration ?? 1;
            bool hasOpenOldSessions = state.ActiveDirectorSessions > 0
                || state.ActiveSessionBindings > 0
                || state.SchoolActiveSessions > 0;

            long maxRevokedAccessGen = ledgerEntries
                .Where(e => e.TenantId == state.TenantId && e.Kind == DirectorLicenseExternalEventKind.Revocation)
                .Select(e => e.AccessGeneration ?? e.Generation)
                .DefaultIfEmpty(0)
                .Max();
            bool hasRevocation = maxRevokedAccessGen > 0;
            bool revocationsApplied = !hasRevocation
                || (state.AccessGeneration > maxRevokedAccessGen
                    && state.ActiveOrEndingAssignments == 0
                    && !hasOpenOldSessions
                    && !string.Equals(state.Status, "Active", StringComparison.Ordinal));

            bool hasLedgerPurgeForLatest = ledgerEntries.Any(e =>
                e.TenantId == state.TenantId
                && DirectorLicenseExternalLedger.IsPurgeKind(e.Kind)
                && (e.ArchiveGeneration ?? e.Generation) == archiveGeneration);
            bool purgeApplied = !hasLedgerPurgeForLatest
                || string.Equals(state.LatestArchiveStatus, "OperationallyDeleted", StringComparison.Ordinal)
                || string.Equals(state.LatestArchiveStatus, "BackupExpiryVerified", StringComparison.Ordinal);

            long snapshotSeq = ComputeSnapshotLedgerSequence(
                ledgerEntries, state.TenantId, state.AccessGeneration, state.LatestArchiveGeneration, state.LatestArchiveStatus);

            var candidate = new DirectorLicenseRestoreCandidate(
                TenantId: state.TenantId,
                ArchiveGeneration: archiveGeneration,
                RestoredAccessGeneration: state.AccessGeneration,
                EffectiveAccessGeneration: state.AccessGeneration,
                SnapshotLedgerSequence: snapshotSeq,
                RevocationsApplied: revocationsApplied,
                PurgeDecisionsApplied: purgeApplied,
                SessionsInvalidated: !hasOpenOldSessions,
                ReplacementAccessGeneration: state.LatestArchiveStatus is "OperationallyDeleted" or "BackupExpiryVerified"
                    ? state.ReplacementAccessGeneration : null,
                ReplacedArchiveId: state.ArchiveId);

            DirectorLicenseRestoreVerdict verdict = DirectorLicenseRestoreGate.Evaluate(
                candidate, ledgerEntries, hmacAuthenticationKey);

            reports.Add(new DirectorLicenseTenantRestoreReport(
                state.TenantId,
                state.Status,
                state.AccessGeneration,
                archiveGeneration,
                state.LatestArchiveStatus,
                verdict));
        }

        return new DirectorLicensePostgresRestoreReport(
            LedgerValid: true,
            LedgerBlockers: [],
            LedgerLastSequence: loaded.Verification.LastSequence,
            Tenants: reports);
    }

    /// <summary>
    /// Isolated-recovery settlement: applies outstanding cutoff revocations and
    /// session invalidations from the verified external ledger onto a restored
    /// registry (and optional school databases), raising <c>access_generation</c>
    /// past every revoked generation, then re-evaluates <see cref="VerifyAsync"/>.
    /// Never clears <c>RestoreGenerationPurged</c> or activates a purged generation.
    /// </summary>
    public static async Task<DirectorLicensePostgresRestoreReport> SettleRevocationsAndVerifyAsync(
        NpgsqlDataSource registry,
        string ledgerPath,
        string publicKeyPemPath,
        Guid? tenantFilter = null,
        IReadOnlyDictionary<Guid, NpgsqlDataSource>? schoolDatabases = null,
        byte[]? hmacAuthenticationKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registry);

        DirectorLicenseExternalLedgerLoadResult loaded =
            DirectorLicenseExternalLedgerFileStore.LoadAndVerify(ledgerPath, publicKeyPemPath, hmacAuthenticationKey);
        if (!loaded.IsValid)
        {
            return new DirectorLicensePostgresRestoreReport(
                LedgerValid: false,
                LedgerBlockers: loaded.Verification.Blockers,
                LedgerLastSequence: loaded.Verification.LastSequence,
                Tenants: []);
        }

        IReadOnlyList<DirectorLicenseExternalLedgerEntry> entries = loaded.Entries!;
        var targetTenants = entries
            .Where(e => e.Kind == DirectorLicenseExternalEventKind.Revocation
                        && (tenantFilter is null || e.TenantId == tenantFilter.Value))
            .GroupBy(e => e.TenantId)
            .Select(g => new
            {
                TenantId = g.Key,
                MaxRevokedAccessGen = g.Max(e => e.AccessGeneration ?? e.Generation),
                LatestCutoffUtc = g.Max(e => e.CutoffAtUtc ?? e.OccurredAtUtc),
            })
            .ToList();

        if (targetTenants.Count > 0)
        {
            await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            OptionalTables optional = await ProbeTablesAsync(connection, transaction, ct).ConfigureAwait(false);

            foreach (var target in targetTenants)
            {
                long requiredAccessGen = target.MaxRevokedAccessGen + 1;

                await using (var updateTenant = new NpgsqlCommand(
                    """
                    UPDATE registry.tenants
                    SET status = CASE WHEN status = 'Active' THEN 'Suspended' ELSE status END,
                        access_generation = GREATEST(access_generation, @min_gen)
                    WHERE tenant_id = @tenant_id
                    """, connection, transaction))
                {
                    updateTenant.Parameters.Add(new NpgsqlParameter("min_gen", NpgsqlDbType.Bigint) { Value = requiredAccessGen });
                    updateTenant.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = target.TenantId });
                    await updateTenant.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                if (optional.HasAssignments)
                {
                    if (optional.HasDirectorSessions)
                    {
                        await using var revokeSessions = new NpgsqlCommand(
                            """
                            UPDATE director.director_sessions
                            SET revoked_at = COALESCE(revoked_at, now())
                            WHERE director_id IN (
                                SELECT director_id FROM director.assignments
                                WHERE tenant_id = @tenant_id
                            )
                              AND revoked_at IS NULL
                            """, connection, transaction);
                        revokeSessions.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = target.TenantId });
                        await revokeSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await using var endAssignments = new NpgsqlCommand(
                        """
                        UPDATE director.assignments
                        SET status = 'Ended',
                            ends_at = COALESCE(ends_at, @cutoff),
                            version = version + 1
                        WHERE tenant_id = @tenant_id AND status IN ('Active', 'Ending')
                        """, connection, transaction);
                    endAssignments.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = target.TenantId });
                    endAssignments.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = target.LatestCutoffUtc.ToUniversalTime() });
                    await endAssignments.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                if (optional.HasSchoolSessionBindings)
                {
                    await using var deleteBindings = new NpgsqlCommand(
                        "DELETE FROM director.school_session_bindings WHERE tenant_id = @tenant_id",
                        connection, transaction);
                    deleteBindings.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = target.TenantId });
                    await deleteBindings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);

            if (schoolDatabases is not null)
            {
                foreach (var target in targetTenants)
                {
                    if (schoolDatabases.TryGetValue(target.TenantId, out NpgsqlDataSource? schoolSource))
                    {
                        await InvalidateSchoolSessionsAsync(schoolSource, target.TenantId, ct).ConfigureAwait(false);
                    }
                }
            }
        }

        return await VerifyAsync(
            registry, ledgerPath, publicKeyPemPath, tenantFilter, schoolDatabases, hmacAuthenticationKey, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Exports cutoff revocations and proven purge outcomes from the registry
    /// database into the independent signed external ledger idempotently.
    /// </summary>
    public static async Task<DirectorLicenseExternalLedger> SyncFromRegistryAsync(
        NpgsqlDataSource registry,
        string ledgerPath,
        string privateKeyPemPath,
        string publicKeyPemPath,
        byte[]? hmacAuthenticationKey = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var requests = new List<DirectorLicenseExternalLedgerAppendRequest>();

        await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        OptionalTables optional = await ProbeTablesAsync(connection, transaction, ct).ConfigureAwait(false);

        if (optional.HasTransferOperations)
        {
            await using var cmd = new NpgsqlCommand(
                """
                SELECT tr.id, tr.source_tenant_id, tr.cutoff, tr.purge_at, tr.archive_id, tr.archive_generation,
                       tr.cutoff, CASE WHEN to_jsonb(tr) ? 'revoked_access_generation' THEN (to_jsonb(tr)->>'revoked_access_generation')::bigint + 1 ELSE t.access_generation END
                FROM director.transfer_operations tr
                JOIN registry.tenants t ON t.tenant_id = tr.source_tenant_id
                WHERE tr.status IN ('CutoffEffective', 'SourceClosed', 'AwaitingDestination', 'Completed')
                  AND tr.cutoff IS NOT NULL
                ORDER BY tr.cutoff, tr.id
                """, connection, transaction);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid transferId = reader.GetGuid(0);
                Guid tenantId = reader.GetGuid(1);
                DateTimeOffset cutoff = reader.GetFieldValue<DateTimeOffset>(2).ToUniversalTime();
                Guid? archiveId = reader.IsDBNull(4) ? null : reader.GetGuid(4);
                long? archiveGen = reader.IsDBNull(5) ? null : reader.GetInt64(5);
                DateTimeOffset occurredAt = reader.GetFieldValue<DateTimeOffset>(6).ToUniversalTime();
                long currentAccessGen = reader.GetInt64(7);
                long revokedAccessGen = Math.Max(1L, currentAccessGen - 1L);

                requests.Add(new DirectorLicenseExternalLedgerAppendRequest(
                    EventId: DeterministicEventId(tenantId, archiveId.HasValue ? "Revocation" : "Cutoff", transferId),
                    Kind: DirectorLicenseExternalEventKind.Revocation,
                    TenantId: tenantId,
                    Generation: revokedAccessGen,
                    ArchiveId: archiveId,
                    OccurredAtUtc: occurredAt,
                    CutoffAtUtc: cutoff,
                    PurgeAtUtc: cutoff + DirectorLicenseExternalLedger.PurgeWindow,
                    ArchiveGeneration: archiveGen,
                    AccessGeneration: revokedAccessGen));
            }
        }

        if (optional.HasArchives)
        {
            await using var cmd = new NpgsqlCommand(
                """
                SELECT a.id, a.tenant_id, a.generation, a.cutoff, a.purge_at, a.status, CASE WHEN to_jsonb(a) ? 'closed_access_generation' THEN (to_jsonb(a)->>'closed_access_generation')::bigint ELSE t.access_generation END
                FROM director.archives a
                JOIN registry.tenants t ON t.tenant_id = a.tenant_id
                WHERE a.status IN ('PurgePending', 'PurgeOverdue', 'Purging', 'OperationallyDeleted', 'BackupExpiryVerified')
                ORDER BY a.cutoff, a.id
                """, connection, transaction);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                Guid archiveId = reader.GetGuid(0);
                Guid tenantId = reader.GetGuid(1);
                long archiveGen = reader.GetInt64(2);
                DateTimeOffset cutoff = reader.GetFieldValue<DateTimeOffset>(3).ToUniversalTime();
                DateTimeOffset purgeAt = reader.GetFieldValue<DateTimeOffset>(4).ToUniversalTime();
                string status = reader.GetString(5);
                long accessGen = reader.GetInt64(6);

                if (string.Equals(status, "OperationallyDeleted", StringComparison.Ordinal))
                {
                    requests.Add(new DirectorLicenseExternalLedgerAppendRequest(
                        EventId: DeterministicEventId(tenantId, "OperationallyDeleted", archiveId),
                        Kind: DirectorLicenseExternalEventKind.OperationallyDeleted,
                        TenantId: tenantId,
                        Generation: archiveGen,
                        ArchiveId: archiveId,
                        OccurredAtUtc: purgeAt,
                        CutoffAtUtc: cutoff,
                        PurgeAtUtc: purgeAt,
                        ArchiveGeneration: archiveGen,
                        AccessGeneration: accessGen));
                }
                else if (string.Equals(status, "BackupExpiryVerified", StringComparison.Ordinal))
                {
                    requests.Add(new DirectorLicenseExternalLedgerAppendRequest(
                        EventId: DeterministicEventId(tenantId, "BackupExpiryVerified", archiveId),
                        Kind: DirectorLicenseExternalEventKind.BackupExpiryVerified,
                        TenantId: tenantId,
                        Generation: archiveGen,
                        ArchiveId: archiveId,
                        OccurredAtUtc: purgeAt,
                        CutoffAtUtc: cutoff,
                        PurgeAtUtc: purgeAt,
                        ArchiveGeneration: archiveGen,
                        AccessGeneration: accessGen));
                }
                else
                {
                    requests.Add(new DirectorLicenseExternalLedgerAppendRequest(
                        EventId: DeterministicEventId(tenantId, "PurgeDecision", archiveId),
                        Kind: DirectorLicenseExternalEventKind.PurgeDecision,
                        TenantId: tenantId,
                        Generation: archiveGen,
                        ArchiveId: archiveId,
                        OccurredAtUtc: purgeAt,
                        CutoffAtUtc: cutoff,
                        PurgeAtUtc: purgeAt,
                        ArchiveGeneration: archiveGen,
                        AccessGeneration: accessGen));
                }
            }
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);

        return DirectorLicenseExternalLedgerFileStore.AppendAndSignAtomic(
            ledgerPath, privateKeyPemPath, publicKeyPemPath, requests, hmacAuthenticationKey);
    }

    private sealed record OptionalTables(
        bool HasArchives,
        bool HasAssignments,
        bool HasDirectorSessions,
        bool HasSchoolSessionBindings,
        bool HasTransferOperations);

    private sealed record RestoredTenantState(
        Guid TenantId,
        string Status,
        long AccessGeneration,
        long? LatestArchiveGeneration,
        string? LatestArchiveStatus,
        Guid? ArchiveId,
        long? ReplacementAccessGeneration,
        long ActiveOrEndingAssignments,
        long ActiveDirectorSessions,
        long ActiveSessionBindings,
        long SchoolActiveSessions);

    private static async Task<OptionalTables> ProbeTablesAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT to_regclass('director.archives') IS NOT NULL,
                   to_regclass('director.assignments') IS NOT NULL,
                   to_regclass('director.director_sessions') IS NOT NULL,
                   to_regclass('director.school_session_bindings') IS NOT NULL,
                   to_regclass('director.transfer_operations') IS NOT NULL
            """, connection, transaction);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return new OptionalTables(
            reader.GetBoolean(0),
            reader.GetBoolean(1),
            reader.GetBoolean(2),
            reader.GetBoolean(3),
            reader.GetBoolean(4));
    }

    private static async Task<List<RestoredTenantState>> LoadRestoredTenantStatesAsync(
        NpgsqlConnection connection,
        Guid? tenantFilter,
        IReadOnlyDictionary<Guid, NpgsqlDataSource>? schoolDatabases,
        CancellationToken ct)
    {
        OptionalTables optional = await ProbeTablesAsync(connection, null, ct).ConfigureAwait(false);
        var tenants = new List<(Guid TenantId, string Status, long AccessGen)>();
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT tenant_id, status, access_generation
            FROM registry.tenants
            WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id)
            ORDER BY tenant_id
            """, connection))
        {
            cmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = (object?)tenantFilter ?? DBNull.Value });
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                tenants.Add((reader.GetGuid(0), reader.GetString(1), reader.GetInt64(2)));
            }
        }

        var results = new List<RestoredTenantState>(tenants.Count);
        foreach ((Guid tenantId, string status, long accessGen) in tenants)
        {
            long? latestArchiveGen = null;
            string? latestArchiveStatus = null;
            Guid? archiveId = null;
            long? replacementAccessGeneration = null;
            if (optional.HasArchives)
            {
                await using var arCmd = new NpgsqlCommand(
                    """
                    SELECT generation, status, id, (to_jsonb(ar)->>'replacement_access_generation')::bigint
                    FROM director.archives ar
                    WHERE tenant_id = @tenant_id
                    ORDER BY generation DESC
                    LIMIT 1
                    """, connection);
                arCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                await using NpgsqlDataReader arReader = await arCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                if (await arReader.ReadAsync(ct).ConfigureAwait(false))
                {
                    latestArchiveGen = arReader.GetInt64(0);
                    latestArchiveStatus = arReader.GetString(1);
                    archiveId = arReader.GetGuid(2);
                    replacementAccessGeneration = arReader.IsDBNull(3) ? null : arReader.GetInt64(3);
                }
            }

            long activeAssignments = 0;
            long activeDirectorSessions = 0;
            if (optional.HasAssignments)
            {
                await using var aCmd = new NpgsqlCommand(
                    "SELECT count(*) FROM director.assignments WHERE tenant_id = @tenant_id AND status IN ('Active', 'Ending')",
                    connection);
                aCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                activeAssignments = Convert.ToInt64(await aCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);

                if (optional.HasDirectorSessions)
                {
                    await using var dsCmd = new NpgsqlCommand(
                        """
                        SELECT count(*)
                        FROM director.director_sessions s
                        JOIN director.assignments a ON a.director_id = s.director_id
                        WHERE a.tenant_id = @tenant_id AND s.revoked_at IS NULL
                        """, connection);
                    dsCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                    activeDirectorSessions = Convert.ToInt64(await dsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
            }

            long activeBindings = 0;
            if (optional.HasSchoolSessionBindings)
            {
                await using var bCmd = new NpgsqlCommand(
                    "SELECT count(*) FROM director.school_session_bindings WHERE tenant_id = @tenant_id",
                    connection);
                bCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                activeBindings = Convert.ToInt64(await bCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            long schoolActiveSessions = 0;
            if (schoolDatabases is not null && schoolDatabases.TryGetValue(tenantId, out NpgsqlDataSource? schoolSource))
            {
                schoolActiveSessions = await CountSchoolSessionsAsync(schoolSource, tenantId, ct).ConfigureAwait(false);
            }

            results.Add(new RestoredTenantState(
                tenantId, status, accessGen, latestArchiveGen, latestArchiveStatus, archiveId, replacementAccessGeneration,
                activeAssignments, activeDirectorSessions, activeBindings, schoolActiveSessions));
        }

        return results;
    }

    private static async Task<long> CountSchoolSessionsAsync(NpgsqlDataSource schoolSource, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = new NpgsqlCommand(
            """
            SELECT count(*) FROM public.server_sessions WHERE tenant_id IS NULL OR tenant_id = @tenant_id
            """, conn);
        cmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static async Task InvalidateSchoolSessionsAsync(NpgsqlDataSource schoolSource, Guid tenantId, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var cmd = new NpgsqlCommand(
            """
            DELETE FROM public.server_sessions WHERE tenant_id IS NULL OR tenant_id = @tenant_id;
            UPDATE public.server_user_session_generations
            SET latest_generation = latest_generation + 1,
                min_valid_generation = GREATEST(min_valid_generation, latest_generation + 2),
                updated_at_utc = to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
            """, conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    private static long ComputeSnapshotLedgerSequence(
        IReadOnlyList<DirectorLicenseExternalLedgerEntry> entries,
        Guid tenantId,
        long accessGeneration,
        long? latestArchiveGeneration,
        string? latestArchiveStatus)
    {
        long maxSeq = 0;
        foreach (DirectorLicenseExternalLedgerEntry entry in entries)
        {
            if (entry.TenantId != tenantId)
            {
                continue;
            }

            if (entry.Kind == DirectorLicenseExternalEventKind.Revocation
                && accessGeneration > (entry.AccessGeneration ?? entry.Generation))
            {
                maxSeq = Math.Max(maxSeq, entry.Seq);
            }
            else if (DirectorLicenseExternalLedger.IsPurgeKind(entry.Kind)
                && latestArchiveGeneration is { } ag
                && (entry.ArchiveGeneration ?? entry.Generation) == ag
                && (string.Equals(latestArchiveStatus, "OperationallyDeleted", StringComparison.Ordinal)
                    || string.Equals(latestArchiveStatus, "BackupExpiryVerified", StringComparison.Ordinal)))
            {
                maxSeq = Math.Max(maxSeq, entry.Seq);
            }
        }

        return maxSeq;
    }

    internal static Guid DeterministicEventId(Guid tenantId, string kind, Guid sourceId)
    {
        string input = string.Create(CultureInfo.InvariantCulture, $"pencil2-ledger:{tenantId:D}:{kind}:{sourceId:D}");
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x40);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        return new Guid(guidBytes);
    }
}
