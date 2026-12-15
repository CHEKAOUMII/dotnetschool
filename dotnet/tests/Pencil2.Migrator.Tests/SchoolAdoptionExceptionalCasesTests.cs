using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.Adoption;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Wave-7 exceptional adoption cases (multi-school spec §4.1–4.3) on
/// throwaway synthetic PostgreSQL databases, building on
/// <see cref="SchoolAdoptionCommandRehearsalTests"/>:
/// (a) legacy physical names (<c>pencil2_schema_*</c>) supplied explicitly
/// through the adopt manifest/request — never derived from the login code
/// or the tenant id — with wrong database/owner names refused before any
/// write, at both the service and the <c>school adopt</c> CLI level;
/// (b) two different operation ids racing the same destination with real
/// concurrency: exactly one wins, the loser is refused with the stable
/// <c>adopt-already-registered-other-operation</c> code, one registry
/// tenant row, one identity stamp and an untouched directeur credential;
/// (c) a final-verify failure after stamp+reserve quarantines the
/// destination (registry <c>Maintenance</c>: routing and activation
/// blocked, named <c>adopt-verify-failed</c>/<c>adopt-quarantined</c>
/// codes, audit event) with no auto-rollback, and resuming the same
/// operation after fixing the cause completes without duplicates; the
/// manual quarantine path is exercised separately;
/// (d) resume after an injected interruption at every adoption checkpoint
/// (<c>AfterSchemaUpgrade</c>, <c>AfterIdentityStamp</c>,
/// <c>AfterRegistryReserve</c>) and a rollback rehearsal restoring the
/// pre-stamp backup into an alternate database.
/// Database cases follow the local migrator pattern
/// (<see cref="MigratorPostgresDatabase.TryCreateAsync"/>): without
/// <c>PENCIL2_TEST_POSTGRES_CS</c> they return without asserting, and with
/// <c>PENCIL2_REQUIRE_POSTGRES_TESTS=1</c> a missing configuration fails
/// explicitly. Synthetic data only; no secret is ever printed.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolAdoptionExceptionalCasesTests(ITestOutputHelper output)
{
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);
    private const string ClusterId = "local-synthetic";
    private const string SchoolYear = "2026/2027";
    private const string Stamp = "2026-09-15T00:00:00.000Z";

    // ---------------- pure manifest extraction (no database) ----------------

    [Fact]
    public void LegacyManifestExtractionRequiresAnExplicitValidNamePair()
    {
        string withPair = ManifestJson(
            ("databaseName", "pencil2_schema_legacy_a"), ("ownerRole", "pencil2_owner_legacy_a"));
        string stripped = SchoolCommand.ExtractLegacyAdoptionNames(
            withPair, out string? databaseName, out string? ownerRole);
        Assert.Equal("pencil2_schema_legacy_a", databaseName);
        Assert.Equal("pencil2_owner_legacy_a", ownerRole);
        SchoolManifest parsed = SchoolManifest.Parse(stripped);
        // The strict manifest still derives its own defaults; the legacy
        // names live only in the adoption request built by the command.
        Assert.Equal($"p2_school_{parsed.TenantId:N}", parsed.DatabaseName);
        Assert.NotEqual(databaseName, parsed.DatabaseName);

        string withAliases = ManifestJson(
            ("legacyDatabaseName", "pencil2_schema_legacy_b"), ("legacyOwnerRole", "pencil2_owner_legacy_b"));
        SchoolCommand.ExtractLegacyAdoptionNames(withAliases, out string? aliasDb, out string? aliasOwner);
        Assert.Equal("pencil2_schema_legacy_b", aliasDb);
        Assert.Equal("pencil2_owner_legacy_b", aliasOwner);

        string withoutNames = ManifestJson();
        string untouched = SchoolCommand.ExtractLegacyAdoptionNames(
            withoutNames, out string? absentDb, out string? absentOwner);
        Assert.Null(absentDb);
        Assert.Null(absentOwner);
        Assert.Equal(withoutNames, untouched);
        Assert.Equal("DEMO-A", SchoolManifest.Parse(untouched).Code);

        Assert.Throws<InvalidDataException>(() => SchoolCommand.ExtractLegacyAdoptionNames(
            ManifestJson(("databaseName", "pencil2_schema_only")), out _, out _));
        Assert.Throws<InvalidDataException>(() => SchoolCommand.ExtractLegacyAdoptionNames(
            ManifestJson(("ownerRole", "pencil2_owner_only")), out _, out _));
        Assert.Throws<InvalidDataException>(() => SchoolCommand.ExtractLegacyAdoptionNames(
            ManifestJson(
                ("databaseName", "pencil2_schema_one"), ("legacyDatabaseName", "pencil2_schema_two"),
                ("ownerRole", "pencil2_owner_pair")), out _, out _));
        Assert.Throws<InvalidDataException>(() => SchoolCommand.ExtractLegacyAdoptionNames(
            ManifestJson(
                ("databaseName", "pencil2_schema_pair"), ("ownerRole", "bad role;drop")), out _, out _));

        var numeric = new JsonObject
        {
            ["TenantId"] = Guid.NewGuid().ToString(),
            ["OperationId"] = Guid.NewGuid().ToString(),
            ["Code"] = "DEMO-A",
            ["Name"] = "Exceptional Adoption School",
            ["SchoolCode"] = "EXC-001",
            ["Year"] = SchoolYear,
            ["Director"] = "directeur",
            ["Actor"] = "operator.synthetic",
            ["Reason"] = "exceptional adoption rehearsal",
            ["Kind"] = "Trial",
            ["databaseName"] = 42,
            ["ownerRole"] = "pencil2_owner_numeric",
        };
        Assert.Throws<InvalidDataException>(() => SchoolCommand.ExtractLegacyAdoptionNames(
            numeric.ToJsonString(), out _, out _));
    }

    // ---------------- (a) legacy names at the service level ----------------

    [Fact]
    public async Task LegacyNamedDatabaseAndOwnerMismatchesRefusedBeforeWritesThenAdopts()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        // The fixture database already carries a legacy-style physical
        // name (pencil2_schema_<guid>), distinct from every derived name.
        Assert.StartsWith("pencil2_schema_", schoolDatabase.DatabaseName, StringComparison.Ordinal);

        Guid tenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            string fingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            string actualOwner = await ReadDatabaseOwnerAsync(schoolDatabase.ConnectionString);

            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);

            // Wrong explicit owner: refused in plan and execute, no writes.
            SchoolAdoptionRequest wrongOwner = Request(
                tenantId, schoolDatabase.DatabaseName, storageRoot, ownerRole: "pencil2_owner_absent");
            SchoolAdoptionPlanResult ownerPlan = await service.PlanAsync(wrongOwner);
            Assert.False(ownerPlan.CanAdopt);
            Assert.Contains(SchoolAdoptionErrorCodes.OwnerMismatch, ownerPlan.Blockers);
            Assert.Equal(actualOwner, ownerPlan.DatabaseOwner);
            SchoolAdoptionException ownerRefusal = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => service.AdoptAsync(wrongOwner));
            Assert.Equal(SchoolAdoptionErrorCodes.OwnerMismatch, ownerRefusal.ErrorCode);
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.True(SchoolBaseline.Matches(before,
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));

            // Wrong explicit legacy database name: refused before writes.
            SchoolAdoptionRequest wrongDatabase = Request(
                tenantId, "pencil2_schema_absent", storageRoot, ownerRole: actualOwner);
            SchoolAdoptionPlanResult databasePlan = await service.PlanAsync(wrongDatabase);
            Assert.False(databasePlan.CanAdopt);
            Assert.Contains(SchoolAdoptionErrorCodes.DatabaseMismatch, databasePlan.Blockers);
            Assert.Equal(schoolDatabase.DatabaseName, databasePlan.ActualDatabaseName);
            SchoolAdoptionException databaseRefusal = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => service.AdoptAsync(wrongDatabase));
            Assert.Equal(SchoolAdoptionErrorCodes.DatabaseMismatch, databaseRefusal.ErrorCode);
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.True(SchoolBaseline.Matches(before,
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));

            // Correct explicit legacy pair: adopts under the legacy name,
            // never under a name derived from the login code or tenant id.
            SchoolAdoptionRequest request = Request(
                tenantId, schoolDatabase.DatabaseName, storageRoot, ownerRole: actualOwner);
            SchoolAdoptionPlanResult plan = await service.PlanAsync(request);
            Assert.True(plan.CanAdopt, string.Join(", ", plan.Blockers));
            Assert.Equal(schoolDatabase.DatabaseName, plan.DatabaseName);
            Assert.NotEqual($"p2_school_{tenantId:N}", plan.DatabaseName);
            Assert.False(string.Equals("p2_school_demo_a", plan.DatabaseName, StringComparison.OrdinalIgnoreCase));

            SchoolAdoptionResult adopted = await service.AdoptAsync(request);
            Assert.Equal("Provisioning", adopted.Status);
            SchoolTenantSnapshot? tenant = await registry.GetTenantAsync(tenantId);
            Assert.NotNull(tenant);
            Assert.Equal(schoolDatabase.DatabaseName, tenant.DatabaseName);
            Assert.Equal("DEMO-A", tenant.LoginCodeNormalized);
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(
                before with { TenantId = tenantId }, adopted.BaselineAfter));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- (a) legacy names through the CLI ----------------

    [Fact]
    public async Task AdoptCommandWithLegacyManifestNamesRefusesMismatchesAndExecutes()
    {
        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }

        string registryDatabaseName = "p2_test_registry_" + Guid.NewGuid().ToString("N");
        string rawAdmin = Environment.GetEnvironmentVariable(MigratorPostgresDatabase.ConnectionStringEnv)!;
        var adminBuilder = new NpgsqlConnectionStringBuilder(rawAdmin.Trim())
        {
            Database = string.IsNullOrWhiteSpace(new NpgsqlConnectionStringBuilder(rawAdmin.Trim()).Database)
                ? "postgres" : new NpgsqlConnectionStringBuilder(rawAdmin.Trim()).Database,
            Pooling = false,
        };
        string registryConnectionString = new NpgsqlConnectionStringBuilder(rawAdmin.Trim())
        {
            Database = registryDatabaseName, Pooling = false,
        }.ConnectionString;
        string maintenanceConnectionString = new NpgsqlConnectionStringBuilder(rawAdmin.Trim())
        {
            Database = "postgres", Pooling = false,
        }.ConnectionString;

        Guid tenantId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        Directory.CreateDirectory(storageRoot);
        string[] environmentKeys =
        [
            "PENCIL2_SCHOOL_REGISTRY", "PENCIL2_SCHOOL_MAINTENANCE", "PENCIL2_SCHOOL_MODE",
            "PENCIL2_SCHOOL_STORAGE", "PENCIL2_SCHOOL_RUNTIME_PASSWORD",
        ];
        Dictionary<string, string?> originals = environmentKeys.ToDictionary(
            key => key, key => Environment.GetEnvironmentVariable(key), StringComparer.Ordinal);
        string manifestDirectory = Path.Combine(storageRoot, "manifests");
        Directory.CreateDirectory(manifestDirectory);
        try
        {
            await ExecuteSqlAsync(adminBuilder.ConnectionString,
                $"CREATE DATABASE \"{registryDatabaseName}\" WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0;");
            SchoolRegistry registry = new(registryConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            string fingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);
            string actualOwner = await ReadDatabaseOwnerAsync(schoolDatabase.ConnectionString);

            // The wrong-owner CLI case must be an existing role the
            // maintenance login may assume, with read grants, so the
            // connection and baseline succeed and the refusal is the
            // named owner-mismatch from the plan itself.
            string maintenanceUser = new NpgsqlConnectionStringBuilder(maintenanceConnectionString).Username!;
            await ExecuteSqlAsync(adminBuilder.ConnectionString,
                "CREATE ROLE pencil2_owner_absent;");
            await ExecuteSqlAsync(adminBuilder.ConnectionString,
                $"GRANT pencil2_owner_absent TO \"{maintenanceUser}\";");
            await ExecuteSqlAsync(schoolDatabase.ConnectionString, """
                GRANT USAGE ON SCHEMA public TO pencil2_owner_absent;
                GRANT USAGE ON SCHEMA school_identity TO pencil2_owner_absent;
                GRANT SELECT ON ALL TABLES IN SCHEMA public TO pencil2_owner_absent;
                GRANT SELECT ON ALL TABLES IN SCHEMA school_identity TO pencil2_owner_absent;
                """);

            string wrongOwnerManifest = await WriteManifestAsync(manifestDirectory, "wrong-owner.json",
                tenantId, operationId, schoolDatabase.DatabaseName, "pencil2_owner_absent");
            string wrongDatabaseManifest = await WriteManifestAsync(manifestDirectory, "wrong-database.json",
                tenantId, operationId, "pencil2_schema_absent", actualOwner);
            string correctManifest = await WriteManifestAsync(manifestDirectory, "legacy.json",
                tenantId, operationId, schoolDatabase.DatabaseName, actualOwner);

            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_REGISTRY", registryConnectionString);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MAINTENANCE", maintenanceConnectionString);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Synthetic");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_STORAGE", storageRoot);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_PASSWORD", "synthetic-runtime-password-0123456789");

            // Wrong owner and wrong database are refused by --plan (exit 1,
            // stable code, no secret echoed) before any write.
            using (var ownerOutput = new StringWriter(CultureInfo.InvariantCulture))
            {
                // A blocked --plan preview is written to stdout with exit 1.
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", wrongOwnerManifest, "--plan"], ownerOutput, TextWriter.Null));
                using JsonDocument refusal = JsonDocument.Parse(ownerOutput.ToString());
                Assert.False(refusal.RootElement.GetProperty("CanAdopt").GetBoolean());
                Assert.Contains(
                    refusal.RootElement.GetProperty("Blockers").EnumerateArray().Select(blocker => blocker.GetString()),
                    blocker => blocker == SchoolAdoptionErrorCodes.OwnerMismatch);
            }
            using (var databaseError = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", wrongDatabaseManifest, "--plan"], TextWriter.Null, databaseError));
                using JsonDocument refusal = JsonDocument.Parse(databaseError.ToString());
                // The CLI connects to the manifest database name itself, so
                // a nonexistent destination surfaces as baseline-unavailable
                // at connect time; the named adopt-database-mismatch code is
                // proven at the service level above, where the connection
                // and the expected destination are specified independently.
                Assert.Equal(SchoolAdoptionErrorCodes.BaselineUnavailable,
                    refusal.RootElement.GetProperty("code").GetString());
            }
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryConnectionString, tenantId));

            // Correct legacy pair: --plan previews the explicit name, then
            // execution registers it exactly once.
            using (var planOutput = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", correctManifest, "--plan"], planOutput, TextWriter.Null));
                using JsonDocument preview = JsonDocument.Parse(planOutput.ToString());
                Assert.True(preview.RootElement.GetProperty("CanAdopt").GetBoolean());
                Assert.Equal(schoolDatabase.DatabaseName,
                    preview.RootElement.GetProperty("DatabaseName").GetString());
                Assert.Equal(schoolDatabase.DatabaseName,
                    preview.RootElement.GetProperty("ActualDatabaseName").GetString());
            }
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));

            using (var executeOutput = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", correctManifest], executeOutput, TextWriter.Null));
                using JsonDocument executed = JsonDocument.Parse(executeOutput.ToString());
                Assert.Equal("Provisioning", executed.RootElement.GetProperty("outcome").GetString());
                Assert.Equal(schoolDatabase.DatabaseName,
                    executed.RootElement.GetProperty("databaseName").GetString());
                Assert.False(executed.RootElement.GetProperty("IsReplay").GetBoolean());
            }
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryConnectionString, tenantId));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            SchoolTenantSnapshot? registered = await registry.GetTenantAsync(tenantId);
            Assert.NotNull(registered);
            Assert.Equal(schoolDatabase.DatabaseName, registered.DatabaseName);

            // Same manifest again: replay, still one row and one stamp.
            using (var replayOutput = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", correctManifest], replayOutput, TextWriter.Null));
                using JsonDocument replayed = JsonDocument.Parse(replayOutput.ToString());
                Assert.True(replayed.RootElement.GetProperty("IsReplay").GetBoolean());
            }
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryConnectionString, tenantId));
        }
        finally
        {
            foreach ((string key, string? value) in originals)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
            await ExecuteSqlAsync(schoolDatabase.ConnectionString, """
                REVOKE ALL ON ALL TABLES IN SCHEMA public FROM pencil2_owner_absent;
                REVOKE ALL ON ALL TABLES IN SCHEMA school_identity FROM pencil2_owner_absent;
                REVOKE ALL ON SCHEMA public FROM pencil2_owner_absent;
                REVOKE ALL ON SCHEMA school_identity FROM pencil2_owner_absent;
                """);
            await ExecuteSqlAsync(adminBuilder.ConnectionString,
                "DROP ROLE IF EXISTS pencil2_owner_absent;");
            await ExecuteSqlAsync(adminBuilder.ConnectionString,
                $"DROP DATABASE IF EXISTS \"{registryDatabaseName}\";");
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- (b) concurrent different-operation race ----------------

    [Fact]
    public async Task ConcurrentDifferentOperationsExactlyOneWinsLoserIsNamedConflict()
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

            SchoolAdoptionRequest requestA = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);
            SchoolAdoptionRequest requestB = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);
            Assert.NotEqual(requestA.OperationId, requestB.OperationId);

            // Both operations must pass the identity stamp before either
            // may reserve, so the race window is truly overlapped. The
            // barrier timeout keeps a one-sided failure from hanging.
            using var barrier = new Barrier(participantCount: 2);
            SchoolAdoptionService Service() => new(
                registryDatabase.ConnectionString,
                schoolDatabase.ConnectionString,
                checkpoint: stage =>
                {
                    if (stage == SchoolAdoptionService.CheckpointAfterIdentityStamp)
                    {
                        try { barrier.SignalAndWait(TimeSpan.FromSeconds(10)); }
                        catch (BarrierPostPhaseException) { }
                        catch (ObjectDisposedException) { }
                    }
                });

            async Task<(Guid OperationId, SchoolAdoptionResult? Result, SchoolAdoptionException? Error)> Run(
                SchoolAdoptionRequest request)
            {
                try
                {
                    return (request.OperationId, await Task.Run(() => Service().AdoptAsync(request)), null);
                }
                catch (SchoolAdoptionException ex)
                {
                    return (request.OperationId, null, ex);
                }
            }

            (Guid OperationId, SchoolAdoptionResult? Result, SchoolAdoptionException? Error)[] outcomes =
                await Task.WhenAll(Run(requestA), Run(requestB));

            Assert.Single(outcomes, outcome => outcome.Result is not null);
            Assert.Single(outcomes, outcome => outcome.Error is not null);
            var winner = Assert.Single(outcomes, outcome => outcome.Result is not null);
            var loser = Assert.Single(outcomes, outcome => outcome.Error is not null);
            Assert.Equal(winner.OperationId, winner.Result!.OperationId);
            Assert.NotEqual(winner.OperationId, loser.OperationId);
            Assert.True(
                loser.Error!.ErrorCode == SchoolAdoptionErrorCodes.AlreadyRegisteredOtherOperation
                || loser.Error.Blockers.Contains(SchoolAdoptionErrorCodes.AlreadyRegisteredOtherOperation),
                $"Loser code was {loser.Error.ErrorCode}.");
            Assert.Equal("Provisioning", winner.Result.Status);

            // Exactly one tenant row, one identity stamp, one succeeded
            // Reserve step, and the pre-existing directeur is untouched.
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await ScalarLongAsync(registryDatabase.ConnectionString,
                "SELECT count(*) FROM registry.provisioning_steps WHERE tenant_id = @tenant_id AND step_key = 'Reserve' AND state = 'Succeeded';",
                ("tenant_id", tenantId)));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(
                before with { TenantId = tenantId },
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
            SchoolTenantSnapshot? tenant = await registry.GetTenantAsync(tenantId);
            Assert.NotNull(tenant);
            Assert.Equal("Provisioning", tenant.Status);
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- (c) final-verify failure quarantine + resume ----------------

    [Fact]
    public async Task FinalVerifyFailureQuarantinesAndResumeAfterFixCompletesWithoutDuplicates()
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
            (string cycleCode, string levelCode) = await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            string fingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);

            // Inject the cause after stamp+reserve, before final verify:
            // one extra student record drifts the §4.1 counts.
            var crashing = new SchoolAdoptionService(
                registryDatabase.ConnectionString,
                schoolDatabase.ConnectionString,
                checkpoint: stage =>
                {
                    if (stage == SchoolAdoptionService.CheckpointAfterRegistryReserve)
                    {
                        SyncInsertStudent(schoolDatabase.ConnectionString, cycleCode, levelCode, "EXC-INJECTED-1");
                    }
                });

            SchoolAdoptionException failure = await Assert.ThrowsAsync<SchoolAdoptionException>(
                () => crashing.AdoptAsync(request));
            Assert.Equal(SchoolAdoptionErrorCodes.VerifyFailed, failure.ErrorCode);
            Assert.Contains(SchoolAdoptionErrorCodes.Quarantined, failure.Blockers);

            // No auto-rollback: stamp and registry row remain, but the
            // destination is quarantined (Maintenance in tenants and in
            // the routing view) with a named audit reason.
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal("Maintenance", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal("Maintenance", await ReadRoutingStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(1L, await CountAuditAsync(registryDatabase.ConnectionString, tenantId, "AdoptQuarantine"));
            Assert.Equal(SchoolAdoptionErrorCodes.VerifyFailed, await ScalarTextAsync(
                registryDatabase.ConnectionString,
                "SELECT error_code FROM registry.audit_events WHERE tenant_id = @tenant_id AND action = 'AdoptQuarantine' ORDER BY occurred_at_utc DESC LIMIT 1;",
                ("tenant_id", tenantId)));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));

            SchoolBaselineSnapshot drifted = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.Contains(drifted.StudentsByScope,
                cell => cell.SchoolYear == SchoolYear && cell.CycleCode == cycleCode && cell.Count == 2);

            // Activation is blocked while quarantined.
            SchoolActivationBlockedException blocked = await Assert.ThrowsAsync<SchoolActivationBlockedException>(
                () => registry.ActivateAsync(ActivationRequest(tenantId)));
            Assert.Contains("status:Maintenance", blocked.Blockers);

            // The same operation may resume (quarantined-resume plan), but
            // only completes after the cause is fixed.
            var resuming = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionPlanResult quarantinedPlan = await resuming.PlanAsync(request);
            Assert.True(quarantinedPlan.IsQuarantined);
            Assert.True(quarantinedPlan.CanAdopt, string.Join(", ", quarantinedPlan.Blockers));

            await ExecuteSqlAsync(schoolDatabase.ConnectionString,
                "DELETE FROM public.students WHERE code = 'EXC-INJECTED-1';");

            SchoolAdoptionResult resumed = await resuming.ResumeAsync(request);
            Assert.True(resumed.WasQuarantined);
            Assert.Equal("Provisioning", resumed.Status);
            Assert.True(resumed.IsReplay);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, resumed.IdentityOutcome);
            Assert.Equal("Provisioning", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(1L, await CountAuditAsync(registryDatabase.ConnectionString, tenantId, "AdoptQuarantineCleared"));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(
                before with { TenantId = tenantId }, resumed.BaselineAfter));

            // A further resume is a plain replay: still no duplicates.
            SchoolAdoptionResult replay = await resuming.ResumeAsync(request);
            Assert.False(replay.WasQuarantined);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task ManualQuarantineBlocksActivationAndResumeClearsIt()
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
            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);
            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionResult adopted = await service.AdoptAsync(request);
            Assert.Equal("Provisioning", adopted.Status);

            // Manual path: operator quarantines after discovering drift.
            await service.QuarantineDestinationAsync(request);
            Assert.Equal("Maintenance", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal("Maintenance", await ReadRoutingStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(1L, await CountAuditAsync(registryDatabase.ConnectionString, tenantId, "AdoptQuarantine"));
            Assert.Equal(SchoolAdoptionErrorCodes.Quarantined, await ScalarTextAsync(
                registryDatabase.ConnectionString,
                "SELECT error_code FROM registry.audit_events WHERE tenant_id = @tenant_id AND action = 'AdoptQuarantine' ORDER BY occurred_at_utc DESC LIMIT 1;",
                ("tenant_id", tenantId)));

            SchoolActivationBlockedException blocked = await Assert.ThrowsAsync<SchoolActivationBlockedException>(
                () => registry.ActivateAsync(ActivationRequest(tenantId)));
            Assert.Contains("status:Maintenance", blocked.Blockers);

            // Idempotent: a second manual quarantine writes no second audit.
            await service.QuarantineDestinationAsync(request);
            Assert.Equal(1L, await CountAuditAsync(registryDatabase.ConnectionString, tenantId, "AdoptQuarantine"));
            Assert.Equal("Maintenance", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));

            // Stamp and row were never deleted; resume clears quarantine.
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            SchoolAdoptionResult resumed = await service.ResumeAsync(request);
            Assert.True(resumed.WasQuarantined);
            Assert.Equal("Provisioning", resumed.Status);
            Assert.Equal("Provisioning", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(1L, await CountAuditAsync(registryDatabase.ConnectionString, tenantId, "AdoptQuarantineCleared"));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- (d) resume at every checkpoint ----------------

    [Fact]
    public async Task ResumeAfterInterruptionAfterIdentityStampReplaysOnce()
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
                registryDatabase.ConnectionString, schoolDatabase.ConnectionString,
                checkpoint: stage =>
                {
                    if (stage == SchoolAdoptionService.CheckpointAfterIdentityStamp)
                    {
                        throw new InjectedInterruptionException();
                    }
                });
            await Assert.ThrowsAsync<InjectedInterruptionException>(() => crashing.AdoptAsync(request));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            var resuming = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionResult resumed = await resuming.ResumeAsync(request);
            Assert.Equal("Provisioning", resumed.Status);
            Assert.False(resumed.IsReplay);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, resumed.IdentityOutcome);
            Assert.False(resumed.WasQuarantined);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(before with { TenantId = tenantId }, resumed.BaselineAfter));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task ResumeAfterInterruptionAfterRegistryReserveReplaysOnce()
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
                registryDatabase.ConnectionString, schoolDatabase.ConnectionString,
                checkpoint: stage =>
                {
                    if (stage == SchoolAdoptionService.CheckpointAfterRegistryReserve)
                    {
                        throw new InjectedInterruptionException();
                    }
                });
            await Assert.ThrowsAsync<InjectedInterruptionException>(() => crashing.AdoptAsync(request));
            // Both committed stages survive the interruption.
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal("Provisioning", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));

            var resuming = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionResult resumed = await resuming.ResumeAsync(request);
            Assert.Equal("Provisioning", resumed.Status);
            Assert.True(resumed.IsReplay);
            Assert.Equal(SchoolTenantIdentityOutcome.AlreadyPresent, resumed.IdentityOutcome);
            Assert.False(resumed.WasQuarantined);
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
            Assert.True(SchoolBaseline.Matches(before with { TenantId = tenantId }, resumed.BaselineAfter));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    [Fact]
    public async Task ResumeAfterInterruptionAfterSchemaUpgradeCompletesOlderSchemaAdoption()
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
            await MigratorPostgresSql.MigrateToAsync(schoolDatabase.ConnectionString, operationalId);
            await MigratorPostgresSql.SeedFourRoleLegacyUsersAsync(schoolDatabase.ConnectionString);

            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);
            var crashing = new SchoolAdoptionService(
                registryDatabase.ConnectionString, schoolDatabase.ConnectionString,
                checkpoint: stage =>
                {
                    if (stage == SchoolAdoptionService.CheckpointAfterSchemaUpgrade)
                    {
                        throw new InjectedInterruptionException();
                    }
                });
            await Assert.ThrowsAsync<InjectedInterruptionException>(() => crashing.AdoptAsync(request));

            // The gated upgrade committed; stamp and registration did not.
            Assert.Equal(known.MigrationIds,
                await MigratorPostgresSql.HistoryAsync(schoolDatabase.ConnectionString));
            Assert.Empty(await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(0L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            var resuming = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionResult resumed = await resuming.ResumeAsync(request);
            Assert.Equal("Provisioning", resumed.Status);
            Assert.Equal(SchoolAdoptionSchemaState.AtHead, resumed.SchemaStateBefore);
            Assert.Equal(SchoolTenantIdentityOutcome.Inserted, resumed.IdentityOutcome);
            Assert.Equal(13L, SchoolAdoptionService.TotalUsers(resumed.BaselineAfter));
            Assert.Equal(13L, await ScalarLongAsync(
                schoolDatabase.ConnectionString, "SELECT count(*) FROM public.users;"));
            Assert.Equal("hash-101", await ScalarTextAsync(
                schoolDatabase.ConnectionString, "SELECT password_hash FROM public.users WHERE id = 101;"));
            Assert.Equal("directeur", await ScalarTextAsync(
                schoolDatabase.ConnectionString, "SELECT role FROM public.users WHERE id = 101;"));
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));
            Assert.Equal(1L, await CountRegistryTenantsAsync(registryDatabase.ConnectionString, tenantId));

            // Replay once more: still one row, users untouched.
            SchoolAdoptionResult replay = await resuming.ResumeAsync(request);
            Assert.True(replay.IsReplay);
            Assert.Equal(13L, await ScalarLongAsync(
                schoolDatabase.ConnectionString, "SELECT count(*) FROM public.users;"));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- (d) rollback rehearsal: pre-stamp backup ----------------

    [Fact]
    public async Task RollbackRehearsalRestoresPreStampBackupToAlternateDatabase()
    {
        string? pgBin = Environment.GetEnvironmentVariable("PENCIL2_TEST_PG_BIN");
        if (string.IsNullOrWhiteSpace(pgBin))
        {
            output.WriteLine("No PENCIL2_TEST_PG_BIN. No physical rollback evidence for this run.");
            return;
        }

        await using MigratorPostgresDatabase? schoolDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (schoolDatabase is null) { return; }
        await using MigratorPostgresDatabase? registryDatabase = await MigratorPostgresDatabase.TryCreateAsync();
        if (registryDatabase is null) { return; }

        Guid tenantId = Guid.NewGuid();
        string storageRoot = NewStorageRoot();
        try
        {
            Directory.CreateDirectory(storageRoot);
            SchoolRegistry registry = new(registryDatabase.ConnectionString);
            await registry.MigrateAsync();
            await CreateLegacySchoolAsync(schoolDatabase, tenantId, storageRoot);
            string fingerprintBefore = await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString);
            SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString);
            Assert.Null(before.TenantId);

            // Pre-stamp backup: taken before any adoption write.
            string archive = Path.Combine(storageRoot, "pre-stamp.dump");
            await RunArchiveToolAsync(pgBin, schoolDatabase, archive, restore: false);

            SchoolAdoptionRequest request = Request(tenantId, schoolDatabase.DatabaseName, storageRoot);
            var service = new SchoolAdoptionService(registryDatabase.ConnectionString, schoolDatabase.ConnectionString);
            SchoolAdoptionResult adopted = await service.AdoptAsync(request);
            Assert.Equal("Provisioning", adopted.Status);
            Assert.Equal(new[] { tenantId }, await ReadIdentityIdsAsync(schoolDatabase.ConnectionString));

            // Rollback rehearsal: restore the pre-stamp image into an
            // isolated alternate database; the adopted school is untouched.
            await using MigratorPostgresDatabase? recovered = await MigratorPostgresDatabase.TryCreateAsync();
            Assert.NotNull(recovered);
            Assert.NotEqual(schoolDatabase.DatabaseName, recovered.DatabaseName);
            Stopwatch recovery = Stopwatch.StartNew();
            await RunArchiveToolAsync(pgBin, recovered, archive, restore: true);
            SchoolBaselineSnapshot restored = await SchoolBaseline.CaptureAsync(recovered.ConnectionString);
            recovery.Stop();
            output.WriteLine($"Pre-stamp backup restore and verification: {recovery.ElapsedMilliseconds} ms.");
            Assert.Null(restored.TenantId);
            Assert.True(SchoolBaseline.Matches(before, restored));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(recovered.ConnectionString));

            Assert.Equal("Provisioning", await ReadRegistryStatusAsync(registryDatabase.ConnectionString, tenantId));
            Assert.True(SchoolBaseline.Matches(
                before with { TenantId = tenantId },
                await SchoolBaseline.CaptureAsync(schoolDatabase.ConnectionString)));
            Assert.Equal(fingerprintBefore, await ReadDirecteurFingerprintAsync(schoolDatabase.ConnectionString));
        }
        finally
        {
            DeleteIfExists(storageRoot);
        }
    }

    // ---------------- arrange / probe helpers ----------------

    private static string ManifestJson(params (string Name, string Value)[] extra)
    {
        var node = new JsonObject
        {
            ["TenantId"] = Guid.NewGuid().ToString(),
            ["OperationId"] = Guid.NewGuid().ToString(),
            ["Code"] = "DEMO-A",
            ["Name"] = "Exceptional Adoption School",
            ["SchoolCode"] = "EXC-001",
            ["Year"] = SchoolYear,
            ["Director"] = "directeur",
            ["Actor"] = "operator.synthetic",
            ["Reason"] = "exceptional adoption rehearsal",
            ["Kind"] = "Trial",
        };
        foreach ((string name, string value) in extra)
        {
            node[name] = value;
        }

        return node.ToJsonString();
    }

    private static SchoolAdoptionRequest Request(
        Guid tenantId, string databaseName, string storageRoot, Guid? operationId = null, string? ownerRole = null) => new()
    {
        OperationId = operationId ?? Guid.NewGuid(),
        TenantId = tenantId,
        LoginCode = "DEMO-A",
        TenantKind = SchoolTenantKind.Trial,
        DisplayName = "Exceptional Adoption School",
        ClusterId = ClusterId,
        DatabaseName = databaseName,
        CredentialRef = "vault://synthetic/exc-a",
        Actor = "operator.synthetic",
        Reason = "exceptional adoption rehearsal",
        ExpectedOwnerRole = ownerRole,
        StorageRoot = storageRoot,
        SchoolYear = SchoolYear,
    };

    private static SchoolActivationRequest ActivationRequest(Guid tenantId) => new()
    {
        OperationId = Guid.NewGuid(),
        TenantId = tenantId,
        Actor = "operator.synthetic",
        Reason = "activation must stay blocked while quarantined",
        Delivery = new SchoolDeliveryConfirmation(
            "delegate.synthetic", SchoolDeliveryChannel.InPerson, DateTimeOffset.UtcNow.AddMinutes(-5)),
    };

    private static async Task<string> WriteManifestAsync(
        string directory, string fileName, Guid tenantId, Guid operationId, string databaseName, string ownerRole)
    {
        string path = Path.Combine(directory, fileName);
        var node = new JsonObject
        {
            ["TenantId"] = tenantId.ToString(),
            ["OperationId"] = operationId.ToString(),
            ["Code"] = "DEMO-A",
            ["Name"] = "Legacy Adoption School",
            ["SchoolCode"] = "LEGACY-001",
            ["Year"] = SchoolYear,
            ["Director"] = "directeur",
            ["Actor"] = "operator.synthetic",
            ["Reason"] = "legacy adopt cli rehearsal",
            ["Kind"] = "Trial",
            ["databaseName"] = databaseName,
            ["ownerRole"] = ownerRole,
        };
        await File.WriteAllTextAsync(path, node.ToJsonString());
        return path;
    }

    /// <summary>
    /// Existing legacy school at the compiled head without tenant identity
    /// or registry destination: schema + references, one active directeur,
    /// one section and one student. Returns the seeded cycle/level codes.
    /// </summary>
    private static async Task<(string CycleCode, string LevelCode)> CreateLegacySchoolAsync(
        MigratorPostgresDatabase database, Guid tenantId, string storageRoot)
    {
        SchoolSetupPlan plan = new(
            TenantId: tenantId,
            ExpectedDatabaseName: database.DatabaseName,
            ProvisioningConnectionString: database.ConnectionString,
            SchoolName: "Exceptional Adoption School",
            StorageRoot: storageRoot,
            SchoolOfficialCode: null,
            SchoolYear: SchoolYear,
            TenantKind: "Trial",
            LoginCodeNormalized: "DEMO-A");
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
                ('EXC-STU-1', 'Exceptional Adoption Student', 'Rehearsal', @level_code,
                 'Exceptional Adoption School', @school_year, 'active', 'new',
                 @cycle_code, '1APIC-1', @stamp, @stamp);
            """,
            ("level_code", levelCode),
            ("school_year", SchoolYear),
            ("cycle_code", cycleCode),
            ("stamp", Stamp));
        return (cycleCode, levelCode);
    }

    private static void SyncInsertStudent(string connectionString, string cycleCode, string levelCode, string code)
    {
        using NpgsqlConnection connection = new(connectionString);
        connection.Open();
        using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO public.students
                (code, full_name, birth_place, level, school_name, school_year, status,
                 registration_type, cycle_code, section, created_at, updated_at)
            VALUES
                (@code, 'Injected Drift Student', 'Rehearsal', @level_code,
                 'Exceptional Adoption School', @school_year, 'active', 'new',
                 @cycle_code, '1APIC-1', @stamp, @stamp);
            """;
        command.Parameters.AddWithValue("code", code);
        command.Parameters.AddWithValue("level_code", levelCode);
        command.Parameters.AddWithValue("school_year", SchoolYear);
        command.Parameters.AddWithValue("cycle_code", cycleCode);
        command.Parameters.AddWithValue("stamp", Stamp);
        command.ExecuteNonQuery();
    }

    private static async Task RunArchiveToolAsync(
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
        if (!string.IsNullOrEmpty(cs.Password))
        {
            start.Environment["PGPASSWORD"] = cs.Password;
        }

        string[] options = ["-w", "-h", cs.Host!, "-p", cs.Port.ToString(CultureInfo.InvariantCulture),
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

    private static string NewStorageRoot() =>
        Path.Combine(Path.GetTempPath(), "pencil2-school-adopt-exc-" + Guid.NewGuid().ToString("N"));

    private static void DeleteIfExists(string storageRoot)
    {
        if (Directory.Exists(storageRoot))
        {
            Directory.Delete(storageRoot, recursive: true);
        }
    }

    private static async Task<string> ReadDatabaseOwnerAsync(string connectionString) =>
        await ScalarTextAsync(
            connectionString,
            """
            SELECT r.rolname FROM pg_database d
              JOIN pg_roles r ON r.oid = d.datdba
             WHERE d.datname = current_database();
            """);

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

    private static async Task<long> CountRegistryTenantsAsync(string registryConnectionString, Guid tenantId) =>
        await ScalarLongAsync(
            registryConnectionString,
            "SELECT count(*) FROM registry.tenants WHERE tenant_id = @tenant_id;",
            ("tenant_id", tenantId));

    private static async Task<string> ReadRegistryStatusAsync(string registryConnectionString, Guid tenantId) =>
        await ScalarTextAsync(
            registryConnectionString,
            "SELECT status FROM registry.tenants WHERE tenant_id = @tenant_id;",
            ("tenant_id", tenantId));

    private static async Task<string> ReadRoutingStatusAsync(string registryConnectionString, Guid tenantId) =>
        await ScalarTextAsync(
            registryConnectionString,
            "SELECT status FROM registry.routing WHERE tenant_id = @tenant_id;",
            ("tenant_id", tenantId));

    private static async Task<long> CountAuditAsync(string registryConnectionString, Guid tenantId, string action) =>
        await ScalarLongAsync(
            registryConnectionString,
            "SELECT count(*) FROM registry.audit_events WHERE tenant_id = @tenant_id AND action = @action;",
            ("tenant_id", tenantId), ("action", action));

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

    private sealed class InjectedInterruptionException : Exception;
}
