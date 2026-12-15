using System.Globalization;
using Npgsql;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.Adoption;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Batch-12 rehearsal completion for the operator command
/// <c>school adopt</c> (multi-school spec §4.1–4.2) through
/// <see cref="SchoolAdoptionService"/> on throwaway synthetic PostgreSQL
/// databases: a read-only plan (identity, owner, schema, destination,
/// registry conflicts) that writes nothing, refusal before any write for a
/// wrong database name, a foreign in-database identity and a registry
/// destination owned by another tenant, stamp-then-register exactly once
/// per operation id (same-id replay, different-id refusal), safe resume
/// after an injected interruption between stamp and registration without
/// touching the existing directeur credential, and an older-prefix schema
/// (0006) upgraded only through the gated schema step with every user row
/// preserved.
///
/// Database cases follow the local migrator pattern exactly
/// (<see cref="MigratorPostgresDatabase.TryCreateAsync"/>): without
/// <c>PENCIL2_TEST_POSTGRES_CS</c> they return without asserting, and with
/// <c>PENCIL2_REQUIRE_POSTGRES_TESTS=1</c> a missing configuration fails
/// explicitly inside the fixture instead of passing vacuously. The pure
/// schema-classification, request-validation and command-parsing cases run
/// without any database. Synthetic data only; no connection string or
/// secret is ever printed.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolAdoptionCommandRehearsalTests
{
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);
    private const string ClusterId = "local-synthetic";
    private const string SchoolYear = "2026/2027";
    private const string Stamp = "2026-09-15T00:00:00.000Z";

    // ---------------- pure (no database) ----------------

    [Fact]
    public void ClassifySchemaAtHeadAndOlderPrefix()
    {
        string[] compiled = ["20260101000000_A", "20260102000000_B", "20260103000000_C"];

        SchoolAdoptionSchemaClassification atHead = SchoolAdoptionService.ClassifySchema(
            ["20260103000000_C", "20260101000000_A", "20260102000000_B"], compiled);
        Assert.Equal(SchoolAdoptionSchemaState.AtHead, atHead.State);
        Assert.Empty(atHead.PendingMigrationIds);
        Assert.Equal("20260103000000_C", atHead.ExpectedHeadMigrationId);

        SchoolAdoptionSchemaClassification older = SchoolAdoptionService.ClassifySchema(
            ["20260101000000_A"], compiled);
        Assert.Equal(SchoolAdoptionSchemaState.OlderPrefix, older.State);
        Assert.Equal(["20260102000000_B", "20260103000000_C"], older.PendingMigrationIds);
        Assert.Equal("20260103000000_C", older.ExpectedHeadMigrationId);
    }

    [Fact]
    public void ClassifySchemaRefusesEmptyUnknownAndDivergedHistories()
    {
        string[] compiled = ["20260101000000_A", "20260102000000_B"];

        SchoolAdoptionSchemaClassification empty = SchoolAdoptionService.ClassifySchema([], compiled);
        Assert.Equal(SchoolAdoptionSchemaState.EmptyHistory, empty.State);
        Assert.Equal(compiled, empty.PendingMigrationIds);

        SchoolAdoptionSchemaClassification unknown = SchoolAdoptionService.ClassifySchema(
            ["20260101000000_A", "99991231000000_Z"], compiled);
        Assert.Equal(SchoolAdoptionSchemaState.UnknownHistory, unknown.State);

        SchoolAdoptionSchemaClassification gap = SchoolAdoptionService.ClassifySchema(
            ["20260102000000_B"], compiled);
        Assert.Equal(SchoolAdoptionSchemaState.DivergedHistory, gap.State);

        SchoolAdoptionSchemaClassification duplicate = SchoolAdoptionService.ClassifySchema(
            ["20260101000000_A", "20260101000000_A"], compiled);
        Assert.Equal(SchoolAdoptionSchemaState.DivergedHistory, duplicate.State);
    }

    [Fact]
    public async Task InvalidAdoptionRequestIsRefusedBeforeAnyConnection()
    {
        // Unreachable loopback endpoint: validation must refuse first, so no
        // connection attempt (and no connection error) can mask the refusal.
        var service = new SchoolAdoptionService(
            "Host=127.0.0.1;Port=1;Database=postgres;Username=synthetic;Password=synthetic",
            "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic");

        SchoolAdoptionRequest emptyTenant = Request(Guid.Empty, "pencil2_synthetic_destination");
        SchoolAdoptionException planError = await Assert.ThrowsAsync<SchoolAdoptionException>(
            () => service.PlanAsync(emptyTenant));
        Assert.Equal(SchoolAdoptionErrorCodes.InvalidRequest, planError.ErrorCode);

        SchoolAdoptionException adoptError = await Assert.ThrowsAsync<SchoolAdoptionException>(
            () => service.AdoptAsync(emptyTenant));
        Assert.Equal(SchoolAdoptionErrorCodes.InvalidRequest, adoptError.ErrorCode);

        SchoolAdoptionRequest badDatabase = Request(Guid.NewGuid(), "bad\"name");
        SchoolAdoptionException databaseError = await Assert.ThrowsAsync<SchoolAdoptionException>(
            () => service.PlanAsync(badDatabase));
        Assert.Equal(SchoolAdoptionErrorCodes.InvalidRequest, databaseError.ErrorCode);
    }

    [Fact]
    public async Task AdoptCommandRejectsMalformedArgumentsWithoutEchoingValues()
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await SchoolCommand.RunAsync(
            ["adopt", "--manifest", "synthetic.json", "--bogus", "marker-123"], TextWriter.Null, error));
        Assert.Contains("SCHOOL_INVALID_COMMAND", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("marker-123", error.ToString(), StringComparison.Ordinal);

        using var error2 = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(2, await SchoolCommand.RunAsync(["adopt", "--plan"], TextWriter.Null, error2));
        Assert.Contains("SCHOOL_INVALID_COMMAND", error2.ToString(), StringComparison.Ordinal);
    }

    // ---------------- database rehearsal ----------------

    [Fact]
    public async Task PlanWritesNothingThenAdoptRegistersOnceAndRejectsDifferentOperation()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            string fingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.Null(before.TenantId);
            Assert.Equal(1L, SchoolAdoptionService.TotalUsers(before));

            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);

            SchoolAdoptionPlanResult plan = await service.PlanAsync(request);
            Assert.True(plan.CanAdopt, string.Join(", ", plan.Blockers));
            Assert.Empty(plan.Blockers);
            Assert.Equal(SchoolAdoptionSchemaState.AtHead, plan.SchemaState);
            Assert.Equal(SchoolOwnershipRules.Decision.InsertIdentity.ToString(), plan.IdentityDecision);
            Assert.Empty(plan.IdentityIds);
            Assert.Equal(schoolDatabase.DatabaseName, plan.ActualDatabaseName);
            Assert.Equal(plan.CurrentUser, plan.DatabaseOwner);
            Assert.Equal(1L, plan.ActiveDirecteurs);
            Assert.False(plan.AlreadyRegistered);
            Assert.Empty(plan.RegistryConflicts);

            // The preview wrote nothing in either database.
            Assert.True(SchoolBaseline.Matches(before,
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            SchoolAdoptionResult adopted = await service.AdoptAsync(request);
            Assert.Equal("Provisioning", adopted.Status);
            Assert.False(adopted.IsReplay);
            Assert.Equal(SchoolTenantIdentityOutcome.Inserted, adopted.IdentityOutcome);
            Assert.Empty(adopted.AppliedThisRunMigrationIds);
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(tenantId, adopted.BaselineAfter.TenantId);
            Assert.True(SchoolBaseline.Matches(
                before with { TenantId = tenantId }, adopted.BaselineAfter));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            // Same operation id: idempotent replay, still exactly one row.
            SchoolAdoptionResult replay = await service.AdoptAsync(request);
            Assert.True(replay.IsReplay);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, replay.IdentityOutcome);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            // Different operation id: refused before writes even though the
            // registry itself would treat an identical payload as a replay.
            SchoolAdoptionRequest otherOperation = request with { OperationId = Guid.NewGuid() };
            SchoolAdoptionException refusal = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => service.AdoptAsync(otherOperation));
            Assert.Contains(SchoolAdoptionErrorCodes.AlreadyRegisteredOtherOperation, refusal.Blockers);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(adopted.BaselineAfter,
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task ResumeAfterInterruptionBetweenStampAndRegistrationPreservesDirecteurCredential()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            string fingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);

            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);
            var crashing = new SchoolAdoptionService(
                registryDatabase.ConnectionString,
                schoolDatabase.ConnectionString,
                checkpoint: stage =>
                {
                    if (stage == SchoolAdoptionService.CheckpointAfterIdentityStamp)
                    {
                        throw new InjectedInterruptionException();
                    }
                });

            await Assert.ThrowsAsync<InjectedInterruptionException>(() => crashing.AdoptAsync(request));
            // Stamped, but not registered: the exact interruption window.
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            var resuming = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionResult resumed = await resuming.ResumeAsync(request);
            Assert.Equal("Provisioning", resumed.Status);
            Assert.False(resumed.IsReplay);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, resumed.IdentityOutcome);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(
                before with { TenantId = tenantId }, resumed.BaselineAfter));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task WrongDatabaseNameIsRefusedBeforeAnyWrite()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);

            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionRequest misdirected = Request(tenantId, "pencil2_some_other_destination", storageRoot);

            SchoolAdoptionPlanResult plan = await service.PlanAsync(misdirected);
            Assert.False(plan.CanAdopt);
            Assert.Contains(SchoolAdoptionErrorCodes.DatabaseMismatch, plan.Blockers);
            Assert.Equal(schoolDatabase.DatabaseName, plan.ActualDatabaseName);

            SchoolAdoptionException refusal = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => service.AdoptAsync(misdirected));
            Assert.Equal(SchoolAdoptionErrorCodes.DatabaseMismatch, refusal.ErrorCode);
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.True(SchoolBaseline.Matches(before,
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task ForeignIdentityInDatabaseIsRefusedBeforeAnyWrite()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid foreignTenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            SchoolTenantIdentityResult foreignStamp = await SchoolTenantIdentity.EnsureAsync(
                schoolDatabase.ConnectionString, foreignTenantId, schoolDatabase.DatabaseName);
            Assert.True(foreignStamp.Succeeded, foreignStamp.Detail);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);

            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);

            SchoolAdoptionPlanResult plan = await service.PlanAsync(request);
            Assert.False(plan.CanAdopt);
            Assert.Contains(SchoolAdoptionErrorCodes.IdentityConflict, plan.Blockers);
            Assert.Equal(new[] { foreignTenantId }, plan.IdentityIds);

            SchoolAdoptionException refusal = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => service.AdoptAsync(request));
            Assert.Equal(SchoolAdoptionErrorCodes.IdentityConflict, refusal.ErrorCode);
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.True(SchoolBaseline.Matches(before,
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task RegistryDestinationOwnedByAnotherTenantIsRefusedBeforeStamp()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid otherTenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);

            SchoolOperationResult other = await registry.ReserveAsync(new SchoolReserveRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = otherTenantId,
                LoginCode = "ADOPT-OTHER",
                TenantKind = SchoolTenantKind.Trial,
                DisplayName = "Other Synthetic School",
                ClusterId = ClusterId,
                DatabaseName = schoolDatabase.DatabaseName,
                CredentialRef = "vault://synthetic/adopt-other",
                Actor = "operator.synthetic",
                Reason = "destination owner rehearsal",
            });
            Assert.Equal("Provisioning", other.Tenant.Status);

            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);

            SchoolAdoptionPlanResult plan = await service.PlanAsync(request);
            Assert.False(plan.CanAdopt);
            Assert.Contains(SchoolAdoptionErrorCodes.RegistryConflict, plan.Blockers);
            Assert.Contains(plan.RegistryConflicts, conflict => conflict.Kind == "destination");

            SchoolAdoptionException refusal = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => service.AdoptAsync(request));
            Assert.Contains(SchoolAdoptionErrorCodes.RegistryConflict, refusal.Blockers);
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, otherTenantId));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task OlderSchemaFrom0006IsUpgradedThroughGatedStepWithoutLosingUsers()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();

            SchemaOperationSet known = DesignTimeMigrations.Load();
            string operationalId = Assert.Single(
                known.MigrationIds, id => id.EndsWith("_0006_ServerOperationalSchema", StringComparison.Ordinal));
            string fourRolesId = Assert.Single(
                known.MigrationIds, id => id.EndsWith("_0007_FourSchoolRoles", StringComparison.Ordinal));
            await MigratorPostgresSql.MigrateToAsync(schoolDatabase.ConnectionString, operationalId);
            await MigratorPostgresSql.SeedFourRoleLegacyUsersAsync(schoolDatabase.ConnectionString);

            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);

            SchoolAdoptionPlanResult plan = await service.PlanAsync(request);
            Assert.Equal(SchoolAdoptionSchemaState.OlderPrefix, plan.SchemaState);
            Assert.Contains(fourRolesId, plan.PendingMigrationIds);
            Assert.True(plan.DirecteurCheckDeferred);
            Assert.True(plan.CanAdopt, string.Join(", ", plan.Blockers));
            Assert.Equal(13L, plan.TotalUsers);

            SchoolAdoptionResult adopted = await service.AdoptAsync(request);
            Assert.Equal("Provisioning", adopted.Status);
            Assert.Contains(fourRolesId, adopted.AppliedThisRunMigrationIds);
            Assert.Equal(known.MigrationIds,
                await MigratorPostgresSql.HistoryAsync(schoolDatabase.ConnectionString));

            // Every legacy user row survives the upgrade; only the
            // four-roles rename is expected (admin -> directeur), and the
            // delivered password hash is never touched.
            Assert.Equal(13L, SchoolAdoptionService.TotalUsers(adopted.BaselineBefore));
            Assert.Equal(13L, SchoolAdoptionService.TotalUsers(adopted.BaselineAfter));
            Assert.True(SchoolAdoptionService.CountsPreserved(adopted.BaselineBefore, adopted.BaselineAfter));
            Assert.Equal(13L, await MigratorPostgresSql.ScalarAsync<long>(
                schoolDatabase.ConnectionString, "SELECT count(*) FROM users;"));
            Assert.Equal("hash-101", await MigratorPostgresSql.ScalarAsync<string>(
                schoolDatabase.ConnectionString, "SELECT password_hash FROM users WHERE id = 101;"));
            Assert.Equal("directeur", await MigratorPostgresSql.ScalarAsync<string>(
                schoolDatabase.ConnectionString, "SELECT role FROM users WHERE id = 101;"));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- arrange / probe helpers ----------------

    private static SchoolAdoptionRequest Request(Guid tenantId, string databaseName, string? storageRoot = null) => new()
    {
        OperationId = Guid.NewGuid(),
        TenantId = tenantId,
        LoginCode = "ADOPT-CMD-A",
        TenantKind = SchoolTenantKind.Trial,
        DisplayName = "Adoption Command Rehearsal School",
        ClusterId = ClusterId,
        DatabaseName = databaseName,
        CredentialRef = "vault://synthetic/adopt-cmd-a",
        Actor = "operator.synthetic",
        Reason = "adoption command rehearsal",
        StorageRoot = storageRoot ?? NewStorageRoot(),
        SchoolYear = SchoolYear,
    };

    private static string NewStorageRoot() =>
        Path.Combine(Path.GetTempPath(), "pencil2-school-adopt-cmd-" + Guid.NewGuid().ToString("N"));

    private static void DeleteIfExists(string storageRoot)
    {
        if (Directory.Exists(storageRoot))
        {
            Directory.Delete(storageRoot, recursive: true);
        }
    }

    /// <summary>
    /// Existing legacy school at the compiled head, without tenant identity
    /// or registry destination: schema + references seeded, one active
    /// directeur, one section and one student (same synthetic arrange as
    /// <see cref="SchoolAdoptionRehearsalTests"/>).
    /// </summary>
    private static async Task CreateLegacySchoolAsync(
        MigratorPostgresDatabase database, Guid tenantId, string storageRoot)
    {
        SchoolSetupPlan plan = new(
            TenantId: tenantId,
            ExpectedDatabaseName: database.DatabaseName,
            ProvisioningConnectionString: database.ConnectionString,
            SchoolName: "Adoption Command Rehearsal School",
            StorageRoot: storageRoot,
            SchoolOfficialCode: null,
            SchoolYear: SchoolYear,
            TenantKind: "Trial",
            LoginCodeNormalized: "ADOPT-CMD-A");
        SchoolSetupService setup = new(clock: Clock);

        SchoolSchemaStepResult schema = await setup.ApplySchemaStepAsync(plan);
        Assert.True(schema.Succeeded, string.Join("; ", schema.Errors));
        SchoolReferenceStepResult references = await setup.SeedReferencesStepAsync(plan);
        Assert.True(references.Succeeded, string.Join("; ", references.Errors));

        await ExecuteSqlAsync(
            database.ConnectionString,
            """
            INSERT INTO public.users
                (name, full_name, email, role, password_hash, disabled, must_change_password, revision, created_at)
            VALUES
                ('directeur', 'Directeur', NULL, 'directeur', 'synthetic-hash', FALSE, TRUE, 0, '2026-09-15T00:00:00.000Z');
            """);

        string cycleCode = await ScalarTextAsync(
            database.ConnectionString,
            "SELECT code FROM public.cycles ORDER BY code LIMIT 1;");
        string levelCode = await ScalarTextAsync(
            database.ConnectionString,
            """
            SELECT level_code FROM public.education_levels
            WHERE cycle_code = @cycle_code AND level_code <> '*'
            ORDER BY level_code LIMIT 1;
            """,
            ("cycle_code", cycleCode));
        await ExecuteSqlAsync(
            database.ConnectionString,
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
            database.ConnectionString,
            """
            INSERT INTO public.students
                (code, full_name, birth_place, level, school_name, school_year, status,
                 registration_type, cycle_code, section, created_at, updated_at)
            VALUES
                ('ADOPT-CMD-STU-1', 'Adoption Command Student', 'Rehearsal', @level_code,
                 'Adoption Command Rehearsal School', @school_year, 'active', 'new',
                 @cycle_code, '1APIC-1', @stamp, @stamp);
            """,
            ("level_code", levelCode),
            ("school_year", SchoolYear),
            ("cycle_code", cycleCode),
            ("stamp", Stamp));
    }

    private static async Task<string> ReadDirecteurFingerprintAsync(string connectionString) =>
        await ScalarTextAsync(
            connectionString,
            """
            SELECT md5(to_jsonb(u)::text) FROM public.users u
            WHERE u.role = 'directeur' AND (SELECT count(*) FROM public.users) = 1;
            """);

    private static async Task<IReadOnlyList<Guid>> ReadIdentityIdsAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        return await SchoolTenantIdentity.ReadIdentityIdsAsync(connection, transaction: null);
    }

    private static async Task<long> CountRegistryTenantsAsync(string registryConnectionString, Guid tenantId)
    {
        await using NpgsqlConnection connection = new(registryConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM registry.tenants WHERE tenant_id = @tenant_id;";
        command.Parameters.AddWithValue("tenant_id", tenantId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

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

    private sealed class InjectedInterruptionException : Exception;
}
