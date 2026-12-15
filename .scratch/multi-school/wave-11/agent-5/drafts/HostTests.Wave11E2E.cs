// ============================================================================
// WAVE 11 — TRACK 5 DRAFT (prepared in .scratch/multi-school/wave-11/agent-5/)
// NOT COMPILED. NOT RUN. Do not merge while Wave 10 is still writing the tree.
//
// Coordinator merge instructions (after Wave 10 is delivered and frozen):
//   1. Copy this file verbatim to:
//      dotnet/tests/Pencil2.Server.Tests/MultiSchool/HostTests.Wave11E2E.cs
//      It is a `partial` of the existing HostTests class, so it reuses the
//      existing private helpers (OpenSchoolHostAsync, LoginSchoolAsync,
//      TestCredentials, RegisterAsync/SeedAsync via OpenSchoolHostAsync,
//      SchoolSqlAsync, Password, Year) with NO edits to any existing file.
//   2. dotnet build Pencil2.Server.Tests (expect to fix at most trivial
//      usings/field names flagged by TODO(merge) comments below).
//   3. Run on a fresh private PG19 loopback lab, sequentially:
//      dotnet test dotnet/tests/Pencil2.Server.Tests/Pencil2.Server.Tests.csproj \
//        --filter "FullyQualifiedName~Wave11TwoSchoolE2E" \
//        -p:XunitMaxParallelThreads=1
//      with PENCIL2_REQUIRE_POSTGRES_TESTS=1 (see runbook-checks.ps1).
//   4. Add the filter above to .github/workflows/dotnet.yml +
//      verify_required_tests.py DEFAULT_REQUIRED_TESTS (coordinator-owned).
//
// KNOWN BLOCKER for E2E-02 (gap G-1, wave-10 readiness checklist):
//   session of school A under school code B currently answers 503, while the
//   contract asserted here is exact 401. Do NOT weaken the assertion to
//   force green. Resolve the contract with the auth owner first, then run.
//
// Covers spec T03/T04/T09/T10/T16/T18/T22 at HTTP+real-pilot-client level
// (TestServer transport; true TCP loopback is E2E-06 in the client draft).
// ============================================================================

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

public sealed partial class HostTests
{
    private static readonly DateOnly Wave11AbsenceDate = new(2026, 9, 4);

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
    public async Task Wave11TwoSchoolE2E01_RealOpsPersistReadBackAndIsolate()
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
            // TODO(merge): confirm UserAdminDto member name (UserName) on the frozen tree.
            Assert.Contains(directoryA, u => u.UserName == "specialiste2");
            DailyAbsencesScreenResponse screenA =
                await pilotA.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate);
            Assert.Contains(screenA.AbsenceDays, row => row.StudentCode == "100");

            var directoryB = await pilotB.GetUserDirectoryAsync();
            Assert.DoesNotContain(directoryB, u => u.UserName == "specialiste2");
            DailyAbsencesScreenResponse screenB =
                await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate);
            Assert.Empty(screenB.AbsenceDays);
            Assert.Equal(0L, await SchoolSqlAsync(db.AdminB,
                "SELECT count(*) FROM absence_days WHERE student_code = '100'"));
            // TODO(merge): confirm absence_days/student_code column names on frozen tree;
            // if different, replace with the SQL used by the wave-10 absence read-back.

            // Mirror write in B (different date), prove A does not see it.
            SaveDailyAbsencesRequest saveB = new(
                "2026/2027", "1APIC-1", new DateOnly(2026, 9, 7),
                [new DailyAbsenceRowDto("100", "unjustified", 1, false, SlotKey: "8-9")],
                []) { ExpectedDayRows = [] };
            SaveDailyAbsencesResponse savedB = await pilotB.SaveDailyAbsencesAsync(
                saveB, "w11-e2e01-b-absence-save");
            Assert.True(savedB.SavedCount >= 1);
            Assert.Contains(
                await pilotB.GetDailyAbsencesScreenAsync(Year, "1APIC-1", new DateOnly(2026, 9, 7)),
                s => s.AbsenceDays.Any(r => r.StudentCode == "100"));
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
    // BLOCKER G-1: expected 401 below; server currently answers 503 (wave-10
    // checklist). Keep exact; resolve the contract first (see file header).
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E02_CrossSessionRejectedExactlyNoWrites()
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
                db.AdminB, "SELECT count(*) FROM users"));

            // Session A under code B, and session B under code A: exact 401, no data.
            using HttpResponseMessage crossAB = await http.SendAsync(CrossRequest("DEMO-B", pilotA.SessionToken));
            Assert.Equal(HttpStatusCode.Unauthorized, crossAB.StatusCode); // G-1: today 503.
            using HttpResponseMessage crossBA = await http.SendAsync(CrossRequest("DEMO-A", pilotB.SessionToken));
            Assert.Equal(HttpStatusCode.Unauthorized, crossBA.StatusCode); // G-1: today 503.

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
                db.AdminB, "SELECT count(*) FROM users")));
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
    public async Task Wave11TwoSchoolE2E03_SameOperationIdOneEffectPerSchool()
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
    public async Task Wave11TwoSchoolE2E04_MixedSchemasBothServeHttp()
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
            // Each screen shows only its own student name (seeded differently).
            // TODO(merge): assert via school-identity/probe on frozen tree if a
            // pilot-visible student-name read exists; absence isolation above
            // plus SQL current_database checks in HostTests are the fallback.
        }
        finally
        {
            Wave11DeleteStorageRoot(storage);
        }
    }

    // ---------------------------------------------------------------- E2E-05
    // Persistence across a full host restart + reversed login order (T22):
    // data written before restart is read back after; old sessions are dead.
    [PostgreSql19Fact]
    public async Task Wave11TwoSchoolE2E05_HostRestartKeepsDataReversedOrder()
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

            await using var host2 = await OpenSchoolHostAsync(
                db, new TestCredentials(db.SchoolA, db.SchoolB), storage2);
            using var http2 = host2.GetTestClient();

            // Reversed order: B first, then A.
            Pencil2HttpPilotClient pilotB2 = await LoginSchoolAsync(http2, "DEMO-B", db.IdB);
            Pencil2HttpPilotClient pilotA2 = await LoginSchoolAsync(http2, "DEMO-A", db.IdA);

            // Data survived; B still empty for that date; old token is dead.
            Assert.Contains(
                (await pilotA2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate)).AbsenceDays,
                r => r.StudentCode == "100");
            Assert.Empty(
                (await pilotB2.GetDailyAbsencesScreenAsync(Year, "1APIC-1", Wave11AbsenceDate)).AbsenceDays);

            using var stale = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
            stale.Headers.TryAddWithoutValidation(
                Pencil2HttpHeaders.AppVersion, Pencil2HttpHeaders.SyntheticTenantVersion);
            stale.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, "DEMO-A");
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
