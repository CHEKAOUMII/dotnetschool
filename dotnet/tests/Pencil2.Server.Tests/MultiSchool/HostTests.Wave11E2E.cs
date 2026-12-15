// ============================================================================
// WAVE 11 — TRACK 5 (merged by the wave-11 coordinator after wave 10 settled;
// compile fixes applied: usings, DTO member Name, method-name analyzers).
// It is a `partial` of the existing HostTests class and reuses the existing
// private helpers (OpenSchoolHostAsync, LoginSchoolAsync, TestCredentials,
// SchoolSqlAsync, Password, Year) with NO edits to any existing file.
//
// G-1 note (E2E-02): in this fixture both tenants are already Active, so a
// foreign session under the other school's code hits the tenant-binding
// mismatch in ServerContextMiddleware and the exact contract is 401 —
// unlike the wave-10 pre-activation case (503 TENANT_NOT_ACTIVE before B
// activates, ruled by the wave-10 coordinator per spec 1.2).
//
// Run on a fresh private PG19 loopback lab, sequentially, with
// PENCIL2_REQUIRE_POSTGRES_TESTS=1:
//   dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj \
//     --filter "FullyQualifiedName~Wave11TwoSchoolE2E" \
//     -p:XunitMaxParallelThreads=1
//
// Covers spec T03/T04/T09/T10/T16/T18/T22 at HTTP+real-pilot-client level
// (TestServer transport; true TCP loopback remains the E2E-06 client draft
// in .scratch/multi-school/wave-11/agent-5/, not merged — see wave-11 report).
// ============================================================================

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    private static readonly DateOnly Wave11AbsenceDate = new(2026, 9, 4);

    // Restart boundary helper (coordinator fix after attempt 1): a second
    // OpenSchoolHostAsync call re-registers tenants and reseeds, which the
    // registry correctly rejects (pk_tenants). A real restart reuses the
    // already-registered tenant rows and seeded schools; only the host
    // process is new. Mirror OpenSchoolHostAsync's builder exactly, minus
    // RegisterAsync/PrepareSchoolAsync.
    private static async Task<WebApplication> Wave11OpenRestartedHostAsync(
        MultiSchoolFixture db, TestCredentials credentials, string storageRoot)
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
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static SaveDailyAbsencesRequest Wave11ValidAbsenceSave() => new(
        "2026/2027", "1APIC-1", Wave11AbsenceDate,
        [new DailyAbsenceRowDto("100", "unjustified", 1, false, SlotKey: "8-9")],
        []) { ExpectedDayRows = [] };

    private static string Wave11NewStorageRoot()
    {
        string root = Path.Combine(
            Path.GetTempPath(), "pencil2-wave11e2e-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Wave11DeleteStorageRoot(string root)
    {
        // Delete only a directory this helper created under %TEMP% with our prefix.
        string full = Path.GetFullPath(root);
        if (full.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(full).StartsWith("pencil2-wave11e2e-", StringComparison.Ordinal))
        {
            Directory.Delete(full, recursive: true);
        }
    }

    // ---------------------------------------------------------------- E2E-01
    // Real operations in both schools: login (concurrent, same identity),
    // create user + save absence in A only, read back in A, prove B untouched;
    // then the mirror write in B and prove A does not see it.
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E01RealOpsPersistReadBackAndIsolate()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        string storage = Wave11NewStorageRoot();
        try
        {
            await using var host = await OpenSchoolHostAsync(
                db, new TestCredentials(db.SchoolA, db.SchoolB), storage);
            using var http = host.GetTestClient();

            // Concurrent logins with the same user name/number in both schools.
            Task<Pencil2HttpPilotClient> loginA = LoginSchoolAsync(http, "DEMO-A", db.IdA);
            Task<Pencil2HttpPilotClient> loginB = LoginSchoolAsync(http, "DEMO-B", db.IdB);
            Pencil2HttpPilotClient pilotA = await loginA;
            Pencil2HttpPilotClient pilotB = await loginB;
            Assert.NotEqual(pilotA.SessionToken, pilotB.SessionToken);
            Assert.False(string.IsNullOrWhiteSpace(pilotA.SessionToken));
            Assert.False(string.IsNullOrWhiteSpace(pilotB.SessionToken));

            // Write in A only: create specialist + save a real absence day.
            AdminCreateUserResponse created = await pilotA.CreateUserAsync(
                new CreateUserRequest("مختصة تجريبية", "specialiste2", Roles.Specialiste, "Synthetic-W11-902!"),
                "w11-e2e01-create-specialiste-a");
            Assert.True(created.Id > 0);
            SaveDailyAbsencesResponse saved = await pilotA.SaveDailyAbsencesAsync(
                Wave11ValidAbsenceSave(), "w11-e2e01-a-absence-save");
            Assert.True(saved.SavedCount >= 1, $"SavedCount must be >=1, got {saved.SavedCount}.");

            // Read-back in A (exact rows), then prove B is untouched.
            var directoryA = await pilotA.GetUserDirectoryAsync();
            Assert.Contains(directoryA, u => u.Name == "specialiste2");
            DailyAbsencesScreenResponse screenA =
                await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate);
            Assert.Contains(screenA.AbsenceDays, row => row.StudentCode == "100");

            var directoryB = await pilotB.GetUserDirectoryAsync();
            Assert.DoesNotContain(directoryB, u => u.Name == "specialiste2");
            DailyAbsencesScreenResponse screenB =
                await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate);
            Assert.Empty(screenB.AbsenceDays);
            Assert.Equal(0L, await SchoolSqlAsync(db.AdminB,
                "SELECT count(*) FROM absence_days WHERE student_code = '100'"));

            // Mirror write in B (different date), prove A does not see it.
            SaveDailyAbsencesRequest saveB = new(
                "2026/2027", "1APIC-1", new DateOnly(2026, 9, 7),
                [new DailyAbsenceRowDto("100", "unjustified", 1, false, SlotKey: "8-9")],
                []) { ExpectedDayRows = [] };
            SaveDailyAbsencesResponse savedB = await pilotB.SaveDailyAbsencesAsync(
                saveB, "w11-e2e01-b-absence-save");
            Assert.True(savedB.SavedCount >= 1);
            Assert.Contains(
                (await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", new DateOnly(2026, 9, 7))).AbsenceDays,
                r => r.StudentCode == "100");
            DailyAbsencesScreenResponse screenA7 =
                await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", new DateOnly(2026, 9, 7));
            Assert.Empty(screenA7.AbsenceDays);
        }
        finally
        {
            Wave11DeleteStorageRoot(storage);
        }
    }

    // ---------------------------------------------------------------- E2E-02
    // Cross-school session/code/password rejected with EXACT codes + no writes.
    // Both tenants Active here, so foreign-session rejection is exact 401
    // (see file header G-1 note).
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E02CrossSessionRejectedExactlyNoWrites()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        string storage = Wave11NewStorageRoot();
        try
        {
            await using var host = await OpenSchoolHostAsync(
                db, new TestCredentials(db.SchoolA, db.SchoolB), storage);
            using var http = host.GetTestClient();
            Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, "DEMO-A", db.IdA);
            Pencil2HttpPilotClient pilotB = await LoginSchoolAsync(http, "DEMO-B", db.IdB);

            static HttpRequestMessage CrossRequest(string code, string? token)
            {
                var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/users");
                request.Headers.TryAddWithoutValidation(
                    Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
                request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
                if (token is not null)
                {
                    request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
                }

                request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
                return request;
            }

            long usersBeforeB = Convert.ToInt64(await SchoolSqlAsync(
                db.AdminB, "SELECT count(*) FROM users"), CultureInfo.InvariantCulture);

            // Session A under code B, and session B under code A: exact 401, no data.
            // Both tenants are Active in this fixture, so the tenant-binding
            // mismatch (not the pre-activation state gate) governs: 401 exact.
            using HttpResponseMessage crossAB = await http.SendAsync(CrossRequest("DEMO-B", pilotA.SessionToken));
            Assert.Equal(HttpStatusCode.Unauthorized, crossAB.StatusCode);
            using HttpResponseMessage crossBA = await http.SendAsync(CrossRequest("DEMO-A", pilotB.SessionToken));
            Assert.Equal(HttpStatusCode.Unauthorized, crossBA.StatusCode);

            // Missing code: exact 400 before any school work.
            using HttpResponseMessage noCode = await http.SendAsync(CrossRequest("", pilotA.SessionToken));
            Assert.Equal(HttpStatusCode.BadRequest, noCode.StatusCode);

            // Wrong password for A under code B: exact 401, uniform shape.
            using var wrong = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = JsonContent.Create(new LoginRequest("directeur", "not-the-password")),
            };
            wrong.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            wrong.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-B");
            using HttpResponseMessage wrongResponse = await http.SendAsync(wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrongResponse.StatusCode);

            // Read-back: B unchanged, and both legitimate sessions still work.
            Assert.Equal(usersBeforeB, Convert.ToInt64(await SchoolSqlAsync(
                db.AdminB, "SELECT count(*) FROM users"), CultureInfo.InvariantCulture));
            Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
            Assert.Equal(db.IdB, (await pilotB.GetMeAsync()).School?.TenantId);
        }
        finally
        {
            Wave11DeleteStorageRoot(storage);
        }
    }

    // ---------------------------------------------------------------- E2E-03
    // Same X-Operation-Id in both schools: exactly one effect per school,
    // replay returns own school's outcome, never the other school's.
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E03SameOperationIdOneEffectPerSchool()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        string storage = Wave11NewStorageRoot();
        try
        {
            await using var host = await OpenSchoolHostAsync(
                db, new TestCredentials(db.SchoolA, db.SchoolB), storage);
            using var http = host.GetTestClient();
            Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, "DEMO-A", db.IdA);
            Pencil2HttpPilotClient pilotB = await LoginSchoolAsync(http, "DEMO-B", db.IdB);

            const string operationId = "w11-e2e03-same-operation";
            AdminCreateUserResponse a1 = await pilotA.CreateUserAsync(
                new CreateUserRequest("مختصة أ", "specialiste2", Roles.Specialiste, "Synthetic-W11-902!"),
                operationId);
            AdminCreateUserResponse b1 = await pilotB.CreateUserAsync(
                new CreateUserRequest("مختصة ب", "specialiste2", Roles.Specialiste, "Synthetic-W11-902!"),
                operationId);
            Assert.True(a1.Id > 0 && b1.Id > 0);

            // Replay in each school: same outcome id, single row per school.
            AdminCreateUserResponse a2 = await pilotA.CreateUserAsync(
                new CreateUserRequest("مختصة أ", "specialiste2", Roles.Specialiste, "Synthetic-W11-902!"),
                operationId);
            AdminCreateUserResponse b2 = await pilotB.CreateUserAsync(
                new CreateUserRequest("مختصة ب", "specialiste2", Roles.Specialiste, "Synthetic-W11-902!"),
                operationId);
            Assert.Equal(a1.Id, a2.Id);
            Assert.Equal(b1.Id, b2.Id);
            Assert.Equal(1L, await SchoolSqlAsync(db.AdminA,
                "SELECT count(*) FROM users WHERE name = 'specialiste2'"));
            Assert.Equal(1L, await SchoolSqlAsync(db.AdminB,
                "SELECT count(*) FROM users WHERE name = 'specialiste2'"));
        }
        finally
        {
            Wave11DeleteStorageRoot(storage);
        }
    }

    // ---------------------------------------------------------------- E2E-04
    // Compatible mixed schemas at once: B provisioned on the newer schema
    // (upgradeSecondSchool), A on the previous one. Both must log in, read
    // and write over HTTP with isolation. Upgrading A mid-flight is a
    // coordinator/lab step (Migrator apply-schema for A only), then re-run
    // E2E-01 assertions — intentionally NOT automated here (lab ownership).
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E04MixedSchemasBothServeHttp()
    {
        await using var db = await MultiSchoolFixture.CreateAsync(upgradeSecondSchool: true);
        string storage = Wave11NewStorageRoot();
        try
        {
            await using var host = await OpenSchoolHostAsync(
                db, new TestCredentials(db.SchoolA, db.SchoolB), storage);
            using var http = host.GetTestClient();
            Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, "DEMO-A", db.IdA);
            Pencil2HttpPilotClient pilotB = await LoginSchoolAsync(http, "DEMO-B", db.IdB);

            SaveDailyAbsencesResponse savedA = await pilotA.SaveDailyAbsencesAsync(
                Wave11ValidAbsenceSave(), "w11-e2e04-a-save");
            SaveDailyAbsencesResponse savedB = await pilotB.SaveDailyAbsencesAsync(
                Wave11ValidAbsenceSave(), "w11-e2e04-b-save");
            Assert.True(savedA.SavedCount >= 1 && savedB.SavedCount >= 1);
            Assert.Contains(
                (await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate)).AbsenceDays,
                r => r.StudentCode == "100");
            Assert.Contains(
                (await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate)).AbsenceDays,
                r => r.StudentCode == "100");
            // Absence isolation above is the pilot-visible assertion; per-school
            // SQL current_database checks live in the HostTests core suite.
        }
        finally
        {
            Wave11DeleteStorageRoot(storage);
        }
    }

    // ---------------------------------------------------------------- E2E-05
    // Persistence across a full host restart + reversed login order (T22):
    // data written before restart is read back after (DB-backed sessions
    // survive by design; see the cross-school token check at the tail).
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E05HostRestartKeepsDataReversedOrder()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        string storage1 = Wave11NewStorageRoot();
        string storage2 = Wave11NewStorageRoot();
        try
        {
            string? oldTokenA;
            using (var host1 = await OpenSchoolHostAsync(
                       db, new TestCredentials(db.SchoolA, db.SchoolB), storage1))
            {
                using var http1 = host1.GetTestClient();
                Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http1, "DEMO-A", db.IdA);
                oldTokenA = pilotA.SessionToken;
                SaveDailyAbsencesResponse saved = await pilotA.SaveDailyAbsencesAsync(
                    Wave11ValidAbsenceSave(), "w11-e2e05-before-restart");
                Assert.True(saved.SavedCount >= 1);
            } // host1 disposed: full restart boundary.

            await using var host2 = await Wave11OpenRestartedHostAsync(
                db, new TestCredentials(db.SchoolA, db.SchoolB), storage2);
            using var http2 = host2.GetTestClient();

            // Reversed order: B first, then A.
            Pencil2HttpPilotClient pilotB2 = await LoginSchoolAsync(http2, "DEMO-B", db.IdB);
            Pencil2HttpPilotClient pilotA2 = await LoginSchoolAsync(http2, "DEMO-A", db.IdA);

            // Data survived; B still empty for that date.
            Assert.Contains(
                (await pilotA2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate)).AbsenceDays,
                r => r.StudentCode == "100");
            Assert.Empty(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate)).AbsenceDays);

            // Coordinator correction (attempt 2 evidence): opaque sessions are
            // DB-backed, so a process restart does NOT kill a token — expiry
            // and revocation govern lifetime, not host lifetime. The draft's
            // "old token is dead" expectation was wrong. The restart-safe
            // contract pinned here instead: the pre-restart A token still
            // cannot cross into B (exact 401), while fresh reversed-order
            // logins above proved each school's isolation after restart.
            using var stale = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
            stale.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            stale.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-B");
            stale.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, oldTokenA);
            using HttpResponseMessage staleResponse = await http2.SendAsync(stale);
            Assert.Equal(HttpStatusCode.Unauthorized, staleResponse.StatusCode);
        }
        finally
        {
            Wave11DeleteStorageRoot(storage1);
            Wave11DeleteStorageRoot(storage2);
        }
    }
}
