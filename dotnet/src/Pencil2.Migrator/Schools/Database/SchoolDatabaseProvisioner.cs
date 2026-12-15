using System.Globalization;

namespace Pencil2.Migrator.Schools.Database;

/// <summary>
/// PostgreSQL 19 school-database provisioning component (spec §3.1–3.2).
/// <para>
/// Mergeable surface for the migrator integrator: <see cref="Plan"/> previews,
/// <see cref="ProvisionAsync"/> ensures roles + isolated database under a session
/// advisory lock (resumable after a <c>CREATE DATABASE</c> interruption, refusing
/// ambiguous resources per O02), <see cref="GrantRuntimeAccessAfterSchemaAsync"/>
/// issues runtime grants only after the schema exists, and
/// <see cref="VerifyRuntimeAccessAsync"/> proves the grants practically with a
/// real runtime-role session (including a denied CREATE TABLE probe).
/// </para>
/// <para>
/// This component does not apply EF migrations, touch the platform registry, or
/// manage secrets storage. Sessions are supplied by the integrator: the maintenance
/// session belongs to the provisioner/superuser identity (kept outside the HTTP
/// server, spec §3.1), the target session applies schema-time grants, and the
/// runtime session must authenticate as the runtime role. Neither the owner role
/// nor the runtime role is ever used to own objects at runtime: the database owner
/// is the NOLOGIN owner role, separated from the LOGIN runtime role.
/// </para>
/// </summary>
public static class SchoolDatabaseProvisioner
{
    /// <summary>
    /// Ensures the owner role, runtime role and school database, stamps provenance,
    /// revokes PUBLIC database privileges (including CONNECT) from the maintenance
    /// connection before the school database is ever opened by this component, and
    /// verifies ownership. Safe to re-run: existing resources are adopted only when
    /// provenance and ownership prove they belong to this tenant/database; anything
    /// else stops with <see cref="SchoolDatabaseAmbiguousResourceException"/> (O02)
    /// before any change. A database left behind by an interrupted
    /// <c>CREATE DATABASE</c> (owner role already stamped, database comment not yet
    /// written) is resumed, not recreated and not adopted blindly.
    /// </summary>
    /// <param name="request">Validated provisioning request (password never printed).</param>
    /// <param name="maintenanceExecutorFactory">
    /// Opens the single maintenance session held for the whole operation (lock scope).
    /// The returned executor is disposed by this method.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<SchoolDatabaseProvisionResult> ProvisionAsync(
        SchoolDatabaseProvisionRequest request,
        Func<CancellationToken, Task<ISchoolDatabaseSqlExecutor>> maintenanceExecutorFactory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(maintenanceExecutorFactory);
        request.Validate();
        var steps = new List<SchoolDatabaseStepResult>
        {
            new(SchoolDatabaseStep.ValidateRequest, false, "Request identifiers and secret policy validated."),
        };

        ISchoolDatabaseSqlExecutor maintenance;
        try
        {
            maintenance = await maintenanceExecutorFactory(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SchoolDatabaseProvisionException(
                SchoolDatabaseStep.AcquireAdvisoryLock,
                "Maintenance session could not be opened.");
        }

        try
        {
            await ExecuteAsync(
                maintenance,
                SchoolDatabaseSql.AcquireLock(request),
                SchoolDatabaseStep.AcquireAdvisoryLock,
                cancellationToken).ConfigureAwait(false);
            steps.Add(new SchoolDatabaseStepResult(
                SchoolDatabaseStep.AcquireAdvisoryLock,
                false,
                "Session advisory lock acquired for this database name."));

            bool databaseCreated = false;
            bool databaseResumed = false;
            try
            {
                // Phase 1 (read-only): inspect every existing resource and prove
                // origin + owner BEFORE any change. Any mismatch stops here (O02)
                // with nothing created or altered — spec §3.2 step 2.
                RoleState? ownerState = await InspectRoleAsync(
                    maintenance,
                    request.OwnerRoleName,
                    SchoolDatabaseStep.EnsureOwnerRole,
                    cancellationToken).ConfigureAwait(false);
                if (ownerState is not null)
                {
                    VerifyExistingRole(request, SchoolDatabaseSql.OwnerRoleKind, request.OwnerRoleName, ownerState);
                }

                RoleState? runtimeState = await InspectRoleAsync(
                    maintenance,
                    request.RuntimeRoleName,
                    SchoolDatabaseStep.EnsureRuntimeRole,
                    cancellationToken).ConfigureAwait(false);
                if (runtimeState is not null)
                {
                    VerifyExistingRole(request, SchoolDatabaseSql.RuntimeRoleKind, request.RuntimeRoleName, runtimeState);
                }

                string? databaseOwner = await QueryScalarAsync(
                    maintenance,
                    SchoolDatabaseSql.SelectDatabaseOwner(request),
                    SchoolDatabaseStep.EnsureDatabase,
                    cancellationToken).ConfigureAwait(false);
                string? databaseComment = databaseOwner is null
                    ? null
                    : await QueryScalarAsync(
                        maintenance,
                        SchoolDatabaseSql.SelectDatabaseComment(request),
                        SchoolDatabaseStep.EnsureDatabase,
                        cancellationToken).ConfigureAwait(false);

                bool databaseCommentPresent = false;
                if (databaseOwner is not null)
                {
                    // The owner role was (or will be) created and stamped before the
                    // database, so a matching owner anchors provenance even when
                    // CREATE DATABASE was interrupted before COMMENT ON DATABASE ran.
                    // A different owner, or a comment belonging to another tenant,
                    // cluster or database, is O02 — detected here, before any write.
                    if (!string.Equals(databaseOwner, request.OwnerRoleName, StringComparison.Ordinal))
                    {
                        throw new SchoolDatabaseAmbiguousResourceException(
                            "database",
                            request.DatabaseName,
                            $"Database '{request.DatabaseName}' already exists with a different owner than '{request.OwnerRoleName}'; refusing to adopt or alter it (O02).");
                    }

                    bool commentMatches = SchoolDatabaseSql.DatabaseProvenanceMatches(
                        databaseComment,
                        request,
                        out databaseCommentPresent);
                    if (databaseCommentPresent && !commentMatches)
                    {
                        throw new SchoolDatabaseAmbiguousResourceException(
                            "database",
                            request.DatabaseName,
                            $"Database '{request.DatabaseName}' provenance belongs to a different tenant, cluster or database; refusing to adopt or alter it (O02).");
                    }

                    // A comment-less database owned by our stamped owner role could
                    // also be a foreign database whose owner role was squatted, so the
                    // owner role's own provenance (verified above) is part of the proof:
                    // when the owner role pre-exists it must already be stamped, which
                    // VerifyExistingRole has just enforced.
                }

                // Phase 2 (writes): create only what inspection proved absent.
                bool ownerCreated = false;
                if (ownerState is null)
                {
                    await CreateRoleInTransactionAsync(
                        maintenance,
                        request,
                        SchoolDatabaseSql.OwnerRoleKind,
                        SchoolDatabaseStep.EnsureOwnerRole,
                        cancellationToken).ConfigureAwait(false);
                    ownerCreated = true;
                }

                steps.Add(new SchoolDatabaseStepResult(
                    SchoolDatabaseStep.EnsureOwnerRole,
                    ownerCreated,
                    ownerCreated
                        ? "Owner role created and provenance-stamped in one transaction."
                        : "Existing owner role provenance and attributes verified."));

                bool runtimeCreated = false;
                if (runtimeState is null)
                {
                    await CreateRoleInTransactionAsync(
                        maintenance,
                        request,
                        SchoolDatabaseSql.RuntimeRoleKind,
                        SchoolDatabaseStep.EnsureRuntimeRole,
                        cancellationToken).ConfigureAwait(false);
                    runtimeCreated = true;
                }

                steps.Add(new SchoolDatabaseStepResult(
                    SchoolDatabaseStep.EnsureRuntimeRole,
                    runtimeCreated,
                    runtimeCreated
                        ? "Runtime role created with restricted attributes; password literal is never reported."
                        : "Existing runtime role provenance and restricted attributes verified."));

                bool stampedNow = false;
                if (databaseOwner is null)
                {
                    // CREATE DATABASE cannot run in a transaction; if the process dies
                    // here, the resume path below re-inspects pg_database first.
                    await ExecuteAsync(
                        maintenance,
                        SchoolDatabaseSql.CreateDatabase(request),
                        SchoolDatabaseStep.EnsureDatabase,
                        cancellationToken).ConfigureAwait(false);
                    databaseCreated = true;

                    // Revoke PUBLIC immediately (standalone statement, visible at once)
                    // before stamping and before any session opens the new database.
                    await ExecuteAsync(
                        maintenance,
                        SchoolDatabaseSql.RevokePublicOnDatabase(request),
                        SchoolDatabaseStep.RevokePublicDatabasePrivileges,
                        cancellationToken).ConfigureAwait(false);
                    steps.Add(new SchoolDatabaseStepResult(
                        SchoolDatabaseStep.RevokePublicDatabasePrivileges,
                        true,
                        "PUBLIC database privileges (including CONNECT) revoked before the database is opened."));

                    await ExecuteAsync(
                        maintenance,
                        SchoolDatabaseSql.CommentOnDatabase(request),
                        SchoolDatabaseStep.StampDatabaseProvenance,
                        cancellationToken).ConfigureAwait(false);
                    stampedNow = true;
                }
                else
                {
                    // Resume path: origin and owner were proven in phase 1, before
                    // any write. Revoke PUBLIC first, then stamp if the interruption
                    // happened between CREATE DATABASE and COMMENT ON DATABASE.
                    databaseResumed = true;
                    string? publicConnectBefore = await QueryScalarAsync(
                        maintenance,
                        SchoolDatabaseSql.SelectPublicConnect(request),
                        SchoolDatabaseStep.RevokePublicDatabasePrivileges,
                        cancellationToken).ConfigureAwait(false);
                    await ExecuteAsync(
                        maintenance,
                        SchoolDatabaseSql.RevokePublicOnDatabase(request),
                        SchoolDatabaseStep.RevokePublicDatabasePrivileges,
                        cancellationToken).ConfigureAwait(false);
                    steps.Add(new SchoolDatabaseStepResult(
                        SchoolDatabaseStep.RevokePublicDatabasePrivileges,
                        !IsFalse(publicConnectBefore),
                        "PUBLIC database privileges (including CONNECT) revoked before the database is opened."));

                    if (!databaseCommentPresent)
                    {
                        await ExecuteAsync(
                            maintenance,
                            SchoolDatabaseSql.CommentOnDatabase(request),
                            SchoolDatabaseStep.StampDatabaseProvenance,
                            cancellationToken).ConfigureAwait(false);
                        stampedNow = true;
                    }
                }

                steps.Add(new SchoolDatabaseStepResult(
                    SchoolDatabaseStep.EnsureDatabase,
                    databaseCreated,
                    databaseCreated
                        ? "Database created from template0 with LC_COLLATE/LC_CTYPE 'C'."
                        : "Existing database resumed after ownership verification; CREATE DATABASE not re-run."));
                steps.Add(new SchoolDatabaseStepResult(
                    SchoolDatabaseStep.StampDatabaseProvenance,
                    stampedNow,
                    stampedNow
                        ? "Database provenance comment stamped (tenant, cluster, database, operation)."
                        : "Existing database provenance comment verified."));

                await VerifyDatabaseOwnershipAsync(maintenance, request, cancellationToken).ConfigureAwait(false);
                await ExecuteAsync(maintenance, SchoolDatabaseSql.EnableConnections(request),
                    SchoolDatabaseStep.EnsureDatabase, cancellationToken).ConfigureAwait(false);
                steps.Add(new SchoolDatabaseStepResult(
                    SchoolDatabaseStep.VerifyDatabaseOwnership,
                    false,
                    "Database owner, provenance comment and PUBLIC CONNECT revocation verified."));
            }
            finally
            {
                await ReleaseLockQuietlyAsync(maintenance, request).ConfigureAwait(false);
            }

            steps.Add(new SchoolDatabaseStepResult(
                SchoolDatabaseStep.ReleaseAdvisoryLock,
                false,
                "Session advisory lock released."));

            return new SchoolDatabaseProvisionResult(
                request.TenantId,
                request.ClusterId,
                request.DatabaseName,
                databaseCreated,
                databaseResumed,
                steps);
        }
        finally
        {
            await maintenance.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Revokes all PUBLIC privileges on the school database (including CONNECT) from
    /// the maintenance session. Callers on resume/adopt paths must run this before
    /// opening the school database for schema or application work (spec §3.1).
    /// </summary>
    public static async Task<SchoolDatabaseStepResult> RevokePublicConnectBeforeOpeningAsync(
        SchoolDatabaseProvisionRequest request,
        ISchoolDatabaseSqlExecutor maintenanceExecutor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(maintenanceExecutor);
        request.Validate();
        await ExecuteAsync(
            maintenanceExecutor,
            SchoolDatabaseSql.RevokePublicOnDatabase(request),
            SchoolDatabaseStep.RevokePublicDatabasePrivileges,
            cancellationToken).ConfigureAwait(false);
        return new SchoolDatabaseStepResult(
            SchoolDatabaseStep.RevokePublicDatabasePrivileges,
            true,
            "PUBLIC database privileges (including CONNECT) revoked from the maintenance session.");
    }

    /// <summary>
    /// Grants after the schema exists (spec §3.2 step 4): first proves the EF
    /// migration history is present (and matches <paramref name="expectedHeadMigrationId"/>
    /// when supplied) on the target session, then grants CONNECT to the runtime role
    /// and the restricted schema/table/sequence grants. The whole grant runs under
    /// the same session advisory lock as provisioning, on the maintenance session.
    /// </summary>
    /// <param name="request">Provisioning request identifying tenant, database and roles.</param>
    /// <param name="maintenanceExecutor">Maintenance session (provisioner identity); caller-owned.</param>
    /// <param name="targetExecutor">Session connected to the school database as provisioner/owner admin; caller-owned.</param>
    /// <param name="expectedHeadMigrationId">Optional applied-head migration id that must match exactly.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<IReadOnlyList<SchoolDatabaseStepResult>> GrantRuntimeAccessAfterSchemaAsync(
        SchoolDatabaseProvisionRequest request,
        ISchoolDatabaseSqlExecutor maintenanceExecutor,
        ISchoolDatabaseSqlExecutor targetExecutor,
        string? expectedHeadMigrationId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(maintenanceExecutor);
        ArgumentNullException.ThrowIfNull(targetExecutor);
        request.Validate();
        var steps = new List<SchoolDatabaseStepResult>
        {
            new(SchoolDatabaseStep.ValidateRequest, false, "Request identifiers and secret policy validated."),
        };

        await ExecuteAsync(
            maintenanceExecutor,
            SchoolDatabaseSql.AcquireLock(request),
            SchoolDatabaseStep.AcquireAdvisoryLock,
            cancellationToken).ConfigureAwait(false);
        try
        {
            string? appliedHead;
            try
            {
                appliedHead = await targetExecutor
                    .QuerySingleScalarAsync(
                        SchoolDatabaseSql.SelectAppliedHeadMigration(),
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (SchoolDatabaseSqlException ex)
            {
                throw new SchoolDatabaseProvisionException(
                    SchoolDatabaseStep.VerifySchemaApplied,
                    "School schema is not applied yet (EF migration history unavailable); runtime grants are issued only after schema.",
                    ex.SqlState);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new SchoolDatabaseProvisionException(
                    SchoolDatabaseStep.VerifySchemaApplied,
                    $"School schema could not be verified ({ex.GetType().Name}); runtime grants are issued only after schema.");
            }

            if (string.IsNullOrWhiteSpace(appliedHead))
            {
                throw new SchoolDatabaseProvisionException(
                    SchoolDatabaseStep.VerifySchemaApplied,
                    "School schema is not applied yet (EF migration history is empty); runtime grants are issued only after schema.");
            }

            if (expectedHeadMigrationId is not null
                && !string.Equals(appliedHead, expectedHeadMigrationId, StringComparison.Ordinal))
            {
                throw new SchoolDatabaseProvisionException(
                    SchoolDatabaseStep.VerifySchemaApplied,
                    $"Applied schema head '{appliedHead}' does not match expected head '{expectedHeadMigrationId}'; runtime grants refused.");
            }

            steps.Add(new SchoolDatabaseStepResult(
                SchoolDatabaseStep.VerifySchemaApplied,
                false,
                "EF migration history present on the school database before granting."));

            foreach (SchoolDatabaseStatement statement in SchoolDatabaseSql.RuntimeSchemaGrants(request))
            {
                await ExecuteAsync(
                    targetExecutor,
                    statement,
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                    cancellationToken).ConfigureAwait(false);
            }

            steps.Add(new SchoolDatabaseStepResult(
                SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                true,
                "PUBLIC stripped from schema public; runtime received USAGE and table/sequence DML, without CREATE."));

            // Open the runtime connection only after all object privileges are in place.
            await ExecuteAsync(
                maintenanceExecutor,
                SchoolDatabaseSql.GrantConnect(request),
                SchoolDatabaseStep.GrantRuntimeConnect,
                cancellationToken).ConfigureAwait(false);
            steps.Add(new SchoolDatabaseStepResult(
                SchoolDatabaseStep.GrantRuntimeConnect,
                true,
                "CONNECT granted to the runtime role only."));

        }
        finally
        {
            await ReleaseLockQuietlyAsync(maintenanceExecutor, request).ConfigureAwait(false);
        }

        steps.Add(new SchoolDatabaseStepResult(
            SchoolDatabaseStep.ReleaseAdvisoryLock,
            false,
            "Session advisory lock released."));
        return steps;
    }

    /// <summary>
    /// Practical verification with real sessions: ownership separation and PUBLIC
    /// revocation are read from the maintenance session; identity, privilege
    /// boundaries and a rolled-back CREATE TABLE probe run as the runtime role.
    /// Failed probes are reported as failed checks, never thrown, so the operator
    /// receives the full picture (and the exact resume step) in one pass.
    /// </summary>
    /// <param name="request">Provisioning request identifying tenant, database and roles.</param>
    /// <param name="maintenanceExecutor">Maintenance session (provisioner identity); caller-owned.</param>
    /// <param name="runtimeExecutor">Session authenticated as the runtime role; caller-owned.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public static async Task<SchoolDatabaseVerificationResult> VerifyRuntimeAccessAsync(
        SchoolDatabaseProvisionRequest request,
        ISchoolDatabaseSqlExecutor maintenanceExecutor,
        ISchoolDatabaseSqlExecutor runtimeExecutor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(maintenanceExecutor);
        ArgumentNullException.ThrowIfNull(runtimeExecutor);
        request.Validate();
        var checks = new List<SchoolDatabaseCheckResult>();

        checks.Add(await RunCheckAsync(
            "database-owner-is-separate-owner-role",
            async () =>
            {
                string? owner = await QueryScalarAsync(
                    maintenanceExecutor,
                    SchoolDatabaseSql.SelectDatabaseOwner(request),
                    SchoolDatabaseStep.VerifyDatabaseOwnership,
                    cancellationToken).ConfigureAwait(false);
                bool separated = !string.Equals(request.OwnerRoleName, request.RuntimeRoleName, StringComparison.Ordinal);
                bool passed = separated
                    && string.Equals(owner, request.OwnerRoleName, StringComparison.Ordinal);
                return (passed, $"Database owner is '{owner ?? "(missing)"}'; runtime role is '{request.RuntimeRoleName}'.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "owner-role-cannot-login",
            async () =>
            {
                RoleState? owner = await InspectRoleAsync(
                    maintenanceExecutor,
                    request.OwnerRoleName,
                    SchoolDatabaseStep.VerifyDatabaseOwnership,
                    cancellationToken).ConfigureAwait(false);
                return owner is not null && !owner.CanLogin
                    ? (true, "Owner role exists with LOGIN disabled.")
                    : (false, "Owner role is missing or can log in; owner/runtime separation is broken.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "public-connect-revoked",
            async () =>
            {
                string? allowed = await QueryScalarAsync(
                    maintenanceExecutor,
                    SchoolDatabaseSql.SelectPublicConnect(request),
                    SchoolDatabaseStep.VerifyDatabaseOwnership,
                    cancellationToken).ConfigureAwait(false);
                return IsFalse(allowed)
                    ? (true, "PUBLIC has no CONNECT privilege on the school database.")
                    : (false, "PUBLIC still has CONNECT on the school database.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "runtime-connect-granted",
            async () =>
            {
                string? allowed = await QueryScalarAsync(
                    maintenanceExecutor,
                    SchoolDatabaseSql.SelectRuntimeConnect(request),
                    SchoolDatabaseStep.GrantRuntimeConnect,
                    cancellationToken).ConfigureAwait(false);
                return IsTrue(allowed)
                    ? (true, "Runtime role has CONNECT on its own school database.")
                    : (false, "Runtime role lacks CONNECT on its school database; grant step must run after schema.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "runtime-identity",
            async () =>
            {
                string? currentUser = await QueryScalarAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectCurrentUser(),
                    SchoolDatabaseStep.GrantRuntimeConnect,
                    cancellationToken).ConfigureAwait(false);
                return string.Equals(currentUser, request.RuntimeRoleName, StringComparison.Ordinal)
                    ? (true, "Runtime session is authenticated as the expected runtime role.")
                    : (false, $"Runtime session identity is '{currentUser ?? "(unknown)"}', not '{request.RuntimeRoleName}'.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "runtime-not-privileged",
            async () =>
            {
                IReadOnlyList<string?> row = await QueryRowAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectCurrentUserRoleFlags(),
                    SchoolDatabaseStep.GrantRuntimeConnect,
                    cancellationToken).ConfigureAwait(false);
                bool passed = row.Count >= 3 && !IsTrue(row[0]) && !IsTrue(row[1]) && !IsTrue(row[2]);
                return passed
                    ? (true, "Runtime role is neither superuser nor CREATEDB/CREATEROLE.")
                    : (false, "Runtime role carries superuser/createdb/createrole privileges.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "runtime-schema-usage-without-create",
            async () =>
            {
                string? usage = await QueryScalarAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectSchemaUsage(request.RuntimeRoleName),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                    cancellationToken).ConfigureAwait(false);
                string? create = await QueryScalarAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectSchemaCreate(request.RuntimeRoleName),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                    cancellationToken).ConfigureAwait(false);
                return IsTrue(usage) && IsFalse(create)
                    ? (true, "Runtime role has USAGE without CREATE on schema public.")
                    : (false, "Runtime schema privileges must be USAGE without CREATE on public.");
            }).ConfigureAwait(false));

        checks.Add(await RunCreateProbeCheckAsync(runtimeExecutor, cancellationToken).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "runtime-table-dml-grants",
            async () =>
            {
                string? table = await QueryScalarAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectFirstPublicTable(),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                    cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(table))
                {
                    return (true, "Schema has no public tables yet; DML grants are governed by default privileges.");
                }

                string? select = await QueryScalarAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectTablePrivilege(request.RuntimeRoleName, table, "SELECT"),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                    cancellationToken).ConfigureAwait(false);
                string? insert = await QueryScalarAsync(
                    runtimeExecutor,
                    SchoolDatabaseSql.SelectTablePrivilege(request.RuntimeRoleName, table, "INSERT"),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess,
                    cancellationToken).ConfigureAwait(false);
                return IsTrue(select) && IsTrue(insert)
                    ? (true, "Runtime role holds SELECT/INSERT on schema tables.")
                    : (false, "Runtime role is missing table DML grants on schema public.");
            }).ConfigureAwait(false));

        // Wave-11 (agent-4 P1-1): the broad public grant must not leave the
        // runtime role able to rewrite the academic audit log or the
        // migration history; verify both append-only/read-only outcomes
        // practically instead of trusting the grant step.
        checks.Add(await RunCheckAsync(
            "runtime-audit-log-append-only",
            async () =>
            {
                string? insert = await QueryScalarAsync(runtimeExecutor,
                    SchoolDatabaseSql.SelectTablePrivilege(request.RuntimeRoleName, "audit_log", "INSERT"),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess, cancellationToken).ConfigureAwait(false);
                string? update = await QueryScalarAsync(runtimeExecutor,
                    SchoolDatabaseSql.SelectTablePrivilege(request.RuntimeRoleName, "audit_log", "UPDATE"),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess, cancellationToken).ConfigureAwait(false);
                string? delete = await QueryScalarAsync(runtimeExecutor,
                    SchoolDatabaseSql.SelectTablePrivilege(request.RuntimeRoleName, "audit_log", "DELETE"),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess, cancellationToken).ConfigureAwait(false);
                return IsTrue(insert) && IsFalse(update) && IsFalse(delete)
                    ? (true, "Runtime role can append audit rows but cannot UPDATE/DELETE audit_log.")
                    : (false, "Runtime role audit_log privileges are not append-only; re-run the grant step.");
            }).ConfigureAwait(false));

        checks.Add(await RunCheckAsync(
            "runtime-migration-history-read-only",
            async () =>
            {
                string? update = await QueryScalarAsync(runtimeExecutor,
                    SchoolDatabaseSql.SelectTablePrivilege(request.RuntimeRoleName, "__EFMigrationsHistory", "UPDATE"),
                    SchoolDatabaseStep.GrantRuntimeSchemaAccess, cancellationToken).ConfigureAwait(false);
                return IsFalse(update)
                    ? (true, "Runtime role cannot update __EFMigrationsHistory.")
                    : (false, "Runtime role can still update the migration history.");
            }).ConfigureAwait(false));

        return new SchoolDatabaseVerificationResult(checks);
    }

    /// <summary>
    /// Builds the redacted preview plan without touching any database.
    /// The runtime-role password appears only as <c>***</c>.
    /// </summary>
    public static SchoolDatabaseProvisionPlan Plan(SchoolDatabaseProvisionRequest request)
    {
        request.Validate();
        var steps = new List<SchoolDatabasePlanStep>
        {
            new(SchoolDatabaseStep.ValidateRequest, "(validate identifiers and secret policy; no SQL)"),
            new(SchoolDatabaseStep.AcquireAdvisoryLock, SchoolDatabaseSql.AcquireLock(request).RedactedSql),
            new(
                SchoolDatabaseStep.EnsureOwnerRole,
                string.Join(
                    "; ",
                    SchoolDatabaseSql.Begin().RedactedSql,
                    SchoolDatabaseSql.CreateOwnerRole(request).RedactedSql,
                    SchoolDatabaseSql.CommentOnRole(request, request.OwnerRoleName, SchoolDatabaseSql.OwnerRoleKind).RedactedSql,
                    SchoolDatabaseSql.Commit().RedactedSql) +
                "  -- skipped when the stamped role already exists"),
            new(
                SchoolDatabaseStep.EnsureRuntimeRole,
                string.Join(
                    "; ",
                    SchoolDatabaseSql.Begin().RedactedSql,
                    SchoolDatabaseSql.CreateRuntimeRole(request).RedactedSql,
                    SchoolDatabaseSql.CommentOnRole(request, request.RuntimeRoleName, SchoolDatabaseSql.RuntimeRoleKind).RedactedSql,
                    SchoolDatabaseSql.Commit().RedactedSql) +
                "  -- skipped when the stamped role already exists"),
            new(
                SchoolDatabaseStep.EnsureDatabase,
                SchoolDatabaseSql.CreateDatabase(request).RedactedSql +
                "  -- skipped on resume after owner/provenance verification"),
            new(
                SchoolDatabaseStep.RevokePublicDatabasePrivileges,
                SchoolDatabaseSql.RevokePublicOnDatabase(request).RedactedSql),
            new(
                SchoolDatabaseStep.StampDatabaseProvenance,
                SchoolDatabaseSql.CommentOnDatabase(request).RedactedSql),
            new(
                SchoolDatabaseStep.VerifyDatabaseOwnership,
                string.Join(
                    "; ",
                    SchoolDatabaseSql.SelectDatabaseOwner(request),
                    SchoolDatabaseSql.SelectDatabaseComment(request),
                    SchoolDatabaseSql.SelectPublicConnect(request),
                    SchoolDatabaseSql.EnableConnections(request).RedactedSql)),
            new(SchoolDatabaseStep.ReleaseAdvisoryLock, SchoolDatabaseSql.ReleaseLock(request).RedactedSql),
        };

        return new SchoolDatabaseProvisionPlan(
            request.TenantId,
            request.ClusterId,
            request.DatabaseName,
            request.OwnerRoleName,
            request.RuntimeRoleName,
            steps);
    }

    private sealed record RoleState(
        bool CanLogin,
        bool Superuser,
        bool CreateDb,
        bool CreateRole,
        bool Replication,
        bool BypassRls,
        bool Inherit,
        int ConnectionLimit,
        string? Comment);

    private static async Task CreateRoleInTransactionAsync(
        ISchoolDatabaseSqlExecutor maintenance,
        SchoolDatabaseProvisionRequest request,
        string roleKind,
        SchoolDatabaseStep step,
        CancellationToken cancellationToken)
    {
        string roleName = roleKind == SchoolDatabaseSql.OwnerRoleKind
            ? request.OwnerRoleName
            : request.RuntimeRoleName;
        SchoolDatabaseStatement create = roleKind == SchoolDatabaseSql.OwnerRoleKind
            ? SchoolDatabaseSql.CreateOwnerRole(request)
            : SchoolDatabaseSql.CreateRuntimeRole(request);
        SchoolDatabaseStatement comment = SchoolDatabaseSql.CommentOnRole(request, roleName, roleKind);

        // Role + provenance comment commit atomically, so an interruption can never
        // leave a comment-less role that a later run would have to guess about.
        bool began = false;
        try
        {
            await ExecuteRawAsync(maintenance, SchoolDatabaseSql.Begin().Sql, step, cancellationToken).ConfigureAwait(false);
            began = true;
            await ExecuteRawAsync(maintenance, create.Sql, step, cancellationToken).ConfigureAwait(false);
            await ExecuteRawAsync(maintenance, comment.Sql, step, cancellationToken).ConfigureAwait(false);
            await ExecuteRawAsync(maintenance, SchoolDatabaseSql.Commit().Sql, step, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (began)
            {
                await RollbackQuietlyAsync(maintenance).ConfigureAwait(false);
            }

            throw;
        }
    }

    private static void VerifyExistingRole(
        SchoolDatabaseProvisionRequest request,
        string roleKind,
        string roleName,
        RoleState existing)
    {
        bool isOwner = roleKind == SchoolDatabaseSql.OwnerRoleKind;
        bool attributesMatch = !existing.Superuser
            && !existing.CreateDb
            && !existing.CreateRole
            && !existing.Replication
            && !existing.BypassRls
            && !existing.Inherit
            && existing.CanLogin == !isOwner
            && (isOwner || existing.ConnectionLimit == request.RuntimeConnectionLimit);
        bool provenanceMatches = SchoolDatabaseSql.RoleProvenanceMatches(existing.Comment, request, roleKind);
        if (!attributesMatch || !provenanceMatches)
        {
            throw new SchoolDatabaseAmbiguousResourceException(
                "role",
                roleName,
                $"Role '{roleName}' already exists but is not proven to belong to this tenant/database as {(isOwner ? "owner" : "runtime")} (attributes or provenance mismatch); refusing to adopt or alter it (O02).");
        }
    }

    internal static async Task VerifyDatabaseOwnershipAsync(
        ISchoolDatabaseSqlExecutor maintenance,
        SchoolDatabaseProvisionRequest request,
        CancellationToken cancellationToken)
    {
        string? owner = await QueryScalarAsync(
            maintenance,
            SchoolDatabaseSql.SelectDatabaseOwner(request),
            SchoolDatabaseStep.VerifyDatabaseOwnership,
            cancellationToken).ConfigureAwait(false);
        string? comment = await QueryScalarAsync(
            maintenance,
            SchoolDatabaseSql.SelectDatabaseComment(request),
            SchoolDatabaseStep.VerifyDatabaseOwnership,
            cancellationToken).ConfigureAwait(false);
        string? publicConnect = await QueryScalarAsync(
            maintenance,
            SchoolDatabaseSql.SelectPublicConnect(request),
            SchoolDatabaseStep.VerifyDatabaseOwnership,
            cancellationToken).ConfigureAwait(false);

        bool commentMatches = SchoolDatabaseSql.DatabaseProvenanceMatches(
            comment,
            request,
            out bool commentPresent);
        if (!string.Equals(owner, request.OwnerRoleName, StringComparison.Ordinal)
            || !commentPresent
            || !commentMatches
            || !IsFalse(publicConnect))
        {
            throw new SchoolDatabaseProvisionException(
                SchoolDatabaseStep.VerifyDatabaseOwnership,
                "Post-provision verification failed: database owner, provenance comment or PUBLIC CONNECT revocation does not match the request.");
        }
    }

    private static async Task<SchoolDatabaseCheckResult> RunCreateProbeCheckAsync(
        ISchoolDatabaseSqlExecutor runtimeExecutor,
        CancellationToken cancellationToken)
    {
        const string checkName = "runtime-cannot-create-table";
        try
        {
            await runtimeExecutor
                .ExecuteAsync(SchoolDatabaseSql.Begin().Sql, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SchoolDatabaseSqlException ex)
        {
            return new SchoolDatabaseCheckResult(
                checkName,
                false,
                string.Create(CultureInfo.InvariantCulture, $"CREATE probe could not start its transaction (SQLSTATE {ex.SqlState})."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SchoolDatabaseCheckResult(
                checkName,
                false,
                $"CREATE probe could not start its transaction ({ex.GetType().Name}).");
        }

        bool created = false;
        string? denialState = null;
        try
        {
            await runtimeExecutor
                .ExecuteAsync(SchoolDatabaseSql.CreateProbeTable().Sql, cancellationToken)
                .ConfigureAwait(false);
            created = true;
        }
        catch (SchoolDatabaseSqlException ex)
        {
            denialState = ex.SqlState;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            denialState = ex.GetType().Name;
        }
        finally
        {
            await RollbackQuietlyAsync(runtimeExecutor).ConfigureAwait(false);
        }

        if (created)
        {
            return new SchoolDatabaseCheckResult(
                checkName,
                false,
                "Runtime role created a table in schema public; CREATE privilege must be revoked (probe rolled back).");
        }

        return string.Equals(denialState, "42501", StringComparison.Ordinal)
            ? new SchoolDatabaseCheckResult(
                checkName,
                true,
                "Runtime role was denied CREATE TABLE in schema public (SQLSTATE 42501); probe rolled back.")
            : new SchoolDatabaseCheckResult(
                checkName,
                false,
                $"CREATE probe failed with unexpected SQLSTATE '{denialState ?? "(none)"}'; expected a privilege denial.");
    }

    private static async Task<SchoolDatabaseCheckResult> RunCheckAsync(
        string name,
        Func<Task<(bool Passed, string Detail)>> check)
    {
        try
        {
            (bool passed, string detail) = await check().ConfigureAwait(false);
            return new SchoolDatabaseCheckResult(name, passed, detail);
        }
        catch (SchoolDatabaseSqlException ex)
        {
            return new SchoolDatabaseCheckResult(
                name,
                false,
                string.Create(CultureInfo.InvariantCulture, $"Check could not run (SQLSTATE {ex.SqlState})."));
        }
        catch (SchoolDatabaseProvisionException ex)
        {
            return new SchoolDatabaseCheckResult(
                name,
                false,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Check could not run at step {ex.Step} (SQLSTATE {ex.SqlState ?? "unknown"})."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SchoolDatabaseCheckResult(name, false, $"Check could not run ({ex.GetType().Name}).");
        }
    }

    private static async Task<RoleState?> InspectRoleAsync(
        ISchoolDatabaseSqlExecutor executor,
        string roleName,
        SchoolDatabaseStep step,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<string?> row = await QueryRowAsync(
            executor,
            SchoolDatabaseSql.SelectRole(roleName),
            step,
            cancellationToken).ConfigureAwait(false);
        if (row.Count == 0)
        {
            return null;
        }

        if (row.Count < 9)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                "Role inspection returned an unexpected shape; refusing to proceed.");
        }

        int connectionLimit = int.TryParse(row[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : int.MinValue;
        return new RoleState(
            IsTrue(row[0]),
            IsTrue(row[1]),
            IsTrue(row[2]),
            IsTrue(row[3]),
            IsTrue(row[4]),
            IsTrue(row[5]),
            IsTrue(row[6]),
            connectionLimit,
            row[8]);
    }

    private static async Task ExecuteAsync(
        ISchoolDatabaseSqlExecutor executor,
        SchoolDatabaseStatement statement,
        SchoolDatabaseStep step,
        CancellationToken cancellationToken) =>
        await ExecuteRawAsync(executor, statement.Sql, step, cancellationToken).ConfigureAwait(false);

    private static async Task ExecuteRawAsync(
        ISchoolDatabaseSqlExecutor executor,
        string sql,
        SchoolDatabaseStep step,
        CancellationToken cancellationToken)
    {
        try
        {
            await executor.ExecuteAsync(sql, cancellationToken).ConfigureAwait(false);
        }
        catch (SchoolDatabaseSqlException ex)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                string.Create(CultureInfo.InvariantCulture, $"Step {step} failed (SQLSTATE {ex.SqlState})."),
                ex.SqlState);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                $"Step {step} failed ({ex.GetType().Name}).");
        }
    }

    private static async Task<string?> QueryScalarAsync(
        ISchoolDatabaseSqlExecutor executor,
        string sql,
        SchoolDatabaseStep step,
        CancellationToken cancellationToken)
    {
        try
        {
            return await executor.QuerySingleScalarAsync(sql, cancellationToken).ConfigureAwait(false);
        }
        catch (SchoolDatabaseSqlException ex)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                string.Create(CultureInfo.InvariantCulture, $"Step {step} failed (SQLSTATE {ex.SqlState})."),
                ex.SqlState);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                $"Step {step} failed ({ex.GetType().Name}).");
        }
    }

    private static async Task<IReadOnlyList<string?>> QueryRowAsync(
        ISchoolDatabaseSqlExecutor executor,
        string sql,
        SchoolDatabaseStep step,
        CancellationToken cancellationToken)
    {
        try
        {
            return await executor.QuerySingleRowAsync(sql, cancellationToken).ConfigureAwait(false);
        }
        catch (SchoolDatabaseSqlException ex)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                string.Create(CultureInfo.InvariantCulture, $"Step {step} failed (SQLSTATE {ex.SqlState})."),
                ex.SqlState);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new SchoolDatabaseProvisionException(
                step,
                $"Step {step} failed ({ex.GetType().Name}).");
        }
    }

    private static async Task ReleaseLockQuietlyAsync(
        ISchoolDatabaseSqlExecutor maintenance,
        SchoolDatabaseProvisionRequest request)
    {
        try
        {
            await maintenance
                .ExecuteAsync(SchoolDatabaseSql.ReleaseLock(request).Sql, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Session disposal releases a session-level advisory lock; never mask
            // the primary outcome (success or the real failure) with unlock noise.
            _ = ex;
        }
    }

    private static async Task RollbackQuietlyAsync(ISchoolDatabaseSqlExecutor executor)
    {
        try
        {
            await executor
                .ExecuteAsync(SchoolDatabaseSql.Rollback().Sql, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort rollback only; the primary failure (if any) is reported.
            _ = ex;
        }
    }

    private static bool IsTrue(string? cell) =>
        string.Equals(cell, "t", StringComparison.OrdinalIgnoreCase)
        || string.Equals(cell, "true", StringComparison.OrdinalIgnoreCase);

    private static bool IsFalse(string? cell) =>
        string.Equals(cell, "f", StringComparison.OrdinalIgnoreCase)
        || string.Equals(cell, "false", StringComparison.OrdinalIgnoreCase);
}
