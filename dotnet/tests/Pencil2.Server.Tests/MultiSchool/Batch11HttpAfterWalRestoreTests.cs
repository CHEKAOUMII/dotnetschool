using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch 11 follow-up (wave 7): HTTP login/read/write after a point-in-time
/// restore of school B, on the synthetic two-school TestServer host
/// (<see cref="SyntheticSchoolHost"/>, the same composition HostTests uses).
/// <para>
/// Honest scope: this is the strongest HTTP-level equivalent available to an
/// xUnit test today — a logical point-in-time restore (custom-format
/// <c>pg_dump</c> snapshot of school B taken at the recovery target,
/// <c>pg_restore</c> into a separate empty database, operator repoint of the
/// registry destination, which the registry trigger answers with a raised
/// <c>AccessGeneration</c>), then real HTTP calls through the pilot client.
/// It is <b>not</b> a physical WAL replay: the physical drill
/// (<c>deploy/postgresql/scripts/pitr-restore.ps1</c>, exercised on the lab
/// by the coordinator and mirrored at row level in
/// <see cref="Batch11O05PointInTimeRecoveryTests"/>) restores probe-only
/// databases (<c>pitr_probe</c>) that carry no school schema, so no HTTP
/// school route can serve them. Closing that last gap needs a lab script
/// change (a WAL cluster seeded with full migrated school databases), listed
/// in the wave-7 agent-1 report; it is not faked here.
/// </para>
/// <para>
/// Semantics asserted over HTTP: the pre-target absence-day marker is
/// present after the restore, the post-target marker is absent, a session
/// issued before the restore is rejected (401) once the live registry
/// generation has moved, a fresh login in school B can read and write, and
/// school A (session, generation, pre/post-target rows) is unaffected
/// throughout. Synthetic data only (DEMO-A/DEMO-B); no operational
/// acceptance is claimed and no D03 judgment is made. When this test runs
/// (PostgreSQL configured, or required mode) missing pg_dump/pg_restore
/// tools fail explicitly — see <c>RequirePgTools</c>.
/// </para>
/// </summary>
public sealed class Batch11HttpAfterWalRestoreTests(ITestOutputHelper output)
{
    private const string Year = "2026/2027";
    private const string Password = "Synthetic-Batch11-HttpRestore-902!";
    private const string NameA = "أحمد التجريبي";
    private const string NameB = "سلمى التجريبية";
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";

    private readonly ITestOutputHelper _output = output;

    private sealed record RoutingState(string DatabaseName, long AccessGeneration);

    [MultiSchoolPostgreSqlFact]
    public async Task HttpLoginReadWriteAfterPointInTimeRestoreOfSchoolBWhileSchoolAUnaffected()
    {
        string runDir = NewTempDirectory("pencil2-b11http-run-");
        string? restoredDatabase = null;
        MultiSchoolFixture? db = null;
        WebApplication? host = null;
        HttpClient? httpA = null;
        HttpClient? httpB = null;
        HttpClient? httpFreshB = null;
        try
        {
            (string pgDump, string pgRestore) = RequirePgTools();
            db = await MultiSchoolFixture.CreateAsync();
            string maintenanceCs = MaintenanceConnectionString(db);
            restoredDatabase = ScratchDatabaseName();

            var credentials = new MutableCredentials();
            credentials.Set("synthetic", "ref-a", 1, db.SchoolA);
            credentials.Set("synthetic", "ref-b", 1, db.SchoolB);

            var root = Directory.CreateTempSubdirectory("pencil2-b11http-host-");
            try
            {
                host = await OpenHostAsync(db, credentials, root.FullName);
            }
            catch
            {
                root.Delete(recursive: true);
                throw;
            }

            httpA = host.GetTestClient();
            httpB = host.GetTestClient();
            var pilotA = await LoginSchoolAsync(httpA, CodeA, db.IdA);
            var pilotB = await LoginSchoolAsync(httpB, CodeB, db.IdB);

            var beforeDate = new DateOnly(2026, 12, 8);
            var afterDate = new DateOnly(2026, 12, 9);
            var postRestoreDate = new DateOnly(2026, 12, 10);

            // Pre-target markers (committed before the recovery target).
            await SaveAbsenceAsync(pilotA, "b11http-a-before", hours: 1, beforeDate);
            await SaveAbsenceAsync(pilotB, "b11http-b-before", hours: 1, beforeDate);
            RoutingState routingB0 = await ReadRoutingAsync(db.RegistryAdmin, db.IdB);
            RoutingState routingA0 = await ReadRoutingAsync(db.RegistryAdmin, db.IdA);
            Assert.Equal(db.SchoolBDatabaseName, routingB0.DatabaseName);
            Assert.Equal(db.SchoolADatabaseName, routingA0.DatabaseName);

            // Recovery target: logical snapshot of school B at this point.
            string snapshotDump = Path.Combine(runDir, "school-b-target.dump");
            long dumpMs = await RunToolTimedAsync(pgDump,
                PgDumpArguments(db.AdminB, db.SchoolBDatabaseName, snapshotDump),
                PgPassword(db.AdminB), "pg_dump (HTTP PITR target)");

            // Post-target markers: they must be absent from the restored
            // school B, but school A keeps writing (unaffected).
            await SaveAbsenceAsync(pilotB, "b11http-b-after", hours: 2, afterDate);
            await SaveAbsenceAsync(pilotA, "b11http-a-after", hours: 1, afterDate);
            Assert.Equal(2.0, Assert.Single(
                (await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays).Hours);

            // Restore school B into a separate empty database and grant the
            // limited runtime role exactly the fixture privileges.
            await CreateScratchDatabaseAsync(maintenanceCs, restoredDatabase);
            string restoredAdminCs = WithDatabase(db.AdminB, restoredDatabase);
            long restoreMs = await RunToolTimedAsync(pgRestore,
                PgRestoreArguments(restoredAdminCs, restoredDatabase, snapshotDump),
                PgPassword(restoredAdminCs), "pg_restore (HTTP PITR target)");
            string roleB = new NpgsqlConnectionStringBuilder(db.SchoolB).Username!;
            AssertSafeIdentifier(roleB);
            AssertSafeIdentifier(restoredDatabase);
            await GrantRestoredSchoolRoleAsync(maintenanceCs, restoredAdminCs, restoredDatabase, roleB);
            Assert.Equal(db.IdB, await ScalarGuidAsync(restoredAdminCs,
                "SELECT tenant_id FROM school_identity.identity"));

            // Operator repoint: registry destination moves to the restored
            // database; the registry trigger raises AccessGeneration, and
            // the credential resolver now serves the restored database for
            // ref-b. The first B request through the router fences the old
            // route and revokes the restored snapshot's sessions.
            await ExecuteAsync(db.RegistryAdmin, """
                UPDATE registry.tenants SET database_name = @database
                WHERE tenant_id = @tenant_id
                """, command =>
            {
                command.Parameters.AddWithValue("database", restoredDatabase);
                command.Parameters.AddWithValue("tenant_id", db.IdB);
            });
            credentials.Set("synthetic", "ref-b", 1, WithDatabase(db.SchoolB, restoredDatabase));
            RoutingState routingB1 = await ReadRoutingAsync(db.RegistryAdmin, db.IdB);
            Assert.Equal(restoredDatabase, routingB1.DatabaseName);
            Assert.True(routingB1.AccessGeneration > routingB0.AccessGeneration,
                "The registry repoint must raise AccessGeneration for school B.");

            // The pre-restore B session is invalid over HTTP now.
            Pencil2ApiException rejected = await Assert.ThrowsAsync<Pencil2ApiException>(
                () => pilotB.GetMeAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

            // Fresh login in the restored school B: routing works, the
            // pre-target marker is present, the post-target marker absent.
            httpFreshB = host.GetTestClient();
            var pilotB2 = await LoginSchoolAsync(httpFreshB, CodeB, db.IdB);
            Assert.Equal(routingB1.AccessGeneration,
                (await ReadRoutingAsync(db.RegistryAdmin, db.IdB)).AccessGeneration);
            Assert.Equal(NameB, Assert.Single(
                (await pilotB2.ListStudentsAsync(new(Year))).Items).FullName);
            Assert.Equal(1.0, Assert.Single(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", beforeDate)).AbsenceDays).Hours);
            Assert.Empty(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays);

            // Post-restore write over HTTP succeeds and reads back.
            await SaveAbsenceAsync(pilotB2, "b11http-b-post-restore", hours: 1, postRestoreDate);
            Assert.Equal(1.0, Assert.Single(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", postRestoreDate)).AbsenceDays).Hours);

            // School A unaffected: same generation, session still valid,
            // its post-target row present, and it keeps writing.
            RoutingState routingA1 = await ReadRoutingAsync(db.RegistryAdmin, db.IdA);
            Assert.Equal(routingA0.AccessGeneration, routingA1.AccessGeneration);
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            Assert.Equal(1.0, Assert.Single(
                (await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", afterDate)).AbsenceDays).Hours);
            await SaveAbsenceAsync(pilotA, "b11http-a-post-restore", hours: 1, postRestoreDate);
            Assert.Equal(1.0, Assert.Single(
                (await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", postRestoreDate)).AbsenceDays).Hours);

            // Database-level cross-check of the restored snapshot state:
            // absence days for student 100 in restored B are exactly the
            // pre-target day and the post-restore day (2), while the
            // original B database still holds pre+post-target rows (2).
            Assert.Equal(2L, await ScalarLongAsync(restoredAdminCs,
                "SELECT count(*) FROM absence_days WHERE student_code = '100'"));
            Assert.Equal(2L, await ScalarLongAsync(db.AdminB,
                "SELECT count(*) FROM absence_days WHERE student_code = '100'"));

            _output.WriteLine(
                "http-after-pitr generationB {0}->{1} generationA {2}->{3} "
                + "dumpMs={4} restoreMs={5} preTargetMarkerPresent=true postTargetMarkerAbsent=true "
                + "oldSessionRejected401=true freshLoginReadWrite=true schoolAUnaffected=true "
                + "restoreKind=logical-pg_dump-pg_restore physicalWalReplay=false "
                + "simulationOnly=true acceptedForOperations=false d03Judgment=none-pending",
                routingB0.AccessGeneration, routingB1.AccessGeneration,
                routingA0.AccessGeneration, routingA1.AccessGeneration, dumpMs, restoreMs);

            httpFreshB.Dispose();
            httpFreshB = null;
            httpA.Dispose();
            httpA = null;
            httpB.Dispose();
            httpB = null;
            await host.DisposeAsync();
            host = null;
            try { root.Delete(recursive: true); } catch (IOException) { /* best-effort temp cleanup */ }

            await DropScratchDatabaseQuietAsync(maintenanceCs, restoredDatabase);
            restoredDatabase = null;
        }
        finally
        {
            httpFreshB?.Dispose();
            httpA?.Dispose();
            httpB?.Dispose();
            if (host is not null)
            {
                await host.DisposeAsync();
            }

            if (restoredDatabase is not null && db is not null)
            {
                await DropScratchDatabaseQuietAsync(MaintenanceConnectionString(db), restoredDatabase);
            }

            if (db is not null)
            {
                await db.DisposeAsync();
            }

            DeleteDirectory(runDir);
        }
    }

    // ------------------------------------------------------------------
    // Synthetic host (mirrors HostTests.Wave3 OpenSchoolHostAsync)
    // ------------------------------------------------------------------

    private static async Task<WebApplication> OpenHostAsync(
        MultiSchoolFixture db, MutableCredentials credentials, string storageRoot)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        var host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
            await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
            string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
            await PrepareSchoolAsync(db.AdminA, NameA, "logo-a", hash);
            await PrepareSchoolAsync(db.AdminB, NameB, "logo-b", hash);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task PrepareSchoolAsync(string admin, string name, string logo, string hash)
    {
        await SeedAsync(admin, name, logo);
        await using (var school = Pencil2DbContextFactory.CreatePostgreSql(admin).CreateDbContext())
        {
            school.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
                { SubjectCode = "math", LabelAr = "الرياضيات", IsActive = true });
            await school.SaveChangesAsync();
        }

        await ExecuteAsync(admin, """
            UPDATE users SET password_hash=@hash WHERE id=1;
            INSERT INTO school_identity(key,value) VALUES ('school_name',@name),('logo_base64',@logo)
            """, command =>
        {
            command.Parameters.AddWithValue("hash", hash);
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("logo",
                Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(logo)));
        });
    }

    private static async Task SeedAsync(string admin, string student, string logo)
    {
        await ExecuteAsync(admin, """
            INSERT INTO users(id,name,role,disabled,must_change_password,created_at)
                VALUES (1,'directeur','directeur',false,false,@now);
            INSERT INTO school_identity(key,value) VALUES ('logo',@logo);
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31',@now,@now);
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,@now,@now);
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,@now,@now);
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,@now,@now);
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,status,
                                 registration_type,cycle_code,created_at,updated_at)
                VALUES (100,'100',@student,'','1APIC-1','1AC',@logo,'2026/2027','active','new','secondary_collegial',@now,@now)
            """, command =>
        {
            command.Parameters.AddWithValue("student", student);
            command.Parameters.AddWithValue("logo", logo);
            command.Parameters.AddWithValue("now", "2026-12-13T10:00:00.000Z");
        });
    }

    private static async Task RegisterAsync(
        string admin, Guid id, string code, string school, string reference)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO registry.tenants(tenant_id,login_code_normalized,tenant_kind,display_name,status,
                cluster_id,database_name,credential_ref,credential_version)
            VALUES (@id,@code,'Demo',@code,'Active','synthetic',@database,@reference,1)
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("code", LoginCode.Normalize(code));
        command.Parameters.AddWithValue("database", new NpgsqlConnectionStringBuilder(school).Database!);
        command.Parameters.AddWithValue("reference", reference);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Pencil2HttpPilotClient> LoginSchoolAsync(
        HttpClient http, string code, Guid expectedTenantId)
    {
        var pilot = new Pencil2HttpPilotClient(http)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SchoolCode = code,
        };
        var response = await pilot.LoginAsync(new("directeur", Password));
        Assert.Equal(expectedTenantId, response.Session.School?.TenantId);
        Assert.Equal(code, response.Session.School?.LoginCode);
        pilot.SetDestination(CycleCodes.Collegial, Year);
        Assert.Equal(response.Session.School, (await pilot.GetMeAsync()).School);
        return pilot;
    }

    private static async Task SaveAbsenceAsync(
        Pencil2HttpPilotClient pilot, string operation, int hours, DateOnly date)
    {
        var row = new DailyAbsenceRowDto("100", AbsenceTypeText.Unjustified,
            hours, false, SlotKey: hours == 1 ? "8-9" : "8-9,9-10");
        await pilot.SaveDailyAbsencesAsync(
            new(Year, "1APIC-1", date, [row], []) { ExpectedDayRows = [] }, operation);
    }

    // ------------------------------------------------------------------
    // Registry / database helpers (parameterised; values never logged)
    // ------------------------------------------------------------------

    private static async Task<RoutingState> ReadRoutingAsync(string registryAdminCs, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(registryAdminCs);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT database_name, access_generation FROM registry.routing WHERE tenant_id = @tenant_id",
            connection);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new RoutingState(reader.GetString(0), reader.GetInt64(1));
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Role and database names are fixture-generated identifiers validated by AssertSafeIdentifier/QuoteIdentifier; no external input reaches the SQL.")]
    private static async Task GrantRestoredSchoolRoleAsync(
        string maintenanceConnectionString, string restoredAdminConnectionString,
        string restoredDatabase, string role)
    {
        await ExecuteAsync(maintenanceConnectionString,
            $"GRANT CONNECT ON DATABASE {QuoteIdentifier(restoredDatabase)} TO {QuoteIdentifier(role)}");

        // Same carve-outs as MultiSchoolFixture.GrantSchoolPrivilegesAsync:
        // full DML on public tables/sequences, SELECT-only on the school
        // identity row and the EF migration history.
        string quotedRole = QuoteIdentifier(role);
        await ExecuteAsync(restoredAdminConnectionString, $"""
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;
            REVOKE ALL ON ALL SEQUENCES IN SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public TO {quotedRole};
            GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {quotedRole};
            GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {quotedRole};
            REVOKE INSERT, UPDATE, DELETE ON public."__EFMigrationsHistory" FROM {quotedRole};
            GRANT SELECT ON public."__EFMigrationsHistory" TO {quotedRole};
            REVOKE ALL ON SCHEMA school_identity FROM PUBLIC;
            GRANT USAGE ON SCHEMA school_identity TO {quotedRole};
            REVOKE ALL ON school_identity.identity FROM PUBLIC;
            GRANT SELECT ON school_identity.identity TO {quotedRole}
            """);
    }

    private static async Task ExecuteAsync(
        string connectionString, string sql, Action<NpgsqlCommand>? configure = null)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        configure?.Invoke(command);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarLongAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<long>(scalar);
    }

    private static async Task<Guid> ScalarGuidAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        object? scalar = await command.ExecuteScalarAsync();
        return Assert.IsType<Guid>(scalar);
    }

    private static void AssertSafeIdentifier(string identifier)
    {
        Assert.False(string.IsNullOrWhiteSpace(identifier));
        Assert.All(identifier, c =>
            Assert.True(char.IsLetterOrDigit(c) || c == '_', "Unsafe identifier in test SQL."));
    }

    private static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    // ------------------------------------------------------------------
    // Scratch database (owned-name pattern only, C collation, loopback)
    // ------------------------------------------------------------------

    private static string ScratchDatabaseName() => "pencil2_b11http_" + Guid.NewGuid().ToString("N");

    private static bool IsScratchDatabaseName(string? name) =>
        name is not null
        && name.StartsWith("pencil2_b11http_", StringComparison.Ordinal)
        && Guid.TryParseExact(name.AsSpan("pencil2_b11http_".Length), "N", out _);

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is fixture-generated and validated by IsScratchDatabaseName/QuoteIdentifier; no external input reaches the SQL.")]
    private static async Task CreateScratchDatabaseAsync(string maintenanceConnectionString, string databaseName)
    {
        if (!IsScratchDatabaseName(databaseName))
        {
            throw new InvalidOperationException("Refusing to create a non-owned scratch database name.");
        }

        await ExecuteAsync(maintenanceConnectionString,
            $"CREATE DATABASE {QuoteIdentifier(databaseName)} WITH ENCODING = 'UTF8' LC_COLLATE = 'C' LC_CTYPE = 'C' TEMPLATE = template0");
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Database name is validated by IsScratchDatabaseName before interpolation; only owned scratch databases are dropped.")]
    private static async Task DropScratchDatabaseQuietAsync(string maintenanceConnectionString, string databaseName)
    {
        if (!IsScratchDatabaseName(databaseName))
        {
            return;
        }

        try
        {
            await ExecuteAsync(maintenanceConnectionString,
                $"DROP DATABASE IF EXISTS {QuoteIdentifier(databaseName)} WITH (FORCE)");
        }
        catch (Exception)
        {
            // Best-effort cleanup in a finally block must not mask the test outcome.
        }
    }

    private static string MaintenanceConnectionString(MultiSchoolFixture db)
    {
        string maintenanceCs = WithDatabase(db.AdminA, "postgres");
        if (!MultiSchoolFixture.IsLoopbackConnectionString(maintenanceCs))
        {
            throw new InvalidOperationException("Refusing non-loopback maintenance connection for scratch databases.");
        }

        return maintenanceCs;
    }

    private static string WithDatabase(string connectionString, string databaseName) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            Database = databaseName,
            Pooling = false,
        }.ConnectionString;

    // ------------------------------------------------------------------
    // PostgreSQL client tools: explicit failure, values never printed.
    // ------------------------------------------------------------------

    private static (string PgDump, string PgRestore) RequirePgTools()
    {
        string? pgDump = ResolveToolFile("pg_dump", "PENCIL2_TEST_PGDUMP_PATH", "PENCIL2_TEST_PG_BIN");
        string? pgRestore = ResolveToolFile("pg_restore", "PENCIL2_TEST_PGRESTORE_PATH", "PENCIL2_TEST_PG_BIN");
        if (pgDump is null || pgRestore is null)
        {
            Assert.Fail(
                "PostgreSQL client tools are required for this restore test: pg_dump/pg_restore were not found. "
                + "Set PENCIL2_TEST_PG_BIN to the PostgreSQL 19 bin directory (or PENCIL2_TEST_PGDUMP_PATH / "
                + "PENCIL2_TEST_PGRESTORE_PATH, or put the tools on PATH).");
            throw new InvalidOperationException("pg_dump/pg_restore missing.");
        }

        return (pgDump, pgRestore);
    }

    private static string? ResolveToolFile(string tool, string directVariable, string binDirectoryVariable)
    {
        string? direct = Environment.GetEnvironmentVariable(directVariable);
        if (!string.IsNullOrWhiteSpace(direct) && File.Exists(direct))
        {
            return direct;
        }

        return FindTool(tool, binDirectoryVariable);
    }

    private static string? FindTool(string tool, string binDirectoryVariable)
    {
        var directories = new List<string>();
        string? configured = Environment.GetEnvironmentVariable(binDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            directories.Add(configured);
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            directories.AddRange(path.Split(Path.PathSeparator));
        }

        string[] candidates = OperatingSystem.IsWindows() ? [tool + ".exe", tool] : [tool];
        foreach (string directory in directories)
        {
            foreach (string candidate in candidates)
            {
                string full = Path.Combine(directory, candidate);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    private static async Task<long> RunToolTimedAsync(
        string exe, IReadOnlyList<string> arguments, string? pgPassword, string step)
    {
        var stopwatch = Stopwatch.StartNew();
        int exit = await RunToolAsync(exe, arguments, pgPassword);
        stopwatch.Stop();
        if (exit != 0)
        {
            throw new InvalidOperationException($"{step} failed (exit {exit}).");
        }

        return stopwatch.ElapsedMilliseconds;
    }

    private static async Task<int> RunToolAsync(string exe, IReadOnlyList<string> arguments, string? pgPassword)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (pgPassword is not null)
        {
            // Password travels only in the child environment, never argv/log.
            info.Environment["PGPASSWORD"] = pgPassword;
        }

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("tool did not start.");
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    private static string[] PgDumpArguments(string adminConnectionString, string database, string outputFile)
    {
        (string host, int port, string user) = PgTarget(adminConnectionString);
        return
        [
            "--format=custom", "--no-owner", "--no-privileges",
            "--host", host, "--port", port.ToString(CultureInfo.InvariantCulture),
            "--username", user, "--dbname", database, "--file", outputFile,
        ];
    }

    private static string[] PgRestoreArguments(string adminConnectionString, string database, string inputFile)
    {
        (string host, int port, string user) = PgTarget(adminConnectionString);
        return
        [
            "--format=custom", "--no-owner", "--no-privileges",
            "--single-transaction", "--exit-on-error",
            "--host", host, "--port", port.ToString(CultureInfo.InvariantCulture),
            "--username", user, "--dbname", database, inputFile,
        ];
    }

    private static (string Host, int Port, string User) PgTarget(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        string host = (builder.Host ?? "localhost").Split(',')[0].Trim().Trim('[', ']');
        int port = builder.Port == 0 ? 5432 : builder.Port;
        return (host, port, builder.Username ?? string.Empty);
    }

    private static string? PgPassword(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString).Password;

    // ------------------------------------------------------------------
    // Small utilities
    // ------------------------------------------------------------------

    private static string NewTempDirectory(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // Temporary synthetic-data cleanup is best-effort in finally blocks.
        }
    }

    private sealed class MutableCredentials : ITenantCredentialResolver
    {
        private readonly Dictionary<(string Cluster, string Reference, long Version), string> _map = [];
        private readonly object _gate = new();

        internal void Set(string cluster, string reference, long version, string connectionString)
        {
            lock (_gate)
            {
                _map[(cluster, reference, version)] = connectionString;
            }
        }

        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_map.TryGetValue((clusterId, credentialRef, credentialVersion), out string? value))
                {
                    return Task.FromResult(value);
                }
            }

            throw new InvalidOperationException();
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    }
}
