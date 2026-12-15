using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;
using Pencil2.Migrator.Schools;
using Pencil2.Migrator.Schools.Adoption;
using Pencil2.Migrator.Schools.Invitations;
using Pencil2.Migrator.Schools.Registry;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Production new-school workflow: guarded <c>--production</c>
/// <c>provision-awaiting</c>, <c>resume-awaiting</c>, <c>invite</c> and
/// <c>reissue</c>. Preview binds the destination before writes, the school
/// stops in <c>AwaitingActivation</c> with no user, and the invitation token
/// is written once to a protected file instead of stdout.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolProductionProvisionTests
{
    private const string SchoolYear = "2026/2027";
    private static readonly DateTimeOffset CodeVerifiedAt = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void ProvisionManifestRejectsDirectorSecretsAndExistingSchoolDrafts()
    {
        string valid = ManifestJson(Guid.NewGuid(), Guid.NewGuid(), "p2_prov_db", "p2_prov_own", "p2_prov_run");
        ProductionProvisionManifest parsed = ProductionProvisionManifest.Parse(valid);
        Assert.Equal("SCHOOL-B", parsed.Code);
        Assert.Equal("SCH-B-001", parsed.SchoolCode);
        Assert.False(parsed.DraftsUsed);

        JsonObject withDirector = JsonNode.Parse(valid)!.AsObject();
        withDirector["Director"] = "directeur";
        Assert.Throws<JsonException>(() => ProductionProvisionManifest.Parse(withDirector.ToJsonString()));

        JsonObject drafts = JsonNode.Parse(valid)!.AsObject();
        drafts["DraftsUsed"] = true;
        Assert.Throws<InvalidDataException>(() => ProductionProvisionManifest.Parse(drafts.ToJsonString()));

        JsonObject secret = JsonNode.Parse(valid)!.AsObject();
        secret["Password"] = "inline-secret";
        Assert.Throws<JsonException>(() => ProductionProvisionManifest.Parse(secret.ToJsonString()));

        JsonObject synthetic = JsonNode.Parse(valid)!.AsObject();
        synthetic["ClusterId"] = "local-synthetic";
        Assert.Throws<InvalidDataException>(() => ProductionProvisionManifest.Parse(synthetic.ToJsonString()));
    }

    [Fact]
    public void ProtectedDeliveryWritesTheTokenOnceAndKeepsItOutOfTheReceipt()
    {
        string directory = Path.Combine(Path.GetTempPath(), "p2-invite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            byte[] tokenBytes = IsolatedInvitationTokenFingerprint.GenerateTokenBytes();
            string token = IsolatedInvitationTokenFingerprint.EncodeTokenText(tokenBytes);
            var tenantId = Guid.NewGuid();
            var invitationId = Guid.NewGuid();
            var issuance = new RegistryInvitationIssuance(
                new RegistryInvitationRecord(
                    invitationId, tenantId, "SCHOOL-B", "New School B", "operator.prod",
                    "first-director-invitation",
                    IsolatedInvitationTokenFingerprint.ComputeFingerprintHex(tokenBytes),
                    RegistryInvitationStatus.Issued,
                    DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(2),
                    null, null, null, null, null, false),
                token);

            ProtectedInvitationDeliveryReceipt receipt =
                ProtectedSingleUseInvitationDelivery.DeliverOnce(directory, issuance, supersededPrevious: false);

            Assert.Equal(ProtectedSingleUseInvitationDelivery.ChannelKind, receipt.ChannelKind);
            Assert.DoesNotContain(token, receipt.ActivationLink, StringComparison.Ordinal);
            Assert.DoesNotContain(token, receipt.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(token, JsonSerializer.Serialize(receipt), StringComparison.Ordinal);
            string tokenPath = Path.Combine(directory, receipt.DeliveryFileName);
            Assert.Equal(token, File.ReadAllText(tokenPath));
            if (OperatingSystem.IsWindows())
            {
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var acl = new FileInfo(tokenPath).GetAccessControl();
                Assert.True(acl.AreAccessRulesProtected);
                var rules = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
                var rule = Assert.Single(rules.Cast<System.Security.AccessControl.FileSystemAccessRule>());
                Assert.Equal(identity.User, rule.IdentityReference);
            }
            else
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(tokenPath));
            }

            SchoolProvisionException second = Assert.Throws<SchoolProvisionException>(() =>
                ProtectedSingleUseInvitationDelivery.DeliverOnce(directory, issuance, supersededPrevious: false));
            Assert.Equal(SchoolProvisionErrorCodes.DeliveryUnavailable, second.ErrorCode);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("provision-awaiting")]
    [InlineData("resume-awaiting")]
    [InlineData("invite")]
    [InlineData("reissue")]
    public async Task ProductionNewSchoolCommandsAreRealSubcommandsAndRefuseSyntheticMode(string action)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "p2-prov-cmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string manifestPath = Path.Combine(tempDir, "b.json");
        await File.WriteAllTextAsync(manifestPath, ManifestJson(Guid.NewGuid(), Guid.NewGuid(), "p2_prov_db", "p2_prov_own", "p2_prov_run"));
        Dictionary<string, string?> saved = CaptureEnv();
        try
        {
            ClearEnv();
            using (var error = new StringWriter())
            {
                int closed = await SchoolCommand.RunAsync(
                    [action, "--manifest", manifestPath, "--production"], TextWriter.Null, error);
                Assert.Equal(1, closed);
                AssertCode(error.ToString(), SchoolAdoptionErrorCodes.ProductionDisabled);
            }

            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "true");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Synthetic");
            using (var error = new StringWriter())
            {
                int mixed = await SchoolCommand.RunAsync(
                    [action, "--manifest", manifestPath, "--production"], TextWriter.Null, error);
                Assert.Equal(1, mixed);
                AssertCode(error.ToString(), SchoolAdoptionErrorCodes.ProductionModeMismatch);
            }
        }
        finally
        {
            RestoreEnv(saved);
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ProvisionAwaitingResumeAndInvitationLeaveTheSchoolEmpty()
    {
        await using ProvisionLab? lab = await ProvisionLab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        Guid tenantId = Guid.NewGuid();
        Guid operationId = Guid.NewGuid();
        string manifestPath = Path.Combine(lab.WorkDir, "school-b.json");
        await File.WriteAllTextAsync(
            manifestPath,
            ManifestJson(tenantId, operationId, lab.SchoolDbName, lab.OwnerRole, lab.RuntimeRole));
        string previewPath = Path.Combine(lab.WorkDir, "preview.json");
        string tamperedPath = Path.Combine(lab.WorkDir, "preview-tampered.json");
        Dictionary<string, string?> saved = CaptureEnv();
        var transcript = new StringWriter();
        try
        {
            lab.ApplyEnv();
            Environment.SetEnvironmentVariable(SchoolInviteOperator.LifetimeHoursVariable, "2");
            Environment.SetEnvironmentVariable(ProtectedSingleUseInvitationDelivery.DirectoryVariable, lab.DeliveryDir);

            Guid unusedTenant = Guid.NewGuid();
            string unusedManifest = Path.Combine(lab.WorkDir, "unused.json");
            string unusedPreview = Path.Combine(lab.WorkDir, "unused-preview.json");
            await File.WriteAllTextAsync(
                unusedManifest,
                ManifestJson(unusedTenant, Guid.NewGuid(), lab.UnusedDbName, lab.OwnerRole, lab.RuntimeRole));
            lab.UseRuntimeDatabase(lab.UnusedDbName);
            (int unusedPlan, _, _) = await RunAsync(
                ["provision-awaiting", "--manifest", unusedManifest, "--plan", "--production", "--preview-out", unusedPreview],
                transcript);
            Assert.Equal(0, unusedPlan);
            (int unusedResume, _, string unusedError) = await RunAsync(
                ["resume-awaiting", "--manifest", unusedManifest, "--production", "--preview-report", unusedPreview],
                transcript);
            Assert.Equal(1, unusedResume);
            AssertCode(unusedError, SchoolProvisionErrorCodes.ResumeWithoutReservation);
            Assert.Equal(0L, await lab.CountDatabasesAsync(lab.UnusedDbName));
            lab.UseRuntimeDatabase(lab.SchoolDbName);

            (int planExit, string planOut, _) = await RunAsync(
                ["provision-awaiting", "--manifest", manifestPath, "--plan", "--production", "--preview-out", previewPath],
                transcript);
            Assert.Equal(0, planExit);
            Assert.DoesNotContain(lab.RuntimePassword, planOut, StringComparison.Ordinal);
            using (JsonDocument plan = JsonDocument.Parse(planOut))
            {
                Assert.True(plan.RootElement.GetProperty("CanProvision").GetBoolean());
                Assert.False(plan.RootElement.GetProperty("BackupVerified").GetBoolean());
                Assert.False(plan.RootElement.GetProperty("DatabaseExists").GetBoolean());
                Assert.Equal(0, plan.RootElement.GetProperty("UserCount").GetInt64());
            }

            Assert.Equal(0L, await lab.CountTenantsAsync(tenantId));
            Assert.Equal(0L, await lab.CountDatabasesAsync(lab.SchoolDbName));

            (int missingPreview, _, string missingError) = await RunAsync(
                ["provision-awaiting", "--manifest", manifestPath, "--production"],
                transcript);
            Assert.Equal(1, missingPreview);
            AssertCode(missingError, SchoolProvisionErrorCodes.PreviewRequired);
            Assert.Equal(0L, await lab.CountDatabasesAsync(lab.SchoolDbName));

            JsonObject tampered = JsonNode.Parse(await File.ReadAllTextAsync(previewPath))!.AsObject();
            tampered["DatabaseName"] = "p2_prov_other_db";
            await File.WriteAllTextAsync(tamperedPath, tampered.ToJsonString());
            (int tamperExit, _, string tamperError) = await RunAsync(
                ["provision-awaiting", "--manifest", manifestPath, "--production", "--preview-report", tamperedPath],
                transcript);
            Assert.Equal(1, tamperExit);
            AssertCode(tamperError, SchoolProvisionErrorCodes.PreviewMismatch);
            Assert.Equal(0L, await lab.CountDatabasesAsync(lab.SchoolDbName));

            SchoolProvisionPlanResult approved = JsonSerializer.Deserialize<SchoolProvisionPlanResult>(
                await File.ReadAllTextAsync(previewPath),
                JsonOptions)!;
            var service = new SchoolProductionProvisionService(
                lab.OperatorRegistryCs,
                lab.MaintenanceCs,
                lab.RuntimePassword,
                lab.WorkDir,
                lab.BackupDir,
                lab.RuntimeCs,
                checkpoint: step =>
                {
                    if (step == SchoolProvisioningStep.CreateDatabase)
                    {
                        throw new StopAfterCreate();
                    }
                });
            await Assert.ThrowsAsync<StopAfterCreate>(() => service.ProvisionAwaitingAsync(
                Request(tenantId, operationId, lab), approved));
            Assert.Equal(1L, await lab.CountDatabasesAsync(lab.SchoolDbName));
            Assert.Equal("Provisioning", await lab.ReadStatusAsync(tenantId));

            (int backupExit, _, string backupError) = await RunAsync(
                ["resume-awaiting", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                transcript);
            Assert.Equal(1, backupExit);
            AssertCode(backupError, SchoolProvisionErrorCodes.BackupVerifyFailed);
            Assert.Equal("Provisioning", await lab.ReadStatusAsync(tenantId));
            Assert.Equal(0L, await lab.CountUsersAsync());
            Assert.Equal(0L, await lab.CountSucceededStepsAsync(tenantId, "FirstDirecteur"));

            lab.WriteBackup(tenantId);
            (int resumed, string resumedOut, _) = await RunAsync(
                ["resume-awaiting", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                transcript);
            Assert.Equal(0, resumed);
            using (JsonDocument done = JsonDocument.Parse(resumedOut))
            {
                Assert.Equal("AwaitingActivation", done.RootElement.GetProperty("outcome").GetString());
                Assert.False(done.RootElement.GetProperty("IsReplay").GetBoolean());
                Assert.Equal(0, done.RootElement.GetProperty("UserCount").GetInt64());
                Assert.True(done.RootElement.GetProperty("BackupVerified").GetBoolean());
                Assert.True(done.RootElement.GetProperty("GrantsVerified").GetBoolean());
            }

            Assert.Equal("AwaitingActivation", await lab.ReadStatusAsync(tenantId));
            Assert.Equal(0L, await lab.CountUsersAsync());
            Assert.Equal("SCH-B-001", await lab.ReadOfficialCodeAsync());
            Assert.Equal(0L, await lab.CountDocumentNamesAsync());
            Assert.Equal(1L, await lab.CountDatabasesAsync(lab.SchoolDbName));

            (int replay, string replayOut, _) = await RunAsync(
                ["provision-awaiting", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                transcript);
            Assert.Equal(0, replay);
            using (JsonDocument again = JsonDocument.Parse(replayOut))
            {
                Assert.True(again.RootElement.GetProperty("IsReplay").GetBoolean());
                Assert.Equal("AwaitingActivation", again.RootElement.GetProperty("outcome").GetString());
            }

            Assert.Equal(0L, await lab.CountUsersAsync());
            Assert.Equal(1L, await lab.CountDatabasesAsync(lab.SchoolDbName));

            (int inviteExit, string inviteOut, string inviteErr) = await RunAsync(
                ["invite", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                transcript);
            Assert.Equal(0, inviteExit);
            using JsonDocument invite = JsonDocument.Parse(inviteOut);
            string inviteFile = invite.RootElement.GetProperty("DeliveryFileName").GetString()!;
            string firstToken = await File.ReadAllTextAsync(Path.Combine(lab.DeliveryDir, inviteFile));
            Assert.DoesNotContain(firstToken, inviteOut, StringComparison.Ordinal);
            Assert.DoesNotContain(firstToken, inviteErr, StringComparison.Ordinal);
            Assert.DoesNotContain(firstToken, invite.RootElement.GetProperty("ActivationLink").GetString(), StringComparison.Ordinal);
            Assert.DoesNotContain(lab.RuntimePassword, inviteOut, StringComparison.Ordinal);
            Guid firstInvitation = invite.RootElement.GetProperty("InvitationId").GetGuid();

            (int duplicateExit, _, _) = await RunAsync(
                ["invite", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                transcript);
            Assert.NotEqual(0, duplicateExit);
            Assert.Equal("Issued", await lab.ReadInvitationStatusAsync(firstInvitation));
            Assert.Equal(firstToken, await File.ReadAllTextAsync(Path.Combine(lab.DeliveryDir, inviteFile)));

            (int reissueExit, string reissueOut, string reissueErr) = await RunAsync(
                ["reissue", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                transcript);
            Assert.Equal(0, reissueExit);
            using JsonDocument reissue = JsonDocument.Parse(reissueOut);
            Assert.True(reissue.RootElement.GetProperty("SupersededPrevious").GetBoolean());
            string reissueFile = reissue.RootElement.GetProperty("DeliveryFileName").GetString()!;
            string secondToken = await File.ReadAllTextAsync(Path.Combine(lab.DeliveryDir, reissueFile));
            Assert.NotEqual(firstToken, secondToken);
            Assert.False(File.Exists(Path.Combine(lab.DeliveryDir, inviteFile)));
            Assert.DoesNotContain(firstToken, reissueOut, StringComparison.Ordinal);
            Assert.DoesNotContain(secondToken, reissueOut, StringComparison.Ordinal);
            Assert.DoesNotContain(secondToken, reissueErr, StringComparison.Ordinal);
            Assert.DoesNotContain(secondToken, reissue.RootElement.GetProperty("ActivationLink").GetString(), StringComparison.Ordinal);
            Assert.Equal("Superseded", await lab.ReadInvitationStatusAsync(firstInvitation));
            Assert.Equal("Issued", await lab.ReadInvitationStatusAsync(reissue.RootElement.GetProperty("InvitationId").GetGuid()));
            Assert.DoesNotContain(firstToken, await lab.ReadAuditTextAsync(), StringComparison.Ordinal);
            Assert.DoesNotContain(secondToken, await lab.ReadAuditTextAsync(), StringComparison.Ordinal);
            Assert.Equal(0L, await lab.CountUsersAsync());
            Assert.Equal("AwaitingActivation", await lab.ReadStatusAsync(tenantId));

            string adoptManifest = Path.Combine(lab.WorkDir, "adopt-b.json");
            await File.WriteAllTextAsync(adoptManifest, AdoptionManifestJson(tenantId, Guid.NewGuid(), lab));
            (int adoptExit, _, _) = await RunAsync(
                ["adopt", "--manifest", adoptManifest, "--plan", "--production"],
                transcript);
            Assert.NotEqual(0, adoptExit);
            Assert.Equal("AwaitingActivation", await lab.ReadStatusAsync(tenantId));
            Assert.Equal(0L, await lab.CountUsersAsync());
            Assert.DoesNotContain(lab.RuntimePassword, transcript.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(firstToken, transcript.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(secondToken, transcript.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            RestoreEnv(saved);
        }
    }

    [Fact]
    public async Task ProvisionAwaitingRefusesAnExistingPopulatedDatabase()
    {
        await using ProvisionLab? lab = await ProvisionLab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        await lab.CreatePopulatedForeignDatabaseAsync();
        Guid tenantId = Guid.NewGuid();
        string manifestPath = Path.Combine(lab.WorkDir, "foreign.json");
        await File.WriteAllTextAsync(
            manifestPath,
            ManifestJson(tenantId, Guid.NewGuid(), lab.ForeignDbName, lab.OwnerRole, lab.RuntimeRole));
        string previewPath = Path.Combine(lab.WorkDir, "foreign-preview.json");
        Dictionary<string, string?> saved = CaptureEnv();
        try
        {
            lab.ApplyEnv();
            lab.UseRuntimeDatabase(lab.ForeignDbName);
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = await SchoolCommand.RunAsync(
                ["provision-awaiting", "--manifest", manifestPath, "--plan", "--production", "--preview-out", previewPath],
                output, error);
            Assert.Equal(1, exit);
            using JsonDocument plan = JsonDocument.Parse(await File.ReadAllTextAsync(previewPath));
            Assert.False(plan.RootElement.GetProperty("CanProvision").GetBoolean());
            Assert.Contains(
                plan.RootElement.GetProperty("Blockers").EnumerateArray().Select(static item => item.GetString()),
                code => code == SchoolProvisionErrorCodes.ExistingSchool);
            (int execute, _, string executeError) = await RunAsync(
                ["provision-awaiting", "--manifest", manifestPath, "--production", "--preview-report", previewPath],
                new StringWriter());
            Assert.Equal(1, execute);
            AssertCode(executeError, SchoolProvisionErrorCodes.PreviewMismatch);
            Assert.Equal(0L, await lab.CountTenantsAsync(tenantId));
            Assert.Equal(1L, await lab.CountForeignRowsAsync());
        }
        finally
        {
            RestoreEnv(saved);
        }
    }

    private static SchoolProvisionRequest Request(Guid tenantId, Guid operationId, ProvisionLab lab) => new()
    {
        OperationId = operationId,
        TenantId = tenantId,
        LoginCode = "SCHOOL-B",
        SchoolCode = "SCH-B-001",
        SchoolCodeVerifiedAtUtc = CodeVerifiedAt,
        DisplayName = "New School B",
        SchoolYear = SchoolYear,
        ClusterId = "prod-cluster-b1",
        DatabaseName = lab.SchoolDbName,
        OwnerRole = lab.OwnerRole,
        RuntimeRole = lab.RuntimeRole,
        CredentialRef = "env://PENCIL2_TENANT_B_V1",
        Actor = "operator.prod",
        Reason = "prepare school B",
    };

    private static async Task<(int Exit, string Output, string Error)> RunAsync(string[] args, StringWriter transcript)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = await SchoolCommand.RunAsync(args, output, error);
        transcript.Write(output);
        transcript.Write(error);
        return (exit, output.ToString(), error.ToString());
    }

    private static void AssertCode(string jsonLine, string expectedCode)
    {
        using JsonDocument doc = JsonDocument.Parse(jsonLine.Trim());
        Assert.Equal(expectedCode, doc.RootElement.GetProperty("code").GetString());
    }

    private static string ManifestJson(Guid tenantId, Guid operationId, string database, string owner, string runtime)
    {
        var node = new JsonObject
        {
            ["TenantId"] = tenantId.ToString(),
            ["OperationId"] = operationId.ToString(),
            ["Code"] = "school-b",
            ["Name"] = "New School B",
            ["SchoolCode"] = "sch-b-001",
            ["SchoolCodeVerifiedAtUtc"] = CodeVerifiedAt.ToString("O", CultureInfo.InvariantCulture),
            ["Year"] = SchoolYear,
            ["Actor"] = "operator.prod",
            ["Reason"] = "prepare school B",
            ["Kind"] = "Production",
            ["ClusterId"] = "prod-cluster-b1",
            ["DatabaseName"] = database,
            ["OwnerRole"] = owner,
            ["RuntimeRole"] = runtime,
            ["CredentialRef"] = "env://PENCIL2_TENANT_B_V1",
            ["DraftsUsed"] = false,
        };
        return node.ToJsonString();
    }

    private static string AdoptionManifestJson(Guid tenantId, Guid operationId, ProvisionLab lab)
    {
        var node = new JsonObject
        {
            ["TenantId"] = tenantId.ToString(),
            ["OperationId"] = operationId.ToString(),
            ["Code"] = "school-b",
            ["Name"] = "New School B",
            ["SchoolCode"] = "sch-b-001",
            ["SchoolCodeVerifiedAtUtc"] = CodeVerifiedAt.ToString("O", CultureInfo.InvariantCulture),
            ["Year"] = SchoolYear,
            ["Director"] = "directeur",
            ["Actor"] = "operator.prod",
            ["Reason"] = "adopt must not bypass B",
            ["Kind"] = "Production",
            ["ClusterId"] = "prod-cluster-b1",
            ["DatabaseName"] = lab.SchoolDbName,
            ["OwnerRole"] = lab.OwnerRole,
            ["RuntimeRole"] = lab.RuntimeRole,
            ["CredentialRef"] = "env://PENCIL2_TENANT_B_V1",
            ["DraftsUsed"] = false,
        };
        return node.ToJsonString();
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
            SchoolInviteOperator.LifetimeHoursVariable,
            ProtectedSingleUseInvitationDelivery.DirectoryVariable,
        ];
        return keys.ToDictionary(static key => key, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
    }

    private static void ClearEnv()
    {
        foreach (string key in CaptureEnv().Keys)
        {
            Environment.SetEnvironmentVariable(key, null);
        }
    }

    private static void RestoreEnv(Dictionary<string, string?> saved)
    {
        foreach ((string key, string? value) in saved)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
    }

    private sealed class StopAfterCreate : Exception;

    private sealed class ProvisionLab : IAsyncDisposable
    {
        private readonly string _adminCs;
        private readonly string _operatorRole;
        private readonly string _registryDb;

        private ProvisionLab(
            string adminCs,
            string adminUser,
            string workDir,
            string operatorRole,
            string ownerRole,
            string runtimeRole,
            string registryDb,
            string schoolDb,
            string unusedDb,
            string foreignDb,
            string runtimePassword)
        {
            _adminCs = adminCs;
            AdminUser = adminUser;
            WorkDir = workDir;
            BackupDir = Path.Combine(workDir, "backup");
            DeliveryDir = Path.Combine(workDir, "delivery");
            Directory.CreateDirectory(BackupDir);
            Directory.CreateDirectory(DeliveryDir);
            _operatorRole = operatorRole;
            OwnerRole = ownerRole;
            RuntimeRole = runtimeRole;
            _registryDb = registryDb;
            SchoolDbName = schoolDb;
            UnusedDbName = unusedDb;
            ForeignDbName = foreignDb;
            RuntimePassword = runtimePassword;
            MaintenanceCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = "postgres",
                Username = adminUser,
                Pooling = false,
            }.ConnectionString;
            OperatorRegistryCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = registryDb,
                Username = operatorRole,
                Password = runtimePassword,
                Pooling = false,
            }.ConnectionString;
            RuntimeCs = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = schoolDb,
                Username = runtimeRole,
                Password = runtimePassword,
                Pooling = false,
            }.ConnectionString;
        }

        public string AdminUser { get; }
        public string WorkDir { get; }
        public string BackupDir { get; }
        public string DeliveryDir { get; }
        public string OwnerRole { get; }
        public string RuntimeRole { get; }
        public string SchoolDbName { get; }
        public string UnusedDbName { get; }
        public string ForeignDbName { get; }
        public string RuntimePassword { get; }
        public string MaintenanceCs { get; }
        public string OperatorRegistryCs { get; }
        public string RuntimeCs { get; }

        public static async Task<ProvisionLab?> TryCreateAsync()
        {
            string? raw = Environment.GetEnvironmentVariable(MigratorPostgresDatabase.ConnectionStringEnv);
            bool required = string.Equals(
                Environment.GetEnvironmentVariable(MigratorPostgresDatabase.RequireEnv)?.Trim(),
                "1",
                StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(raw))
            {
                if (required)
                {
                    throw new InvalidOperationException("PENCIL2_TEST_POSTGRES_CS is required.");
                }

                return null;
            }

            string adminCs = new NpgsqlConnectionStringBuilder(raw.Trim()) { Database = "postgres", Pooling = false }.ConnectionString;
            string adminUser;
            await using (var connection = new NpgsqlConnection(adminCs))
            {
                await connection.OpenAsync();
                await using NpgsqlCommand command = connection.CreateCommand();
                command.CommandText = "SELECT current_user";
                adminUser = (string)(await command.ExecuteScalarAsync())!;
            }

            string suffix = Guid.NewGuid().ToString("N")[..12];
            string opRole = "p2_prov_op_" + suffix;
            string ownRole = "p2_prov_own_" + suffix;
            string runRole = "p2_prov_run_" + suffix;
            string regDb = "p2_prov_reg_" + suffix;
            string schDb = "p2_prov_sch_" + suffix;
            string unusedDb = "p2_prov_uns_" + suffix;
            string foreignDb = "p2_prov_old_" + suffix;
            string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            string workDir = Path.Combine(Path.GetTempPath(), "p2-prov-lab-" + suffix);
            Directory.CreateDirectory(workDir);

            await MigratorPostgresSql.ExecuteAsync(adminCs, $"""
                CREATE ROLE "{opRole}" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS NOINHERIT PASSWORD '{secret}';
                """);
            await MigratorPostgresSql.ExecuteAsync(adminCs, $"""
                CREATE DATABASE "{regDb}" OWNER "{opRole}" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C';
                """);
            await MigratorPostgresSql.ExecuteAsync(adminCs, $"""
                REVOKE ALL ON DATABASE "{regDb}" FROM PUBLIC;
                GRANT CONNECT ON DATABASE "{regDb}" TO "{opRole}";
                """);

            var lab = new ProvisionLab(adminCs, adminUser, workDir, opRole, ownRole, runRole, regDb, schDb, unusedDb, foreignDb, secret);
            await new SchoolRegistry(lab.OperatorRegistryCs).MigrateAsync();
            return lab;
        }

        public void ApplyEnv()
        {
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_PRODUCTION_ENABLED", "true");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MODE", "Production");
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_REGISTRY", OperatorRegistryCs);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_MAINTENANCE", MaintenanceCs);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_STORAGE", WorkDir);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_PASSWORD", RuntimePassword);
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_BACKUP_EVIDENCE", BackupDir);
            UseRuntimeDatabase(SchoolDbName);
        }

        public void UseRuntimeDatabase(string database)
        {
            string runtimeCs = new NpgsqlConnectionStringBuilder(_adminCs)
            {
                Database = database,
                Username = RuntimeRole,
                Password = RuntimePassword,
                Pooling = false,
            }.ConnectionString;
            Environment.SetEnvironmentVariable("PENCIL2_SCHOOL_RUNTIME_CS", runtimeCs);
        }

        public void WriteBackup(Guid tenantId)
        {
            string head = SchoolReadinessVerifier.CompiledMigrationIds.Order(StringComparer.Ordinal).Last();
            SchoolBackupEvidenceFixture.WriteDirectoryEvidence(
                BackupDir, tenantId, SchoolDbName, head, snapshotAtUtc: DateTimeOffset.UtcNow.AddMinutes(-2));
        }

        public async Task CreatePopulatedForeignDatabaseAsync()
        {
            await MigratorPostgresSql.ExecuteAsync(_adminCs, $"""
                CREATE DATABASE "{ForeignDbName}" OWNER "{AdminUser}" TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C';
                """);
            string foreignCs = new NpgsqlConnectionStringBuilder(_adminCs)
            {
                Database = ForeignDbName,
                Username = AdminUser,
                Pooling = false,
            }.ConnectionString;
            await MigratorPostgresSql.ExecuteAsync(foreignCs, """
                CREATE TABLE public.kept (id integer);
                INSERT INTO public.kept (id) VALUES (1);
                """);
        }

        public Task<long> CountDatabasesAsync(string name) =>
            MigratorPostgresSql.ScalarAsync<long>(_adminCs, $"SELECT count(*) FROM pg_database WHERE datname = '{name}';");

        public Task<long> CountTenantsAsync(Guid tenantId) =>
            MigratorPostgresSql.ScalarAsync<long>(OperatorRegistryCs, $"SELECT count(*) FROM registry.tenants WHERE tenant_id = '{tenantId}';");

        public Task<string> ReadStatusAsync(Guid tenantId) =>
            MigratorPostgresSql.ScalarAsync<string>(OperatorRegistryCs, $"SELECT status FROM registry.tenants WHERE tenant_id = '{tenantId}';");

        public Task<long> CountSucceededStepsAsync(Guid tenantId, string step) =>
            MigratorPostgresSql.ScalarAsync<long>(
                OperatorRegistryCs,
                $"SELECT count(*) FROM registry.provisioning_steps WHERE tenant_id = '{tenantId}' AND step_key = '{step}' AND state = 'Succeeded';");

        public Task<long> CountDocumentNamesAsync() =>
            MigratorPostgresSql.ScalarAsync<long>(
                new NpgsqlConnectionStringBuilder(_adminCs) { Database = SchoolDbName, Username = AdminUser, Pooling = false }.ConnectionString,
                "SELECT count(*) FROM public.school_identity WHERE key = 'school_name';");

        public Task<long> CountUsersAsync()
        {
            string schoolCs = new NpgsqlConnectionStringBuilder(_adminCs)
            {
                Database = SchoolDbName,
                Username = AdminUser,
                Pooling = false,
            }.ConnectionString;
            return MigratorPostgresSql.ScalarAsync<long>(schoolCs, "SELECT count(*) FROM public.users;");
        }

        public Task<string> ReadOfficialCodeAsync()
        {
            string schoolCs = new NpgsqlConnectionStringBuilder(_adminCs)
            {
                Database = SchoolDbName,
                Username = AdminUser,
                Pooling = false,
            }.ConnectionString;
            return MigratorPostgresSql.ScalarAsync<string>(schoolCs, "SELECT value FROM public.school_identity WHERE key = 'school_code';");
        }

        public Task<string> ReadInvitationStatusAsync(Guid invitationId) =>
            MigratorPostgresSql.ScalarAsync<string>(
                OperatorRegistryCs,
                $"SELECT status FROM registry.invitations WHERE invitation_id = '{invitationId}';");

        public Task<string> ReadAuditTextAsync() =>
            MigratorPostgresSql.ScalarAsync<string>(
                OperatorRegistryCs,
                "SELECT coalesce(string_agg(action || reason || coalesce(error_code, ''), '|'), '') FROM registry.audit_events;");

        public Task<long> CountForeignRowsAsync()
        {
            string foreignCs = new NpgsqlConnectionStringBuilder(_adminCs)
            {
                Database = ForeignDbName,
                Username = AdminUser,
                Pooling = false,
            }.ConnectionString;
            return MigratorPostgresSql.ScalarAsync<long>(foreignCs, "SELECT count(*) FROM public.kept;");
        }

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            await TryAsync($"DROP DATABASE IF EXISTS \"{SchoolDbName}\" WITH (FORCE)");
            await TryAsync($"DROP DATABASE IF EXISTS \"{UnusedDbName}\" WITH (FORCE)");
            await TryAsync($"DROP DATABASE IF EXISTS \"{ForeignDbName}\" WITH (FORCE)");
            await TryAsync($"DROP DATABASE IF EXISTS \"{_registryDb}\" WITH (FORCE)");
            await TryAsync($"REVOKE \"{OwnerRole}\" FROM \"{AdminUser}\"");
            await TryAsync($"DROP ROLE IF EXISTS \"{RuntimeRole}\"");
            await TryAsync($"DROP ROLE IF EXISTS \"{OwnerRole}\"");
            await TryAsync($"DROP ROLE IF EXISTS \"{_operatorRole}\"");
            if (Directory.Exists(WorkDir))
            {
                Directory.Delete(WorkDir, recursive: true);
            }
        }

        private async Task TryAsync(string sql)
        {
            try
            {
                await MigratorPostgresSql.ExecuteAsync(_adminCs, sql);
            }
            catch (PostgresException)
            {
            }
        }
    }
}
