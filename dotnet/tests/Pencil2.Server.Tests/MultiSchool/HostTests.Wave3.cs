using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    [PostgreSql19Fact]
    public async Task Batch05CleanInstallAndUpgrade()
    {
        await using var db = await MultiSchoolFixture.CreateAsync(upgradeSecondSchool: true);
        const string query = """
            SELECT count(*) FROM information_schema.columns
            WHERE table_schema='public' AND table_name='server_sessions'
                AND column_name IN ('tenant_id','access_generation')
            """;
        Assert.Equal(2L, await SchoolSqlAsync(db.SchoolA, query));
        Assert.Equal(2L, await SchoolSqlAsync(db.SchoolB, query));
        Assert.Equal(1L, await SchoolSqlAsync(db.SchoolB, """
            SELECT count(*) FROM server_sessions WHERE token_hash='legacy-probe'
                AND tenant_id IS NULL AND access_generation IS NULL
            """));
    }

    private const string Year = "2026/2027";
    private const string Password = "Synthetic-Wave3-902!";

    private static async Task<WebApplication> OpenSchoolHostAsync(MultiSchoolFixture db, TestCredentials credentials,
        string storageRoot, Action<ConfigurationManager>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Logging.ClearProviders();
        configure?.Invoke(builder.Configuration);
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        var host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            await RegisterAsync(db.RegistryAdmin, db.IdA, "DEMO-A", db.SchoolA, "ref-a");
            await RegisterAsync(db.RegistryAdmin, db.IdB, "DEMO-B", db.SchoolB, "ref-b");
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
        await using (var school = Pencil2.Infrastructure.Data.Pencil2DbContextFactory.CreatePostgreSql(admin).CreateDbContext())
        {
            school.EducationSubjects.Add(new Pencil2.Domain.Lookups.EducationSubject
                { SubjectCode = "math", LabelAr = "الرياضيات", IsActive = true });
            await school.SaveChangesAsync();
        }
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            UPDATE users SET password_hash=@hash WHERE id=1;
            INSERT INTO users(id,name,role,password_hash,disabled,must_change_password,created_at)
                VALUES (2,'second','directeur',@hash,false,false,'2026-12-13T10:00:00.000Z');
            SELECT setval(pg_get_serial_sequence('users','id'),2);
            INSERT INTO school_identity(key,value) VALUES ('school_name',@name),('logo_base64',@logo);
            """, connection);
        command.Parameters.AddWithValue("hash", hash);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("logo", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(logo)));
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> SchoolSqlAsync(string admin, string sql)
    {
        await using var connection = new NpgsqlConnection(admin);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private static async Task<Pencil2HttpPilotClient> LoginSchoolAsync(HttpClient http, string code,
        Guid expected, string user = "directeur")
    {
        var pilot = new Pencil2HttpPilotClient(http)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SchoolCode = code
        };
        var response = await pilot.LoginAsync(new(user, Password));
        Assert.Equal(expected, response.Session.School?.TenantId);
        Assert.Equal(code, response.Session.School?.LoginCode);
        Assert.Equal("Demo", response.Session.School?.TenantKind);
        pilot.SetDestination(CycleCodes.Collegial, Year);
        Assert.Equal(response.Session.School, (await pilot.GetMeAsync()).School);
        return pilot;
    }

    private static async Task WithSchoolsAsync(Func<MultiSchoolFixture, WebApplication, TestCredentials, string, Task> check,
        Action<ConfigurationManager>? configure = null)
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        var root = Directory.CreateTempSubdirectory("pencil2-synthetic-w3-");
        try
        {
            await using var host = await OpenSchoolHostAsync(db, credentials, root.FullName, configure);
            await check(db, host, credentials, root.FullName);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [PostgreSql19Fact]
    public Task Batch05T01T20RejectBeforeSchool() => WithSchoolsAsync(async (_, host, credentials, _) =>
    {
        using var http = host.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);
        using var malformed = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        malformed.Headers.Add(Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
        malformed.Headers.Add(Pencil2HttpHeaders.SchoolCode, "DEMO-A");
        malformed.Headers.Add(Pencil2HttpHeaders.SessionToken, "malformed");
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(malformed)).StatusCode);
        string[] paths = ["login", "change-password", "me"];
        foreach (string path in paths)
        {
            foreach (string? version in new[] { null, "invalid", "0.2.0", "0.3.0" })
            {
                using var request = new HttpRequestMessage(path == "me" ? HttpMethod.Get : HttpMethod.Post,
                    "/api/v1/auth/" + path);
                if (version is not null)
                {
                    request.Headers.Add(Pencil2HttpHeaders.AppVersion, version);
                }
                if (version == "0.3.0")
                {
                    request.Headers.Add(Pencil2HttpHeaders.SchoolCode, ["DEMO-A", "DEMO-B"]);
                }
                using var response = await http.SendAsync(request);
                Assert.Equal(version == "0.3.0" ? HttpStatusCode.BadRequest : HttpStatusCode.UpgradeRequired,
                    response.StatusCode);
                Assert.False(response.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));
            }
        }
        Assert.Equal(0, credentials.Calls);
    });

    [PostgreSql19Fact]
    public Task Batch05T03T04CrossSchoolSession() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        var clients = await Task.WhenAll(LoginSchoolAsync(a, "DEMO-A", db.IdA), LoginSchoolAsync(b, "DEMO-B", db.IdB));
        Assert.NotEqual(clients[0].SessionToken, clients[1].SessionToken);
        using var wrong = host.GetTestClient();
        wrong.DefaultRequestHeaders.Add(Pencil2HttpHeaders.SchoolCode, "DEMO-B");
        var foreign = new Pencil2HttpPilotClient(wrong)
        {
            AppVersion = Pencil2HttpHeaders.SyntheticTenantVersion,
            SessionToken = clients[0].SessionToken
        };
        foreign.SetDestination(CycleCodes.Collegial, Year);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreign.ListStudentsAsync(new(Year)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreign.GetUserDirectoryAsync())).StatusCode);
        Assert.Equal(0, foreign.LastObservedConfigVersion);
        await SchoolSqlAsync(db.RegistryAdmin, """
            UPDATE registry.tenants SET access_generation=access_generation+1
            WHERE login_code_normalized='DEMO-A'
            """);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => clients[0].GetMeAsync())).StatusCode);
        Assert.Equal(db.IdB, (await clients[1].GetMeAsync()).School?.TenantId);
    });

    [PostgreSql19Fact]
    public Task Batch05T06T07LastDirectorRace() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var second = host.GetTestClient();
        using var b = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var other = await LoginSchoolAsync(second, "DEMO-A", db.IdA, "second");
        var control = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        var outcomes = await Task.WhenAll(
            UserLifecycleTestSupport.AttemptAsync(() => first.SetUserDisabledAsync(2, new(true, 0), "disable-2")),
            UserLifecycleTestSupport.AttemptAsync(() => other.SetUserDisabledAsync(1, new(true, 0), "disable-1")));
        var disabled = Assert.Single(outcomes, x => x.Value is not null).Value!;
        // Wave-11 strengthening (was W-4): pin the loser reason. Its actor
        // account was disabled by the winner (revision 0 here never reaches
        // the revision check), so exactly 401 ACCOUNT_DISABLED or
        // 403 FORBIDDEN — never LAST_DIRECTEUR/REVISION_CONFLICT.
        Pencil2ApiException raceLoser = Assert.Single(outcomes, x => x.Error is not null).Error!;
        Assert.Contains(
            (raceLoser.StatusCode, raceLoser.ErrorCode),
            new[]
            {
                (HttpStatusCode.Unauthorized, "ACCOUNT_DISABLED"),
                (HttpStatusCode.Forbidden, "FORBIDDEN"),
            });
        var removed = disabled.Id == 1 ? first : other;
        var survivor = disabled.Id == 1 ? other : first;
        Pencil2ApiException removedError =
            await Assert.ThrowsAsync<Pencil2ApiException>(() => removed.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, removedError.StatusCode);
        Assert.Equal(db.IdA, (await survivor.GetMeAsync()).School?.TenantId);
        Assert.Single(await survivor.GetUserDirectoryAsync(), x => !x.Disabled);
        Assert.Equal(2, (await control.GetUserDirectoryAsync()).Count(x => !x.Disabled));
    });

    [PostgreSql19Fact]
    public Task Batch06T08T09T16SeparateAcademicData() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        var calendar = host.Services.GetRequiredService<ISchoolCalendar>();
        Assert.Throws<InvalidOperationException>(() => calendar.Snapshot);
        var date = new DateOnly(2026, 12, 10);
        async Task CheckSchoolAsync(HttpClient http, Pencil2HttpPilotClient pilot, string name, string logo, int hours)
        {
            var identity = (await pilot.GetSchoolIdentityAsync()).Identity;
            Assert.Equal(name, identity.SchoolName);
            Assert.Equal(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(logo)), identity.LogoBase64);
            Assert.Equal(name, Assert.Single((await pilot.ListStudentsAsync(new(Year))).Items).FullName);
            var students = new StudentManagementClient(http);
            var save = new StudentRegisterSaveRequest(Year, null, new Dictionary<string, string?>
            {
                ["code"] = "SYN2026002", ["full_name"] = name + " 2"
            });
            var scope = new StudentManagementCallScope(pilot.SessionToken, CycleCodes.Collegial, Year, pilot.AppVersion)
                { SchoolCode = pilot.SchoolCode };
            var result = await students.SaveStudentAsync(save, "same-registration", scope);
            Assert.True(result.Success);
            Assert.Equal(result, await students.SaveStudentAsync(save, "same-registration", scope));
            Assert.Equal(name + " 2", Assert.Single((await pilot.SearchStudentsAsync(new(Year, "SYN2026002"))).Items).FullName);
            var row = new DailyAbsenceRowDto("100", Pencil2.Domain.Absences.AbsenceTypeText.Unjustified,
                hours, false, SlotKey: hours == 1 ? "8-9" : "8-9,9-10");
            await pilot.SaveDailyAbsencesAsync(new(Year, "1APIC-1", date, [row], []) { ExpectedDayRows = [] }, "absence");
            var screen = await pilot.GetDailyAbsencesScreenAsync(Year, "1APIC-1", date);
            Assert.Equal(hours, Assert.Single(screen.AbsenceDays).Hours);
        }
        await Task.WhenAll(CheckSchoolAsync(a, first, NameA, "logo-a", 1), CheckSchoolAsync(b, second, NameB, "logo-b", 2));
        await Task.WhenAll(SaveGradeAsync(a, first, "c2", 12), SaveGradeAsync(b, second, "c2", 16));
        static async Task CheckMarkAsync(HttpClient http, Pencil2HttpPilotClient client, double mark)
        {
            var rows = await new GradeStoreHttpClient(http).ListByStudentAsync("100", Year,
                new(client.SessionToken, CycleCodes.Collegial, Year, client.AppVersion) { SchoolCode = client.SchoolCode });
            Assert.Equal(mark, Assert.Single(rows).Grade);
        }
        await Task.WhenAll(CheckMarkAsync(a, first, 12), CheckMarkAsync(b, second, 16));
        await SchoolSqlAsync(db.AdminA, """
            UPDATE school_years SET state='reopened', closed_at='2026-11-01T00:00:00.000Z',
                reopened_at='2026-11-02T00:00:00.000Z',reopen_until='2026-12-01T00:00:00.000Z'
            """);
        static Task<GradeStoreMutationResponse> SaveGradeAsync(HttpClient http, Pencil2HttpPilotClient client,
            string assessment = "c1", double mark = 14) =>
            new GradeStoreHttpClient(http).SaveAsync(new GradeRecord
            {
                StudentCode = "100", SchoolYear = Year, CycleCode = CycleCodes.Collegial,
                Section = "1APIC-1", Subject = "math", SubjectCode = "math",
                Semester = "1", Assessment = assessment, Grade = mark
            }, "same-grade-" + assessment, new(client.SessionToken, CycleCodes.Collegial, Year, client.AppVersion)
                { SchoolCode = client.SchoolCode });
        await Task.WhenAll(first.GetCalendarYearsAsync(), SaveGradeAsync(b, second));
        await Assert.ThrowsAsync<Pencil2ApiException>(() => SaveGradeAsync(a, first));
        Assert.Equal("closed", await SchoolSqlAsync(db.AdminA, "SELECT state FROM school_years WHERE reopen_until IS NULL"));
        Assert.Equal("active", await SchoolSqlAsync(db.AdminB, "SELECT state FROM school_years"));
        Assert.Throws<InvalidOperationException>(() => calendar.Snapshot);
    });

    [PostgreSql19Fact]
    public Task Batch06T10T11ReplayAndRoleRollback() => WithSchoolsAsync(async (db, host, _, _) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        using var target = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        var user = await LoginSchoolAsync(target, "DEMO-A", db.IdA, "second");
        const string key = AllowedSettingsKeys.SystemLogsRetentionDays;
        static async Task ReplayAsync(Pencil2HttpPilotClient client, string value)
        {
            long version = (await client.GetMeAsync()).ConfigVersion;
            var saved = await client.SetSettingValueAsync(key, value, Operation);
            Assert.Equal(version + 1, client.LastObservedConfigVersion);
            Assert.Equal(saved, await client.SetSettingValueAsync(key, value, Operation));
            Assert.Equal(version + 1, (await client.GetMeAsync()).ConfigVersion);
            Assert.Equal(value, (await client.GetSettingValueAsync(key)).Value);
        }
        await Task.WhenAll(ReplayAsync(first, "401"), ReplayAsync(second, "402"));
        await SchoolSqlAsync(db.AdminA, """
            ALTER TABLE server_idempotency_outcomes ADD CONSTRAINT reject_role
            CHECK (operation_id <> 'fail-role' OR is_in_flight) NOT VALID
            """);
        await Assert.ThrowsAsync<Pencil2ApiException>(() => first.SetUserRoleAsync(2, new("censeur", 0), "fail-role"));
        Assert.Equal("directeur", (await user.GetMeAsync()).Role);
        Assert.Equal(0L, await SchoolSqlAsync(db.AdminA,
            "SELECT count(*) FROM server_idempotency_outcomes WHERE operation_id='fail-role'"));
        await second.SetUserRoleAsync(2, new("censeur", 0), "fail-role");
        Assert.Equal("censeur", (await second.GetUserByIdAsync(2))!.Role);
        Assert.Equal("directeur", (await first.GetUserByIdAsync(2))!.Role);
    });

    [PostgreSql19Fact]
    public Task Batch08DesktopToStorage() => WithSchoolsAsync(async (db, host, _, root) =>
    {
        using var a = host.GetTestClient();
        using var b = host.GetTestClient();
        var first = await LoginSchoolAsync(a, "DEMO-A", db.IdA);
        var second = await LoginSchoolAsync(b, "DEMO-B", db.IdB);
        async Task StageAsync(HttpClient http, Pencil2HttpPilotClient pilot, string value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                "/api/v1/imports/stage?schoolYear=2026%2F2027&targetKind=students&fileName=sample.csv")
                { Content = new StringContent(value) };
            request.Headers.Add(Pencil2HttpHeaders.SchoolCode, pilot.SchoolCode);
            request.Headers.Add(Pencil2HttpHeaders.SessionToken, pilot.SessionToken);
            request.Headers.Add(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
            request.Headers.Add(Pencil2HttpHeaders.AppVersion, pilot.AppVersion);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var upload = await response.Content.ReadFromJsonAsync<ImportStagedUploadResponse>();
            Assert.Equal(Year, upload!.SchoolYear);
        }
        await Task.WhenAll(StageAsync(a, first, NameA), StageAsync(b, second, NameB));
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        string pathA = Assert.Single(files, path => File.ReadAllText(path) == NameA);
        string pathB = Assert.Single(files, path => File.ReadAllText(path) == NameB);
        Assert.NotEqual(Path.GetDirectoryName(pathA), Path.GetDirectoryName(pathB));
        var draft = new DraftAccessRequest(new("students-movement", CycleCodes.Collegial, Year, "new"));
        var draftA = await first.GetDraftAccessAsync(draft);
        var draftB = await second.GetDraftAccessAsync(draft);
        Assert.Equal(db.IdA, Guid.Parse(draftA.Institution));
        Assert.Equal(db.IdB, Guid.Parse(draftB.Institution));
        Assert.NotEqual(draftA.Key, draftB.Key);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        await using var connection = OfficeRealtimePostgreSqlTests.Connect(host.GetTestServer(), first,
            CycleCodes.Collegial, Year);
        await connection.StartAsync(ct);
        await using var stream = connection.StreamAsync<bool>("Watch",
            new OfficeWatch(OfficeScreen.StudentMovements), ct).GetAsyncEnumerator(ct);
        Assert.True(await stream.MoveNextAsync());
        Assert.False(stream.Current);
        await first.LogoutAsync();
        await Assert.ThrowsAsync<HubException>(() => stream.MoveNextAsync().AsTask());
        Assert.Null(first.SessionToken);
        Assert.Equal(db.IdB, (await second.GetMeAsync()).School?.TenantId);
    });
}
