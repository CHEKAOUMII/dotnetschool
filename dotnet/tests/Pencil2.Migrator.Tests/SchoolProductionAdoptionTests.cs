using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.Adoption;
using Pencil2.Migrator.Schools.Database;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Production existing-school adoption tests (School A activation package):
/// closed-by-default production gate, strict separation from synthetic lab
/// settings, explicit production action allowlist, draft InstitutionId and
/// official school-code verification, matching preview enforcement before writes,
/// safe resume after interruption, verification and activation with an existing
/// active directeur without creating or modifying any account, pre-write
/// rollback disabling the registry destination without deleting accounts or
/// identity, suspend/reactivate/credential-rotation, and negative rejections.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolProductionAdoptionTests
{
    private static readonly SchoolSetupFixedClock Clock = SchoolSetupFixedClock.At(2026, 9, 15);
    private const string SchoolYear = "2026/2027";
    private const string Stamp = "2026-09-15T00:00:00.000Z";
    private const string ClusterId = "prod-cluster-ma1";

    // ---------------- pure / negative gates (no database) ----------------

    [Fact]
    public async Task ProductionPathIsClosedByDefaultAndRefusesSyntheticMode()
    {
        string tempDir = NewTempDir();
        Directory.CreateDirectory(tempDir);
        string manifestPath = await WriteProductionManifestAsync(
            tempDir, "prod-a.json", Guid.NewGuid(), Guid.NewGuid(),
            "school_a_db", "school_a_owner", "school_a_app", draftsUsed: true);

        Dictionary<string, string?> originals = CaptureEnv();
        try
        {
            ClearSchoolEnv();
            // 1. Default (unset): closed before any DB connection.
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--plan", "--production"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.ProductionDisabled);
            }

            // 2. Explicitly false: still closed.
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "false");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Production");
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--plan", "--production"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.ProductionDisabled);
            }

            // 3. Enabled but Mode=Synthetic: test settings cannot run production commands.
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "true");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Synthetic");
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--plan", "--production"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.ProductionModeMismatch);
            }

            // 4. Mode=Production cannot run synthetic commands (lab barrier preserved).
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Production");
            string syntheticManifest = Path.Combine(tempDir, "synthetic.json");
            await File.WriteAllTextAsync(syntheticManifest, JsonSerializer.Serialize(SchoolCommandTests.Example()));
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", syntheticManifest, "--plan"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), "SCHOOL_OPERATION_REFUSED");
            }
        }
        finally
        {
            RestoreEnv(originals);
            DeleteIfExists(tempDir);
        }
    }

    [Fact]
    public async Task RollbackRequiresExplicitConfirmationBeforeReadingTheManifest()
    {
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        int exit = await SchoolCommand.RunAsync(
            ["rollback", "--manifest", "unused.json", "--production"], TextWriter.Null, error);
        Assert.Equal(2, exit);
        Assert.Equal("SCHOOL_ROLLBACK_CONFIRMATION_REQUIRED", error.ToString().Trim());
    }

    [Theory]
    [InlineData("provision")]
    [InlineData("fleet-plan")]
    [InlineData("plan")]
    public async Task ProductionPathRefusesNonAdoptionActionsExplicitly(string forbiddenAction)
    {
        string tempDir = NewTempDir();
        Directory.CreateDirectory(tempDir);
        string manifestPath = await WriteProductionManifestAsync(
            tempDir, "prod-a.json", Guid.NewGuid(), Guid.NewGuid(),
            "school_a_db", "school_a_owner", "school_a_app", draftsUsed: false);

        using var err = new StringWriter(CultureInfo.InvariantCulture);
        int exit = await SchoolCommand.RunAsync(
            [forbiddenAction, "--manifest", manifestPath, "--production"],
            TextWriter.Null, err);
        Assert.Equal(2, exit);
        Assert.Contains("SCHOOL_PRODUCTION_ACTION_FORBIDDEN", err.ToString(), StringComparison.Ordinal);
        DeleteIfExists(tempDir);
    }

    [Fact]
    public void ProductionManifestRejectsSyntheticKindsInlineSecretsAndLocalCluster()
    {
        Guid tenantId = Guid.NewGuid();
        Guid opId = Guid.NewGuid();
        string validJson = BuildManifestJson(
            tenantId, opId, "school_a_db", "school_a_owner", "school_a_app",
            draftsUsed: true, draftInstitutionId: tenantId);

        ProductionAdoptionManifest parsed = ProductionAdoptionManifest.Parse(validJson);
        Assert.Equal("SCHOOL-A", parsed.Code);
        Assert.Equal("SCH-A-001", parsed.SchoolCode);

        // Existing SchoolManifest.Parse must still reject Production kind.
        Assert.Throws<InvalidDataException>(() => SchoolManifest.Parse(
            JsonSerializer.Serialize(SchoolCommandTests.Example() with { Kind = "Production" })));

        // ProductionAdoptionManifest rejects Trial/Demo/Training, local-synthetic, unknown keys, same owner/runtime.
        var node = JsonNode.Parse(validJson)!.AsObject();
        node["Kind"] = "Trial";
        Assert.Throws<InvalidDataException>(() => ProductionAdoptionManifest.Parse(node.ToJsonString()));

        node = JsonNode.Parse(validJson)!.AsObject();
        node["ClusterId"] = "local-synthetic";
        Assert.Throws<InvalidDataException>(() => ProductionAdoptionManifest.Parse(node.ToJsonString()));

        node = JsonNode.Parse(validJson)!.AsObject();
        node["RuntimeRole"] = "school_a_owner";
        Assert.Throws<InvalidDataException>(() => ProductionAdoptionManifest.Parse(node.ToJsonString()));

        node = JsonNode.Parse(validJson)!.AsObject();
        node["Password"] = "inline-secret-forbidden";
        Assert.Throws<JsonException>(() => ProductionAdoptionManifest.Parse(node.ToJsonString()));
    }

    [Fact]
    public async Task ProductionEnvironmentRejectsTestRegistryAndSharedRolesBeforeConnections()
    {
        string tempDir = NewTempDir();
        Directory.CreateDirectory(tempDir);
        string manifestPath = await WriteProductionManifestAsync(
            tempDir, "prod-a.json", Guid.NewGuid(), Guid.NewGuid(),
            "school_a_db", "school_a_owner", "school_a_app", draftsUsed: false);

        Dictionary<string, string?> originals = CaptureEnv();
        try
        {
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "true");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Production");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_STORAGE", tempDir);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_PASSWORD", "synthetic-runtime-secret-0123456789");

            // Rejects p2_test_registry_* database.
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_REGISTRY",
                "Host=127.0.0.1;Port=5432;Database=p2_test_registry_abc;Username=op_role;Password=x");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MAINTENANCE",
                "Host=127.0.0.1;Port=5432;Database=postgres;Username=mig_role;Password=x");
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--plan", "--production"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.InvalidRequest);
            }

            // Rejects shared operator and migrator roles.
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_REGISTRY",
                "Host=127.0.0.1;Port=5432;Database=p2_prod_registry;Username=shared_role;Password=x");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MAINTENANCE",
                "Host=127.0.0.1;Port=5432;Database=postgres;Username=shared_role;Password=x");
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--plan", "--production"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.RoleSeparationViolation);
            }
        }
        finally
        {
            RestoreEnv(originals);
            DeleteIfExists(tempDir);
        }
    }

    [Fact]
    public async Task DraftInstitutionIdMissingOrMismatchedIsRefusedBeforeAnyConnection()
    {
        var service = new SchoolAdoptionService(
            "Host=127.0.0.1;Port=1;Database=p2_prod_reg;Username=op_role;Password=x",
            "Host=127.0.0.1;Port=1;Database=school_a;Username=mig_role;Password=x");

        Guid tenantId = Guid.NewGuid();
        SchoolAdoptionRequest baseReq = StrictRequest(tenantId, Guid.NewGuid(), "school_a", "owner_a", "run_a");

        // DraftsUsed=true without LegacyDraftInstitutionId -> refused before DB connection.
        SchoolAdoptionException missing = await Assert.ThrowsAsync<SchoolAdoptionException>(() =>
            service.PlanAsync(baseReq with { DraftsUsed = true, LegacyDraftInstitutionId = null }));
        Assert.Equal(SchoolAdoptionErrorCodes.DraftInstitutionMissing, missing.ErrorCode);

        // DraftsUsed=true with mismatched LegacyDraftInstitutionId -> refused before DB connection.
        SchoolAdoptionException mismatch = await Assert.ThrowsAsync<SchoolAdoptionException>(() =>
            service.PlanAsync(baseReq with { DraftsUsed = true, LegacyDraftInstitutionId = Guid.NewGuid() }));
        Assert.Equal(SchoolAdoptionErrorCodes.DraftInstitutionMismatch, mismatch.ErrorCode);

        // Explicit check required when DraftsUsed is null.
        SchoolAdoptionException unspecified = await Assert.ThrowsAsync<SchoolAdoptionException>(() =>
            service.PlanAsync(baseReq with { DraftsUsed = null, LegacyDraftInstitutionId = null }));
        Assert.Equal(SchoolAdoptionErrorCodes.DraftInstitutionMissing, unspecified.ErrorCode);
    }

    [Fact]
    public async Task AdoptRequiresApprovedPreviewReportAndRefusesTamperedPreview()
    {
        string tempDir = NewTempDir();
        Directory.CreateDirectory(tempDir);
        Guid tenantId = Guid.NewGuid();
        Guid opId = Guid.NewGuid();
        string manifestPath = await WriteProductionManifestAsync(
            tempDir, "prod-a.json", tenantId, opId,
            "school_a_db", "school_a_owner", "school_a_app", draftsUsed: true);

        Dictionary<string, string?> originals = CaptureEnv();
        try
        {
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "true");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Production");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_REGISTRY",
                "Host=127.0.0.1;Port=1;Database=p2_prod_reg;Username=op_role;Password=x");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MAINTENANCE",
                "Host=127.0.0.1;Port=1;Database=postgres;Username=mig_role;Password=x");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_STORAGE", tempDir);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_PASSWORD", "synthetic-runtime-secret-0123456789");

            // Missing --preview-report is refused before any connection.
            using var err = new StringWriter(CultureInfo.InvariantCulture);
            Assert.Equal(1, await SchoolCommand.RunAsync(
                ["adopt", "--manifest", manifestPath, "--production"],
                TextWriter.Null, err));
            AssertCode(err.ToString(), SchoolAdoptionErrorCodes.PreviewRequired);
        }
        finally
        {
            RestoreEnv(originals);
            DeleteIfExists(tempDir);
        }
    }

    // ---------------- PostgreSQL 19 synthetic production end-to-end ----------------

    [Fact]
    public async Task FullProductionAdoptionLifecycleVerifyActivateSuspendReactivateRotateWithoutModifyingAccounts()
    {
        await using ProdLabEnvironment? lab = await ProdLabEnvironment.TryCreateAsync();
        if (lab is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid adoptOpId = Guid.NewGuid();
        await lab.SetupExistingSchoolAsync(tenantId, olderPrefix: false, schoolIdentityCode: "SCH-A-001");
        string usersFingerprintBefore = await lab.ReadAllUsersFingerprintAsync();
        SchoolBaselineSnapshot baselineBefore = await SchoolBaseline.CaptureAsync(lab.SchoolOwnerCs);
        Assert.Null(baselineBefore.TenantId);
        Assert.Equal(2L, SchoolAdoptionService.TotalUsers(baselineBefore)); // directeur + censeur

        string manifestPath = await WriteProductionManifestAsync(
            lab.WorkDir, "school-a.json", tenantId, adoptOpId,
            lab.SchoolDbName, lab.OwnerRole, lab.RuntimeRole,
            draftsUsed: true, draftInstitutionId: tenantId, newCredentialRef: "env://PENCIL2_TENANT_A_V2");
        string previewPath = Path.Combine(lab.WorkDir, "school-a-preview.json");

        Dictionary<string, string?> originals = CaptureEnv();
        try
        {
            lab.ApplyEnv(includeBackup: false);

            // 1. adopt --plan --production: read-only, writes nothing.
            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                int exit = await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--plan", "--production", "--preview-out", previewPath],
                    outWriter, TextWriter.Null);
                Assert.Equal(0, exit);
                using JsonDocument previewDoc = JsonDocument.Parse(outWriter.ToString());
                Assert.True(previewDoc.RootElement.GetProperty("CanAdopt").GetBoolean());
                Assert.True(previewDoc.RootElement.GetProperty("DraftsUsed").GetBoolean());
                Assert.Equal(tenantId.ToString(), previewDoc.RootElement.GetProperty("LegacyDraftInstitutionId").GetString());
                Assert.False(string.IsNullOrWhiteSpace(previewDoc.RootElement.GetProperty("PreviewDigest").GetString()));
            }
            Assert.Empty(await lab.ReadSchoolIdentityIdsAsync());
            Assert.Equal(0L, await lab.CountRegistryTenantsAsync(tenantId));
            Assert.Equal(usersFingerprintBefore, await lab.ReadAllUsersFingerprintAsync());

            // 2. Mismatch negative check: mutate preview file -> refused before writing!
            string tamperedPreviewPath = Path.Combine(lab.WorkDir, "tampered-preview.json");
            var previewNode = JsonNode.Parse(await File.ReadAllTextAsync(previewPath))!.AsObject();
            previewNode["DatabaseName"] = "other_school_db";
            await File.WriteAllTextAsync(tamperedPreviewPath, previewNode.ToJsonString());
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--production", "--preview-report", tamperedPreviewPath],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.PreviewMismatch);
            }
            Assert.Empty(await lab.ReadSchoolIdentityIdsAsync());
            Assert.Equal(0L, await lab.CountRegistryTenantsAsync(tenantId));

            // 3. adopt --production with matching preview: stamps identity & reserves Provisioning.
            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                int exit = await SchoolCommand.RunAsync(
                    ["adopt", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                    outWriter, TextWriter.Null);
                Assert.Equal(0, exit);
                using JsonDocument adoptedDoc = JsonDocument.Parse(outWriter.ToString());
                Assert.Equal("Provisioning", adoptedDoc.RootElement.GetProperty("outcome").GetString());
            }
            Assert.Equal(new[] { tenantId }, await lab.ReadSchoolIdentityIdsAsync());
            Assert.Equal(1L, await lab.CountRegistryTenantsAsync(tenantId));
            Assert.Equal(usersFingerprintBefore, await lab.ReadAllUsersFingerprintAsync());

            // 4. activate before verify -> refused!
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["activate", "--manifest", manifestPath, "--production"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.VerifyFailed);
            }
            Assert.Equal("Provisioning", await lab.ReadRegistryStatusAsync(tenantId));

            // 5. verify without backup evidence -> fails closed and records Failed Verify step.
            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                int exit = await SchoolCommand.RunAsync(
                    ["verify", "--manifest", manifestPath, "--production"],
                    outWriter, TextWriter.Null);
                Assert.Equal(1, exit);
                using JsonDocument verifyDoc = JsonDocument.Parse(outWriter.ToString());
                Assert.False(verifyDoc.RootElement.GetProperty("Passed").GetBoolean());
            }
            Assert.True(await lab.CountVerifyAttemptsAsync(tenantId, "Failed") >= 1);

            // 6. Provide valid backup evidence -> verify passes, then activate succeeds with existing directeur!
            lab.WriteValidBackupEvidence(tenantId);
            lab.ApplyEnv(includeBackup: true);

            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                int exit = await SchoolCommand.RunAsync(
                    ["verify", "--manifest", manifestPath, "--production"],
                    outWriter, TextWriter.Null);
                Assert.Equal(0, exit);
                using JsonDocument verifyDoc = JsonDocument.Parse(outWriter.ToString());
                Assert.True(verifyDoc.RootElement.GetProperty("Passed").GetBoolean());
                Assert.Equal(2L, verifyDoc.RootElement.GetProperty("TotalUsers").GetInt64());
                Assert.Equal(1L, verifyDoc.RootElement.GetProperty("ActiveDirecteurs").GetInt64());
            }

            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                int exit = await SchoolCommand.RunAsync(
                    ["activate", "--manifest", manifestPath, "--production"],
                    outWriter, TextWriter.Null);
                Assert.Equal(0, exit);
                using JsonDocument activateDoc = JsonDocument.Parse(outWriter.ToString());
                Assert.Equal("Active", activateDoc.RootElement.GetProperty("outcome").GetString());
                Assert.Equal(2L, activateDoc.RootElement.GetProperty("TotalUsers").GetInt64());
                Assert.Equal(1L, activateDoc.RootElement.GetProperty("ActiveDirecteurs").GetInt64());
            }
            Assert.Equal("Active", await lab.ReadRoutingStatusAsync(tenantId));
            // Existing directeur and censeur accounts & password hashes remain byte-for-byte untouched!
            Assert.Equal(usersFingerprintBefore, await lab.ReadAllUsersFingerprintAsync());

            // 7. suspend -> reactivate -> rotate-credential.
            long genBeforeSuspend = await lab.ReadRoutingAccessGenerationAsync(tenantId);
            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["suspend", "--manifest", manifestPath, "--production"],
                    outWriter, TextWriter.Null));
                using JsonDocument doc = JsonDocument.Parse(outWriter.ToString());
                Assert.Equal("Suspended", doc.RootElement.GetProperty("outcome").GetString());
            }
            long genAfterSuspend = await lab.ReadRoutingAccessGenerationAsync(tenantId);
            Assert.True(genAfterSuspend > genBeforeSuspend);

            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["reactivate", "--manifest", manifestPath, "--production"],
                    outWriter, TextWriter.Null));
                using JsonDocument doc = JsonDocument.Parse(outWriter.ToString());
                Assert.Equal("Active", doc.RootElement.GetProperty("outcome").GetString());
            }

            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["rotate-credential", "--manifest", manifestPath, "--production"],
                    outWriter, TextWriter.Null));
                using JsonDocument doc = JsonDocument.Parse(outWriter.ToString());
                Assert.Equal("env://PENCIL2_TENANT_A_V2", doc.RootElement.GetProperty("NewCredentialRef").GetString());
                Assert.Equal(2L, doc.RootElement.GetProperty("CredentialVersion").GetInt64());
                Assert.True(doc.RootElement.GetProperty("AccessGeneration").GetInt64() > genAfterSuspend);
            }
            Assert.Equal(usersFingerprintBefore, await lab.ReadAllUsersFingerprintAsync());
        }
        finally
        {
            RestoreEnv(originals);
        }
    }

    [Fact]
    public async Task SafeResumeAfterInterruptionWithApprovedPreviewAndOlderSchemaPreservesAccounts()
    {
        await using ProdLabEnvironment? lab = await ProdLabEnvironment.TryCreateAsync();
        if (lab is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid adoptOpId = Guid.NewGuid();
        await lab.SetupExistingSchoolAsync(tenantId, olderPrefix: true, schoolIdentityCode: null);
        string expectedFingerprintBeforeUpgrade = await lab.ReadLegacyPasswordHashesFingerprintAsync();

        var prodRequest = new SchoolProductionAdoptionRequest
        {
            Adoption = StrictRequest(tenantId, adoptOpId, lab.SchoolDbName, lab.OwnerRole, lab.RuntimeRole,
                storageRoot: lab.WorkDir, draftsUsed: true, draftInstitutionId: tenantId) with
            {
                ExpectedDirectorUsername = "boss.admin",
            },
            RuntimeConnectionString = lab.SchoolRuntimeCs,
            BackupEvidencePath = lab.BackupDir,
            Clock = Clock,
        };

        var planner = new SchoolProductionAdoptionService(lab.OperatorRegistryCs, lab.SchoolOwnerCs);
        SchoolAdoptionPlanResult approvedPreview = await planner.PreviewAsync(prodRequest);
        Assert.True(approvedPreview.CanAdopt, string.Join(", ", approvedPreview.Blockers));
        Assert.Equal(SchoolAdoptionSchemaState.OlderPrefix, approvedPreview.SchemaState);

        // Interrupt right after IdentityStamp (after schema upgrade + identity stamp committed).
        var crashing = new SchoolProductionAdoptionService(
            lab.OperatorRegistryCs,
            lab.SchoolOwnerCs,
            checkpoint: stage =>
            {
                if (stage == SchoolAdoptionService.CheckpointAfterIdentityStamp)
                {
                    throw new InjectedInterruptionException();
                }
            });
        await Assert.ThrowsAsync<InjectedInterruptionException>(() =>
            crashing.AdoptWithPreviewAsync(prodRequest, approvedPreview));
        Assert.Equal(new[] { tenantId }, await lab.ReadSchoolIdentityIdsAsync());
        Assert.Equal(0L, await lab.CountRegistryTenantsAsync(tenantId));

        // Safe resume with the ORIGINAL approved preview completes!
        var resuming = new SchoolProductionAdoptionService(lab.OperatorRegistryCs, lab.SchoolOwnerCs);
        SchoolAdoptionResult resumed = await resuming.AdoptWithPreviewAsync(prodRequest, approvedPreview);
        Assert.Equal("Provisioning", resumed.Status);
        Assert.Equal(1L, await lab.CountRegistryTenantsAsync(tenantId));
        Assert.Equal(expectedFingerprintBeforeUpgrade, await lab.ReadLegacyPasswordHashesFingerprintAsync());

        // Apply runtime grants after upgrade to head, provide backup, verify and activate!
        await lab.GrantRuntimeAfterSchemaAsync(tenantId, adoptOpId);
        lab.WriteValidBackupEvidence(tenantId, Clock.GetUtcNow().AddMinutes(-1));

        SchoolAdoptionVerifyResult verified = await resuming.VerifyAdoptedAsync(prodRequest);
        Assert.True(verified.Passed, string.Join("; ", verified.Errors));
        SchoolAdoptionActivateResult activated = await resuming.ActivateAdoptedAsync(prodRequest);
        Assert.Equal("Active", activated.Status);
        Assert.Equal(expectedFingerprintBeforeUpgrade, await lab.ReadLegacyPasswordHashesFingerprintAsync());
    }

    [Fact]
    public async Task PreWriteRollbackDisablesRegistryDestinationWithoutDeletingAccountsOrIdentity()
    {
        await using ProdLabEnvironment? lab = await ProdLabEnvironment.TryCreateAsync();
        if (lab is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid adoptOpId = Guid.NewGuid();
        await lab.SetupExistingSchoolAsync(tenantId, olderPrefix: false, schoolIdentityCode: "SCH-A-001");
        string usersFingerprintBefore = await lab.ReadAllUsersFingerprintAsync();

        string manifestPath = await WriteProductionManifestAsync(
            lab.WorkDir, "school-a-rb.json", tenantId, adoptOpId,
            lab.SchoolDbName, lab.OwnerRole, lab.RuntimeRole,
            draftsUsed: true, draftInstitutionId: tenantId);
        string previewPath = Path.Combine(lab.WorkDir, "school-a-rb-preview.json");

        Dictionary<string, string?> originals = CaptureEnv();
        try
        {
            lab.WriteValidBackupEvidence(tenantId);
            lab.ApplyEnv(includeBackup: true);

            Assert.Equal(0, await SchoolCommand.RunAsync(
                ["adopt", "--manifest", manifestPath, "--plan", "--production", "--preview-out", previewPath],
                TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, await SchoolCommand.RunAsync(
                ["adopt", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, await SchoolCommand.RunAsync(
                ["verify", "--manifest", manifestPath, "--production"],
                TextWriter.Null, TextWriter.Null));
            Assert.Equal(0, await SchoolCommand.RunAsync(
                ["activate", "--manifest", manifestPath, "--production"],
                TextWriter.Null, TextWriter.Null));

            long generationBeforeRollback = await lab.ReadRoutingAccessGenerationAsync(tenantId);
            Assert.Equal("Active", await lab.ReadRoutingStatusAsync(tenantId));

            string unrelatedManifest = Path.Combine(lab.WorkDir, "unrelated-operation.json");
            var changed = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!.AsObject();
            changed["OperationId"] = Guid.NewGuid().ToString();
            await File.WriteAllTextAsync(unrelatedManifest, changed.ToJsonString());
            using (var error = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["rollback", "--manifest", unrelatedManifest, "--production", "--confirm-writes-closed"],
                    TextWriter.Null, error));
                AssertCode(error.ToString(), "rollback-destination-mismatch");
            }
            Assert.Equal(generationBeforeRollback, await lab.ReadRoutingAccessGenerationAsync(tenantId));

            // Negative: rollback refused once general writes have opened.
            using (var err = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(1, await SchoolCommand.RunAsync(
                    ["rollback", "--manifest", manifestPath, "--production", "--writes-opened"],
                    TextWriter.Null, err));
                AssertCode(err.ToString(), SchoolAdoptionErrorCodes.RollbackWritesAlreadyOpened);
            }
            Assert.Equal("Active", await lab.ReadRoutingStatusAsync(tenantId));

            // Pre-write rollback disables routing (Suspended), bumps access_generation,
            // and preserves both school_identity.identity and all user accounts!
            using (var outWriter = new StringWriter(CultureInfo.InvariantCulture))
            {
                Assert.Equal(0, await SchoolCommand.RunAsync(
                    ["rollback", "--manifest", manifestPath, "--production", "--confirm-writes-closed"],
                    outWriter, TextWriter.Null));
                using JsonDocument rbDoc = JsonDocument.Parse(outWriter.ToString());
                Assert.True(rbDoc.RootElement.GetProperty("RegistryDestinationFound").GetBoolean());
                Assert.False(rbDoc.RootElement.GetProperty("RoutingActive").GetBoolean());
                Assert.Equal("Suspended", rbDoc.RootElement.GetProperty("RegistryStatus").GetString());
                Assert.True(rbDoc.RootElement.GetProperty("IdentityPreserved").GetBoolean());
                Assert.Equal(2L, rbDoc.RootElement.GetProperty("TotalUsers").GetInt64());
                Assert.Equal(1L, rbDoc.RootElement.GetProperty("ActiveDirecteurs").GetInt64());
            }

            Assert.Equal("Suspended", await lab.ReadRoutingStatusAsync(tenantId));
            Assert.True(await lab.ReadRoutingAccessGenerationAsync(tenantId) > generationBeforeRollback);
            Assert.Equal(new[] { tenantId }, await lab.ReadSchoolIdentityIdsAsync());
            Assert.Equal(usersFingerprintBefore, await lab.ReadAllUsersFingerprintAsync());
        }
        finally
        {
            RestoreEnv(originals);
        }
    }

    [Fact]
    public async Task NegativeVerifyCasesRejectConflictingSchoolCodeOverBroadGrantsAndMissingDirector()
    {
        await using ProdLabEnvironment? lab = await ProdLabEnvironment.TryCreateAsync();
        if (lab is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid adoptOpId = Guid.NewGuid();
        // Legacy school_identity holds a DIFFERENT school_code -> blocked at plan & adopt!
        await lab.SetupExistingSchoolAsync(tenantId, olderPrefix: false, schoolIdentityCode: "OTHER-999");

        var service = new SchoolProductionAdoptionService(lab.OperatorRegistryCs, lab.SchoolOwnerCs);
        var conflictingCodeReq = new SchoolProductionAdoptionRequest
        {
            Adoption = StrictRequest(tenantId, adoptOpId, lab.SchoolDbName, lab.OwnerRole, lab.RuntimeRole,
                storageRoot: lab.WorkDir, draftsUsed: false),
            RuntimeConnectionString = lab.SchoolRuntimeCs,
            BackupEvidencePath = lab.BackupDir,
            Clock = Clock,
        };

        SchoolAdoptionPlanResult blockedPlan = await service.PreviewAsync(conflictingCodeReq);
        Assert.False(blockedPlan.CanAdopt);
        Assert.Contains(SchoolAdoptionErrorCodes.SchoolCodeConflict, blockedPlan.Blockers);

        // Fix school_code to match, adopt, then grant overly broad UPDATE on audit_log to runtime -> verify must fail!
        await lab.SetSchoolIdentityCodeAsync("SCH-A-001");
        SchoolAdoptionPlanResult cleanPlan = await service.PreviewAsync(conflictingCodeReq);
        Assert.True(cleanPlan.CanAdopt, string.Join(", ", cleanPlan.Blockers));
        await service.AdoptWithPreviewAsync(conflictingCodeReq, cleanPlan);
        lab.WriteValidBackupEvidence(tenantId, Clock.GetUtcNow().AddMinutes(-1));

        await lab.GrantUnsafeAuditUpdateToRuntimeAsync();
        SchoolAdoptionVerifyResult unsafeVerify = await service.VerifyAdoptedAsync(conflictingCodeReq);
        Assert.False(unsafeVerify.Passed);
        Assert.Contains(unsafeVerify.Checks, c => c.Name == "runtime_grants" && !c.Passed);

        // Activate must be refused while verify failed.
        SchoolAdoptionException actRefusal = await Assert.ThrowsAsync<SchoolAdoptionException>(() =>
            service.ActivateAdoptedAsync(conflictingCodeReq));
        Assert.Equal(SchoolAdoptionErrorCodes.VerifyFailed, actRefusal.ErrorCode);

        // Restore safe grants, disable expected directeur -> verify must fail on existing_directeur!
        await lab.GrantRuntimeAfterSchemaAsync(tenantId, adoptOpId);
        await lab.DisableDirecteurAsync();
        SchoolAdoptionVerifyResult noDirectorVerify = await service.VerifyAdoptedAsync(conflictingCodeReq);
        Assert.False(noDirectorVerify.Passed);
        Assert.Contains(noDirectorVerify.Checks, c => c.Name == "existing_directeur" && !c.Passed);
    }

    [Fact]
    public async Task AdoptedActivationRefusesNonAdoptedProvisioningTenantAndPreReserveRollbackIsSafe()
    {
        await using ProdLabEnvironment? lab = await ProdLabEnvironment.TryCreateAsync();
        if (lab is null) { return; }

        Guid tenantId = Guid.NewGuid();
        Guid opId = Guid.NewGuid();
        await lab.SetupExistingSchoolAsync(tenantId, olderPrefix: false, schoolIdentityCode: "SCH-A-001");
        string usersFingerprintBefore = await lab.ReadAllUsersFingerprintAsync();

        // 1. Pre-reserve rollback (no tenant row in registry yet): succeeds,
        // confirms RoutingActive=false and preserves all school users.
        var prodService = new SchoolProductionAdoptionService(lab.OperatorRegistryCs, lab.SchoolOwnerCs);
        var prodRequest = new SchoolProductionAdoptionRequest
        {
            Adoption = StrictRequest(tenantId, opId, lab.SchoolDbName, lab.OwnerRole, lab.RuntimeRole,
                storageRoot: lab.WorkDir, draftsUsed: false),
            RuntimeConnectionString = lab.SchoolRuntimeCs,
            BackupEvidencePath = lab.BackupDir,
            Clock = Clock,
        };

        SchoolAdoptionRollbackResult preReserveRollback = await prodService.RollbackBeforeWritesAsync(
            prodRequest, writesOpened: false);
        Assert.False(preReserveRollback.RegistryDestinationFound);
        Assert.False(preReserveRollback.RoutingActive);
        Assert.True(preReserveRollback.IdentityPreserved);
        Assert.Equal(2L, preReserveRollback.TotalUsers);
        Assert.Equal(1L, preReserveRollback.ActiveDirecteurs);
        Assert.Equal(usersFingerprintBefore, await lab.ReadAllUsersFingerprintAsync());

        // 2. A standard non-adopted tenant (which ran CreateDatabase) cannot
        // use ActivateAdoptedAsync or BeginAdoptedVerifyAsync to skip FirstDirecteur.
        var registry = new SchoolRegistry(lab.OperatorRegistryCs);
        Guid newSchoolTenantId = Guid.NewGuid();
        Guid newSchoolOpId = Guid.NewGuid();
        await registry.ReserveAsync(new SchoolReserveRequest
        {
            OperationId = newSchoolOpId,
            TenantId = newSchoolTenantId,
            LoginCode = "NEW-SCHOOL-B",
            TenantKind = SchoolTenantKind.Production,
            SchoolCode = "SCH-B-001",
            SchoolCodeVerifiedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
            DisplayName = "New School B",
            ClusterId = ClusterId,
            DatabaseName = "new_school_b_db",
            CredentialRef = "env://PENCIL2_TENANT_B_V1",
            Actor = "operator.prod",
            Reason = "non-adopted test",
        });
        await registry.BeginStepAsync(new SchoolStepExecutionRequest
        {
            OperationId = newSchoolOpId,
            TenantId = newSchoolTenantId,
            Step = SchoolProvisioningStep.CreateDatabase,
            Actor = "operator.prod",
            Reason = "step 2",
        });
        await registry.CompleteStepAsync(new SchoolStepExecutionRequest
        {
            OperationId = newSchoolOpId,
            TenantId = newSchoolTenantId,
            Step = SchoolProvisioningStep.CreateDatabase,
            Actor = "operator.prod",
            Reason = "step 2",
        });

        SchoolRegistryStateException verifyBlocked = await Assert.ThrowsAsync<SchoolRegistryStateException>(() =>
            registry.BeginAdoptedVerifyAsync(new SchoolStepExecutionRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = newSchoolTenantId,
                Step = SchoolProvisioningStep.Verify,
                Actor = "operator.prod",
                Reason = "must fail",
            }));
        Assert.Equal("not-adopted-tenant", verifyBlocked.ErrorCode);

        SchoolActivationBlockedException activateBlocked = await Assert.ThrowsAsync<SchoolActivationBlockedException>(() =>
            registry.ActivateAdoptedAsync(new SchoolAdoptedActivationRequest
            {
                OperationId = Guid.NewGuid(),
                TenantId = newSchoolTenantId,
                Actor = "operator.prod",
                Reason = "must fail",
                SchemaVersion = "20261214_Head",
                VerifiedAtUtc = DateTimeOffset.UtcNow,
                ExistingDirecteurVerified = true,
                ActiveDirecteurCount = 1,
                GrantsVerified = true,
                BackupVerified = true,
                DraftIdentityVerified = true,
            }));
        Assert.Contains("not-adopted-tenant", activateBlocked.Blockers);
    }

    // ---------------- helpers ----------------

    private static SchoolAdoptionRequest StrictRequest(
        Guid tenantId,
        Guid operationId,
        string databaseName,
        string ownerRole,
        string runtimeRole,
        string? storageRoot = null,
        bool? draftsUsed = true,
        Guid? draftInstitutionId = null) => new()
    {
        OperationId = operationId,
        TenantId = tenantId,
        LoginCode = "SCHOOL-A",
        TenantKind = SchoolTenantKind.Production,
        SchoolCode = "SCH-A-001",
        SchoolCodeVerifiedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-10),
        DisplayName = "Existing Institution A",
        ClusterId = ClusterId,
        DatabaseName = databaseName,
        CredentialRef = "env://PENCIL2_TENANT_A_V1",
        Actor = "operator.prod",
        Reason = "adopt institution A",
        ExpectedOwnerRole = ownerRole,
        ExpectedRuntimeRole = runtimeRole,
        ExpectedDirectorUsername = "directeur",
        StorageRoot = storageRoot ?? Path.GetTempPath(),
        SchoolYear = SchoolYear,
        DraftsUsed = draftsUsed,
        LegacyDraftInstitutionId = draftInstitutionId ?? (draftsUsed == true ? tenantId : null),
        RequireExplicitDraftIdentityCheck = true,
        RequireStrictProductionChecks = true,
    };

    private static string BuildManifestJson(
        Guid tenantId,
        Guid operationId,
        string databaseName,
        string ownerRole,
        string runtimeRole,
        bool draftsUsed,
        Guid? draftInstitutionId = null,
        string? newCredentialRef = null)
    {
        var node = new JsonObject
        {
            ["TenantId"] = tenantId.ToString(),
            ["OperationId"] = operationId.ToString(),
            ["Code"] = "school-a",
            ["Name"] = "Existing Institution A",
            ["SchoolCode"] = "sch-a-001",
            ["SchoolCodeVerifiedAtUtc"] = DateTimeOffset.UtcNow.AddMinutes(-15).ToString("O", CultureInfo.InvariantCulture),
            ["Year"] = SchoolYear,
            ["Director"] = "directeur",
            ["Actor"] = "operator.prod",
            ["Reason"] = "adopt institution A",
            ["Kind"] = "Production",
            ["ClusterId"] = ClusterId,
            ["DatabaseName"] = databaseName,
            ["OwnerRole"] = ownerRole,
            ["RuntimeRole"] = runtimeRole,
            ["CredentialRef"] = "env://PENCIL2_TENANT_A_V1",
            ["DraftsUsed"] = draftsUsed,
        };
        if (draftInstitutionId is Guid id)
        {
            node["DraftInstitutionId"] = id.ToString();
        }

        if (newCredentialRef is not null)
        {
            node["NewCredentialRef"] = newCredentialRef;
        }

        return node.ToJsonString();
    }

    private static async Task<string> WriteProductionManifestAsync(
        string directory,
        string fileName,
        Guid tenantId,
        Guid operationId,
        string databaseName,
        string ownerRole,
        string runtimeRole,
        bool draftsUsed,
        Guid? draftInstitutionId = null,
        string? newCredentialRef = null)
    {
        string path = Path.Combine(directory, fileName);
        string json = BuildManifestJson(
            tenantId, operationId, databaseName, ownerRole, runtimeRole,
            draftsUsed, draftInstitutionId ?? (draftsUsed ? tenantId : null), newCredentialRef);
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    private static void AssertCode(string jsonLine, string expectedCode)
    {
        using JsonDocument doc = JsonDocument.Parse(jsonLine.Trim());
        Assert.Equal(expectedCode, doc.RootElement.GetProperty("code").GetString());
    }

    private static Dictionary<string, string?> CaptureEnv()
    {
        string[] keys =
        [
            "PENCIL2_SCHOOL_PRODUCTION_ENABLED",
            "PENCIL2_SCHOOL_MODE",
            "PENCIL2_SCHOOL_REGISTRY",
            "PENCIL2_SCHOOL_MAINTENANCE",
            "PENCIL2_SCHOOL_STORAGE",
            "PENCIL2_SCHOOL_RUNTIME_PASSWORD",
            "PENCIL2_SCHOOL_RUNTIME_CS",
            "PENCIL2_SCHOOL_BACKUP_EVIDENCE",
        ];
        return keys.ToDictionary(k => k, k => Environment.GetEnvironmentVariable(k), StringComparer.Ordinal);
    }

    private static void ClearSchoolEnv()
    {
        foreach (string key in CaptureEnv().Keys)
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }

    private static void RestoreEnv(Dictionary<string, string?> originals)
    {
        foreach ((string k, string? v) in originals)
        {
            Environment.SetEnvironmentVariable(k, v);
        }
    }

    private static string NewTempDir() =>
        Path.Combine(Path.GetTempPath(), "pencil2-prod-adopt-" + Guid.NewGuid().ToString("N"));

    private static void DeleteIfExists(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private sealed class InjectedInterruptionException : Exception;

    /// <summary>
    /// Isolated PostgreSQL 19 fixture simulating separated production roles:
    /// operator (registry owner), migrator (member of NOLOGIN school owner),
    /// and restricted LOGIN runtime role, on a non-test-prefixed registry DB.
    /// </summary>
    private sealed class ProdLabEnvironment : IAsyncDisposable
    {
        private readonly string _adminCs;
        private readonly string _operatorRole;
        private readonly string _migratorRole;
        private readonly string _registryDbName;
        private readonly string _runtimePassword;

        public string WorkDir { get; }
        public string BackupDir { get; }
        public string SchoolDbName { get; }
        public string OwnerRole { get; }
        public string RuntimeRole { get; }
        public string OperatorRegistryCs { get; }
        public string MigratorMaintenanceCs { get; }
        public string SchoolOwnerCs { get; }
        public string SchoolRuntimeCs { get; }

        private ProdLabEnvironment(
            string adminCs,
            string workDir,
            string operatorRole,
            string migratorRole,
            string ownerRole,
            string runtimeRole,
            string registryDbName,
            string schoolDbName,
            string runtimePassword)
        {
            _adminCs = adminCs;
            WorkDir = workDir;
            BackupDir = Path.Combine(workDir, "backup-evidence");
            _operatorRole = operatorRole;
            _migratorRole = migratorRole;
            OwnerRole = ownerRole;
            RuntimeRole = runtimeRole;
            _registryDbName = registryDbName;
            SchoolDbName = schoolDbName;
            _runtimePassword = runtimePassword;

            OperatorRegistryCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = registryDbName, Username = operatorRole, Password = runtimePassword, Pooling = false,
            }.ConnectionString;
            MigratorMaintenanceCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = schoolDbName, Username = migratorRole, Password = runtimePassword, Pooling = false,
            }.ConnectionString;
            SchoolOwnerCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = schoolDbName, Username = migratorRole, Password = runtimePassword,
                Options = $"-c role={ownerRole}", Pooling = false,
            }.ConnectionString;
            SchoolRuntimeCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = schoolDbName, Username = runtimeRole, Password = runtimePassword, Pooling = false,
            }.ConnectionString;
        }

        public static async Task<ProdLabEnvironment?> TryCreateAsync()
        {
            string? raw = Environment.GetEnvironmentVariable(MigratorPostgresDatabase.ConnectionStringEnv);
            bool required = string.Equals(
                Environment.GetEnvironmentVariable(MigratorPostgresDatabase.RequireEnv)?.Trim(),
                "1", StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (required)
                {
                    throw new InvalidOperationException("PENCIL2_TEST_POSTGRES_CS is required.");
                }
                return null;
            }

            string adminCs = new NpgsqlConnectionStringBuilder(raw.Trim())
            {
                Database = "postgres", Pooling = false,
            }.ConnectionString;

            string suffix = Guid.NewGuid().ToString("N")[..12];
            string opRole = $"p2_prod_op_{suffix}";
            string migRole = $"p2_prod_mig_{suffix}";
            string ownRole = $"p2_prod_own_{suffix}";
            string runRole = $"p2_prod_run_{suffix}";
            string regDb = $"p2_prod_sim_reg_{suffix}";
            string schDb = $"p2_prod_sim_sch_{suffix}";
            string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            string workDir = NewTempDir();
            Directory.CreateDirectory(workDir);

            await MigratorPostgresSql.ExecuteAsync(adminCs,
                $"""
                CREATE ROLE "{opRole}" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOINHERIT PASSWORD '{secret}';
                CREATE ROLE "{migRole}" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOINHERIT PASSWORD '{secret}';
                CREATE ROLE "{ownRole}" NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT;
                CREATE ROLE "{runRole}" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT CONNECTION LIMIT 5 PASSWORD '{secret}';
                GRANT "{ownRole}" TO "{migRole}";
                """);

            await MigratorPostgresSql.ExecuteAsync(adminCs,
                $"CREATE DATABASE \"{regDb}\" OWNER \"{opRole}\" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C';");
            await MigratorPostgresSql.ExecuteAsync(adminCs,
                $"REVOKE ALL ON DATABASE \"{regDb}\" FROM PUBLIC; GRANT CONNECT ON DATABASE \"{regDb}\" TO \"{opRole}\";");

            await MigratorPostgresSql.ExecuteAsync(adminCs,
                $"CREATE DATABASE \"{schDb}\" OWNER \"{ownRole}\" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C';");
            await MigratorPostgresSql.ExecuteAsync(adminCs,
                $"REVOKE ALL ON DATABASE \"{schDb}\" FROM PUBLIC; GRANT CONNECT ON DATABASE \"{schDb}\" TO \"{migRole}\";");

            var env = new ProdLabEnvironment(
                adminCs, workDir, opRole, migRole, ownRole, runRole, regDb, schDb, secret);

            await new SchoolRegistry(env.OperatorRegistryCs).MigrateAsync();
            return env;
        }

        public void ApplyEnv(bool includeBackup)
        {
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "true");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Production");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_REGISTRY", OperatorRegistryCs);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MAINTENANCE", MigratorMaintenanceCs);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_STORAGE", WorkDir);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_PASSWORD", _runtimePassword);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_CS", SchoolRuntimeCs);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_BACKUP_EVIDENCE", includeBackup ? BackupDir : null);
        }

        public void WriteValidBackupEvidence(Guid tenantId, DateTimeOffset? snapshot = null)
        {
            string head = SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last();
            SchoolBackupEvidenceFixture.WriteDirectoryEvidence(BackupDir, tenantId, SchoolDbName, head, snapshotAtUtc: snapshot);
        }

        public async Task SetupExistingSchoolAsync(Guid tenantId, bool olderPrefix, string? schoolIdentityCode)
        {
            if (olderPrefix)
            {
                SchemaOperationSet known = DesignTimeMigrations.Load();
                string operationalId = Assert.Single(
                    known.MigrationIds, id => id.EndsWith("_0006_ServerOperationalSchema", StringComparison.Ordinal));
                await MigratorPostgresSql.MigrateToAsync(SchoolOwnerCs, operationalId);
                await MigratorPostgresSql.SeedFourRoleLegacyUsersAsync(SchoolOwnerCs);
                return;
            }

            var plan = new SchoolSetupPlan(
                TenantId: tenantId,
                ExpectedDatabaseName: SchoolDbName,
                ProvisioningConnectionString: SchoolOwnerCs,
                SchoolName: "Existing Institution A",
                StorageRoot: WorkDir,
                SchoolOfficialCode: schoolIdentityCode ?? "SCH-A-001",
                SchoolYear: SchoolYear,
                TenantKind: "Production",
                LoginCodeNormalized: "SCHOOL-A");
            var setup = new SchoolSetupService(clock: Clock);
            SchoolSchemaStepResult schema = await setup.ApplySchemaStepAsync(plan);
            Assert.True(schema.Succeeded, string.Join("; ", schema.Errors));
            SchoolReferenceStepResult references = await setup.SeedReferencesStepAsync(plan);
            Assert.True(references.Succeeded, string.Join("; ", references.Errors));

            await MigratorPostgresSql.ExecuteAsync(SchoolOwnerCs,
                """
                INSERT INTO public.users
                    (name, full_name, email, role, password_hash, disabled, must_change_password, revision, created_at)
                VALUES
                    ('directeur', 'Directeur A', NULL, 'directeur', 'existing-argon2id-hash-director', FALSE, FALSE, 0, '2026-09-15T00:00:00.000Z'),
                    ('censeur-a', 'Censeur A', NULL, 'censeur', 'existing-argon2id-hash-censeur', FALSE, FALSE, 0, '2026-09-15T00:00:00.000Z');
                """);

            string cycleCode = await MigratorPostgresSql.ScalarAsync<string>(
                SchoolOwnerCs, "SELECT code FROM public.cycles ORDER BY code LIMIT 1;");
            string levelCode = await MigratorPostgresSql.ScalarAsync<string>(
                SchoolOwnerCs,
                $"SELECT level_code FROM public.education_levels WHERE cycle_code = '{cycleCode}' AND level_code <> '*' ORDER BY level_code LIMIT 1;");
            await MigratorPostgresSql.ExecuteAsync(SchoolOwnerCs,
                $"""
                INSERT INTO public.sections
                    (section_code, raw_name, normalized_name, cycle_code, level_code, school_year,
                     is_active, normalizer_version, created_at, updated_at)
                VALUES
                    ('1APIC-1', '1APIC-1', '1apic-1', '{cycleCode}', '{levelCode}', '{SchoolYear}',
                     TRUE, 1, '{Stamp}', '{Stamp}');
                INSERT INTO public.students
                    (code, full_name, birth_place, level, school_name, school_year, status,
                     registration_type, cycle_code, section, created_at, updated_at)
                VALUES
                    ('PROD-A-STU-1', 'Student A', 'Lab', '{levelCode}',
                     'Existing Institution A', '{SchoolYear}', 'active', 'new',
                     '{cycleCode}', '1APIC-1', '{Stamp}', '{Stamp}');
                """);

            await GrantRuntimeAfterSchemaAsync(tenantId, Guid.NewGuid());
        }

        public async Task GrantRuntimeAfterSchemaAsync(Guid tenantId, Guid opId)
        {
            string head = SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last();
            var dbReq = new SchoolDatabaseProvisionRequest(
                tenantId, ClusterId, SchoolDbName, OwnerRole, RuntimeRole, opId.ToString("N"), _runtimePassword);
            string adminSchoolCs = new NpgsqlConnectionStringBuilder(_adminCs)
            {
                Database = SchoolDbName, Pooling = false,
            }.ConnectionString;
            await using var adminExec = new NpgsqlSchoolDatabaseSqlExecutor(adminSchoolCs);
            await using var ownerExec = new NpgsqlSchoolDatabaseSqlExecutor(SchoolOwnerCs);
            await SchoolDatabaseProvisioner.GrantRuntimeAccessAfterSchemaAsync(dbReq, adminExec, ownerExec, head);
        }

        public async Task GrantUnsafeAuditUpdateToRuntimeAsync()
        {
            await MigratorPostgresSql.ExecuteAsync(SchoolOwnerCs,
                $"GRANT UPDATE ON public.\"audit_log\" TO \"{RuntimeRole}\";");
        }

        public async Task DisableDirecteurAsync()
        {
            await MigratorPostgresSql.ExecuteAsync(SchoolOwnerCs,
                "UPDATE public.users SET disabled = TRUE WHERE name = 'directeur';");
        }

        public async Task SetSchoolIdentityCodeAsync(string code)
        {
            await MigratorPostgresSql.ExecuteAsync(SchoolOwnerCs,
                $"UPDATE public.school_identity SET value = '{code}' WHERE key = 'school_code';");
        }

        public async Task<string> ReadAllUsersFingerprintAsync() =>
            await MigratorPostgresSql.ScalarAsync<string>(
                SchoolOwnerCs,
                "SELECT md5(string_agg(to_jsonb(u)::text, '|' ORDER BY id)) FROM public.users u;");

        public async Task<string> ReadLegacyPasswordHashesFingerprintAsync() =>
            await MigratorPostgresSql.ScalarAsync<string>(
                SchoolOwnerCs,
                "SELECT md5(string_agg(id::text || ':' || coalesce(password_hash, ''), '|' ORDER BY id)) FROM public.users;");

        public async Task<IReadOnlyList<Guid>> ReadSchoolIdentityIdsAsync()
        {
            await using NpgsqlConnection conn = new(SchoolOwnerCs);
            await conn.OpenAsync();
            return await SchoolTenantIdentity.ReadIdentityIdsAsync(conn, null);
        }

        public Task<long> CountRegistryTenantsAsync(Guid tenantId) =>
            MigratorPostgresSql.ScalarAsync<long>(
                OperatorRegistryCs, $"SELECT count(*) FROM registry.tenants WHERE tenant_id = '{tenantId}';");

        public Task<string> ReadRegistryStatusAsync(Guid tenantId) =>
            MigratorPostgresSql.ScalarAsync<string>(
                OperatorRegistryCs, $"SELECT status FROM registry.tenants WHERE tenant_id = '{tenantId}';");

        public Task<string> ReadRoutingStatusAsync(Guid tenantId) =>
            MigratorPostgresSql.ScalarAsync<string>(
                OperatorRegistryCs, $"SELECT status FROM registry.routing WHERE tenant_id = '{tenantId}';");

        public Task<long> ReadRoutingAccessGenerationAsync(Guid tenantId) =>
            MigratorPostgresSql.ScalarAsync<long>(
                OperatorRegistryCs, $"SELECT access_generation FROM registry.routing WHERE tenant_id = '{tenantId}';");

        public Task<long> CountVerifyAttemptsAsync(Guid tenantId, string state) =>
            MigratorPostgresSql.ScalarAsync<long>(
                OperatorRegistryCs,
                $"SELECT count(*) FROM registry.provisioning_steps WHERE tenant_id = '{tenantId}' AND step_key = 'Verify' AND state = '{state}';");

        public async ValueTask DisposeAsync()
        {
            // DROP DATABASE must run as a standalone statement. Only close
            // connections to the two databases created by this test.
            await MigratorPostgresSql.ExecuteAsync(_adminCs,
                $"DROP DATABASE IF EXISTS \"{_registryDbName}\" WITH (FORCE)");
            await MigratorPostgresSql.ExecuteAsync(_adminCs,
                $"DROP DATABASE IF EXISTS \"{SchoolDbName}\" WITH (FORCE)");
            await MigratorPostgresSql.ExecuteAsync(_adminCs,
                $"""
                DROP ROLE IF EXISTS "{_operatorRole}";
                DROP ROLE IF EXISTS "{_migratorRole}";
                DROP ROLE IF EXISTS "{OwnerRole}";
                DROP ROLE IF EXISTS "{RuntimeRole}";
                """);
            DeleteIfExists(WorkDir);
        }
    }
}
