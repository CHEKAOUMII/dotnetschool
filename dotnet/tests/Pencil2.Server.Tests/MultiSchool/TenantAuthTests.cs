using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Tenancy;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Server.Endpoints;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Pencil2.Server.Tenancy.Routing;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Batch-05 acceptance for multi-school authentication (spec 2.2: T01–T07, T20)
/// against one synthetic host with two independent school databases. The host is
/// composed exactly as production will be: tenant hosting + tenant authentication,
/// then the existing endpoint groups. T02's timing protocol follows D08 (adopted for
/// the synthetic experiment in wave-3/implementation.md): warmup, then three
/// interleaved rounds of 100 samples per case, 429 responses excluded by a high
/// per-host limit and asserted separately.
/// </summary>
public sealed class TenantAuthTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string CodeA = "DEMO-A";
    private const string CodeB = "DEMO-B";
    private const string Version = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string DirectorPassword = "Director#2026";
    private const string TempPassword = "Temp#2026xZ";
    private const string StudentAName = "أحمد التجريبي";
    private const string StudentBName = "سلمى التجريبية";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void T02SchoolAndAccountLimitsAreIndependent()
    {
        using var limits = new TenantLoginLimits(Microsoft.Extensions.Options.Options.Create(
            new ServerOptions { TenantAccountLoginLimit = 1, TenantLoginLimit = 3 }));
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        Assert.True(limits.Admit(first, "directeur"));
        Assert.False(limits.Admit(first, " DIRECTEUR "));
        Assert.True(limits.Admit(first, "second"));
        Assert.False(limits.Admit(first, "third"));
        Assert.True(limits.Admit(second, "directeur"));
    }

    [PostgreSql19Fact]
    public async Task T01MissingOrConflictingSchoolCodeRejectedBeforeAnySchoolConnection()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http = app.GetTestClient();

        (HttpStatusCode loginStatus, LoginResponse? loginBody, _) = await LoginAsync(http, CodeA, "directeur", DirectorPassword);
        Assert.Equal(HttpStatusCode.OK, loginStatus);
        Assert.NotNull(loginBody);
        LoginResponse login = loginBody!;
        int callsAfterLogin = credentials.Calls;

        // Missing school code on a school route and on login.
        using (HttpResponseMessage missing = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", code: null, token: login!.SessionToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Equal("SCHOOL_CODE_REQUIRED", (await ReadErrorAsync(missing)).Code);
        }

        using (HttpResponseMessage missingLogin = await SendLoginRawAsync(http, codeHeader: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingLogin.StatusCode);
            Assert.Equal("SCHOOL_CODE_REQUIRED", (await ReadErrorAsync(missingLogin)).Code);
        }

        // Two conflicting codes: repeated headers and one comma-joined header.
        using (HttpRequestMessage request = CredentialRequest(HttpMethod.Get, "/api/v1/auth/me", token: login.SessionToken))
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, CodeA);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, CodeB);
            using HttpResponseMessage conflict = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
            Assert.Equal("SCHOOL_CODE_CONFLICT", (await ReadErrorAsync(conflict)).Code);
        }

        using (HttpRequestMessage request = CredentialRequest(HttpMethod.Get, "/api/v1/auth/me", token: login.SessionToken))
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, CodeA + "," + CodeB);
            using HttpResponseMessage conflict = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
            Assert.Equal("SCHOOL_CODE_CONFLICT", (await ReadErrorAsync(conflict)).Code);
        }

        // Unnormalizable code.
        using (HttpResponseMessage invalid = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", code: "bad code!", token: login.SessionToken))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("SCHOOL_CODE_INVALID", (await ReadErrorAsync(invalid)).Code);
        }

        // Zero school connections were opened by the rejected requests.
        Assert.Equal(callsAfterLogin, credentials.Calls);
    }

    [PostgreSql19Fact]
    public async Task T02UnknownSchoolUnknownAccountAndWrongPasswordFailUniformly()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http = app.GetTestClient();

        ApiErrorResponse unknownSchool = await LoginErrorAsync(http, "DEMO-UNKNOWN", "directeur", "Whatever#2026");

        // The unknown school never reached credential resolution (no school connection).
        Assert.Equal(0, credentials.Calls);

        ApiErrorResponse unknownAccount = await LoginErrorAsync(http, CodeA, "ghost-account", "Whatever#2026");
        ApiErrorResponse wrongPassword = await LoginErrorAsync(http, CodeA, "directeur", "WrongPassword#1");

        AssertUniformCredentialFailure(unknownSchool);
        AssertUniformCredentialFailure(unknownAccount);
        AssertUniformCredentialFailure(wrongPassword);
        Assert.Equal(unknownSchool.Code, unknownAccount.Code);
        Assert.Equal(unknownSchool.Message, unknownAccount.Message);
        Assert.Equal(unknownSchool.Message, wrongPassword.Message);

        // The same uniform failure covers password change with an unknown school.
        var changeBody = new ChangePasswordRequest("directeur", TempPassword, "Replacement#2026");
        using HttpRequestMessage request = CredentialRequest(HttpMethod.Post, "/api/v1/auth/change-password", code: "DEMO-UNKNOWN", body: changeBody);
        using HttpResponseMessage response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        AssertUniformCredentialFailure(await ReadErrorAsync(response));
    }

    [PostgreSql19Fact]
    public async Task T02SourceRateLimitRejectsBeforeSchoolConnection()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials, authRateLimit: 3);
        using var http = app.GetTestClient();

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await LoginErrorAsync(http, CodeA, "directeur", "WrongPassword#" + attempt);
        }

        // Wave-8 coordinator adaptation: the router caches one verified source
        // per route fingerprint, so credential resolution runs once for the
        // three admitted attempts (later ones reuse the cached destination and
        // still authenticate inside the school database). The invariant under
        // test is unchanged: admitted attempts reach resolution, the limited
        // attempt is rejected before any further resolution.
        int callsAfterAdmitted = credentials.Calls;
        Assert.True(callsAfterAdmitted >= 1, $"Admitted attempts should reach credential resolution, got {callsAfterAdmitted}.");

        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", code: CodeA,
            body: new LoginRequest("directeur", "WrongPassword#4"));
        using HttpResponseMessage limited = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("RATE_LIMITED", (await ReadErrorAsync(limited)).Code);
        Assert.Equal(callsAfterAdmitted, credentials.Calls);
    }

    [PostgreSql19Fact]
    public async Task T02LoginFailureTimingIsUniformAcrossRounds()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials, authRateLimit: 1_000_000);
        using var http = app.GetTestClient();

        string[] caseNames = ["unknown-school", "unknown-account", "wrong-password"];

        async Task SampleAsync(string caseName)
        {
            HttpResponseMessage response = caseName switch
            {
                "unknown-school" => await SendLoginRawAsync(http, codeHeader: "DEMO-UNKNOWN", userName: "directeur", password: "WrongPassword#1"),
                "unknown-account" => await SendLoginRawAsync(http, codeHeader: CodeA, userName: "ghost-account", password: "WrongPassword#1"),
                _ => await SendLoginRawAsync(http, CodeA, "directeur", "WrongPassword#1"),
            };

            using (response)
            {
                _ = await response.Content.ReadAsStringAsync();
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
        }

        // Warmup under the same conditions as the measurement rounds.
        for (int warmup = 0; warmup < 5; warmup++)
        {
            foreach (string caseName in caseNames)
            {
                await ResetAttemptsAsync(db.AdminA);
                await SampleAsync(caseName);
            }
        }

        for (int round = 0; round < 3; round++)
        {
            var samples = caseNames.ToDictionary(name => name, _ => new List<double>(), StringComparer.Ordinal);
            for (int i = 0; i < 100; i++)
            {
                // Interleaved order, rotating the starting case each round.
                for (int offset = 0; offset < caseNames.Length; offset++)
                {
                    string caseName = caseNames[(i + round + offset) % caseNames.Length];
                    if (caseName == "wrong-password")
                    {
                        await ResetAttemptsAsync(db.AdminA);
                    }
                    var stopwatch = Stopwatch.StartNew();
                    await SampleAsync(caseName);
                    stopwatch.Stop();
                    samples[caseName].Add(stopwatch.Elapsed.TotalMilliseconds);
                }
            }

            double[] medians = caseNames.Select(name => Median(samples[name])).ToArray();
            double[] p95s = caseNames.Select(name => Percentile95(samples[name])).ToArray();
            output.WriteLine(FormattableString.Invariant(
                $"round {round+1} median_ms {medians[0]:F2} {medians[1]:F2} {medians[2]:F2} p95_ms {p95s[0]:F2} {p95s[1]:F2} {p95s[2]:F2}"));
            double minMedian = medians.Min();
            double minP95 = p95s.Min();

            Assert.True(
                medians.Max() - minMedian <= 0.10 * minMedian,
                $"Round {round}: median spread {medians.Max() - minMedian:0.0}ms exceeds 10% of {minMedian:0.0}ms (medians: {string.Join(", ", medians.Select(v => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}).");
            Assert.True(
                p95s.Max() - minP95 <= 0.15 * minP95,
                $"Round {round}: p95 spread {p95s.Max() - minP95:0.0}ms exceeds 15% of {minP95:0.0}ms (p95s: {string.Join(", ", p95s.Select(v => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}).");
        }
    }

    [PostgreSql19Fact]
    public async Task T03SessionFromOtherSchoolRejectedWithoutDataOrChanges()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        await SeedDirectorOnlyAsync(db.AdminB, StudentBName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http = app.GetTestClient();

        LoginResponse loginA = await LoginOkAsync(http, CodeA);
        LoginResponse loginB = await LoginOkAsync(http, CodeB);

        // Own-school probe returns only that school's student.
        using (HttpResponseMessage own = await SendAsync(http, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, loginA.SessionToken))
        {
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
            string raw = await own.Content.ReadAsStringAsync();
            Assert.Contains(StudentAName, raw, StringComparison.Ordinal);
            Assert.DoesNotContain(StudentBName, raw, StringComparison.Ordinal);
        }

        // Cross-school session is rejected on a data probe and on account administration.
        foreach (string path in new[] { "/api/v1/probe/whoami", "/api/v1/admin/users", "/api/v1/auth/me" })
        {
            using HttpResponseMessage cross = await SendAsync(http, HttpMethod.Get, path, CodeB, loginA.SessionToken);
            Assert.Equal(HttpStatusCode.Unauthorized, cross.StatusCode);
            string body = await cross.Content.ReadAsStringAsync();
            Assert.DoesNotContain(StudentBName, body, StringComparison.Ordinal);
            Assert.DoesNotContain("directeur", body, StringComparison.Ordinal);

            using HttpResponseMessage reverse = await SendAsync(http, HttpMethod.Get, path, CodeA, loginB.SessionToken);
            Assert.Equal(HttpStatusCode.Unauthorized, reverse.StatusCode);
        }

        // Nothing in B changed: its own director still works and sees only B data.
        using HttpResponseMessage ownB = await SendAsync(http, HttpMethod.Get, "/api/v1/probe/whoami", CodeB, loginB.SessionToken);
        Assert.Equal(HttpStatusCode.OK, ownB.StatusCode);
        Assert.Contains(StudentBName, await ownB.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [PostgreSql19Fact]
    public async Task T04ConcurrentLoginsWithSameIdentityReturnOwnSchool()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        await SeedDirectorOnlyAsync(db.AdminB, StudentBName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var httpA = app.GetTestClient();
        using var httpB = app.GetTestClient();

        Task<(HttpStatusCode Status, LoginResponse? Body, string Raw)> loginTaskA =
            LoginAsync(httpA, CodeA, "directeur", DirectorPassword);
        Task<(HttpStatusCode Status, LoginResponse? Body, string Raw)> loginTaskB =
            LoginAsync(httpB, CodeB, "directeur", DirectorPassword);
        (HttpStatusCode statusA, LoginResponse? loginABody, _) = await loginTaskA;
        (HttpStatusCode statusB, LoginResponse? loginBBody, _) = await loginTaskB;
        Assert.Equal(HttpStatusCode.OK, statusA);
        Assert.Equal(HttpStatusCode.OK, statusB);
        Assert.NotNull(loginABody);
        Assert.NotNull(loginBBody);
        LoginResponse loginA = loginABody!;
        LoginResponse loginB = loginBBody!;

        // Identical user id and name, distinct school identities from the registry.
        Assert.Equal(loginA.Session.UserId, loginB.Session.UserId);
        Assert.Equal(db.IdA, loginA.Session.School!.TenantId);
        Assert.Equal(CodeA, loginA.Session.School.LoginCode);
        Assert.Equal(db.IdB, loginB.Session.School!.TenantId);
        Assert.Equal(CodeB, loginB.Session.School.LoginCode);
        Assert.True(loginA.Session.School.AccessGeneration >= 1);
        Assert.NotEqual(loginA.SessionToken, loginB.SessionToken);

        using HttpResponseMessage probeA = await SendAsync(httpA, HttpMethod.Get, "/api/v1/probe/whoami", CodeA, loginA.SessionToken);
        using HttpResponseMessage probeB = await SendAsync(httpB, HttpMethod.Get, "/api/v1/probe/whoami", CodeB, loginB.SessionToken);
        Assert.Contains(StudentAName, await probeA.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(StudentBName, await probeB.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [PostgreSql19Fact]
    public async Task T05PasswordChangeReferenceCannotCrossSchoolsAndIsOneUse()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolAsync(
            db.AdminA, StudentAName,
            [new SeedUser(1, "directeur", Roles.Directeur, TempPassword, MustChange: true),
             new SeedUser(3, "temp-second", Roles.Specialiste, TempPassword, MustChange: true)]);
        await SeedSchoolAsync(
            db.AdminB, StudentBName,
            [new SeedUser(1, "directeur", Roles.Directeur, TempPassword, MustChange: true)]);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http = app.GetTestClient();

        // Sign-in with a temporary password issues a one-use reference, no session.
        using HttpResponseMessage loginA = await SendLoginRawAsync(http, CodeA, "directeur", TempPassword);
        Assert.Equal(HttpStatusCode.Forbidden, loginA.StatusCode);
        ApiErrorResponse required = await ReadErrorAsync(loginA);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, required.Code);
        Assert.False(string.IsNullOrWhiteSpace(required.PasswordChangeReference));
        string referenceA = required.PasswordChangeReference!;

        // Presenting A's reference under B's code is rejected and B is untouched:
        // B still demands a change with the original temporary password.
        ChangePasswordRequest cross = new("directeur", TempPassword, "Replacement#2026") { PasswordChangeReference = referenceA };
        using (HttpResponseMessage crossResponse = await SendChangePasswordAsync(http, CodeB, cross))
        {
            Assert.Equal(HttpStatusCode.BadRequest, crossResponse.StatusCode);
            Assert.Equal("PASSWORD_CHANGE_REFERENCE_INVALID", (await ReadErrorAsync(crossResponse)).Code);
        }

        using HttpResponseMessage loginB = await SendLoginRawAsync(http, CodeB, "directeur", TempPassword);
        Assert.Equal(HttpStatusCode.Forbidden, loginB.StatusCode);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, (await ReadErrorAsync(loginB)).Code);

        // A reference is required in multi-school mode.
        using (HttpResponseMessage missing = await SendChangePasswordAsync(http, CodeA, new ChangePasswordRequest("directeur", TempPassword, "Replacement#2026")))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            Assert.Equal("PASSWORD_CHANGE_REFERENCE_REQUIRED", (await ReadErrorAsync(missing)).Code);
        }

        async Task<string> ReissueAsync()
        {
            using var login = await SendLoginRawAsync(http, CodeA, "directeur", TempPassword);
            Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
            return Assert.IsType<string>((await ReadErrorAsync(login)).PasswordChangeReference);
        }

        async Task RejectAsync(string reference)
        {
            using var rejected = await SendChangePasswordAsync(http, CodeA,
                cross with { PasswordChangeReference = reference });
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("PASSWORD_CHANGE_REFERENCE_INVALID", (await ReadErrorAsync(rejected)).Code);
        }

        string nextReference = await ReissueAsync();
        await RejectAsync(referenceA);
        await using (var registry = new NpgsqlConnection(db.RegistryAdmin))
        {
            await registry.OpenAsync();
            await using var bump = new NpgsqlCommand(
                "UPDATE registry.tenants SET access_generation=access_generation+1 WHERE login_code_normalized='DEMO-A'", registry);
            Assert.Equal(1, await bump.ExecuteNonQueryAsync());
        }
        await RejectAsync(nextReference);
        string oldRevision = await ReissueAsync();
        await using (var school = new NpgsqlConnection(db.AdminA))
        {
            await school.OpenAsync();
            await using var bump = new NpgsqlCommand("UPDATE users SET revision=revision+1 WHERE id=1", school);
            Assert.Equal(1, await bump.ExecuteNonQueryAsync());
        }
        await RejectAsync(oldRevision);
        referenceA = await ReissueAsync();

        // The legitimate change succeeds in A and yields an A-bound session.
        ChangePasswordRequest legitimate = new("directeur", TempPassword, "Replacement#2026") { PasswordChangeReference = referenceA };
        using (HttpResponseMessage changed = await SendChangePasswordAsync(http, CodeA, legitimate))
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            LoginResponse? changedBody = await changed.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
            Assert.NotNull(changedBody);
            Assert.Equal(db.IdA, changedBody!.Session.School!.TenantId);
            Assert.Equal("Demo", changedBody.Session.School.TenantKind);
        }

        // Two concurrent attempts with one reference: exactly one succeeds.
        using HttpResponseMessage loginSecond = await SendLoginRawAsync(http, CodeA, "temp-second", TempPassword);
        string referenceSecond = (await ReadErrorAsync(loginSecond)).PasswordChangeReference!;
        Assert.False(string.IsNullOrWhiteSpace(referenceSecond));

        using var http1 = app.GetTestClient();
        using var http2 = app.GetTestClient();
        Task<HttpResponseMessage> attempt1 = SendChangePasswordAsync(http1, CodeA,
            new ChangePasswordRequest("temp-second", TempPassword, "WinnerOne#2026") { PasswordChangeReference = referenceSecond });
        Task<HttpResponseMessage> attempt2 = SendChangePasswordAsync(http2, CodeA,
            new ChangePasswordRequest("temp-second", TempPassword, "WinnerTwo#2026") { PasswordChangeReference = referenceSecond });
        HttpResponseMessage[] attempts = await Task.WhenAll(attempt1, attempt2);
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
        // Wave-11 strengthening (was W-6): pin the exact loser contract. The
        // loser either loses the one-use reference consume
        // (400 PASSWORD_CHANGE_REFERENCE_INVALID) or authenticates after the
        // winner already changed the password (401 INVALID_CREDENTIALS).
        HttpResponseMessage loser = Assert.Single(attempts, response => response.StatusCode != HttpStatusCode.OK);
        Assert.Contains(
            (loser.StatusCode, (await ReadErrorAsync(loser)).Code),
            new[]
            {
                (HttpStatusCode.BadRequest, "PASSWORD_CHANGE_REFERENCE_INVALID"),
                (HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS"),
            });
        foreach (HttpResponseMessage attempt in attempts)
        {
            attempt.Dispose();
        }

        // The temporary password no longer works; exactly one new password does.
        (HttpStatusCode tempLogin, _, _) = await LoginAsync(http, CodeA, "temp-second", TempPassword);
        Assert.Equal(HttpStatusCode.Unauthorized, tempLogin);
        (HttpStatusCode winnerOne, _, _) = await LoginAsync(http, CodeA, "temp-second", "WinnerOne#2026");
        (HttpStatusCode winnerTwo, _, _) = await LoginAsync(http, CodeA, "temp-second", "WinnerTwo#2026");
        // Wave-11 strengthening (was W-5): the loser is exactly 401, never a
        // 500/404 counted as "the other password lost".
        Assert.Equal(1, new[] { winnerOne, winnerTwo }.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, new[] { winnerOne, winnerTwo }.Count(status => status == HttpStatusCode.Unauthorized));
    }

    [PostgreSql19Fact]
    public async Task T06DisableAndRoleChangeInOneSchoolRevokeOnlyThatSchool()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolAsync(
            db.AdminA, StudentAName,
            [new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword, MustChange: false),
             new SeedUser(2, "specialiste", Roles.Specialiste, DirectorPassword, MustChange: false),
             new SeedUser(3, "censeur", Roles.Censeur, DirectorPassword, MustChange: false)]);
        await SeedSchoolAsync(
            db.AdminB, StudentBName,
            [new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword, MustChange: false),
             new SeedUser(2, "specialiste", Roles.Specialiste, DirectorPassword, MustChange: false)]);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http = app.GetTestClient();

        LoginResponse actorA = await LoginOkAsync(http, CodeA, "directeur");
        LoginResponse targetA = await LoginOkAsync(http, CodeA, "specialiste");
        LoginResponse roleTargetA = await LoginOkAsync(http, CodeA, "censeur");
        LoginResponse counterpartB = await LoginOkAsync(http, CodeB, "specialiste");

        long targetRevision = await GetRevisionAsync(http, CodeA, actorA.SessionToken, 2);
        using (HttpResponseMessage disabled = await SendAdminAsync(
            http, HttpMethod.Put, "/api/v1/admin/users/2/disabled", CodeA, actorA.SessionToken,
            new SetUserDisabledRequest(true, targetRevision)))
        {
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        }

        using (HttpResponseMessage me = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeA, targetA.SessionToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        // The same-numbered account in B keeps its session and row.
        using (HttpResponseMessage meB = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeB, counterpartB.SessionToken))
        {
            Assert.Equal(HttpStatusCode.OK, meB.StatusCode);
        }

        (bool disabledB, string roleB, _, _) = await GetUserStateAsync(db.AdminB, 2);
        Assert.False(disabledB);
        Assert.Equal(Roles.Specialiste, roleB);

        // Role change revokes the target's sessions in A only as well.
        long roleRevision = await GetRevisionAsync(http, CodeA, actorA.SessionToken, 3);
        using (HttpResponseMessage roleChanged = await SendAdminAsync(
            http, HttpMethod.Put, "/api/v1/admin/users/3/role", CodeA, actorA.SessionToken,
            new ChangeUserRoleRequest(Roles.Surveillant, roleRevision)))
        {
            Assert.Equal(HttpStatusCode.OK, roleChanged.StatusCode);
        }

        using (HttpResponseMessage meRole = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeA, roleTargetA.SessionToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, meRole.StatusCode);
        }

        // The actor's own session survives both changes, and B still has its director.
        using (HttpResponseMessage meActor = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeA, actorA.SessionToken))
        {
            Assert.Equal(HttpStatusCode.OK, meActor.StatusCode);
        }

        Assert.Equal(1, await CountActiveDirecteursAsync(db.AdminB));
    }

    [PostgreSql19Fact]
    public async Task T07ConcurrentDisableOfLastDirecteursKeepsOneActiveAndLeavesOtherSchoolAlone()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await RegisterAsync(db.RegistryAdmin, db.IdB, CodeB, db.SchoolB, "ref-b");
        await SeedSchoolAsync(
            db.AdminA, StudentAName,
            [new SeedUser(1, "directeur-one", Roles.Directeur, DirectorPassword, MustChange: false),
             new SeedUser(2, "directeur-two", Roles.Directeur, DirectorPassword, MustChange: false)]);
        await SeedSchoolAsync(
            db.AdminB, StudentBName,
            [new SeedUser(1, "directeur-one", Roles.Directeur, DirectorPassword, MustChange: false)]);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http1 = app.GetTestClient();
        using var http2 = app.GetTestClient();

        LoginResponse first = await LoginOkAsync(http1, CodeA, "directeur-one");
        LoginResponse second = await LoginOkAsync(http2, CodeA, "directeur-two");
        long revisionOfTwo = await GetRevisionAsync(http1, CodeA, first.SessionToken, 2);
        long revisionOfOne = await GetRevisionAsync(http2, CodeA, second.SessionToken, 1);

        Task<HttpResponseMessage> disableTwo = SendAdminAsync(
            http1, HttpMethod.Put, "/api/v1/admin/users/2/disabled", CodeA, first.SessionToken,
            new SetUserDisabledRequest(true, revisionOfTwo));
        Task<HttpResponseMessage> disableOne = SendAdminAsync(
            http2, HttpMethod.Put, "/api/v1/admin/users/1/disabled", CodeA, second.SessionToken,
            new SetUserDisabledRequest(true, revisionOfOne));
        HttpResponseMessage[] responses = await Task.WhenAll(disableTwo, disableOne);

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        // Wave-11 strengthening (was W-7/T07): the losing directeur's account
        // was disabled by the winner, so the loser is refused exactly as
        // 401 ACCOUNT_DISABLED (session live check) or 403 FORBIDDEN
        // (endpoint actor re-read under the account lock). LAST_DIRECTEUR
        // cannot be the race loser: RequireActiveDirecteurAsync runs before
        // the last-directeur guard in EfUserAdminStore.ChangeAsync.
        HttpResponseMessage disableLoser = Assert.Single(responses, response => response.StatusCode != HttpStatusCode.OK);
        Assert.Contains(
            (disableLoser.StatusCode, (await ReadErrorAsync(disableLoser)).Code),
            new[]
            {
                (HttpStatusCode.Unauthorized, "ACCOUNT_DISABLED"),
                (HttpStatusCode.Forbidden, "FORBIDDEN"),
            });
        foreach (HttpResponseMessage response in responses)
        {
            response.Dispose();
        }

        Assert.Equal(1, await CountActiveDirecteursAsync(db.AdminA));
        Assert.Equal(1, await CountActiveDirecteursAsync(db.AdminB));
    }

    [PostgreSql19Fact]
    public async Task T20OldOrMissingClientVersionRejectedBeforeSchoolRead()
    {
        await using var db = await MultiSchoolFixture.CreateAsync();
        await RegisterAsync(db.RegistryAdmin, db.IdA, CodeA, db.SchoolA, "ref-a");
        await SeedDirectorOnlyAsync(db.AdminA, StudentAName);
        var credentials = new TestCredentials(db.SchoolA, db.SchoolB);
        await using var app = await CreateHostAsync(db, credentials);
        using var http = app.GetTestClient();

        foreach ((string? version, string expectedCode) in new (string?, string)[]
        {
            (null, "APP_VERSION_REQUIRED"),
            ("0.2.0", "APP_VERSION_OUTDATED"),
            ("not-a-version", "APP_VERSION_INVALID"),
        })
        {
            using HttpResponseMessage login = await SendLoginRawAsync(http, CodeA, "directeur", DirectorPassword, version: version);
            Assert.Equal(HttpStatusCode.UpgradeRequired, login.StatusCode);
            ApiErrorResponse error = await ReadErrorAsync(login);
            Assert.Equal(expectedCode, error.Code);
            Assert.Contains(Version, error.Message, StringComparison.Ordinal);
        }

        // The guard also covers password change and authenticated routes.
        using HttpResponseMessage change = await SendChangePasswordAsync(
            http, CodeA, new ChangePasswordRequest("directeur", TempPassword, "Replacement#2026"), version: "0.2.0");
        Assert.Equal(HttpStatusCode.UpgradeRequired, change.StatusCode);
        Assert.Equal(0, credentials.Calls);

        LoginResponse loginOk = await LoginOkAsync(http, CodeA);
        Assert.Equal(1, credentials.Calls);

        using (HttpResponseMessage me = await SendAsync(http, HttpMethod.Get, "/api/v1/auth/me", CodeA, loginOk.SessionToken, version: null))
        {
            Assert.Equal(HttpStatusCode.UpgradeRequired, me.StatusCode);
            Assert.Equal("APP_VERSION_REQUIRED", (await ReadErrorAsync(me)).Code);
        }

        Assert.Equal(1, credentials.Calls);
    }

    private static double Median(List<double> samples)
    {
        double[] sorted = samples.OrderBy(value => value).ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2.0;
    }

    private static double Percentile95(List<double> samples)
    {
        double[] sorted = samples.OrderBy(value => value).ToArray();
        int index = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static void AssertUniformCredentialFailure(ApiErrorResponse error)
    {
        Assert.Equal("INVALID_CREDENTIALS", error.Code);
        Assert.Equal("Authentication", error.FailureKind);
        Assert.Equal("اسم المستخدم أو كلمة المرور غير صحيحة", error.Message);
        Assert.Null(error.PasswordChangeReference);
    }

    private static async Task<WebApplication> CreateHostAsync(MultiSchoolFixture db, TestCredentials credentials, int authRateLimit = 10_000)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Server:MinClientVersion"] = Version;
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = authRateLimit.ToString(System.Globalization.CultureInfo.InvariantCulture);
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        AuthEndpointProtection.Add(builder);
        builder.Services.AddTenantHosting(db.RegistryReader, credentials);
        builder.Services.Configure<ServerOptions>(options =>
        {
            options.TenantLoginLimit = authRateLimit;
            options.TenantAccountLoginLimit = authRateLimit;
        });
        builder.Services.AddTenantAcademics();
        builder.Services.AddTenantAuthentication();
        builder.Services.AddSingleton<IServerCorrectionTokenService, ServerCorrectionTokenService>();
        builder.Services.AddSingleton<CalculationPreviewTokenService>();
        builder.Services.AddProblemDetails();

        WebApplication app = builder.Build();
        app.UseExceptionHandler();
        app.UseTenantAuthentication();
        app.MapTenantHealth();
        app.UseTenantAcademics();
        app.MapGet("/api/v1/probe/whoami", async (
            ServerRequestContextAccessor accessor,
            IDbContextFactory<Pencil2DbContext> factory,
            CancellationToken ct) =>
        {
            ServerRequestContext? ctx = accessor.Current;
            if (ctx is null)
            {
                return Results.Unauthorized();
            }

            await using Pencil2DbContext context = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            string student = await context.Students.Where(s => s.Id == 100)
                .Select(s => s.FullName).SingleAsync(ct).ConfigureAwait(false);
            return Results.Ok(new
            {
                UserId = ctx.Session.UserId,
                Role = ctx.Session.Role,
                Student = student,
                TenantId = ctx.Session.TenantId,
                Generation = ctx.Session.AccessGeneration,
            });
        });

        await app.StartAsync();
        return app;
    }

    private static HttpRequestMessage CredentialRequest(HttpMethod method, string path, string? code = CodeA, string? token = null, string? version = Version, string? operationId = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (version is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.AppVersion, version);
        }

        if (code is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, code);
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SessionToken, token);
        }

        if (operationId is not null)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.OperationId, operationId);
        }

        request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, "secondary_collegial");
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string path, string? code, string? token, string? version = Version)
    {
        using HttpRequestMessage request = CredentialRequest(method, path, code, token, version);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAdminAsync(HttpClient http, HttpMethod method, string path, string code, string token, object body)
    {
        using HttpRequestMessage request = CredentialRequest(
            method, path, code, token, Version, operationId: "op-" + Guid.NewGuid().ToString("N"), body: body);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendLoginRawAsync(HttpClient http, string? codeHeader, string userName = "directeur", string password = DirectorPassword, string? version = Version)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/login", codeHeader, version: version,
            body: new LoginRequest(userName, password));
        return await http.SendAsync(request);
    }

    private static async Task ResetAttemptsAsync(string adminConnection)
    {
        // Keep the account outside lockout so every sample performs real verify work.
        await using (var connection = new NpgsqlConnection(adminConnection))
        {
            await connection.OpenAsync();
            await using var delete = new NpgsqlCommand("DELETE FROM login_attempts WHERE user_id = 1", connection);
            await delete.ExecuteNonQueryAsync();
        }


    }

    private static async Task<HttpResponseMessage> SendChangePasswordAsync(HttpClient http, string code, ChangePasswordRequest body, string? version = Version)
    {
        using HttpRequestMessage request = CredentialRequest(
            HttpMethod.Post, "/api/v1/auth/change-password", code, version: version, body: body);
        return await http.SendAsync(request);
    }

    private static async Task<(HttpStatusCode Status, LoginResponse? Body, string Raw)> LoginAsync(HttpClient http, string code, string userName, string password)
    {
        using HttpResponseMessage response = await SendLoginRawAsync(http, code, userName, password);
        string raw = await response.Content.ReadAsStringAsync();
        LoginResponse? body = response.StatusCode == HttpStatusCode.OK
            ? JsonSerializer.Deserialize<LoginResponse>(raw, JsonOptions)
            : null;
        return (response.StatusCode, body, raw);
    }

    private static async Task<LoginResponse> LoginOkAsync(HttpClient http, string code, string userName = "directeur")
    {
        (HttpStatusCode status, LoginResponse? body, string raw) = await LoginAsync(http, code, userName, DirectorPassword);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(body);
        Assert.False(string.IsNullOrWhiteSpace(body!.SessionToken), raw);
        return body!;
    }

    private static async Task<ApiErrorResponse> LoginErrorAsync(HttpClient http, string code, string userName, string password)
    {
        using HttpResponseMessage response = await SendLoginRawAsync(http, code, userName, password);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        return await ReadErrorAsync(response);
    }

    private static async Task<ApiErrorResponse> ReadErrorAsync(HttpResponseMessage response)
    {
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(JsonOptions);
        Assert.NotNull(error);
        return error!;
    }

    private static async Task<long> GetRevisionAsync(HttpClient http, string code, string token, long userId)
    {
        using HttpResponseMessage response = await SendAsync(http, HttpMethod.Get, $"/api/v1/admin/users/{userId}", code, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        UserAdminDto? user = await response.Content.ReadFromJsonAsync<UserAdminDto>(JsonOptions);
        Assert.NotNull(user);
        return user!.Revision;
    }

    private sealed record SeedUser(long Id, string Name, string Role, string Password, bool MustChange);

    private static readonly PasswordHasher SharedHasher = new();

    private static async Task SeedDirectorOnlyAsync(string adminConnection, string studentName) =>
        await SeedSchoolAsync(adminConnection, studentName,
            [new SeedUser(1, "directeur", Roles.Directeur, DirectorPassword, MustChange: false)]);

    private static async Task SeedSchoolAsync(string adminConnection, string studentName, IReadOnlyList<SeedUser> users)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();

        foreach (SeedUser user in users)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
                VALUES (@id,@name,@full_name,@email,@role,@hash,false,@must_change,0,'2026-12-13T10:00:00.000Z')
                """;
            insert.Parameters.AddWithValue("id", user.Id);
            insert.Parameters.AddWithValue("name", user.Name);
            insert.Parameters.AddWithValue("full_name", user.Name);
            insert.Parameters.AddWithValue("email", user.Name + "@school.local");
            insert.Parameters.AddWithValue("role", user.Role);
            insert.Parameters.AddWithValue("hash", SharedHasher.Hash(user.Password));
            insert.Parameters.AddWithValue("must_change", user.MustChange);
            await insert.ExecuteNonQueryAsync();
        }

        await using var seed = new NpgsqlCommand("""
            INSERT INTO school_identity(key,value) VALUES ('logo','logo-seed');
            INSERT INTO school_years(school_year,state,start_date,end_date,created_at,updated_at)
                VALUES ('2026/2027','active','2026-08-01','2027-07-31','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO cycles(code,label_ar,sort_order,is_active,created_at,updated_at)
                VALUES ('secondary_collegial','إعدادي',2,true,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
                VALUES ('1AC','secondary_collegial','الأولى',1,true,false,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,is_active,
                                 normalizer_version,created_at,updated_at)
                VALUES ('1APIC-1','1APIC-1','1apic-1','secondary_collegial','1AC','2026/2027',true,1,'2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z');
            INSERT INTO students(id,code,full_name,birth_place,section,level,school_name,school_year,status,
                                 registration_type,cycle_code,created_at,updated_at)
                VALUES (100,'100',@student,'','1APIC-1','1AC','seed','2026/2027','active','new','secondary_collegial','2026-12-13T10:00:00.000Z','2026-12-13T10:00:00.000Z')
            """, connection);
        seed.Parameters.AddWithValue("student", studentName);
        await seed.ExecuteNonQueryAsync();
    }

    private static async Task RegisterAsync(string admin, Guid id, string code, string school, string reference)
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

    private static async Task<(bool Disabled, string Role, bool MustChange, long Revision)> GetUserStateAsync(string adminConnection, long userId)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT disabled, role, must_change_password, revision FROM users WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", userId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetBoolean(0), reader.GetString(1), reader.GetBoolean(2), reader.GetInt64(3));
    }

    private static async Task<long> CountActiveDirecteursAsync(string adminConnection)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM users WHERE NOT disabled AND role = 'directeur'", connection);
        return (long)(await command.ExecuteScalarAsync() ?? 0L);
    }

    private sealed class TestCredentials(string a, string b) : ITenantCredentialResolver
    {
        private int _calls;
        internal int Calls => Volatile.Read(ref _calls);

        public Task<string> ResolveAsync(string clusterId, string credentialRef, long credentialVersion, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _calls);
            return Task.FromResult((clusterId, credentialRef, credentialVersion) switch
            {
                ("synthetic", "ref-a", 1) => a,
                ("synthetic", "ref-b", 1) => b,
                _ => throw new InvalidOperationException(),
            });
        }
    }
}

/// <summary>
/// Single-school pattern preservation: optional tenant fields stay absent and the
/// legacy password-change flow works without a reference.
/// </summary>
public sealed class TenantAuthSingleSchoolTests : IClassFixture<Pencil2ServerTestFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Pencil2ServerTestFactory _factory;

    public TenantAuthSingleSchoolTests(Pencil2ServerTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SingleSchoolLoginOmitsSchoolAndLegacyPasswordChangeNeedsNoReference()
    {
        using HttpClient http = _factory.CreateClient();

        using HttpResponseMessage login = await http.PostAsJsonAsync(
            "/api/v1/auth/login",
            new LoginRequest(Pencil2ServerTestFactory.SupervisorUserName, Pencil2ServerTestFactory.TestPassword),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        string loginRaw = await login.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\"school\"", loginRaw, StringComparison.Ordinal);
        LoginResponse? loginBody = JsonSerializer.Deserialize<LoginResponse>(loginRaw, JsonOptions);
        Assert.NotNull(loginBody);
        Assert.Null(loginBody!.Session.School);

        // A must-change account gets no reference in single-school mode, and the
        // legacy change (no reference presented) still succeeds.
        const string userName = "must-change-single";
        long userId = await CreateUserAsync(userName);
        try
        {
            using HttpResponseMessage required = await http.PostAsJsonAsync(
                "/api/v1/auth/login",
                new LoginRequest(userName, Pencil2ServerTestFactory.TestPassword),
                JsonOptions);
            Assert.Equal(HttpStatusCode.Forbidden, required.StatusCode);
            string requiredRaw = await required.Content.ReadAsStringAsync();
            Assert.DoesNotContain("passwordChangeReference", requiredRaw, StringComparison.OrdinalIgnoreCase);

            using HttpResponseMessage changed = await http.PostAsJsonAsync(
                "/api/v1/auth/change-password",
                new ChangePasswordRequest(userName, Pencil2ServerTestFactory.TestPassword, "Replacement#2026"),
                JsonOptions);
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
            LoginResponse? changedBody = await changed.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
            Assert.NotNull(changedBody);
            Assert.Null(changedBody!.Session.School);
        }
        finally
        {
            await using Pencil2DbContext db = _factory.CreateDbContext();
            UserAccount? row = await db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (row is not null)
            {
                db.Users.Remove(row);
                await db.SaveChangesAsync();
            }
        }
    }

    private async Task<long> CreateUserAsync(string userName)
    {
        IPasswordHasher hasher = _factory.Services.GetRequiredService<IPasswordHasher>();
        await using Pencil2DbContext db = _factory.CreateDbContext();
        UserAccount user = new()
        {
            Name = userName,
            FullName = userName,
            Email = userName + "@school.local",
            Role = Roles.Directeur,
            PasswordHash = hasher.Hash(Pencil2ServerTestFactory.TestPassword),
            Disabled = false,
            MustChangePassword = true,
            CreatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }
}
