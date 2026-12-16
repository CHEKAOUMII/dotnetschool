using System.Diagnostics;
using Npgsql;
using Pencil2.Migrator.Schools.Adoption;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Adoption rehearsal for an existing school database (multi-school spec
/// §4.1–4.2) on throwaway synthetic PostgreSQL databases through
/// <see cref="MigratorPostgresDatabase"/>: a legacy school database that
/// already holds schema, seeded references, one student record, one section
/// and exactly one active <c>directeur</c> — but no tenant identity row and
/// no registry destination — is previewed read-only (physical database,
/// database owner, identity decision, registry conflicts), a misdirected
/// stamp is refused before any write (timed separately from recovery),
/// the tenant identity is then stamped and the destination registered
/// exactly once, a safe re-run replays both without duplicating the
/// directeur, and a wrong tenant identity is refused without overwriting
/// anything (also timed). Before/after §4.1 comparisons use
/// <see cref="SchoolBaseline.CaptureAsync"/> /
/// <see cref="SchoolBaseline.Matches"/>: adoption must not copy or duplicate
/// a single school row, so the post-adoption baseline may differ from the
/// pre-adoption one only by the stamped <c>TenantId</c>. Synthetic data
/// only; returns vacuously when no test PostgreSQL is configured, matching
/// the existing migrator test pattern.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolAdoptionRehearsalTests(ITestOutputHelper output)
{
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);
    private static readonly TimeSpan RejectionBudget = TimeSpan.FromSeconds(30);
    private const string ClusterId = "local-synthetic";
    private const string LoginCode = "ADOPT-A";
    private const string SchoolName = "Adoption Rehearsal School";
    private const string SchoolYear = "2026/2027";
    private const string Stamp = "2026-09-15T00:00:00.000Z";

    [Fact]
    public async Task AdoptingExistingSchoolDatabaseStampsIdentityAndRegistersDestinationOnceWithoutDuplicatingDirecteur()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null)
        {
            return;
        }

        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null)
        {
            return;
        }

        Guid tenantId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        string storageRoot = Path.Combine(
            Path.GetTempPath(), "pencil2-school-adoption-pg-" + Guid.NewGuid().ToString("N"));
        try
        {
            // ---- Arrange: the existing (legacy) school database ----
            // Schema (step 3) and references (step 5) are in place, exactly
            // like a school that ran before multi-tenancy; step 4 (tenant
            // identity) is deliberately NOT run, so school_identity.identity
            // is empty and no registry destination exists yet.
            SchoolSetupPlan plan = new(
                TenantId: tenantId,
                ExpectedDatabaseName: schoolDatabase.DatabaseName,
                ProvisioningConnectionString: schoolDatabase.ConnectionString,
                SchoolName: SchoolName,
                StorageRoot: storageRoot,
                SchoolOfficialCode: "ADOPT-001",
                SchoolYear: SchoolYear,
                TenantKind: "Production",
                LoginCodeNormalized: LoginCode);
            SchoolSetupService service = new(clock: Clock);

            SchoolSchemaStepResult schema = await service.ApplySchemaStepAsync(plan);
            Assert.True(schema.Succeeded, string.Join("; ", schema.Errors));

            SchoolReferenceStepResult references = await service.SeedReferencesStepAsync(plan);
            Assert.True(references.Succeeded, string.Join("; ", references.Errors));

            // Pre-existing life of the school: one active directeur (raw SQL
            // stand-in, as in SchoolSetupPostgresTests), one section and one
            // student record in one seeded cycle. Adoption must preserve
            // every row exactly once — never copy or duplicate them.
            await ExecuteSqlAsync(
                schoolDatabase.ConnectionString,
                """
                INSERT INTO public.users
                    (name, full_name, email, role, password_hash, disabled, must_change_password, revision, created_at)
                VALUES
                    ('directeur', 'Directeur', NULL, 'directeur', 'synthetic-hash', FALSE, TRUE, 0, '2026-09-15T00:00:00.000Z');
                """);

            string cycleCode = await ScalarTextAsync(
                schoolDatabase.ConnectionString,
                "SELECT code FROM public.cycles ORDER BY code LIMIT 1;");
            string levelCode = await ScalarTextAsync(
                schoolDatabase.ConnectionString,
                """
                SELECT level_code FROM public.education_levels
                WHERE cycle_code = @cycle_code AND level_code <> '*'
                ORDER BY level_code LIMIT 1;
                """,
                ("cycle_code", cycleCode));
            await ExecuteSqlAsync(
                schoolDatabase.ConnectionString,
                """
                INSERT INTO public.sections
                    (section_code, raw_name, normalized_name, cycle_code, level_code, school_year,
                     is_active, normalizer_version, created_at, updated_at)
                VALUES
                    ('1APIC-1', '1APIC-1', '1apic-1', @cycle_code, @level_code, @school_year,
                     TRUE, 1, @stamp, @stamp);
                """,
                ("cycle_code", cycleCode),
                ("level_code", levelCode),
                ("school_year", SchoolYear),
                ("stamp", Stamp));
            await ExecuteSqlAsync(
                schoolDatabase.ConnectionString,
                """
                INSERT INTO public.students
                    (code, full_name, birth_place, level, school_name, school_year, status,
                     registration_type, cycle_code, section, created_at, updated_at)
                VALUES
                    ('ADOPT-STU-1', 'Adoption Rehearsal Student', 'Rehearsal', @level_code,
                     @school_name, @school_year, 'active', 'new', @cycle_code, '1APIC-1', @stamp, @stamp);
                """,
                ("level_code", levelCode),
                ("school_name", SchoolName),
                ("school_year", SchoolYear),
                ("cycle_code", cycleCode),
                ("stamp", Stamp));

            string directeurFingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);

            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            // ---- Baseline BEFORE adoption (§4.1 fingerprint + counts) ----
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            string archive = Path.Combine(storageRoot, "before.dump");
            string? pgBin = Environment.GetEnvironmentVariable("PENCIL2_TEST_PG_BIN");
            if (!string.IsNullOrWhiteSpace(pgBin))
            {
                Directory.CreateDirectory(storageRoot);
                await RunArchiveToolAsync(pgBin, schoolDatabase, archive, restore: false);
            }
            else
            {
                output.WriteLine("No PENCIL2_TEST_PG_BIN. No physical rollback evidence for this run.");
            }

            Assert.Null(before.TenantId);
            Assert.Equal(schoolDatabase.DatabaseName, before.DatabaseName);
            Assert.False(string.IsNullOrWhiteSpace(before.SchemaFingerprint));
            Assert.NotEmpty(before.AppliedMigrationIds);
            SchoolBaselineRoleCount directeurCounts = Assert.Single(before.UsersByRole);
            Assert.Equal("directeur", directeurCounts.Role);
            Assert.Equal(1L, directeurCounts.Total);
            Assert.Equal(1L, directeurCounts.Enabled);
            Assert.Equal(0L, directeurCounts.Disabled);
            Assert.Contains(
                before.StudentsByScope,
                cell => cell.SchoolYear == SchoolYear && cell.CycleCode == cycleCode && cell.Count == 1);
            Assert.Contains(
                before.SectionsByScope,
                cell => cell.SchoolYear == SchoolYear && cell.CycleCode == cycleCode && cell.Count == 1);
            Assert.Empty(before.TeachersByScope);
            Assert.Empty(before.GradesByScope);
            Assert.Empty(before.AbsenceDaysByScope);
            Assert.Empty(before.AbsenceTotalsByScope);
            Assert.Contains(before.SchoolYears, year => year.SchoolYear == SchoolYear);

            // ---- Preview (§4.2 step 3): owner and identity, read-only ----
            PreviewFacts preview = await ReadPreviewFactsAsync(schoolDatabase.ConnectionString);
            Assert.Equal(schoolDatabase.DatabaseName, preview.DatabaseName);
            // The synthetic database was created by the provisioning admin,
            // so its owner must be the connected provisioning user.
            Assert.Equal(preview.CurrentUser, preview.DatabaseOwner);
            Assert.Empty(preview.IdentityIds);
            Assert.Equal(1L, preview.ActiveDirecteurs);
            Assert.Equal(
                SchoolOwnershipRules.Decision.InsertIdentity,
                SchoolOwnershipRules.Decide(
                    preview.DatabaseName, schoolDatabase.DatabaseName, preview.IdentityIds, tenantId));

            SchoolConflictProbe probe = new()
            {
                LoginCode = LoginCode,
                TenantId = tenantId,
                TenantKind = SchoolTenantKind.Production,
                SchoolCode = "ADOPT-001",
                ClusterId = ClusterId,
                DatabaseName = schoolDatabase.DatabaseName,
            };
            SchoolConflictCheckResult conflictPreview = await registry.CheckConflictsAsync(probe);
            Assert.True(conflictPreview.CanReserve);
            Assert.Empty(conflictPreview.Conflicts);

            // Preview wrote nothing: no identity row, no registry tenant.
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            // ---- Pre-write refusal (§4.1, §4.3 before opening writes) ----
            // A stamp aimed at the wrong physical database is refused before
            // any write; aborting here leaves the legacy school untouched.
            // The rejection time is measured and asserted against the budget.
            Stopwatch destinationWatch = Stopwatch.StartNew();
            SchoolTenantIdentityResult misdirected = await SchoolTenantIdentity.EnsureAsync(
                schoolDatabase.ConnectionString, tenantId, "pencil2_wrong_destination");
            destinationWatch.Stop();
            output.WriteLine(
                $"Pre-write destination rejection (database mismatch) took {destinationWatch.Elapsed}.");
            Assert.False(misdirected.Succeeded);
            Assert.Equal(SchoolTenantIdentityOutcome.DatabaseMismatch, misdirected.Outcome);
            Assert.Equal(SchoolSetupErrorCodes.DatabaseMismatch, misdirected.ErrorCode);
            Assert.True(
                destinationWatch.Elapsed < RejectionBudget,
                $"Pre-write destination rejection took {destinationWatch.Elapsed}; budget {RejectionBudget}.");

            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            SchoolBaselineSnapshot afterRejectedPreview = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.True(SchoolBaseline.Matches(before, afterRejectedPreview));

            // ---- Adopt (§4.2 step 4): stamp identity, register once ----
            SchoolTenantIdentityResult stamped = await SchoolTenantIdentity.EnsureAsync(
                schoolDatabase.ConnectionString, tenantId, schoolDatabase.DatabaseName);
            Assert.True(stamped.Succeeded, stamped.Detail);
            Assert.Equal(SchoolTenantIdentityOutcome.Inserted, stamped.Outcome);
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));

            SchoolReserveRequest reserveRequest = new()
            {
                OperationId = operationId,
                TenantId = tenantId,
                LoginCode = LoginCode,
                TenantKind = SchoolTenantKind.Production,
                SchoolCode = "ADOPT-001",
                SchoolCodeVerifiedAtUtc = DateTimeOffset.UtcNow.AddDays(-1),
                DisplayName = SchoolName,
                ClusterId = ClusterId,
                DatabaseName = schoolDatabase.DatabaseName,
                CredentialRef = "vault://synthetic/adopt-a",
                Actor = "operator.synthetic",
                Reason = "adoption rehearsal",
            };
            SchoolOperationResult reserved = await registry.ReserveAsync(reserveRequest);
            Assert.False(reserved.IsReplay);
            Assert.Equal("Provisioning", reserved.Tenant.Status);
            Assert.Equal(tenantId, reserved.Tenant.TenantId);
            Assert.Equal(schoolDatabase.DatabaseName, reserved.Tenant.DatabaseName);
            Assert.Equal(ClusterId, reserved.Tenant.ClusterId);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            SchoolProvisioningState stateAfterReserve = await registry.GetProvisioningStateAsync(tenantId);
            Assert.Equal(new[] { SchoolProvisioningStep.Reserve }, stateAfterReserve.CompletedSteps);

            // ---- Baseline AFTER adoption: no copy, no duplication ----
            // Matches also compares TenantId, so the unadjusted snapshots
            // must differ; with the stamped identity applied to "before",
            // every §4.1 dimension (schema, migrations, counts) must match.
            SchoolBaselineSnapshot after = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.Equal(tenantId, after.TenantId);
            Assert.False(SchoolBaseline.Matches(before, after));
            Assert.True(SchoolBaseline.Matches(before with { TenantId = tenantId }, after));
            Assert.Equal(before.SchemaFingerprint, after.SchemaFingerprint);
            Assert.Equal(before.AppliedMigrationIds, after.AppliedMigrationIds);
            Assert.Equal(before.UsersByRole, after.UsersByRole);
            Assert.Equal(before.StudentsByScope, after.StudentsByScope);
            Assert.Equal(before.SectionsByScope, after.SectionsByScope);
            Assert.Equal(directeurFingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            // ---- Safe re-run: stamp and registration replay exactly once ----
            SchoolTenantIdentityResult restamped = await SchoolTenantIdentity.EnsureAsync(
                schoolDatabase.ConnectionString, tenantId, schoolDatabase.DatabaseName);
            Assert.True(restamped.Succeeded, restamped.Detail);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, restamped.Outcome);

            SchoolOperationResult replaySameOperation = await registry.ReserveAsync(reserveRequest);
            Assert.True(replaySameOperation.IsReplay);
            SchoolOperationResult replayNewOperation = await registry.ReserveAsync(
                reserveRequest with { OperationId = Guid.NewGuid() });
            Assert.True(replayNewOperation.IsReplay);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            SchoolConflictCheckResult conflictAfter = await registry.CheckConflictsAsync(probe);
            Assert.False(conflictAfter.CanReserve);
            Assert.Contains(conflictAfter.Conflicts, conflict => conflict.Kind == "destination");

            SchoolBaselineSnapshot afterRerun = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.True(SchoolBaseline.Matches(after, afterRerun));
            Assert.Equal(directeurFingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            // ---- Wrong identity: refused before write, timed, no overwrite ----
            Stopwatch rejectionWatch = Stopwatch.StartNew();
            SchoolTenantIdentityResult wrongIdentity = await SchoolTenantIdentity.EnsureAsync(
                schoolDatabase.ConnectionString, Guid.NewGuid(), schoolDatabase.DatabaseName);
            rejectionWatch.Stop();
            output.WriteLine($"Wrong-identity rejection took {rejectionWatch.Elapsed}.");
            Assert.False(wrongIdentity.Succeeded);
            Assert.Equal(SchoolTenantIdentityOutcome.Conflict, wrongIdentity.Outcome);
            Assert.Equal(SchoolSetupErrorCodes.OwnershipConflict, wrongIdentity.ErrorCode);
            Assert.True(
                rejectionWatch.Elapsed < RejectionBudget,
                $"Wrong-identity rejection took {rejectionWatch.Elapsed}; budget {RejectionBudget}.");

            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            SchoolBaselineSnapshot afterRejection = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.True(SchoolBaseline.Matches(after, afterRejection));
            Assert.Equal(directeurFingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            // Restore the last pre-write image to an isolated database. Never
            // overwrite the adopted school or route users during this drill.
            if (!string.IsNullOrWhiteSpace(pgBin))
            {
                Stopwatch recovery = Stopwatch.StartNew();
                await using MigratorPostgresDatabase? recovered = await MigratorPostgresDatabase.TryCreateAsync();
                Assert.NotNull(recovered);
                Assert.NotEqual(schoolDatabase.DatabaseName, recovered.DatabaseName);
                await RunArchiveToolAsync(pgBin, recovered, archive, restore: true);
                SchoolBaselineSnapshot restored = await SchoolBaseline.CaptureAsync(recovered.ConnectionString);
                Assert.Null(restored.TenantId);
                Assert.True(SchoolBaseline.Matches(before, restored));
                Assert.Equal(directeurFingerprintBefore, await ReadDirecteurFingerprintAsync(recovered.ConnectionString));
                recovery.Stop();
                output.WriteLine($"Pre-write database recovery and verification: {recovery.ElapsedMilliseconds} ms.");
                Assert.True(SchoolBaseline.Matches(after, await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
            }
        }
        finally
        {
            if (Directory.Exists(storageRoot))
            {
                Directory.Delete(storageRoot, recursive: true);
            }
        }
    }

    internal static async Task RunArchiveToolAsync(
        string bin, MigratorPostgresDatabase database, string archive, bool restore)
    {
        NpgsqlConnectionStringBuilder cs = new(database.ConnectionString);
        Assert.True(cs.Host is "127.0.0.1" or "localhost" or "::1");
        Assert.StartsWith("pencil2_schema_", database.DatabaseName, StringComparison.Ordinal);
        string tool = restore ? "pg_restore" : "pg_dump";
        ProcessStartInfo start = new(Path.Combine(bin, OperatingSystem.IsWindows() ? tool + ".exe" : tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.Environment.Remove("PGSERVICE");
        start.Environment.Remove("PGHOSTADDR");
        start.Environment["PGPASSWORD"] = cs.Password;
        string[] options = ["-w", "-h", cs.Host!, "-p", cs.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-U", cs.Username!, "-d", database.DatabaseName, "--no-owner", "--no-privileges",
            restore ? "--single-transaction" : "--format=custom", restore ? archive : "--file=" + archive];
        foreach (string option in options)
        {
            start.ArgumentList.Add(option);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException(tool);
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(2));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        Assert.Equal(0, process.ExitCode);
    }

    private sealed record PreviewFacts(
        string DatabaseName,
        string CurrentUser,
        string DatabaseOwner,
        long ActiveDirecteurs,
        IReadOnlyList<Guid> IdentityIds);

    private static async Task<PreviewFacts> ReadPreviewFactsAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText =
            """
            SELECT current_database(), current_user,
                   (SELECT r.rolname FROM pg_database d
                     JOIN pg_roles r ON r.oid = d.datdba
                     WHERE d.datname = current_database()),
                   (SELECT count(*) FROM public.users
                     WHERE role = 'directeur' AND NOT disabled
                       AND password_hash IS NOT NULL AND btrim(password_hash) <> '');
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        string databaseName = reader.GetString(0);
        string currentUser = reader.GetString(1);
        string databaseOwner = reader.GetString(2);
        long activeDirecteurs = reader.GetInt64(3);
        await reader.CloseAsync();

        List<Guid> identityIds = await SchoolTenantIdentity.ReadIdentityIdsAsync(connection, transaction: null);
        return new PreviewFacts(databaseName, currentUser, databaseOwner, activeDirecteurs, identityIds);
    }

    private static async Task<IReadOnlyList<Guid>> ReadIdentityIdsAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return await SchoolTenantIdentity.ReadIdentityIdsAsync(connection, transaction: null);
    }

    private static async Task<string> ReadDirecteurFingerprintAsync(string connectionString) =>
        await ScalarTextAsync(
            connectionString,
            """
            SELECT md5(to_jsonb(u)::text) FROM public.users u
            WHERE u.role = 'directeur' AND (SELECT count(*) FROM public.users) = 1;
            """);

    private static async Task<long> CountRegistryTenantsAsync(string registryConnectionString, Guid tenantId) =>
        await ScalarLongAsync(
            registryConnectionString,
            "SELECT count(*) FROM registry.tenants WHERE tenant_id = @tenant_id;",
            ("tenant_id", tenantId));

    private static async Task ExecuteSqlAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarTextAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> ScalarLongAsync(
        string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync())!;
    }
}
