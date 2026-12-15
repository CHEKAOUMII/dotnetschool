using System.Globalization;
using System.Text.Json;
using Npgsql;
using Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;
using Pencil2.Migrator.Schools.Invitations;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Stage-07 <c>director-provision</c> CLI wiring tests: usage and disabled
/// paths refuse before any environment read or database write, a missing
/// tenant connection parks the approved request in
/// <c>WaitingForCredential</c>, and the real
/// <see cref="DirectorPreprovisionedTenantAdapter"/> plus
/// <see cref="DirectorSchoolProvisioner"/> issue a fingerprint-only invitation
/// only after registry-route and tenant-identity proof. New codes are asserted
/// to appear solely in the exclusive protected delivery file, never in stdout
/// or stderr, and the registry tenant is never activated by this command.
/// Live PostgreSQL tests use disposable synthetic databases through
/// <see cref="MigratorPostgresDatabase"/> and return without asserting when no
/// test server is configured (failing explicitly when tests are required).
/// </summary>
public sealed class DirectorLicenseProvisionCommandTests
{
    private static readonly string[] TestCycles = ["Secondary"];
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
    private const string ClusterId = "synthetic-cluster";
    private const string TenantEnvironmentVariable = "SYNTHETIC_TENANT_CS";
    private const string SentinelSecret = "SENTINEL-SECRET-DO-NOT-PRINT";
    private const string TenantConnectionSentinel = "Host=127.0.0.1;Database=unused;Username=synthetic;Password=synthetic-password";

    [Fact]
    public async Task HelpReturnsUsageOnStdout()
    {
        (int exit, string stdout, string stderr) = await RunCommandAsync(["--help"], name => null);

        Assert.Equal(0, exit);
        Assert.Contains("director-provision --school-request", stdout, StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr);
    }

    [Fact]
    public async Task MissingExecuteOrStatusIsUsageErrorAndReadsNoEnvironment()
    {
        int environmentReads = 0;
        string[] args = ["--school-request", Guid.NewGuid().ToString("D")];

        (int exit, string stdout, string stderr) = await RunCommandAsync(
            args,
            name =>
            {
                environmentReads++;
                return SentinelSecret;
            });

        Assert.Equal(2, exit);
        Assert.Equal(0, environmentReads);
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("nothing is provisioned without --execute", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(SentinelSecret, stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidArgumentsAreUsageErrors()
    {
        string directory = CreateTempDirectory();
        try
        {
            string requestId = Guid.NewGuid().ToString("D");
            string[][] cases =
            [
                ["--school-request", "not-a-guid", "--execute", "--delivery-dir", directory],
                ["--school-request", Guid.Empty.ToString("D"), "--status"],
                ["--school-request", requestId, "--execute", "--delivery-dir", directory, "--lifetime-hours", "0"],
                ["--school-request", requestId, "--execute", "--delivery-dir", directory, "--lifetime-hours", "721"],
                ["--school-request", requestId, "--execute", "--delivery-dir", directory, "--credential-version", "0"],
                ["--school-request", requestId, "--execute", "--delivery-dir", directory, "--database", "Bad-Name"],
                ["--school-request", requestId, "--execute", "--delivery-dir", directory, "--bogus"],
                ["--school-request", requestId, "--status", "--execute", "--delivery-dir", directory],
                ["--school-request", requestId, "--execute"],
                ["--school-request", requestId, "--school-request", requestId, "--status"],
                ["--school-request", requestId, "--execute", "--delivery-dir", Path.Combine(directory, "missing")],
                ["--school-request", requestId, "--status", "--reissue"],
            ];

            foreach (string[] args in cases)
            {
                (int exit, string stdout, string stderr) = await RunCommandAsync(args, _ => SentinelSecret);

                Assert.Equal(2, exit);
                Assert.Equal(string.Empty, stdout);
                Assert.DoesNotContain(SentinelSecret, stdout + stderr, StringComparison.Ordinal);
            }
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task StatusWithoutRegistryConnectionIsRefusedSecretFree()
    {
        string[] args = ["--school-request", Guid.NewGuid().ToString("D"), "--status"];

        (int missingExit, string missingStdout, string missingStderr) =
            await RunCommandAsync(args, _ => null);
        Assert.Equal(2, missingExit);
        Assert.Equal(string.Empty, missingStdout);
        Assert.Contains(DirectorProvisionCommand.RegistryConnectionMissingCode, missingStderr, StringComparison.Ordinal);

        (int malformedExit, string malformedStdout, string malformedStderr) =
            await RunCommandAsync(args, _ => "Host=broken " + SentinelSecret);
        Assert.NotEqual(0, malformedExit);
        Assert.DoesNotContain(SentinelSecret, malformedStdout + malformedStderr, StringComparison.Ordinal);
    }

    [Fact]
    public void DeliveryWritesExclusiveProtectedFileOnceAndRedacts()
    {
        string directory = CreateTempDirectory();
        try
        {
            Guid tenantId = Guid.NewGuid();
            Guid invitationId = Guid.NewGuid();
            const string code = "SYNTHETIC-CODE-VALUE-0123456789abcd";
            var result = new DirectorSchoolProvisioningResult(
                Guid.NewGuid(), Guid.NewGuid(), tenantId,
                DirectorProvisioningStatuses.InvitationReady, DirectorProvisioningSteps.IssueInvitation,
                invitationId, code, T0.AddHours(72), null);

            DirectorCodeDeliveryReceipt receipt =
                DirectorInvitationCodeDelivery.DeliverOnce(directory, result);

            Assert.Equal(DirectorInvitationCodeDelivery.ChannelKind, receipt.ChannelKind);
            Assert.EndsWith(".director-invitation", receipt.DeliveryFileName, StringComparison.Ordinal);
            Assert.Equal(code, File.ReadAllText(Path.Combine(directory, receipt.DeliveryFileName)));
            Assert.DoesNotContain(code, receipt.ToString(), StringComparison.Ordinal);

            DirectorProvisioningException refused = Assert.Throws<DirectorProvisioningException>(
                () => DirectorInvitationCodeDelivery.DeliverOnce(directory, result));
            Assert.Equal(DirectorInvitationCodeDelivery.DeliveryUnavailableCode, refused.ErrorCode);
        }
        finally
        {
            DeleteTempDirectory(directory);
        }
    }

    [Fact]
    public async Task ExecuteHappyPathDeliversCodeOnlyToProtectedFileAndNeverActivates()
    {
        await using MigratorPostgresDatabase? registryDb = await TryCreateLabDatabaseAsync();
        if (registryDb is null)
        {
            return;
        }

        await using MigratorPostgresDatabase? tenantDb = await TryCreateLabDatabaseAsync();
        if (tenantDb is null)
        {
            return;
        }

        string deliveryDirectory = CreateTempDirectory();
        try
        {
            await ApplyRegistrySchemaAsync(registryDb);
            string schoolCode = NewSchoolCode();
            (Guid directorId, Guid requestId) = await SeedDirectorRequestAsync(registryDb, schoolCode);
            Guid tenantId = Guid.NewGuid();
            string credentialRef = "school/" + tenantId.ToString("N") + "/runtime";
            await SeedRegistryRouteAsync(
                registryDb, tenantId, schoolCode, tenantDb.DatabaseName, credentialRef);
            await SeedTenantIdentityAsync(tenantDb, tenantId, schoolCode);

            var environment = new Dictionary<string, string?>
            {
                [DirectorProvisionCommand.DefaultRegistryEnvironmentVariable] = registryDb.ConnectionString,
                [TenantEnvironmentVariable] = tenantDb.ConnectionString,
            };
            string[] args =
            [
                "--school-request", requestId.ToString("D"),
                "--tenant", tenantId.ToString("D"),
                "--execute",
                "--cluster", ClusterId,
                "--database", tenantDb.DatabaseName,
                "--credential-ref", credentialRef,
                "--tenant-postgres-env", TenantEnvironmentVariable,
                "--delivery-dir", deliveryDirectory,
                "--lifetime-hours", "24",
            ];

            (int exit, string stdout, string stderr) = await RunCommandAsync(
                args, name => environment.TryGetValue(name, out string? value) ? value : null);

            Assert.Equal(0, exit);
            Assert.Equal(string.Empty, stderr);
            using JsonDocument document = JsonDocument.Parse(stdout);
            JsonElement root = document.RootElement;
            Assert.Equal(DirectorProvisioningStatuses.InvitationReady, root.GetProperty("status").GetString());
            Assert.True(root.GetProperty("codeDelivered").GetBoolean());
            string deliveryFileName = root.GetProperty("deliveryFileName").GetString()!;
            Guid invitationId = root.GetProperty("invitationId").GetGuid();
            Assert.Equal(tenantId, root.GetProperty("tenantId").GetGuid());

            string code = await File.ReadAllTextAsync(Path.Combine(deliveryDirectory, deliveryFileName));
            Assert.Equal(43, code.Length);
            Assert.DoesNotContain(code, stdout, StringComparison.Ordinal);
            Assert.DoesNotContain(code, stderr, StringComparison.Ordinal);

            string fingerprint = (await ScalarStringAsync(registryDb,
                "SELECT code_fingerprint FROM director.invitations WHERE id = @id",
                ("id", invitationId)))!;
            Assert.True(IsolatedInvitationTokenFingerprint.MatchesToken(code, fingerprint));
            Assert.Equal(directorId.ToString("D"), await ScalarStringAsync(registryDb,
                "SELECT expected_director_id::text FROM director.invitations WHERE id = @id",
                ("id", invitationId)));
            Assert.Equal("AwaitingActivation", await ScalarStringAsync(registryDb,
                "SELECT status FROM registry.tenants WHERE tenant_id = @id", ("id", tenantId)));
            Assert.Equal("InvitationReady", await ScalarStringAsync(registryDb,
                "SELECT status FROM director.school_requests WHERE id = @id", ("id", requestId)));

            // A replay without --reissue reuses the invitation and delivers nothing new.
            (int replayExit, string replayStdout, _) = await RunCommandAsync(
                args, name => environment.TryGetValue(name, out string? value) ? value : null);
            Assert.Equal(0, replayExit);
            using JsonDocument replayDocument = JsonDocument.Parse(replayStdout);
            Assert.False(replayDocument.RootElement.GetProperty("codeDelivered").GetBoolean());
            Assert.Equal(invitationId, replayDocument.RootElement.GetProperty("invitationId").GetGuid());
            Assert.Single(Directory.GetFiles(deliveryDirectory));
        }
        finally
        {
            DeleteTempDirectory(deliveryDirectory);
        }
    }

    [Fact]
    public async Task TenantIdentityMismatchIssuesNoInvitationAndDeliversNothing()
    {
        await using MigratorPostgresDatabase? registryDb = await TryCreateLabDatabaseAsync();
        if (registryDb is null)
        {
            return;
        }

        await using MigratorPostgresDatabase? tenantDb = await TryCreateLabDatabaseAsync();
        if (tenantDb is null)
        {
            return;
        }

        string deliveryDirectory = CreateTempDirectory();
        try
        {
            await ApplyRegistrySchemaAsync(registryDb);
            string schoolCode = NewSchoolCode();
            (_, Guid requestId) = await SeedDirectorRequestAsync(registryDb, schoolCode);
            Guid tenantId = Guid.NewGuid();
            string credentialRef = "school/" + tenantId.ToString("N") + "/runtime";
            await SeedRegistryRouteAsync(
                registryDb, tenantId, schoolCode, tenantDb.DatabaseName, credentialRef);
            // The pre-provisioned database belongs to a different tenant.
            await SeedTenantIdentityAsync(tenantDb, Guid.NewGuid(), schoolCode);

            var environment = new Dictionary<string, string?>
            {
                [DirectorProvisionCommand.DefaultRegistryEnvironmentVariable] = registryDb.ConnectionString,
                [TenantEnvironmentVariable] = tenantDb.ConnectionString,
            };
            string[] args =
            [
                "--school-request", requestId.ToString("D"),
                "--tenant", tenantId.ToString("D"),
                "--execute",
                "--cluster", ClusterId,
                "--database", tenantDb.DatabaseName,
                "--credential-ref", credentialRef,
                "--tenant-postgres-env", TenantEnvironmentVariable,
                "--delivery-dir", deliveryDirectory,
            ];

            (int exit, string stdout, string stderr) = await RunCommandAsync(
                args, name => environment.TryGetValue(name, out string? value) ? value : null);

            Assert.Equal(1, exit);
            Assert.Equal(string.Empty, stdout);
            Assert.Contains(DirectorProvisioningErrorCodes.StepFailed, stderr, StringComparison.Ordinal);
            Assert.Equal(0L, await ScalarLongAsync(registryDb,
                "SELECT count(*) FROM director.invitations WHERE school_request_id = @id", ("id", requestId)));
            Assert.Empty(Directory.GetFiles(deliveryDirectory));
            Assert.Equal("Provisioning", await ScalarStringAsync(registryDb,
                "SELECT status FROM director.school_requests WHERE id = @id", ("id", requestId)));
            Assert.Equal("AwaitingActivation", await ScalarStringAsync(registryDb,
                "SELECT status FROM registry.tenants WHERE tenant_id = @id", ("id", tenantId)));
        }
        finally
        {
            DeleteTempDirectory(deliveryDirectory);
        }
    }

    [Fact]
    public async Task AbsentTenantConnectionParksWaitingForCredentialWithoutInvitation()
    {
        await using MigratorPostgresDatabase? registryDb = await TryCreateLabDatabaseAsync();
        if (registryDb is null)
        {
            return;
        }

        string deliveryDirectory = CreateTempDirectory();
        try
        {
            await ApplyRegistrySchemaAsync(registryDb);
            string schoolCode = NewSchoolCode();
            (_, Guid requestId) = await SeedDirectorRequestAsync(registryDb, schoolCode);
            Guid tenantId = Guid.NewGuid();
            string[] args =
            [
                "--school-request", requestId.ToString("D"),
                "--tenant", tenantId.ToString("D"),
                "--execute",
                "--cluster", ClusterId,
                "--database", "pencil2_dlcmd_school",
                "--credential-ref", "school/" + tenantId.ToString("N") + "/runtime",
                "--tenant-postgres-env", TenantEnvironmentVariable,
                "--delivery-dir", deliveryDirectory,
            ];

            // The tenant variable is named but never populated: disabled, parked, no guess.
            (int exit, string stdout, string stderr) = await RunCommandAsync(
                args,
                name => string.Equals(name, DirectorProvisionCommand.DefaultRegistryEnvironmentVariable, StringComparison.Ordinal)
                    ? registryDb.ConnectionString
                    : null);

            Assert.Equal(1, exit);
            Assert.Equal(string.Empty, stderr);
            using JsonDocument document = JsonDocument.Parse(stdout);
            Assert.Equal(
                DirectorProvisioningStatuses.WaitingForCredential,
                document.RootElement.GetProperty("status").GetString());
            Assert.False(document.RootElement.GetProperty("codeDelivered").GetBoolean());
            Assert.Equal(0L, await ScalarLongAsync(registryDb,
                "SELECT count(*) FROM director.invitations WHERE school_request_id = @id", ("id", requestId)));
            Assert.Equal("WaitingForCredential", await ScalarStringAsync(registryDb,
                "SELECT status FROM director.school_requests WHERE id = @id", ("id", requestId)));
            Assert.Empty(Directory.GetFiles(deliveryDirectory));
        }
        finally
        {
            DeleteTempDirectory(deliveryDirectory);
        }
    }

    [Fact]
    public async Task AdapterRejectsRegistryRouteAndCredentialVersionMismatch()
    {
        await using MigratorPostgresDatabase? registryDb = await TryCreateLabDatabaseAsync();
        if (registryDb is null)
        {
            return;
        }

        await using MigratorPostgresDatabase? tenantDb = await TryCreateLabDatabaseAsync();
        if (tenantDb is null)
        {
            return;
        }

        await ApplyRegistrySchemaAsync(registryDb);
        string schoolCode = NewSchoolCode();
        Guid tenantId = Guid.NewGuid();
        string credentialRef = "school/" + tenantId.ToString("N") + "/runtime";
        await SeedRegistryRouteAsync(
            registryDb, tenantId, schoolCode, "pencil2_other_school", credentialRef);
        await SeedTenantIdentityAsync(tenantDb, tenantId, schoolCode);

        await using NpgsqlDataSource registry = NpgsqlDataSource.Create(registryDb.ConnectionString);
        var context = new DirectorTenantProvisioningContext(
            tenantId, Guid.NewGuid(), schoolCode, ClusterId, tenantDb.DatabaseName, credentialRef);
        var adapter = new DirectorPreprovisionedTenantAdapter(registry, _ => tenantDb.ConnectionString);

        DirectorProvisioningException mismatched = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => adapter.EnsureTenantDatabaseAsync(context));
        Assert.Equal(DirectorPreprovisionedTenantAdapter.RegistryRouteMismatchCode, mismatched.ErrorCode);
        Assert.False(await adapter.VerifyTenantDatabaseIdentityAsync(context));

        // Correct the routed database, then pin a credential version the route does not carry.
        await ExecuteAsync(registryDb,
            "UPDATE registry.tenants SET database_name = @database WHERE tenant_id = @id",
            ("database", tenantDb.DatabaseName), ("id", tenantId));
        var versionPinned = new DirectorPreprovisionedTenantAdapter(
            registry, _ => tenantDb.ConnectionString, expectedCredentialVersion: 99);
        DirectorProvisioningException versionMismatch = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => versionPinned.EnsureTenantDatabaseAsync(context));
        Assert.Equal(DirectorPreprovisionedTenantAdapter.RegistryRouteMismatchCode, versionMismatch.ErrorCode);
        Assert.False(await versionPinned.VerifyTenantDatabaseIdentityAsync(context));

        // With an unpinned adapter the same destination now verifies.
        Assert.True(await adapter.VerifyTenantDatabaseIdentityAsync(context));
    }

    [Fact]
    public async Task NoExecuteWritesNoProvisioningOperation()
    {
        await using MigratorPostgresDatabase? registryDb = await TryCreateLabDatabaseAsync();
        if (registryDb is null)
        {
            return;
        }

        string deliveryDirectory = CreateTempDirectory();
        try
        {
            await ApplyRegistrySchemaAsync(registryDb);
            string schoolCode = NewSchoolCode();
            (_, Guid requestId) = await SeedDirectorRequestAsync(registryDb, schoolCode);

            int environmentReads = 0;
            string[] args =
            [
                "--school-request", requestId.ToString("D"),
                "--tenant-postgres-env", TenantEnvironmentVariable,
                "--delivery-dir", deliveryDirectory,
            ];
            (int exit, string stdout, string stderr) = await RunCommandAsync(
                args,
                name =>
                {
                    environmentReads++;
                    return string.Equals(name, DirectorProvisionCommand.DefaultRegistryEnvironmentVariable, StringComparison.Ordinal)
                        ? registryDb.ConnectionString
                        : TenantConnectionSentinel;
                });

            Assert.Equal(2, exit);
            Assert.Equal(0, environmentReads);
            Assert.Equal(string.Empty, stdout);
            Assert.Contains("nothing is provisioned without --execute", stderr, StringComparison.Ordinal);
            Assert.Equal(0L, await ScalarLongAsync(registryDb,
                "SELECT count(*) FROM director.provisioning_operations"));
        }
        finally
        {
            DeleteTempDirectory(deliveryDirectory);
        }
    }

    private static async Task<MigratorPostgresDatabase?> TryCreateLabDatabaseAsync()
    {
        // The shared Migrator lab helper reads PENCIL2_TEST_POSTGRES_CS; the
        // documented disposable PG19 lab fixture may instead provide
        // PENCIL2_TEST_POSTGRES19_CS. Accept either, never a daily server.
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(MigratorPostgresDatabase.ConnectionStringEnv)))
        {
            string? pg19 = Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES19_CS");
            if (!string.IsNullOrWhiteSpace(pg19))
            {
                Environment.SetEnvironmentVariable(MigratorPostgresDatabase.ConnectionStringEnv, pg19);
            }
        }

        return await MigratorPostgresDatabase.TryCreateAsync();
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunCommandAsync(
        string[] args, Func<string, string?> environmentReader)
    {
        var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var stderr = new StringWriter(CultureInfo.InvariantCulture);
        int exit = await DirectorProvisionCommand.RunAsync(
            args, stdout, stderr, environmentReader, new TestClock(T0));
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static string NewSchoolCode() =>
        "DLCMD-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "pencil2_dlcmd_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup of a synthetic delivery directory.
        }
    }

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static async Task ApplyRegistrySchemaAsync(MigratorPostgresDatabase database)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            CoreDdl + ReadProvisioningSql() + RegistryDdl, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(Guid DirectorId, Guid RequestId)> SeedDirectorRequestAsync(
        MigratorPostgresDatabase database, string schoolCode)
    {
        Guid directorId = Guid.NewGuid();
        Guid requestId = Guid.NewGuid();
        await ExecuteAsync(database, """
            INSERT INTO director.accounts
                (id, full_name, contact, verified_at, password_hash, status)
            VALUES (@id, 'Synthetic Director', @contact, @verified_at, 'synthetic-hash', 'Active')
            """,
            ("id", directorId),
            ("contact", "dlcmd-" + directorId.ToString("N") + "@example.invalid"),
            ("verified_at", T0.AddDays(-1)));
        await ExecuteAsync(database, """
            INSERT INTO director.school_requests
                (id, director_id, tenant_id, kind, school_code, school_name, academy,
                 directorate, commune, cycles, status, revision)
            VALUES
                (@id, @director_id, NULL, 'NewSchool', @school_code, 'DLCMD School', 'Academy',
                 'Directorate', 'Commune', @cycles, 'Approved', 1)
            """,
            ("id", requestId),
            ("director_id", directorId),
            ("school_code", schoolCode),
            ("cycles", new NpgsqlParameter("cycles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = TestCycles,
            }));
        return (directorId, requestId);
    }

    private static async Task SeedRegistryRouteAsync(
        MigratorPostgresDatabase database,
        Guid tenantId,
        string schoolCode,
        string databaseName,
        string credentialRef,
        string status = "AwaitingActivation")
    {
        await ExecuteAsync(database, """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, school_code_normalized,
                 display_name, status, cluster_id, database_name, credential_ref, credential_version)
            VALUES
                (@tenant_id, @login_code, 'Production', @school_code,
                 'DLCMD School', @status, @cluster_id, @database_name, @credential_ref, 1)
            """,
            ("tenant_id", tenantId),
            ("login_code", "DLCMD-" + tenantId.ToString("N")[..8].ToUpperInvariant()),
            ("school_code", schoolCode.ToUpperInvariant()),
            ("status", status),
            ("cluster_id", ClusterId),
            ("database_name", databaseName),
            ("credential_ref", credentialRef));
    }

    private static async Task SeedTenantIdentityAsync(
        MigratorPostgresDatabase database, Guid tenantId, string schoolCode)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            CREATE SCHEMA school_identity;
            CREATE TABLE school_identity.identity (tenant_id uuid NOT NULL);
            CREATE TABLE public.school_identity (key text PRIMARY KEY, value text NOT NULL);
            """, connection);
        await command.ExecuteNonQueryAsync();
        await ExecuteAsync(database,
            "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id)",
            ("tenant_id", tenantId));
        await ExecuteAsync(database,
            "INSERT INTO public.school_identity (key, value) VALUES ('school_code', @school_code)",
            ("school_code", schoolCode));
    }

    private static async Task ExecuteAsync(
        MigratorPostgresDatabase database, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        AddParameters(command, parameters);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string?> ScalarStringAsync(
        MigratorPostgresDatabase database, string sql, params (string Name, object? Value)[] parameters) =>
        await ScalarAsync(database, sql, parameters) as string;

    private static async Task<long> ScalarLongAsync(
        MigratorPostgresDatabase database, string sql, params (string Name, object? Value)[] parameters) =>
        Convert.ToInt64(await ScalarAsync(database, sql, parameters), CultureInfo.InvariantCulture);

    private static async Task<object?> ScalarAsync(
        MigratorPostgresDatabase database, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        AddParameters(command, parameters);
        return await command.ExecuteScalarAsync();
    }

    private static void AddParameters(
        NpgsqlCommand command, IEnumerable<(string Name, object? Value)> parameters)
    {
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.Add(value is NpgsqlParameter parameter
                ? parameter
                : new NpgsqlParameter(name, value ?? DBNull.Value));
        }
    }

    private static string ReadProvisioningSql()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName, "dotnet/src/Pencil2.Server/DirectorLicensing/Provisioning/Provisioning.sql");
            if (File.Exists(candidate))
            {
                return File.ReadAllText(candidate);
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Provisioning.sql was not found above the test output directory.");
    }

    // Minimal core tables used by unit 07, mirroring Schema/00-core.sql.
    private const string CoreDdl = """
        CREATE SCHEMA IF NOT EXISTS director;
        CREATE TABLE IF NOT EXISTS director.accounts (
            id uuid PRIMARY KEY, full_name text NOT NULL, contact text NOT NULL UNIQUE,
            verified_at timestamptz, password_hash text NOT NULL,
            security_version bigint NOT NULL DEFAULT 1,
            status text NOT NULL DEFAULT 'Pending',
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.school_requests (
            id uuid PRIMARY KEY,
            director_id uuid NOT NULL REFERENCES director.accounts(id),
            tenant_id uuid, kind text NOT NULL, school_code text NOT NULL,
            school_name text NOT NULL, academy text NOT NULL, directorate text NOT NULL,
            commune text, cycles text[] NOT NULL, status text NOT NULL,
            revision bigint NOT NULL DEFAULT 1, message text,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.school_profiles (
            tenant_id uuid PRIMARY KEY, school_code text NOT NULL UNIQUE,
            school_name text NOT NULL, academy text NOT NULL, directorate text NOT NULL,
            commune text, cycles text[] NOT NULL,
            created_at timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS director.assignments (
            id uuid PRIMARY KEY,
            director_id uuid NOT NULL REFERENCES director.accounts(id),
            tenant_id uuid NOT NULL, local_user_id bigint, status text NOT NULL,
            version bigint NOT NULL DEFAULT 1, starts_at timestamptz, ends_at timestamptz,
            CHECK (ends_at IS NULL OR starts_at IS NULL OR ends_at >= starts_at));
        CREATE TABLE IF NOT EXISTS director.events (
            id uuid PRIMARY KEY, actor_id uuid NOT NULL, resource_id uuid NOT NULL,
            kind text NOT NULL, occurred_at timestamptz NOT NULL DEFAULT now());

        """;

    // Minimal registry route surface, mirroring registry.tenants + registry.routing.
    private const string RegistryDdl = """
        CREATE SCHEMA IF NOT EXISTS registry;
        CREATE TABLE IF NOT EXISTS registry.tenants (
            tenant_id uuid PRIMARY KEY,
            login_code_normalized text NOT NULL,
            tenant_kind text NOT NULL,
            school_code_normalized text NULL,
            display_name text NOT NULL,
            status text NOT NULL,
            cluster_id text NOT NULL,
            database_name text NOT NULL,
            credential_ref text NOT NULL,
            credential_version bigint NOT NULL DEFAULT 1,
            revision bigint NOT NULL DEFAULT 1,
            access_generation bigint NOT NULL DEFAULT 1);
        CREATE OR REPLACE VIEW registry.routing AS
        SELECT tenant_id, login_code_normalized, status, cluster_id, database_name,
               credential_ref, credential_version, revision, access_generation,
               tenant_kind, school_code_normalized
        FROM registry.tenants;

        """;
}
