using System.Globalization;
using System.Net;
using Npgsql;
using Pencil2.Migrator.Schools.DirectorLicenses.Provisioning;
using Pencil2.Migrator.Schools.Invitations;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Unit 07 trusted provisioner tests (V09/V10 in part) against a disposable
/// PostgreSQL 19 database: an Approved new-school request is provisioned
/// resumably (profile reserved, tenant ensured once, identity verified,
/// fingerprint-only invitation bound to the verified director), parks in
/// WaitingForCredential without a trusted credential reference, issues no
/// invitation on identity mismatch or unverified director, and resumes
/// after an interruption past tenant creation with the same operation.
/// When no loopback test server is configured the live tests return without
/// asserting; with PENCIL2_REQUIRE_POSTGRES_TESTS=1 they fail explicitly.
/// Synthetic data only; no connection value is ever printed.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class DirectorLicense07ProvisionerTests
{
    private static readonly string[] TestCycles = ["Secondary"];
    private static readonly DateTimeOffset T0 = new(2026, 12, 15, 8, 0, 0, TimeSpan.Zero);
    private const string ClusterId = "synthetic-cluster";
    private const string DatabaseName = "pencil2_dl07_school";
    private const string CredentialRef = "synthetic-credential-ref";

    [Fact]
    public async Task HappyPathIssuesFingerprintOnlyInvitationBoundToVerifiedDirector()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (Guid directorId, Guid requestId, string schoolCode) = await lab.SeedRequestAsync();
        var tenant = new FakeTenantProvisioner();
        var provisioner = new DirectorSchoolProvisioner(lab.DataSource, new TestClock(T0), tenant);

        DirectorSchoolProvisioningResult result = await provisioner.ProvisionAsync(Request(requestId));

        Assert.Equal(DirectorProvisioningStatuses.InvitationReady, result.Status);
        Assert.NotNull(result.PlaintextCode);
        Assert.Equal(43, result.PlaintextCode!.Length);
        Assert.NotEqual(Guid.Empty, result.TenantId);
        Assert.Equal(1, tenant.EnsureCalls);
        Assert.Equal(1, tenant.VerifyCalls);
        Assert.Equal(result.TenantId, tenant.Contexts[0].TenantId);
        Assert.Equal(DatabaseName, tenant.Contexts[0].DatabaseName);
        Assert.Equal(CredentialRef, tenant.Contexts[0].CredentialRef);

        Assert.Equal("InvitationReady", await lab.ScalarStringAsync(
            "SELECT status FROM director.school_requests WHERE id = @id", ("id", requestId)));
        Assert.Equal(result.TenantId.ToString("D"), await lab.ScalarStringAsync(
            "SELECT tenant_id::text FROM director.school_requests WHERE id = @id", ("id", requestId)));
        Assert.Equal(schoolCode, await lab.ScalarStringAsync(
            "SELECT school_code FROM director.school_profiles WHERE tenant_id = @id", ("id", result.TenantId)));
        Assert.Equal("InvitationReady", await lab.ScalarStringAsync(
            "SELECT status FROM director.provisioning_operations WHERE school_request_id = @id", ("id", requestId)));
        Assert.Equal(4L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.provisioning_steps WHERE provisioning_operation_id = @id AND status = 'Succeeded'",
            ("id", result.OperationId)));

        string fingerprint = (await lab.ScalarStringAsync(
            "SELECT code_fingerprint FROM director.invitations WHERE id = @id", ("id", result.InvitationId!.Value)))!;
        Assert.True(IsolatedInvitationTokenFingerprint.IsStoredFingerprint(fingerprint));
        Assert.True(IsolatedInvitationTokenFingerprint.MatchesToken(result.PlaintextCode, fingerprint));
        Assert.Equal(directorId.ToString("D"), await lab.ScalarStringAsync(
            "SELECT expected_director_id::text FROM director.invitations WHERE id = @id",
            ("id", result.InvitationId.Value)));
        Assert.DoesNotContain(result.PlaintextCode, result.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(result.PlaintextCode, fingerprint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InterruptionAfterTenantCreationResumesWithoutEnsuringTwice()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (_, Guid requestId, _) = await lab.SeedRequestAsync();
        var tenant = new FakeTenantProvisioner();
        bool crashArmed = true;
        var crashing = new DirectorSchoolProvisioner(
            lab.DataSource, new TestClock(T0), tenant,
            stepCheckpoint: step =>
            {
                if (crashArmed && step == DirectorProvisioningSteps.EnsureTenantDatabase)
                {
                    throw new InvalidOperationException("simulated interruption after tenant creation");
                }
            });

        await Assert.ThrowsAsync<InvalidOperationException>(() => crashing.ProvisionAsync(Request(requestId)));
        Assert.Equal(1, tenant.EnsureCalls);
        DirectorSchoolProvisioningResult parked = await crashing.GetStatusAsync(requestId);
        Assert.Equal(DirectorProvisioningStatuses.Provisioning, parked.Status);

        crashArmed = false;
        DirectorSchoolProvisioningResult resumed = await crashing.ProvisionAsync(Request(requestId));

        Assert.Equal(DirectorProvisioningStatuses.InvitationReady, resumed.Status);
        Assert.Equal(parked.OperationId, resumed.OperationId);
        Assert.Equal(parked.TenantId, resumed.TenantId);
        Assert.Equal(1, tenant.EnsureCalls);
        Assert.Equal(1, tenant.VerifyCalls);
        Assert.NotNull(resumed.PlaintextCode);
    }

    [Fact]
    public async Task MissingCredentialParksWaitingForCredentialWithoutInvitationThenResumes()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (_, Guid requestId, _) = await lab.SeedRequestAsync();
        var tenant = new FakeTenantProvisioner();
        var provisioner = new DirectorSchoolProvisioner(lab.DataSource, new TestClock(T0), tenant);

        DirectorSchoolProvisioningResult waiting = await provisioner.ProvisionAsync(
            new DirectorSchoolProvisioningRequest
            {
                SchoolRequestId = requestId,
                ClusterId = ClusterId,
                DatabaseName = DatabaseName,
                CredentialRef = null,
            });

        Assert.Equal(DirectorProvisioningStatuses.WaitingForCredential, waiting.Status);
        Assert.Null(waiting.PlaintextCode);
        Assert.Null(waiting.InvitationId);
        Assert.Equal(0, tenant.EnsureCalls);
        Assert.Equal("WaitingForCredential", await lab.ScalarStringAsync(
            "SELECT status FROM director.school_requests WHERE id = @id", ("id", requestId)));
        Assert.Equal(0L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.invitations WHERE school_request_id = @id", ("id", requestId)));

        DirectorSchoolProvisioningResult resumed = await provisioner.ProvisionAsync(Request(requestId));

        Assert.Equal(waiting.OperationId, resumed.OperationId);
        Assert.Equal(DirectorProvisioningStatuses.InvitationReady, resumed.Status);
        Assert.NotNull(resumed.PlaintextCode);
        Assert.Equal(1, tenant.EnsureCalls);
    }

    [Fact]
    public async Task TenantIdentityMismatchIssuesNoInvitationAndResumesAfterCorrection()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (_, Guid requestId, _) = await lab.SeedRequestAsync();
        var tenant = new FakeTenantProvisioner { VerifyResult = false };
        var provisioner = new DirectorSchoolProvisioner(lab.DataSource, new TestClock(T0), tenant);

        DirectorProvisioningException ex = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request(requestId)));

        Assert.Equal(DirectorProvisioningErrorCodes.TenantIdentityMismatch, ex.ErrorCode);
        Assert.Equal(0L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.invitations WHERE school_request_id = @id", ("id", requestId)));
        Assert.Equal(DirectorProvisioningErrorCodes.TenantIdentityMismatch, await lab.ScalarStringAsync(
            "SELECT last_error_code FROM director.provisioning_steps WHERE step = 'VerifyTenantDatabaseIdentity' AND provisioning_operation_id = @id",
            ("id", (await provisioner.GetStatusAsync(requestId)).OperationId)));

        tenant.VerifyResult = true;
        DirectorSchoolProvisioningResult resumed = await provisioner.ProvisionAsync(Request(requestId));

        Assert.Equal(DirectorProvisioningStatuses.InvitationReady, resumed.Status);
        Assert.Equal(1, tenant.EnsureCalls);
        Assert.Equal(2, tenant.VerifyCalls);
    }

    [Fact]
    public async Task UnverifiedDirectorIssuesNoInvitationUntilAccountVerified()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (Guid directorId, Guid requestId, _) = await lab.SeedRequestAsync(verified: false);
        var tenant = new FakeTenantProvisioner();
        var provisioner = new DirectorSchoolProvisioner(lab.DataSource, new TestClock(T0), tenant);

        DirectorProvisioningException ex = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request(requestId)));

        Assert.Equal(DirectorProvisioningErrorCodes.DirectorNotVerified, ex.ErrorCode);
        Assert.Equal(0L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.invitations WHERE school_request_id = @id", ("id", requestId)));

        await lab.ExecuteAsync(
            "UPDATE director.accounts SET verified_at = @now, status = 'Active' WHERE id = @id",
            ("now", T0), ("id", directorId));
        DirectorSchoolProvisioningResult resumed = await provisioner.ProvisionAsync(Request(requestId));

        Assert.Equal(DirectorProvisioningStatuses.InvitationReady, resumed.Status);
        Assert.Equal(1, tenant.EnsureCalls);
    }

    [Fact]
    public async Task ResumeAfterIssuanceReusesInvitationReissueReplacesItOnce()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (_, Guid requestId, _) = await lab.SeedRequestAsync();
        var tenant = new FakeTenantProvisioner();
        var provisioner = new DirectorSchoolProvisioner(lab.DataSource, new TestClock(T0), tenant);

        DirectorSchoolProvisioningResult first = await provisioner.ProvisionAsync(Request(requestId));
        DirectorSchoolProvisioningResult replay = await provisioner.ProvisionAsync(Request(requestId));

        Assert.NotNull(first.PlaintextCode);
        Assert.Null(replay.PlaintextCode);
        Assert.Equal(first.InvitationId, replay.InvitationId);
        Assert.Equal(1L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.invitations WHERE school_request_id = @id AND status = 'Issued'",
            ("id", requestId)));

        DirectorSchoolProvisioningResult reissued = await provisioner.ProvisionAsync(
            new DirectorSchoolProvisioningRequest
            {
                SchoolRequestId = requestId,
                ClusterId = ClusterId,
                DatabaseName = DatabaseName,
                CredentialRef = CredentialRef,
                ReissueInvitation = true,
            });

        Assert.NotNull(reissued.PlaintextCode);
        Assert.NotEqual(first.PlaintextCode, reissued.PlaintextCode);
        Assert.NotEqual(first.InvitationId, reissued.InvitationId);
        Assert.Equal(1L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.invitations WHERE school_request_id = @id AND status = 'Issued'",
            ("id", requestId)));
        Assert.Equal("Superseded", await lab.ScalarStringAsync(
            "SELECT status FROM director.invitations WHERE id = @id", ("id", first.InvitationId!.Value)));
        Assert.Equal(1, tenant.EnsureCalls);
    }

    [Fact]
    public async Task PendingAndExistingKindRequestsAreRejectedBeforeAnyProvisioning()
    {
        await using Lab? lab = await Lab.TryCreateAsync();
        if (lab is null)
        {
            return;
        }

        (_, Guid pendingId, _) = await lab.SeedRequestAsync(status: "Pending");
        (_, Guid joinId, _) = await lab.SeedRequestAsync(kind: "JoinExisting");
        var tenant = new FakeTenantProvisioner();
        var provisioner = new DirectorSchoolProvisioner(lab.DataSource, new TestClock(T0), tenant);

        DirectorProvisioningException pending = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request(pendingId)));
        DirectorProvisioningException join = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => provisioner.ProvisionAsync(Request(joinId)));

        Assert.Equal(DirectorProvisioningErrorCodes.SchoolRequestNotApproved, pending.ErrorCode);
        Assert.Equal(DirectorProvisioningErrorCodes.NotNewSchool, join.ErrorCode);
        Assert.Equal(0, tenant.EnsureCalls);
        Assert.Equal(0L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.provisioning_operations"));
        Assert.Equal(0L, await lab.ScalarLongAsync(
            "SELECT count(*) FROM director.school_profiles"));
    }

    [Fact]
    public async Task InvalidRequestsThrowBeforeAnyDatabaseContact()
    {
        await using NpgsqlDataSource dataSource =
            NpgsqlDataSource.Create("Host=127.0.0.1;Port=5432;Database=unused_dl07;Username=synthetic;Password=synthetic-password");
        var provisioner = new DirectorSchoolProvisioner(dataSource, new TestClock(T0), new FakeTenantProvisioner());

        DirectorProvisioningException emptyId = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => provisioner.ProvisionAsync(new DirectorSchoolProvisioningRequest { SchoolRequestId = Guid.Empty }));
        DirectorProvisioningException badDb = await Assert.ThrowsAsync<DirectorProvisioningException>(
            () => provisioner.ProvisionAsync(new DirectorSchoolProvisioningRequest
            {
                SchoolRequestId = Guid.NewGuid(),
                ClusterId = ClusterId,
                DatabaseName = "Bad-Name",
                CredentialRef = CredentialRef,
            }));

        Assert.Equal(DirectorProvisioningErrorCodes.InvalidRequest, emptyId.ErrorCode);
        Assert.Equal(DirectorProvisioningErrorCodes.InvalidRequest, badDb.ErrorCode);

        var result = new DirectorSchoolProvisioningResult(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            DirectorProvisioningStatuses.InvitationReady, DirectorProvisioningSteps.IssueInvitation,
            Guid.NewGuid(), "PLAINTEXT-SECRET-VALUE", T0.AddDays(3), null);
        Assert.DoesNotContain("PLAINTEXT-SECRET-VALUE", result.ToString(), StringComparison.Ordinal);

        await using var closed = new NpgsqlConnection(
            "Host=127.0.0.1;Port=5432;Database=unused_dl07;Username=synthetic;Password=synthetic-password");
        await Assert.ThrowsAsync<ArgumentException>(() =>
            DirectorTenantIdentityVerifier.VerifyAsync(closed, Guid.NewGuid(), DatabaseName));
    }

    private static DirectorSchoolProvisioningRequest Request(Guid requestId) => new()
    {
        SchoolRequestId = requestId,
        ClusterId = ClusterId,
        DatabaseName = DatabaseName,
        CredentialRef = CredentialRef,
    };

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeTenantProvisioner : IDirectorTenantDatabaseProvisioner
    {
        public int EnsureCalls { get; private set; }
        public int VerifyCalls { get; private set; }
        public bool VerifyResult { get; set; } = true;
        public List<DirectorTenantProvisioningContext> Contexts { get; } = [];

        public Task EnsureTenantDatabaseAsync(DirectorTenantProvisioningContext context, CancellationToken ct = default)
        {
            EnsureCalls++;
            Contexts.Add(context);
            return Task.CompletedTask;
        }

        public Task<bool> VerifyTenantDatabaseIdentityAsync(
            DirectorTenantProvisioningContext context, CancellationToken ct = default)
        {
            VerifyCalls++;
            return Task.FromResult(VerifyResult);
        }
    }

    private sealed class Lab : IAsyncDisposable
    {
        private readonly string _maintenanceConnectionString;
        private readonly string _databaseName;
        private int _disposed;

        private Lab(string maintenanceConnectionString, string databaseName, NpgsqlDataSource dataSource)
        {
            _maintenanceConnectionString = maintenanceConnectionString;
            _databaseName = databaseName;
            DataSource = dataSource;
        }

        public NpgsqlDataSource DataSource { get; }

        public static async Task<Lab?> TryCreateAsync()
        {
            string? baseConnectionString =
                Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES19_CS")
                ?? Environment.GetEnvironmentVariable("PENCIL2_TEST_POSTGRES_CS");
            bool required = string.Equals(
                Environment.GetEnvironmentVariable("PENCIL2_REQUIRE_POSTGRES_TESTS")?.Trim(),
                "1", StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(baseConnectionString))
            {
                if (required)
                {
                    throw new InvalidOperationException(
                        "DL07 provisioner PostgreSQL tests are required but no test connection string is configured.");
                }

                return null;
            }

            if (!IsLoopback(baseConnectionString))
            {
                throw new InvalidOperationException("DL07 tests refuse non-loopback PostgreSQL hosts.");
            }

            var baseBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
            string maintenanceDatabase = string.IsNullOrWhiteSpace(baseBuilder.Database)
                ? "postgres"
                : baseBuilder.Database;
            string maintenance = new NpgsqlConnectionStringBuilder(baseConnectionString)
            {
                Database = maintenanceDatabase,
                Pooling = false,
            }.ConnectionString;
            string databaseName = "pencil2_dl07_" + Guid.NewGuid().ToString("N");

            await using (var connection = new NpgsqlConnection(maintenance))
            {
                await connection.OpenAsync();
                await using var version = new NpgsqlCommand(
                    "SELECT current_setting('server_version_num')::integer", connection);
                int major = Convert.ToInt32(
                    await version.ExecuteScalarAsync(), CultureInfo.InvariantCulture) / 10000;
                if (major != 19)
                {
                    throw new InvalidOperationException(
                        $"DL07 tests require PostgreSQL 19 (server major {major} reported).");
                }

                await using var create = new NpgsqlCommand(
                    $"CREATE DATABASE \"{databaseName}\" WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0",
                    connection);
                await create.ExecuteNonQueryAsync();
            }

            string labConnectionString = new NpgsqlConnectionStringBuilder(baseConnectionString)
            {
                Database = databaseName,
                Pooling = false,
            }.ConnectionString;
            NpgsqlDataSource dataSource = NpgsqlDataSource.Create(labConnectionString);
            var lab = new Lab(maintenance, databaseName, dataSource);
            try
            {
                await using NpgsqlConnection connection = await dataSource.OpenConnectionAsync();
                await using var command = new NpgsqlCommand(CoreDdl + ReadProvisioningSql(), connection);
                await command.ExecuteNonQueryAsync();
                return lab;
            }
            catch
            {
                await lab.DisposeAsync();
                throw;
            }
        }

        public async Task<(Guid DirectorId, Guid RequestId, string SchoolCode)> SeedRequestAsync(
            bool verified = true, string kind = "NewSchool", string status = "Approved")
        {
            Guid directorId = Guid.NewGuid();
            Guid requestId = Guid.NewGuid();
            string schoolCode = "DL07-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            await ExecuteAsync("""
                INSERT INTO director.accounts
                    (id, full_name, contact, verified_at, password_hash, status)
                VALUES (@id, 'Synthetic Director', @contact, @verified_at, 'synthetic-hash', @status)
                """,
                ("id", directorId),
                ("contact", "dl07-" + directorId.ToString("N") + "@example.invalid"),
                ("verified_at", verified ? T0.AddDays(-1) : null),
                ("status", verified ? "Active" : "Pending"));
            await ExecuteAsync("""
                INSERT INTO director.school_requests
                    (id, director_id, tenant_id, kind, school_code, school_name, academy,
                     directorate, commune, cycles, status, revision)
                VALUES
                    (@id, @director_id, NULL, @kind, @school_code, 'DL07 School', 'Academy',
                     'Directorate', 'Commune', @cycles, @status, 1)
                """,
                ("id", requestId), ("director_id", directorId), ("kind", kind),
                ("school_code", schoolCode), ("status", status),
                ("cycles", new NpgsqlParameter("cycles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
                { Value = TestCycles }));
            return (directorId, requestId, schoolCode);
        }

        public async Task ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand(sql, connection);
            AddParameters(command, parameters);
            await command.ExecuteNonQueryAsync();
        }

        public async Task<string?> ScalarStringAsync(
            string sql, params (string Name, object? Value)[] parameters) =>
            await ScalarAsync(sql, parameters) as string;

        public async Task<long> ScalarLongAsync(
            string sql, params (string Name, object? Value)[] parameters) =>
            Convert.ToInt64(await ScalarAsync(sql, parameters), CultureInfo.InvariantCulture);

        private async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
        {
            await using NpgsqlConnection connection = await DataSource.OpenConnectionAsync();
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

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            await DataSource.DisposeAsync();
            if (!_databaseName.StartsWith("pencil2_dl07_", StringComparison.Ordinal)
                || !Guid.TryParseExact(_databaseName["pencil2_dl07_".Length..], "N", out _))
            {
                throw new InvalidOperationException("Refusing to drop a non-DL07 test database.");
            }

            await using var connection = new NpgsqlConnection(_maintenanceConnectionString);
            await connection.OpenAsync();
            await using var drop = new NpgsqlCommand(
                $"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", connection);
            await drop.ExecuteNonQueryAsync();
        }

        private static bool IsLoopback(string connectionString)
        {
            try
            {
                _ = new NpgsqlConnectionStringBuilder(connectionString);
            }
            catch (ArgumentException)
            {
                return false;
            }

            var hosts = new List<string>();
            foreach (string segment in connectionString.Split(';'))
            {
                int equals = segment.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                string key = segment[..equals].Trim();
                if (string.Equals(key, "Host", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(key, "Server", StringComparison.OrdinalIgnoreCase))
                {
                    string value = segment[(equals + 1)..].Trim().Trim('"', '\'');
                    if (value.Length > 0)
                    {
                        hosts.Add(value);
                    }
                }
            }

            if (hosts.Count == 0)
            {
                return false;
            }

            foreach (string host in hosts)
            {
                foreach (string part in host.Split(','))
                {
                    string candidate = part.Trim().Trim('[', ']');
                    if (IPAddress.TryParse(candidate, out IPAddress? address))
                    {
                        if (!IPAddress.IsLoopback(address))
                        {
                            return false;
                        }
                    }
                    else if (!string.Equals(candidate, "localhost", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }

            return true;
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

        // Minimal core tables used by this unit, mirroring Schema/00-core.sql.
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
    }
}
