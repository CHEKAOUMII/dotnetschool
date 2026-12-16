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
    IReadOnlyList<DirectorLicenseTenantRestoreReport> Tenants,
    IReadOnlyList<string>? ReportBlockers = null)
{
    public bool AllTenantsAllowed =>
        LedgerValid
        && (ReportBlockers is null || ReportBlockers.Count == 0)
        && Tenants.Count > 0
        && Tenants.All(static t => t.Verdict.IsUserAccessAllowed);
}

/// <summary>
/// Integrates <see cref="DirectorLicenseExternalLedgerFileStore"/> and
/// <see cref="DirectorLicenseRestoreGate"/> with real PostgreSQL registry
/// and school snapshots (A2, V19/V22/V31). Never opens school data
/// for users; fails closed when the external ledger or its OpenSSL-compatible
/// detached signature is missing, tampered, or gapped, when a requested
/// tenant or any tenant is missing, or when a non-purged school database is
/// unverified, while protecting legitimate later generations.
/// </summary>
public static class DirectorLicensePostgresRestoreVerifier
{
    private static readonly HashSet<string> UnrestoredPreHandoverArchiveStatuses = new(StringComparer.Ordinal)
    {
        "Archiving",
        "Sealed",
        "PurgePending",
        "PurgeOverdue",
        "Purging",
        "Hold",
        "Reserved",
        "Restoring",
    };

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
        OptionalTables optional = await ProbeTablesAsync(connection, null, ct).ConfigureAwait(false);
        if (!optional.HasTenantsTable)
        {
            return new DirectorLicensePostgresRestoreReport(
                LedgerValid: true,
                LedgerBlockers: [],
                LedgerLastSequence: loaded.Verification.LastSequence,
                Tenants: [],
                ReportBlockers: [DirectorLicenseRecoveryBlockers.RestoreRegistryMissing]);
        }

        List<RestoredTenantState> states = await LoadRestoredTenantStatesAsync(
            connection, optional, ledgerEntries, tenantFilter, schoolDatabases, ct).ConfigureAwait(false);

        if (states.Count == 0)
        {
            if (tenantFilter is { } missingTenantId)
            {
                return new DirectorLicensePostgresRestoreReport(
                    LedgerValid: true,
                    LedgerBlockers: [],
                    LedgerLastSequence: loaded.Verification.LastSequence,
                    Tenants:
                    [
                        new DirectorLicenseTenantRestoreReport(
                            missingTenantId,
                            "Missing",
                            RestoredAccessGeneration: 0,
                            ArchiveGeneration: 0,
                            ArchiveStatus: null,
                            Verdict: new DirectorLicenseRestoreVerdict(
                                DirectorLicenseRestoreDecision.Blocked,
                                [DirectorLicenseRecoveryBlockers.RestoreTenantNotFound])),
                    ]);
            }

            return new DirectorLicensePostgresRestoreReport(
                LedgerValid: true,
                LedgerBlockers: [],
                LedgerLastSequence: loaded.Verification.LastSequence,
                Tenants: [],
                ReportBlockers: [DirectorLicenseRecoveryBlockers.RestoreNoTenants]);
        }

        var reports = new List<DirectorLicenseTenantRestoreReport>(states.Count);
        foreach (RestoredTenantState state in states)
        {
            reports.Add(EvaluateRestoredTenant(state, ledgerEntries, hmacAuthenticationKey));
        }

        return new DirectorLicensePostgresRestoreReport(
            LedgerValid: true,
            LedgerBlockers: [],
            LedgerLastSequence: loaded.Verification.LastSequence,
            Tenants: reports);
    }

    internal static DirectorLicenseTenantRestoreReport EvaluateRestoredTenant(
        RestoredTenantState state,
        IReadOnlyList<DirectorLicenseExternalLedgerEntry> ledgerEntries,
        byte[]? hmacAuthenticationKey = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(ledgerEntries);

        long archiveGeneration = state.LatestArchiveGeneration ?? 1;
        long maxRevokedAccessGen = ledgerEntries
            .Where(e => e.TenantId == state.TenantId && e.Kind == DirectorLicenseExternalEventKind.Revocation)
            .Select(e => e.AccessGeneration ?? e.Generation)
            .DefaultIfEmpty(0)
            .Max();
        bool hasRevocation = maxRevokedAccessGen > 0;
        bool legitimateLaterGen = hasRevocation && IsLegitimateLaterGenerationState(state, maxRevokedAccessGen);

        bool hasOpenOldSessions = legitimateLaterGen
            ? state.StaleDirectorSessions > 0 || state.StaleSessionBindings > 0 || state.StaleSchoolSessions > 0
            : state.ActiveDirectorSessions > 0 || state.ActiveSessionBindings > 0 || state.SchoolActiveSessions > 0;

        bool revocationsApplied = !hasRevocation
            || (legitimateLaterGen
                ? state.StaleActiveAssignments == 0 && !hasOpenOldSessions
                : state.AccessGeneration > maxRevokedAccessGen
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

        bool isPurgedWithoutReplacement = verdict.Blockers.Contains(
            DirectorLicenseRecoveryBlockers.RestoreGenerationPurged, StringComparer.Ordinal);
        if (!isPurgedWithoutReplacement)
        {
            if (state.SchoolIdentityMismatch)
            {
                verdict = AppendBlocker(
                    verdict,
                    DirectorLicenseRecoveryBlockers.RestoreSchoolIdentityMismatch,
                    hardBlocked: true);
            }
            else if (!state.SchoolVerified)
            {
                verdict = AppendBlocker(
                    verdict,
                    DirectorLicenseRecoveryBlockers.RestoreSchoolDatabaseUnverified,
                    hardBlocked: false);
            }
        }

        return new DirectorLicenseTenantRestoreReport(
            state.TenantId,
            state.Status,
            state.AccessGeneration,
            archiveGeneration,
            state.LatestArchiveStatus,
            verdict);
    }

    /// <summary>
    /// Isolated-recovery settlement: applies outstanding cutoff revocations and
    /// session invalidations from the verified external ledger onto a restored
    /// registry and mapped school databases, raising <c>access_generation</c>
    /// past every revoked generation without disabling legitimate later
    /// generations, then re-evaluates <see cref="VerifyAsync"/>.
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
        var targetByTenant = entries
            .Where(e => e.Kind == DirectorLicenseExternalEventKind.Revocation
                        && (tenantFilter is null || e.TenantId == tenantFilter.Value))
            .GroupBy(e => e.TenantId)
            .ToDictionary(
                g => g.Key,
                g => new RevocationTarget(
                    TenantId: g.Key,
                    MaxRevokedAccessGen: g.Max(e => e.AccessGeneration ?? e.Generation),
                    LatestCutoffUtc: g.Max(e => e.CutoffAtUtc ?? e.OccurredAtUtc)));

        if (targetByTenant.Count > 0)
        {
            await using NpgsqlConnection connection = await registry.OpenConnectionAsync(ct).ConfigureAwait(false);
            // Keep the generation used to plan settlement stable until both stores are fenced.
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable, ct).ConfigureAwait(false);
            OptionalTables optional = await ProbeTablesAsync(connection, transaction, ct).ConfigureAwait(false);
            if (optional.HasTenantsTable)
            {
                List<RestoredTenantState> states = await LoadRestoredTenantStatesAsync(
                    connection, optional, entries, tenantFilter, schoolDatabases, ct, transaction).ConfigureAwait(false);

                var actions = new List<TenantSettlementAction>();
                foreach (RestoredTenantState state in states)
                {
                    if (!targetByTenant.TryGetValue(state.TenantId, out RevocationTarget? target))
                    {
                        continue;
                    }

                    TenantSettlementAction action = PlanRevocationSettlement(state, target);
                    if (action.RequiresAnyMutation)
                    {
                        actions.Add(action);
                    }
                }

                foreach (TenantSettlementAction action in actions.Where(static a => a.RequiresRegistryMutation))
                {
                    await ApplyRegistrySettlementAsync(connection, transaction, optional, action, ct)
                        .ConfigureAwait(false);
                }

                if (schoolDatabases is not null)
                {
                    foreach (TenantSettlementAction action in actions.Where(static a => a.RequiresSchoolMutation))
                    {
                        if (schoolDatabases.TryGetValue(action.TenantId, out NpgsqlDataSource? schoolSource)
                            && schoolSource is not null
                            && action.SchoolCanBeMutated)
                        {
                            await InvalidateSchoolSessionsAsync(schoolSource, action, ct).ConfigureAwait(false);
                        }
                    }
                }
            }
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        return await VerifyAsync(
            registry, ledgerPath, publicKeyPemPath, tenantFilter, schoolDatabases, hmacAuthenticationKey, ct)
            .ConfigureAwait(false);
    }

    internal static TenantSettlementAction PlanRevocationSettlement(
        RestoredTenantState state,
        RevocationTarget target)
    {
        bool needsFullRevocation = state.AccessGeneration <= target.MaxRevokedAccessGen;
        bool legitimateLaterGen = !needsFullRevocation && IsLegitimateLaterGenerationState(state, target.MaxRevokedAccessGen);

        if (needsFullRevocation)
        {
            return new TenantSettlementAction(
                TenantId: state.TenantId,
                RequiredAccessGeneration: target.MaxRevokedAccessGen + 1,
                MaxRevokedAccessGeneration: target.MaxRevokedAccessGen,
                LatestCutoffUtc: target.LatestCutoffUtc,
                SuspendIfActive: true,
                BumpAccessGeneration: true,
                EndAllActiveAssignments: true,
                StaleAssignmentIds: state.StaleAssignmentIds,
                RevokeAllTenantDirectorSessions: false,
                RevokeStaleDirectorSessions: true,
                DeleteAllTenantBindings: true,
                DeleteStaleBindingsOnly: false,
                DeleteAllSchoolSessions: true,
                DeleteStaleSchoolSessionsOnly: false,
                SchoolCanBeMutated: state.SchoolVerified && !state.SchoolIdentityMismatch);
        }

        // Tenant access_generation is already strictly greater than MaxRevokedAccessGen.
        bool endStaleAssignments = state.StaleActiveAssignments > 0;
        bool suspendIfActive = endStaleAssignments
            && string.Equals(state.Status, "Active", StringComparison.Ordinal)
            && state.StaleActiveAssignments >= state.ActiveOrEndingAssignments;
        bool revokeStaleDirectorSessions = state.StaleDirectorSessions > 0;
        bool deleteStaleBindingsOnly = state.StaleSessionBindings > 0;
        bool deleteAllSchoolSessions = !legitimateLaterGen && state.SchoolActiveSessions > 0;
        bool deleteStaleSchoolSessionsOnly = legitimateLaterGen && state.StaleSchoolSessions > 0;

        return new TenantSettlementAction(
            TenantId: state.TenantId,
            RequiredAccessGeneration: target.MaxRevokedAccessGen + 1,
            MaxRevokedAccessGeneration: target.MaxRevokedAccessGen,
            LatestCutoffUtc: target.LatestCutoffUtc,
            SuspendIfActive: suspendIfActive,
            BumpAccessGeneration: false,
            EndAllActiveAssignments: false,
            StaleAssignmentIds: state.StaleAssignmentIds,
            RevokeAllTenantDirectorSessions: false,
            RevokeStaleDirectorSessions: revokeStaleDirectorSessions,
            DeleteAllTenantBindings: false,
            DeleteStaleBindingsOnly: deleteStaleBindingsOnly,
            DeleteAllSchoolSessions: deleteAllSchoolSessions,
            DeleteStaleSchoolSessionsOnly: deleteStaleSchoolSessionsOnly,
            SchoolCanBeMutated: state.SchoolVerified && !state.SchoolIdentityMismatch);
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
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, ct).ConfigureAwait(false);
        await using (var ro = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
        {
            await ro.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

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

    internal sealed record OptionalTables(
        bool HasTenantsTable,
        bool HasArchives,
        bool HasAssignments,
        bool HasDirectorSessions,
        bool HasSchoolSessionBindings,
        bool HasTransferOperations);

    internal sealed record RevocationTarget(
        Guid TenantId,
        long MaxRevokedAccessGen,
        DateTimeOffset LatestCutoffUtc);

    internal sealed record RestoredTenantState(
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
        long SchoolActiveSessions,
        bool SchoolVerified = false,
        bool SchoolIdentityMismatch = false,
        long StaleActiveAssignments = 0,
        long StaleDirectorSessions = 0,
        long StaleSessionBindings = 0,
        long StaleSchoolSessions = 0,
        IReadOnlyList<Guid>? StaleAssignmentIds = null);

    internal sealed record TenantSettlementAction(
        Guid TenantId,
        long RequiredAccessGeneration,
        long MaxRevokedAccessGeneration,
        DateTimeOffset LatestCutoffUtc,
        bool SuspendIfActive,
        bool BumpAccessGeneration,
        bool EndAllActiveAssignments,
        IReadOnlyList<Guid>? StaleAssignmentIds,
        bool RevokeAllTenantDirectorSessions,
        bool RevokeStaleDirectorSessions,
        bool DeleteAllTenantBindings,
        bool DeleteStaleBindingsOnly,
        bool DeleteAllSchoolSessions,
        bool DeleteStaleSchoolSessionsOnly,
        bool SchoolCanBeMutated)
    {
        public bool RequiresRegistryMutation =>
            SuspendIfActive
            || BumpAccessGeneration
            || EndAllActiveAssignments
            || (StaleAssignmentIds is { Count: > 0 } && !EndAllActiveAssignments && SuspendIfActive)
            || (StaleAssignmentIds is { Count: > 0 } && !EndAllActiveAssignments)
            || RevokeAllTenantDirectorSessions
            || RevokeStaleDirectorSessions
            || DeleteAllTenantBindings
            || DeleteStaleBindingsOnly;

        public bool RequiresSchoolMutation =>
            DeleteAllSchoolSessions || DeleteStaleSchoolSessionsOnly;

        public bool RequiresAnyMutation =>
            RequiresRegistryMutation || RequiresSchoolMutation;
    }

    private static bool IsLegitimateLaterGenerationState(RestoredTenantState state, long maxRevokedAccessGen)
    {
        if (state.AccessGeneration <= maxRevokedAccessGen)
        {
            return false;
        }

        if (string.Equals(state.Status, "Active", StringComparison.Ordinal))
        {
            return state.StaleActiveAssignments == 0
                && (state.LatestArchiveStatus is null
                    || !UnrestoredPreHandoverArchiveStatuses.Contains(state.LatestArchiveStatus));
        }

        return false;
    }

    private static DirectorLicenseRestoreVerdict AppendBlocker(
        DirectorLicenseRestoreVerdict verdict,
        string blocker,
        bool hardBlocked)
    {
        var blockers = verdict.Blockers.ToList();
        if (!blockers.Contains(blocker, StringComparer.Ordinal))
        {
            blockers.Add(blocker);
        }

        DirectorLicenseRestoreDecision decision = hardBlocked || verdict.Decision == DirectorLicenseRestoreDecision.Blocked
            ? DirectorLicenseRestoreDecision.Blocked
            : DirectorLicenseRestoreDecision.IsolatedOnly;
        return new DirectorLicenseRestoreVerdict(decision, blockers);
    }

    private static async Task<OptionalTables> ProbeTablesAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            """
            SELECT to_regclass('registry.tenants') IS NOT NULL,
                   to_regclass('director.archives') IS NOT NULL,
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
            reader.GetBoolean(4),
            reader.GetBoolean(5));
    }

    private static async Task<List<RestoredTenantState>> LoadRestoredTenantStatesAsync(
        NpgsqlConnection connection,
        OptionalTables optional,
        IReadOnlyList<DirectorLicenseExternalLedgerEntry> ledgerEntries,
        Guid? tenantFilter,
        IReadOnlyDictionary<Guid, NpgsqlDataSource>? schoolDatabases,
        CancellationToken ct,
        NpgsqlTransaction? settlement = null)
    {
        var tenants = new List<(Guid TenantId, string Status, long AccessGen)>();
        await using (var cmd = new NpgsqlCommand(
            """
            SELECT tenant_id, status, access_generation
            FROM registry.tenants
            WHERE (@tenant_id IS NULL OR tenant_id = @tenant_id)
            ORDER BY tenant_id
            """ + (settlement is null ? string.Empty : " FOR UPDATE"), connection, settlement))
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
            List<DirectorLicenseExternalLedgerEntry> tenantRevocations = ledgerEntries
                .Where(e => e.TenantId == tenantId && e.Kind == DirectorLicenseExternalEventKind.Revocation)
                .ToList();
            long maxRevokedAccessGen = tenantRevocations
                .Select(e => e.AccessGeneration ?? e.Generation)
                .DefaultIfEmpty(0)
                .Max();
            DateTimeOffset? latestCutoffUtc = tenantRevocations.Count == 0
                ? null
                : tenantRevocations.Max(e => e.CutoffAtUtc ?? e.OccurredAtUtc).ToUniversalTime();
            bool hasRevocation = maxRevokedAccessGen > 0;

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
            var staleAssignmentIds = new List<Guid>();
            if (optional.HasAssignments)
            {
                var activeIds = new List<Guid>();
                await using (var aCmd = new NpgsqlCommand(
                    "SELECT id FROM director.assignments WHERE tenant_id = @tenant_id AND status IN ('Active', 'Ending') ORDER BY id",
                    connection))
                {
                    aCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                    await using NpgsqlDataReader aReader = await aCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                    while (await aReader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        activeIds.Add(aReader.GetGuid(0));
                    }
                }

                activeAssignments = activeIds.Count;
                if (hasRevocation && activeIds.Count > 0)
                {
                    bool archiveIsUnrestored = latestArchiveStatus is not null
                        && UnrestoredPreHandoverArchiveStatuses.Contains(latestArchiveStatus);
                    if (accessGen <= maxRevokedAccessGen
                        || status is "Archiving" or "Archived"
                        || (string.Equals(status, "Active", StringComparison.Ordinal) && archiveIsUnrestored))
                    {
                        staleAssignmentIds.AddRange(activeIds);
                    }
                    else if (optional.HasTransferOperations)
                    {
                        await using var trCmd = new NpgsqlCommand(
                            """
                            SELECT DISTINCT tr.source_assignment_id
                            FROM director.transfer_operations tr
                            WHERE tr.source_tenant_id = @tenant_id
                              AND tr.status IN ('CutoffEffective', 'SourceClosed', 'AwaitingDestination', 'Completed')
                              AND tr.source_assignment_id = ANY(@active_ids)
                            """, connection);
                        trCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                        trCmd.Parameters.Add(new NpgsqlParameter("active_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = activeIds.ToArray() });
                        await using NpgsqlDataReader trReader = await trCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                        while (await trReader.ReadAsync(ct).ConfigureAwait(false))
                        {
                            staleAssignmentIds.Add(trReader.GetGuid(0));
                        }
                    }
                }
            }

            long activeDirectorSessions = 0;
            long staleDirectorSessions = 0;
            if (optional.HasAssignments && optional.HasDirectorSessions)
            {
                await using var dsCmd = new NpgsqlCommand(
                    """
                    SELECT count(DISTINCT s.id)
                    FROM director.director_sessions s
                    JOIN director.assignments a ON a.director_id = s.director_id
                    WHERE a.tenant_id = @tenant_id
                      AND s.revoked_at IS NULL
                      AND (
                          a.status IN ('Active', 'Ending')
                          OR @cutoff IS NULL
                          OR s.created_at <= @cutoff
                          OR NOT EXISTS (
                              SELECT 1 FROM director.assignments active_other
                              WHERE active_other.director_id = s.director_id
                                AND active_other.tenant_id <> @tenant_id
                                AND active_other.status IN ('Active', 'Ending')
                          )
                      )
                    """, connection);
                dsCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                dsCmd.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz)
                {
                    Value = (object?)latestCutoffUtc ?? DBNull.Value,
                });
                activeDirectorSessions = Convert.ToInt64(await dsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);

                if (hasRevocation && activeDirectorSessions > 0)
                {
                    if (accessGen <= maxRevokedAccessGen)
                    {
                        staleDirectorSessions = activeDirectorSessions;
                    }
                    else
                    {
                        Guid[] staleArr = staleAssignmentIds.ToArray();
                        bool tenantCanHoldActiveSuccessor = string.Equals(status, "Active", StringComparison.Ordinal)
                            && (latestArchiveStatus is null || !UnrestoredPreHandoverArchiveStatuses.Contains(latestArchiveStatus));

                        await using var staleDsCmd = new NpgsqlCommand(
                            """
                            SELECT count(DISTINCT s.id)
                            FROM director.director_sessions s
                            JOIN director.assignments a ON a.director_id = s.director_id
                            WHERE a.tenant_id = @tenant_id
                              AND s.revoked_at IS NULL
                              AND NOT (
                                  @can_hold_active
                                  AND a.status IN ('Active', 'Ending')
                                  AND NOT (a.id = ANY(@stale_assignment_ids))
                              )
                              AND (
                                  (@cutoff IS NOT NULL AND s.created_at <= @cutoff)
                                  OR NOT EXISTS (
                                      SELECT 1 FROM director.assignments active_other
                                      WHERE active_other.director_id = s.director_id
                                        AND active_other.status IN ('Active', 'Ending')
                                        AND NOT (active_other.id = ANY(@stale_assignment_ids))
                                  )
                              )
                            """, connection);
                        staleDsCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                        staleDsCmd.Parameters.Add(new NpgsqlParameter("can_hold_active", NpgsqlDbType.Boolean) { Value = tenantCanHoldActiveSuccessor });
                        staleDsCmd.Parameters.Add(new NpgsqlParameter("stale_assignment_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleArr });
                        staleDsCmd.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz)
                        {
                            Value = (object?)latestCutoffUtc ?? DBNull.Value,
                        });
                        staleDirectorSessions = Convert.ToInt64(await staleDsCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
                    }
                }
            }

            long activeBindings = 0;
            long staleBindings = 0;
            if (optional.HasSchoolSessionBindings)
            {
                await using var bCmd = new NpgsqlCommand(
                    "SELECT count(*) FROM director.school_session_bindings WHERE tenant_id = @tenant_id",
                    connection);
                bCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                activeBindings = Convert.ToInt64(await bCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);

                if (hasRevocation && activeBindings > 0)
                {
                    if (accessGen <= maxRevokedAccessGen)
                    {
                        staleBindings = activeBindings;
                    }
                    else
                    {
                        Guid[] staleArr = staleAssignmentIds.ToArray();
                        string staleBindingSql = optional.HasAssignments
                            ? """
                              SELECT count(*)
                              FROM director.school_session_bindings b
                              WHERE b.tenant_id = @tenant_id
                                AND (
                                    b.access_generation <= @max_revoked_gen
                                    OR NOT EXISTS (
                                        SELECT 1 FROM director.assignments a
                                        WHERE a.id = b.assignment_id
                                          AND a.tenant_id = @tenant_id
                                          AND a.status = 'Active'
                                          AND NOT (a.id = ANY(@stale_assignment_ids))
                                    )
                                )
                              """
                            : """
                              SELECT count(*)
                              FROM director.school_session_bindings b
                              WHERE b.tenant_id = @tenant_id
                                AND b.access_generation <= @max_revoked_gen
                              """;
                        await using var sbCmd = new NpgsqlCommand(staleBindingSql, connection);
                        sbCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                        sbCmd.Parameters.Add(new NpgsqlParameter("max_revoked_gen", NpgsqlDbType.Bigint) { Value = maxRevokedAccessGen });
                        if (optional.HasAssignments)
                        {
                            sbCmd.Parameters.Add(new NpgsqlParameter("stale_assignment_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleArr });
                        }

                        staleBindings = Convert.ToInt64(await sbCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
                    }
                }
            }

            bool isLegitimateLaterGenCandidate = hasRevocation
                && accessGen > maxRevokedAccessGen
                && string.Equals(status, "Active", StringComparison.Ordinal)
                && staleAssignmentIds.Count == 0
                && (latestArchiveStatus is null || !UnrestoredPreHandoverArchiveStatuses.Contains(latestArchiveStatus));

            SchoolProbeResult schoolProbe = new(
                SchoolVerified: false,
                SchoolIdentityMismatch: false,
                SchoolActiveSessions: 0,
                StaleSchoolSessions: 0);
            if (schoolDatabases is not null
                && schoolDatabases.TryGetValue(tenantId, out NpgsqlDataSource? schoolSource)
                && schoolSource is not null)
            {
                schoolProbe = await ProbeSchoolDatabaseAsync(
                    schoolSource,
                    tenantId,
                    hasRevocation,
                    maxRevokedAccessGen,
                    accessGen,
                    isLegitimateLaterGenCandidate,
                    staleAssignmentIds,
                    ct).ConfigureAwait(false);
            }

            results.Add(new RestoredTenantState(
                tenantId,
                status,
                accessGen,
                latestArchiveGen,
                latestArchiveStatus,
                archiveId,
                replacementAccessGeneration,
                activeAssignments,
                activeDirectorSessions,
                activeBindings,
                schoolProbe.SchoolActiveSessions,
                SchoolVerified: schoolProbe.SchoolVerified,
                SchoolIdentityMismatch: schoolProbe.SchoolIdentityMismatch,
                StaleActiveAssignments: staleAssignmentIds.Count,
                StaleDirectorSessions: staleDirectorSessions,
                StaleSessionBindings: staleBindings,
                StaleSchoolSessions: schoolProbe.StaleSchoolSessions,
                StaleAssignmentIds: staleAssignmentIds));
        }

        return results;
    }

    private sealed record SchoolProbeResult(
        bool SchoolVerified,
        bool SchoolIdentityMismatch,
        long SchoolActiveSessions,
        long StaleSchoolSessions);

    private static async Task<SchoolProbeResult> ProbeSchoolDatabaseAsync(
        NpgsqlDataSource schoolSource,
        Guid tenantId,
        bool hasRevocation,
        long maxRevokedAccessGen,
        long tenantAccessGen,
        bool isLegitimateLaterGenCandidate,
        IReadOnlyList<Guid> staleAssignmentIds,
        CancellationToken ct)
    {
        try
        {
            await using NpgsqlConnection conn = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);

            bool hasSessionsTable;
            bool hasIdentityTable;
            await using (var probeCmd = new NpgsqlCommand(
                """
                SELECT to_regclass('public.server_sessions') IS NOT NULL,
                       to_regclass('school_identity.identity') IS NOT NULL
                """, conn))
            {
                await using NpgsqlDataReader reader = await probeCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await reader.ReadAsync(ct).ConfigureAwait(false);
                hasSessionsTable = reader.GetBoolean(0);
                hasIdentityTable = reader.GetBoolean(1);
            }

            if (!hasIdentityTable || !hasSessionsTable)
            {
                return new SchoolProbeResult(false, false, 0, 0);
            }

            if (!await MatchesSchoolIdentityAsync(conn, tenantId, ct).ConfigureAwait(false))
            {
                return new SchoolProbeResult(false, true, 0, 0);
            }

            long activeSessions;
            await using (var countCmd = new NpgsqlCommand(
                "SELECT count(*) FROM public.server_sessions WHERE tenant_id IS NULL OR tenant_id = @tenant_id",
                conn))
            {
                countCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                activeSessions = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            }

            long staleSessions = 0;
            if (activeSessions > 0)
            {
                if (!hasRevocation || tenantAccessGen <= maxRevokedAccessGen || !isLegitimateLaterGenCandidate)
                {
                    staleSessions = activeSessions;
                }
                else
                {
                    Guid[] staleArr = staleAssignmentIds.ToArray();
                    await using var staleCmd = new NpgsqlCommand(
                        """
                        SELECT count(*)
                        FROM public.server_sessions s
                        WHERE (s.tenant_id IS NULL OR s.tenant_id = @tenant_id)
                          AND (
                              (to_jsonb(s)->>'access_generation') IS NULL
                              OR (to_jsonb(s)->>'access_generation')::bigint <= @max_revoked_gen
                              OR (
                                  (to_jsonb(s)->>'assignment_id') IS NOT NULL
                                  AND (to_jsonb(s)->>'assignment_id')::uuid = ANY(@stale_assignment_ids)
                              )
                          )
                        """, conn);
                    staleCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
                    staleCmd.Parameters.Add(new NpgsqlParameter("max_revoked_gen", NpgsqlDbType.Bigint) { Value = maxRevokedAccessGen });
                    staleCmd.Parameters.Add(new NpgsqlParameter("stale_assignment_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleArr });
                    staleSessions = Convert.ToInt64(await staleCmd.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
            }

            return new SchoolProbeResult(
                SchoolVerified: true,
                SchoolIdentityMismatch: false,
                SchoolActiveSessions: activeSessions,
                StaleSchoolSessions: staleSessions);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (NpgsqlException)
        {
            return new SchoolProbeResult(
                SchoolVerified: false,
                SchoolIdentityMismatch: false,
                SchoolActiveSessions: 0,
                StaleSchoolSessions: 0);
        }
    }

    private static async Task ApplyRegistrySettlementAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        OptionalTables optional,
        TenantSettlementAction action,
        CancellationToken ct)
    {
        if (action.SuspendIfActive || action.BumpAccessGeneration)
        {
            string setClause = action.SuspendIfActive && action.BumpAccessGeneration
                ? """
                  status = CASE WHEN status = 'Active' THEN 'Suspended' ELSE status END,
                  access_generation = GREATEST(access_generation, @min_gen)
                  """
                : action.SuspendIfActive
                    ? "status = CASE WHEN status = 'Active' THEN 'Suspended' ELSE status END"
                    : "access_generation = GREATEST(access_generation, @min_gen)";

            await using var updateTenant = new NpgsqlCommand(
                $"UPDATE registry.tenants SET {setClause} WHERE tenant_id = @tenant_id",
                connection,
                transaction);
            if (action.BumpAccessGeneration)
            {
                updateTenant.Parameters.Add(new NpgsqlParameter("min_gen", NpgsqlDbType.Bigint) { Value = action.RequiredAccessGeneration });
            }

            updateTenant.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
            await updateTenant.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (optional.HasAssignments)
        {
            if (optional.HasDirectorSessions && (action.RevokeAllTenantDirectorSessions || action.RevokeStaleDirectorSessions))
            {
                if (action.RevokeAllTenantDirectorSessions)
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
                    revokeSessions.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                    await revokeSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    Guid[] staleArr = (action.StaleAssignmentIds ?? []).ToArray();
                    await using var revokeStaleSessions = new NpgsqlCommand(
                        """
                        UPDATE director.director_sessions s
                        SET revoked_at = COALESCE(revoked_at, now())
                        WHERE s.revoked_at IS NULL
                          AND EXISTS (
                              SELECT 1 FROM director.assignments a
                              WHERE a.director_id = s.director_id
                                AND a.tenant_id = @tenant_id
                          )
                          AND (
                              @end_all
                              OR NOT EXISTS (
                                  SELECT 1 FROM director.assignments active_self
                                  WHERE active_self.director_id = s.director_id
                                    AND active_self.tenant_id = @tenant_id
                                    AND active_self.status IN ('Active', 'Ending')
                                    AND NOT (active_self.id = ANY(@stale_assignment_ids))
                              )
                          )
                          AND (
                              s.created_at <= @cutoff
                              OR NOT EXISTS (
                                  SELECT 1 FROM director.assignments active_other
                                  WHERE active_other.director_id = s.director_id
                                    AND active_other.status IN ('Active', 'Ending')
                                    AND NOT (active_other.tenant_id = @tenant_id AND @end_all)
                                    AND NOT (active_other.id = ANY(@stale_assignment_ids))
                              )
                          )
                        """, connection, transaction);
                    revokeStaleSessions.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                    revokeStaleSessions.Parameters.Add(new NpgsqlParameter("end_all", NpgsqlDbType.Boolean) { Value = action.EndAllActiveAssignments });
                    revokeStaleSessions.Parameters.Add(new NpgsqlParameter("stale_assignment_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleArr });
                    revokeStaleSessions.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = action.LatestCutoffUtc.ToUniversalTime() });
                    await revokeStaleSessions.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            if (action.EndAllActiveAssignments)
            {
                await using var endAssignments = new NpgsqlCommand(
                    """
                    UPDATE director.assignments
                    SET status = 'Ended',
                        ends_at = COALESCE(ends_at, @cutoff),
                        version = version + 1
                    WHERE tenant_id = @tenant_id AND status IN ('Active', 'Ending')
                    """, connection, transaction);
                endAssignments.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                endAssignments.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = action.LatestCutoffUtc.ToUniversalTime() });
                await endAssignments.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else if (action.StaleAssignmentIds is { Count: > 0 } staleIds)
            {
                await using var endStale = new NpgsqlCommand(
                    """
                    UPDATE director.assignments
                    SET status = 'Ended',
                        ends_at = COALESCE(ends_at, @cutoff),
                        version = version + 1
                    WHERE tenant_id = @tenant_id
                      AND id = ANY(@stale_ids)
                      AND status IN ('Active', 'Ending')
                    """, connection, transaction);
                endStale.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                endStale.Parameters.Add(new NpgsqlParameter("stale_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleIds.ToArray() });
                endStale.Parameters.Add(new NpgsqlParameter("cutoff", NpgsqlDbType.TimestampTz) { Value = action.LatestCutoffUtc.ToUniversalTime() });
                await endStale.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        if (optional.HasSchoolSessionBindings)
        {
            if (action.DeleteAllTenantBindings)
            {
                await using var deleteBindings = new NpgsqlCommand(
                    "DELETE FROM director.school_session_bindings WHERE tenant_id = @tenant_id",
                    connection, transaction);
                deleteBindings.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                await deleteBindings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else if (action.DeleteStaleBindingsOnly)
            {
                Guid[] staleArr = (action.StaleAssignmentIds ?? []).ToArray();
                string sql = optional.HasAssignments
                    ? """
                      DELETE FROM director.school_session_bindings b
                      WHERE b.tenant_id = @tenant_id
                        AND (
                            b.access_generation <= @max_revoked_gen
                            OR NOT EXISTS (
                                SELECT 1 FROM director.assignments a
                                WHERE a.id = b.assignment_id
                                  AND a.tenant_id = @tenant_id
                                  AND a.status = 'Active'
                                  AND NOT (a.id = ANY(@stale_assignment_ids))
                            )
                        )
                      """
                    : """
                      DELETE FROM director.school_session_bindings b
                      WHERE b.tenant_id = @tenant_id
                        AND b.access_generation <= @max_revoked_gen
                      """;
                await using var deleteStaleBindings = new NpgsqlCommand(sql, connection, transaction);
                deleteStaleBindings.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                deleteStaleBindings.Parameters.Add(new NpgsqlParameter("max_revoked_gen", NpgsqlDbType.Bigint) { Value = action.MaxRevokedAccessGeneration });
                if (optional.HasAssignments)
                {
                    deleteStaleBindings.Parameters.Add(new NpgsqlParameter("stale_assignment_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleArr });
                }

                await deleteStaleBindings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> MatchesSchoolIdentityAsync(
        NpgsqlConnection connection, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT tenant_id FROM school_identity.identity LIMIT 2", connection);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            && reader.GetGuid(0) == tenantId
            && !await reader.ReadAsync(ct).ConfigureAwait(false);
    }

    private static async Task InvalidateSchoolSessionsAsync(
        NpgsqlDataSource schoolSource,
        TenantSettlementAction action,
        CancellationToken ct)
    {
        await using NpgsqlConnection conn = await schoolSource.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var identityLock = new NpgsqlCommand("LOCK TABLE school_identity.identity IN SHARE MODE", conn, tx))
        {
            await identityLock.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (!await MatchesSchoolIdentityAsync(conn, action.TenantId, ct).ConfigureAwait(false))
        {
            throw new InvalidDataException(DirectorLicenseRecoveryBlockers.RestoreSchoolIdentityMismatch);
        }

        bool hasGenTable;
        bool hasUsersTable;
        await using (var probeCmd = new NpgsqlCommand(
            """
            SELECT to_regclass('public.server_user_session_generations') IS NOT NULL,
                   to_regclass('public.users') IS NOT NULL
            """, conn, tx))
        {
            await using NpgsqlDataReader reader = await probeCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await reader.ReadAsync(ct).ConfigureAwait(false);
            hasGenTable = reader.GetBoolean(0);
            hasUsersTable = reader.GetBoolean(1);
        }

        if (action.DeleteAllSchoolSessions)
        {
            await using (var deleteCmd = new NpgsqlCommand(
                "DELETE FROM public.server_sessions WHERE tenant_id IS NULL OR tenant_id = @tenant_id",
                conn, tx))
            {
                deleteCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                await deleteCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (hasGenTable)
            {
                if (hasUsersTable)
                {
                    await using var insertBumpCmd = new NpgsqlCommand(
                        """
                        INSERT INTO public.server_user_session_generations (user_id, latest_generation, min_valid_generation, updated_at_utc)
                        SELECT id, 1, 2, to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
                        FROM public.users
                        ON CONFLICT (user_id) DO UPDATE SET
                            latest_generation = public.server_user_session_generations.latest_generation + 1,
                            min_valid_generation = GREATEST(
                                public.server_user_session_generations.min_valid_generation,
                                public.server_user_session_generations.latest_generation + 2),
                            updated_at_utc = to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
                        """, conn, tx);
                    await insertBumpCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    await using var updateBumpCmd = new NpgsqlCommand(
                        """
                        UPDATE public.server_user_session_generations
                        SET latest_generation = latest_generation + 1,
                            min_valid_generation = GREATEST(min_valid_generation, latest_generation + 2),
                            updated_at_utc = to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
                        """, conn, tx);
                    await updateBumpCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }
        }
        else if (action.DeleteStaleSchoolSessionsOnly)
        {
            Guid[] staleArr = (action.StaleAssignmentIds ?? []).ToArray();
            var deletedUserIds = new HashSet<long>();
            await using (var deleteStaleCmd = new NpgsqlCommand(
                """
                DELETE FROM public.server_sessions s
                WHERE (s.tenant_id IS NULL OR s.tenant_id = @tenant_id)
                  AND (
                      (to_jsonb(s)->>'access_generation') IS NULL
                      OR (to_jsonb(s)->>'access_generation')::bigint <= @max_revoked_gen
                      OR (
                          (to_jsonb(s)->>'assignment_id') IS NOT NULL
                          AND (to_jsonb(s)->>'assignment_id')::uuid = ANY(@stale_assignment_ids)
                      )
                  )
                RETURNING s.user_id
                """, conn, tx))
            {
                deleteStaleCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                deleteStaleCmd.Parameters.Add(new NpgsqlParameter("max_revoked_gen", NpgsqlDbType.Bigint) { Value = action.MaxRevokedAccessGeneration });
                deleteStaleCmd.Parameters.Add(new NpgsqlParameter("stale_assignment_ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = staleArr });
                await using NpgsqlDataReader reader = await deleteStaleCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    if (!reader.IsDBNull(0))
                    {
                        deletedUserIds.Add(reader.GetInt64(0));
                    }
                }
            }

            if (hasGenTable && deletedUserIds.Count > 0)
            {
                // Only bump generation for users who had stale sessions deleted AND
                // hold no remaining active later-generation session in this school.
                await using var bumpTargetedCmd = new NpgsqlCommand(
                    """
                    INSERT INTO public.server_user_session_generations (user_id, latest_generation, min_valid_generation, updated_at_utc)
                    SELECT u_id, 1, 2, to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"')
                    FROM unnest(@user_ids) AS u_id
                    WHERE NOT EXISTS (
                        SELECT 1 FROM public.server_sessions active_s
                        WHERE active_s.user_id = u_id
                          AND (active_s.tenant_id IS NULL OR active_s.tenant_id = @tenant_id)
                    )
                    ON CONFLICT (user_id) DO UPDATE SET
                        latest_generation = public.server_user_session_generations.latest_generation + 1,
                        min_valid_generation = GREATEST(
                            public.server_user_session_generations.min_valid_generation,
                            public.server_user_session_generations.latest_generation + 2),
                        updated_at_utc = to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
                    """, conn, tx);
                bumpTargetedCmd.Parameters.Add(new NpgsqlParameter("user_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = deletedUserIds.ToArray() });
                bumpTargetedCmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = action.TenantId });
                await bumpTargetedCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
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
