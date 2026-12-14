using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Pencil2.Server.Security;
using Pencil2.Server.Tenancy;
using Xunit;

namespace Pencil2.Server.Tests.MultiSchool;

// Wave 4 batch 09 (spec 2.2): T01-T07 and T20 through the real
// SyntheticSchoolHost endpoints (registry + two school databases).
// T02 timing is deliberately not duplicated here: the isolated required
// case is TenantAuthTests.T02LoginFailureTimingIsUniformAcrossRounds,
// run alone in its own TRX under the D08 thresholds (decisions-before-05.md).
public sealed partial class HostTests
{
    private const string W4AuthCodeA = "DEMO-A";
    private const string W4AuthCodeB = "DEMO-B";
    private const string W4AuthVersion = Pencil2HttpHeaders.SyntheticTenantVersion;
    private const string W4AuthInvalidCredentialsMessage = "اسم المستخدم أو كلمة المرور غير صحيحة";

    private static readonly JsonSerializerOptions W4AuthJsonOptions = new(JsonSerializerDefaults.Web);

    [PostgreSql19Fact]
    public Task Wave4T01MissingOrConflictingSchoolCodeRejectedBeforeSchoolConnection() => W4AuthWithSchoolsAsync(async (db, host, credentials, _) =>
    {
        using HttpClient http = host.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/healthz")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/readyz")).StatusCode);
        Assert.Equal(0, credentials.Calls);

        Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(http, W4AuthCodeA, db.IdA);
        int callsAfterLogin = credentials.Calls;
        Assert.True(callsAfterLogin > 0);

        using HttpResponseMessage missingMe = await W4AuthSendAsync(http, HttpMethod.Get, "/api/v1/auth/me", code: null, token: pilotA.SessionToken, includeDestination: false);
        Assert.Equal(HttpStatusCode.BadRequest, missingMe.StatusCode);
        Assert.Equal("SCHOOL_CODE_REQUIRED", (await W4AuthReadErrorAsync(missingMe)).Code);
        Assert.False(missingMe.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));

        using HttpResponseMessage missingLogin = await W4AuthLoginRawAsync(http, code: null, userName: "directeur", password: Password);
        Assert.Equal(HttpStatusCode.BadRequest, missingLogin.StatusCode);
        Assert.Equal("SCHOOL_CODE_REQUIRED", (await W4AuthReadErrorAsync(missingLogin)).Code);

        using HttpResponseMessage missingChange = await W4AuthChangePasswordRawAsync(http, code: null, new ChangePasswordRequest("directeur", Password, "Replacement#2026"));
        Assert.Equal(HttpStatusCode.BadRequest, missingChange.StatusCode);
        Assert.Equal("SCHOOL_CODE_REQUIRED", (await W4AuthReadErrorAsync(missingChange)).Code);

        using HttpRequestMessage duplicate = W4AuthRequest(HttpMethod.Get, "/api/v1/auth/me", code: null, token: pilotA.SessionToken, includeDestination: false);
        duplicate.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, W4AuthCodeA);
        duplicate.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, W4AuthCodeB);
        using HttpResponseMessage conflict = await http.SendAsync(duplicate);
        Assert.Equal(HttpStatusCode.BadRequest, conflict.StatusCode);
        Assert.Equal("SCHOOL_CODE_CONFLICT", (await W4AuthReadErrorAsync(conflict)).Code);

        using HttpResponseMessage commaConflict = await W4AuthSendAsync(http, HttpMethod.Get, "/api/v1/auth/me", code: W4AuthCodeA + "," + W4AuthCodeB, token: pilotA.SessionToken, includeDestination: false);
        Assert.Equal(HttpStatusCode.BadRequest, commaConflict.StatusCode);
        Assert.Equal("SCHOOL_CODE_CONFLICT", (await W4AuthReadErrorAsync(commaConflict)).Code);

        using HttpResponseMessage invalid = await W4AuthSendAsync(http, HttpMethod.Get, "/api/v1/auth/me", code: "bad code!", token: pilotA.SessionToken, includeDestination: false);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("SCHOOL_CODE_INVALID", (await W4AuthReadErrorAsync(invalid)).Code);

        using HttpRequestMessage duplicateAcademic = W4AuthRequest(HttpMethod.Post, "/api/v1/roster/students/list", code: null, token: pilotA.SessionToken, body: new StudentListRequest(Year));
        duplicateAcademic.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, W4AuthCodeA);
        duplicateAcademic.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolCode, W4AuthCodeB);
        using HttpResponseMessage academicConflict = await http.SendAsync(duplicateAcademic);
        Assert.Equal(HttpStatusCode.BadRequest, academicConflict.StatusCode);
        Assert.Equal("SCHOOL_CODE_CONFLICT", (await W4AuthReadErrorAsync(academicConflict)).Code);
        Assert.False(academicConflict.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));

        Assert.Equal(callsAfterLogin, credentials.Calls);
    });

    [PostgreSql19Fact]
    public Task Wave4T02UnknownSchoolUnknownAccountAndWrongPasswordFailUniformly() => W4AuthWithSchoolsAsync(async (_, host, credentials, _) =>
    {
        using HttpClient http = host.GetTestClient();

        using HttpResponseMessage unknownSchoolResponse = await W4AuthLoginRawAsync(http, "DEMO-UNKNOWN", "directeur", "Whatever#2026");
        Assert.Equal(HttpStatusCode.Unauthorized, unknownSchoolResponse.StatusCode);
        ApiErrorResponse unknownSchool = await W4AuthReadErrorAsync(unknownSchoolResponse);
        W4AuthAssertUniformCredentialFailure(unknownSchool);
        Assert.Equal(0, credentials.Calls);

        using HttpResponseMessage unknownAccountResponse = await W4AuthLoginRawAsync(http, W4AuthCodeA, "ghost-account", "Whatever#2026");
        Assert.Equal(HttpStatusCode.Unauthorized, unknownAccountResponse.StatusCode);
        ApiErrorResponse unknownAccount = await W4AuthReadErrorAsync(unknownAccountResponse);
        W4AuthAssertUniformCredentialFailure(unknownAccount);

        using HttpResponseMessage wrongPasswordResponse = await W4AuthLoginRawAsync(http, W4AuthCodeA, "directeur", "WrongPassword#1");
        Assert.Equal(HttpStatusCode.Unauthorized, wrongPasswordResponse.StatusCode);
        ApiErrorResponse wrongPassword = await W4AuthReadErrorAsync(wrongPasswordResponse);
        W4AuthAssertUniformCredentialFailure(wrongPassword);

        Assert.Equal(unknownSchool.Code, unknownAccount.Code);
        Assert.Equal(unknownSchool.Code, wrongPassword.Code);
        Assert.Equal(unknownSchool.Message, unknownAccount.Message);
        Assert.Equal(unknownSchool.Message, wrongPassword.Message);

        using HttpResponseMessage changeResponse = await W4AuthChangePasswordRawAsync(http, "DEMO-UNKNOWN", new ChangePasswordRequest("directeur", "Temp#2026xZ", "Replacement#2026"));
        Assert.Equal(HttpStatusCode.Unauthorized, changeResponse.StatusCode);
        W4AuthAssertUniformCredentialFailure(await W4AuthReadErrorAsync(changeResponse));
    });

    [PostgreSql19Fact]
    public Task Wave4T02SourceRateLimitRejectsBeforeSchoolConnection() => W4AuthWithSchoolsAsync(async (_, host, credentials, _) =>
    {
        using HttpClient http = host.GetTestClient();
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            using HttpResponseMessage response = await W4AuthLoginRawAsync(http, W4AuthCodeA, "ghost-" + attempt.ToString(CultureInfo.InvariantCulture), "WrongPassword#1");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        // Wave-8 coordinator adaptation (same as TenantAuthTests): one cached
        // credential resolution per route fingerprint now covers all three
        // admitted attempts; the invariant is that the limited attempt adds none.
        Assert.True(credentials.Calls >= 1);
        int callsAtLimit = credentials.Calls;

        using HttpResponseMessage limited = await W4AuthLoginRawAsync(http, W4AuthCodeA, "directeur", Password);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("RATE_LIMITED", (await W4AuthReadErrorAsync(limited)).Code);
        Assert.Equal(callsAtLimit, credentials.Calls);
    }, authRateLimitPermitLimit: 3);

    [PostgreSql19Fact]
    public Task Wave4T03SessionFromOtherSchoolRejectedWithoutDataOrChanges() => W4AuthWithSchoolsAsync(async (db, host, _, _) =>
    {
        using HttpClient httpA = host.GetTestClient();
        using HttpClient httpB = host.GetTestClient();
        Pencil2HttpPilotClient pilotA = await LoginSchoolAsync(httpA, W4AuthCodeA, db.IdA);
        Pencil2HttpPilotClient pilotB = await LoginSchoolAsync(httpB, W4AuthCodeB, db.IdB);
        string snapshotABefore = await W4AuthSnapshotAsync(db.AdminA);
        string snapshotBBefore = await W4AuthSnapshotAsync(db.AdminB);

        using HttpClient wrongHttpB = host.GetTestClient();
        Pencil2HttpPilotClient foreignInB = W4AuthPilotWithToken(wrongHttpB, W4AuthCodeB, pilotA.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreignInB.ListStudentsAsync(new(Year)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreignInB.GetUserDirectoryAsync())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreignInB.GetSchoolIdentityAsync())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreignInB.SearchStudentsAsync(new(Year, "100")))).StatusCode);
        Assert.Equal(0, foreignInB.LastObservedConfigVersion);

        using HttpClient wrongHttpA = host.GetTestClient();
        Pencil2HttpPilotClient foreignInA = W4AuthPilotWithToken(wrongHttpA, W4AuthCodeA, pilotB.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreignInA.ListStudentsAsync(new(Year)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Assert.ThrowsAsync<Pencil2ApiException>(() => foreignInA.GetUserDirectoryAsync())).StatusCode);

        using HttpResponseMessage rawStudents = await W4AuthSendAsync(httpB, HttpMethod.Post, "/api/v1/roster/students/list", W4AuthCodeB, pilotA.SessionToken, body: new StudentListRequest(Year));
        Assert.Equal(HttpStatusCode.Unauthorized, rawStudents.StatusCode);
        string rawStudentsBody = await rawStudents.Content.ReadAsStringAsync();
        Assert.DoesNotContain(NameB, rawStudentsBody, StringComparison.Ordinal);

        using HttpResponseMessage rawIdentity = await W4AuthSendAsync(httpB, HttpMethod.Get, "/api/v1/settings/school-identity", W4AuthCodeB, pilotA.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, rawIdentity.StatusCode);
        string rawIdentityBody = await rawIdentity.Content.ReadAsStringAsync();
        Assert.DoesNotContain(NameB, rawIdentityBody, StringComparison.Ordinal);
        Assert.False(rawIdentity.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));

        using HttpResponseMessage rawUsers = await W4AuthSendAsync(httpB, HttpMethod.Get, "/api/v1/admin/users", W4AuthCodeB, pilotA.SessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, rawUsers.StatusCode);
        string rawUsersBody = await rawUsers.Content.ReadAsStringAsync();
        Assert.DoesNotContain(NameB, rawUsersBody, StringComparison.Ordinal);

        Assert.Equal(snapshotABefore, await W4AuthSnapshotAsync(db.AdminA));
        Assert.Equal(snapshotBBefore, await W4AuthSnapshotAsync(db.AdminB));

        Assert.Equal(NameB, Assert.Single((await pilotB.ListStudentsAsync(new(Year))).Items).FullName);
        Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);
    });

    [PostgreSql19Fact]
    public Task Wave4T04ConcurrentLoginsWithSameIdentityReturnOwnSchool() => W4AuthWithSchoolsAsync(async (db, host, _, _) =>
    {
        using HttpClient httpA = host.GetTestClient();
        using HttpClient httpB = host.GetTestClient();
        Task<Pencil2HttpPilotClient> loginTaskA = LoginSchoolAsync(httpA, W4AuthCodeA, db.IdA);
        Task<Pencil2HttpPilotClient> loginTaskB = LoginSchoolAsync(httpB, W4AuthCodeB, db.IdB);
        Pencil2HttpPilotClient[] pilots = await Task.WhenAll(loginTaskA, loginTaskB);
        Pencil2HttpPilotClient pilotA = pilots[0];
        Pencil2HttpPilotClient pilotB = pilots[1];

        Assert.False(string.IsNullOrWhiteSpace(pilotA.SessionToken));
        Assert.False(string.IsNullOrWhiteSpace(pilotB.SessionToken));
        Assert.NotEqual(pilotA.SessionToken, pilotB.SessionToken);

        SessionInfoDto meA = await pilotA.GetMeAsync();
        SessionInfoDto meB = await pilotB.GetMeAsync();
        Assert.Equal(meA.UserId, meB.UserId);
        Assert.Equal(db.IdA, meA.School?.TenantId);
        Assert.Equal(W4AuthCodeA, meA.School?.LoginCode);
        Assert.Equal("Demo", meA.School?.TenantKind);
        Assert.True(meA.School!.AccessGeneration >= 1);
        Assert.Equal(db.IdB, meB.School?.TenantId);
        Assert.Equal(W4AuthCodeB, meB.School?.LoginCode);
        Assert.Equal("Demo", meB.School?.TenantKind);
        Assert.Equal(meA.School, (await pilotA.GetMeAsync()).School);
        Assert.Equal(meB.School, (await pilotB.GetMeAsync()).School);

        SchoolIdentityResponse identityA = await pilotA.GetSchoolIdentityAsync();
        Assert.Equal(NameA, identityA.Identity.SchoolName);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("logo-a")), identityA.Identity.LogoBase64);
        Assert.Equal(NameA, Assert.Single((await pilotA.ListStudentsAsync(new(Year))).Items).FullName);

        SchoolIdentityResponse identityB = await pilotB.GetSchoolIdentityAsync();
        Assert.Equal(NameB, identityB.Identity.SchoolName);
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("logo-b")), identityB.Identity.LogoBase64);
        Assert.Equal(NameB, Assert.Single((await pilotB.ListStudentsAsync(new(Year))).Items).FullName);
    });

    [PostgreSql19Fact]
    public Task Wave4T05PasswordChangeReferenceCannotCrossSchools() => W4AuthWithSchoolsAsync(async (db, host, _, _) =>
    {
        await W4AuthExecuteSqlAsync(db.AdminA, "UPDATE users SET must_change_password=true WHERE id=1");
        await W4AuthExecuteSqlAsync(db.AdminB, "UPDATE users SET must_change_password=true WHERE id=1");
        string hashABefore = Assert.IsType<string>(await SchoolSqlAsync(db.AdminA, "SELECT password_hash FROM users WHERE id=1"));
        string hashBBefore = Assert.IsType<string>(await SchoolSqlAsync(db.AdminB, "SELECT password_hash FROM users WHERE id=1"));
        await W4AuthInsertUserAsync(db.AdminA, hashABefore, 3, "temp-second", Roles.Specialiste, mustChangePassword: true);

        using HttpClient http = host.GetTestClient();

        using HttpResponseMessage loginA = await W4AuthLoginRawAsync(http, W4AuthCodeA, "directeur", Password);
        Assert.Equal(HttpStatusCode.Forbidden, loginA.StatusCode);
        ApiErrorResponse requiredA = await W4AuthReadErrorAsync(loginA);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, requiredA.Code);
        string referenceA = Assert.IsType<string>(requiredA.PasswordChangeReference);
        Assert.False(string.IsNullOrWhiteSpace(referenceA));

        ChangePasswordRequest cross = new("directeur", Password, "Replacement#2026") { PasswordChangeReference = referenceA };
        using HttpResponseMessage crossResponse = await W4AuthChangePasswordRawAsync(http, W4AuthCodeB, cross);
        Assert.Equal(HttpStatusCode.BadRequest, crossResponse.StatusCode);
        Assert.Equal("PASSWORD_CHANGE_REFERENCE_INVALID", (await W4AuthReadErrorAsync(crossResponse)).Code);

        using HttpResponseMessage loginB = await W4AuthLoginRawAsync(http, W4AuthCodeB, "directeur", Password);
        Assert.Equal(HttpStatusCode.Forbidden, loginB.StatusCode);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, (await W4AuthReadErrorAsync(loginB)).Code);

        using HttpResponseMessage missing = await W4AuthChangePasswordRawAsync(http, W4AuthCodeA, new ChangePasswordRequest("directeur", Password, "Replacement#2026"));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("PASSWORD_CHANGE_REFERENCE_REQUIRED", (await W4AuthReadErrorAsync(missing)).Code);

        Assert.Equal(hashABefore, Assert.IsType<string>(await SchoolSqlAsync(db.AdminA, "SELECT password_hash FROM users WHERE id=1")));
        Assert.Equal(hashBBefore, Assert.IsType<string>(await SchoolSqlAsync(db.AdminB, "SELECT password_hash FROM users WHERE id=1")));
        Assert.True(Assert.IsType<bool>(await SchoolSqlAsync(db.AdminA, "SELECT must_change_password FROM users WHERE id=1")));
        Assert.True(Assert.IsType<bool>(await SchoolSqlAsync(db.AdminB, "SELECT must_change_password FROM users WHERE id=1")));

        using HttpResponseMessage loginAAgain = await W4AuthLoginRawAsync(http, W4AuthCodeA, "directeur", Password);
        Assert.Equal(HttpStatusCode.Forbidden, loginAAgain.StatusCode);
        string freshReferenceA = Assert.IsType<string>((await W4AuthReadErrorAsync(loginAAgain)).PasswordChangeReference);

        ChangePasswordRequest legitimate = new("directeur", Password, "Replacement#2026") { PasswordChangeReference = freshReferenceA };
        using HttpResponseMessage changed = await W4AuthChangePasswordRawAsync(http, W4AuthCodeA, legitimate);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        LoginResponse changedBody = Assert.IsType<LoginResponse>(await changed.Content.ReadFromJsonAsync<LoginResponse>(W4AuthJsonOptions));
        Assert.Equal(db.IdA, changedBody.Session.School?.TenantId);
        Assert.Equal(W4AuthCodeA, changedBody.Session.School?.LoginCode);
        Assert.Equal("Demo", changedBody.Session.School?.TenantKind);
        Assert.False(string.IsNullOrWhiteSpace(changedBody.SessionToken));

        Pencil2HttpPilotClient pilotA = W4AuthPilotWithToken(http, W4AuthCodeA, changedBody.SessionToken);
        Assert.Equal(db.IdA, (await pilotA.GetMeAsync()).School?.TenantId);

        using HttpResponseMessage replay = await W4AuthChangePasswordRawAsync(http, W4AuthCodeA, legitimate);
        // Wave-11 strengthening (was W-6): sequential replay after a completed
        // change fails authentication with the old password first — exactly
        // 401 INVALID_CREDENTIALS (the reference is never reached).
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("INVALID_CREDENTIALS", (await W4AuthReadErrorAsync(replay)).Code);

        using HttpResponseMessage loginBAgain = await W4AuthLoginRawAsync(http, W4AuthCodeB, "directeur", Password);
        Assert.Equal(HttpStatusCode.Forbidden, loginBAgain.StatusCode);
        Assert.Equal(hashBBefore, Assert.IsType<string>(await SchoolSqlAsync(db.AdminB, "SELECT password_hash FROM users WHERE id=1")));

        using HttpResponseMessage loginSecond = await W4AuthLoginRawAsync(http, W4AuthCodeA, "temp-second", Password);
        Assert.Equal(HttpStatusCode.Forbidden, loginSecond.StatusCode);
        string referenceSecond = Assert.IsType<string>((await W4AuthReadErrorAsync(loginSecond)).PasswordChangeReference);
        Assert.False(string.IsNullOrWhiteSpace(referenceSecond));

        using HttpClient http1 = host.GetTestClient();
        using HttpClient http2 = host.GetTestClient();
        Task<HttpResponseMessage> attempt1 = W4AuthChangePasswordRawAsync(http1, W4AuthCodeA,
            new ChangePasswordRequest("temp-second", Password, "WinnerOne#2026") { PasswordChangeReference = referenceSecond });
        Task<HttpResponseMessage> attempt2 = W4AuthChangePasswordRawAsync(http2, W4AuthCodeA,
            new ChangePasswordRequest("temp-second", Password, "WinnerTwo#2026") { PasswordChangeReference = referenceSecond });
        HttpResponseMessage[] attempts = await Task.WhenAll(attempt1, attempt2);
        Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK);
        // Wave-11 strengthening (was W-6): exact loser contract, see
        // TenantAuthTests twin (400 reference-invalid or 401 invalid-credentials).
        HttpResponseMessage changeLoser = Assert.Single(attempts, response => response.StatusCode != HttpStatusCode.OK);
        Assert.Contains(
            (changeLoser.StatusCode, (await W4AuthReadErrorAsync(changeLoser)).Code),
            new[]
            {
                (HttpStatusCode.BadRequest, "PASSWORD_CHANGE_REFERENCE_INVALID"),
                (HttpStatusCode.Unauthorized, "INVALID_CREDENTIALS"),
            });
        foreach (HttpResponseMessage attempt in attempts)
        {
            attempt.Dispose();
        }

        using HttpResponseMessage tempLogin = await W4AuthLoginRawAsync(http, W4AuthCodeA, "temp-second", Password);
        Assert.Equal(HttpStatusCode.Unauthorized, tempLogin.StatusCode);
        using HttpResponseMessage winnerOne = await W4AuthLoginRawAsync(http, W4AuthCodeA, "temp-second", "WinnerOne#2026");
        using HttpResponseMessage winnerTwo = await W4AuthLoginRawAsync(http, W4AuthCodeA, "temp-second", "WinnerTwo#2026");
        // Wave-11 strengthening (was W-5): loser is exactly 401.
        Assert.Equal(1, new[] { winnerOne.StatusCode, winnerTwo.StatusCode }.Count(status => status == HttpStatusCode.OK));
        Assert.Equal(1, new[] { winnerOne.StatusCode, winnerTwo.StatusCode }.Count(status => status == HttpStatusCode.Unauthorized));
    });

    [PostgreSql19Fact]
    public Task Wave4T06DisableAndRoleChangeRevokeOnlyOwnSchool() => W4AuthWithSchoolsAsync(async (db, host, _, _) =>
    {
        string hash = host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
        await W4AuthInsertUserAsync(db.AdminA, hash, 3, "specialiste", Roles.Specialiste, mustChangePassword: false);
        await W4AuthInsertUserAsync(db.AdminB, hash, 3, "specialiste", Roles.Specialiste, mustChangePassword: false);
        await W4AuthInsertUserAsync(db.AdminA, hash, 4, "censeur", Roles.Censeur, mustChangePassword: false);
        await W4AuthInsertUserAsync(db.AdminB, hash, 4, "censeur", Roles.Censeur, mustChangePassword: false);

        using HttpClient httpActorA = host.GetTestClient();
        using HttpClient httpTargetA = host.GetTestClient();
        using HttpClient httpRoleTargetA = host.GetTestClient();
        using HttpClient httpCounterpartB = host.GetTestClient();
        using HttpClient httpRoleCounterpartB = host.GetTestClient();
        Pencil2HttpPilotClient actorA = await LoginSchoolAsync(httpActorA, W4AuthCodeA, db.IdA);
        Pencil2HttpPilotClient targetA = await LoginSchoolAsync(httpTargetA, W4AuthCodeA, db.IdA, "specialiste");
        Pencil2HttpPilotClient roleTargetA = await LoginSchoolAsync(httpRoleTargetA, W4AuthCodeA, db.IdA, "censeur");
        Pencil2HttpPilotClient counterpartB = await LoginSchoolAsync(httpCounterpartB, W4AuthCodeB, db.IdB, "specialiste");
        Pencil2HttpPilotClient roleCounterpartB = await LoginSchoolAsync(httpRoleCounterpartB, W4AuthCodeB, db.IdB, "censeur");

        long revision3 = (await actorA.GetUserByIdAsync(3))!.Revision;
        await actorA.SetUserDisabledAsync(3, new SetUserDisabledRequest(true, revision3), "w4auth-disable-user-3");

        Pencil2ApiException disabledError = await Assert.ThrowsAsync<Pencil2ApiException>(() => targetA.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, disabledError.StatusCode);
        Assert.Equal(db.IdB, (await counterpartB.GetMeAsync()).School?.TenantId);

        (bool disabledB, string roleB, _) = await W4AuthUserStateAsync(db.AdminB, 3);
        Assert.False(disabledB);
        Assert.Equal(Roles.Specialiste, roleB);
        Assert.True((await W4AuthUserStateAsync(db.AdminA, 3)).Disabled);

        long revision4 = (await actorA.GetUserByIdAsync(4))!.Revision;
        await actorA.SetUserRoleAsync(4, new ChangeUserRoleRequest(Roles.Surveillant, revision4), "w4auth-role-user-4");

        Pencil2ApiException roleError = await Assert.ThrowsAsync<Pencil2ApiException>(() => roleTargetA.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, roleError.StatusCode);
        Assert.Equal(Roles.Surveillant, (await W4AuthUserStateAsync(db.AdminA, 4)).Role);
        Assert.Equal(Roles.Censeur, (await W4AuthUserStateAsync(db.AdminB, 4)).Role);
        Assert.Equal(db.IdB, (await roleCounterpartB.GetMeAsync()).School?.TenantId);
        Assert.Equal(db.IdA, (await actorA.GetMeAsync()).School?.TenantId);

        Assert.Equal(2L, await W4AuthActiveDirectorsAsync(db.AdminA));
        Assert.Equal(2L, await W4AuthActiveDirectorsAsync(db.AdminB));
    });

    [PostgreSql19Fact]
    public Task Wave4T07ConcurrentDisableOfLastDirecteursKeepsOneActive() => W4AuthWithSchoolsAsync(async (db, host, _, _) =>
    {
        using HttpClient httpOne = host.GetTestClient();
        using HttpClient httpTwo = host.GetTestClient();
        using HttpClient httpControlOne = host.GetTestClient();
        using HttpClient httpControlTwo = host.GetTestClient();
        Pencil2HttpPilotClient directeurOne = await LoginSchoolAsync(httpOne, W4AuthCodeA, db.IdA, "directeur");
        Pencil2HttpPilotClient directeurTwo = await LoginSchoolAsync(httpTwo, W4AuthCodeA, db.IdA, "second");
        Pencil2HttpPilotClient controlBOne = await LoginSchoolAsync(httpControlOne, W4AuthCodeB, db.IdB, "directeur");
        Pencil2HttpPilotClient controlBTwo = await LoginSchoolAsync(httpControlTwo, W4AuthCodeB, db.IdB, "second");

        long revisionOfTwo = (await directeurOne.GetUserByIdAsync(2))!.Revision;
        long revisionOfOne = (await directeurTwo.GetUserByIdAsync(1))!.Revision;
        var outcomes = await Task.WhenAll(
            UserLifecycleTestSupport.AttemptAsync(() => directeurOne.SetUserDisabledAsync(2, new SetUserDisabledRequest(true, revisionOfTwo), "w4auth-disable-two")),
            UserLifecycleTestSupport.AttemptAsync(() => directeurTwo.SetUserDisabledAsync(1, new SetUserDisabledRequest(true, revisionOfOne), "w4auth-disable-one")));
        UserAdminDto disabled = Assert.Single(outcomes, outcome => outcome.Value is not null).Value!;
        Pencil2ApiException loser = Assert.Single(outcomes, outcome => outcome.Error is not null).Error!;
        // Wave-11 strengthening (was W-3): exact loser contract (see
        // HostTests.Wave3 twin). "Not 500" accepted any refusal reason.
        Assert.Contains(
            (loser.StatusCode, loser.ErrorCode),
            new[]
            {
                (HttpStatusCode.Unauthorized, "ACCOUNT_DISABLED"),
                (HttpStatusCode.Forbidden, "FORBIDDEN"),
            });

        Pencil2HttpPilotClient removed = disabled.Id == 1 ? directeurOne : directeurTwo;
        Pencil2HttpPilotClient survivor = disabled.Id == 1 ? directeurTwo : directeurOne;
        long survivorId = disabled.Id == 1 ? 2L : 1L;

        Pencil2ApiException removedError =
            await Assert.ThrowsAsync<Pencil2ApiException>(() => removed.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, removedError.StatusCode);
        Assert.Equal(db.IdA, (await survivor.GetMeAsync()).School?.TenantId);
        Assert.Equal(1L, await W4AuthActiveDirectorsAsync(db.AdminA));
        Assert.Equal(2L, await W4AuthActiveDirectorsAsync(db.AdminB));
        Assert.Equal(db.IdB, (await controlBOne.GetMeAsync()).School?.TenantId);
        Assert.Equal(db.IdB, (await controlBTwo.GetMeAsync()).School?.TenantId);

        long survivorRevision = (await survivor.GetUserByIdAsync(survivorId))!.Revision;
        // Wave-11 strengthening: the sequential self-disable retry is refused
        // by the store self-disable check (422 SELF_DISABLE) before the
        // last-directeur guard — pin it instead of any-exception.
        Pencil2ApiException selfDisable = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            survivor.SetUserDisabledAsync(survivorId, new SetUserDisabledRequest(true, survivorRevision), "w4auth-disable-self"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, selfDisable.StatusCode);
        Assert.Equal(UserAdminException.SelfDisableCode, selfDisable.ErrorCode);
        Assert.Equal(1L, await W4AuthActiveDirectorsAsync(db.AdminA));
    });

    [PostgreSql19Fact]
    public Task Wave4T20OldOrMissingClientVersionRejectedBeforeSchoolRead() => W4AuthWithSchoolsAsync(async (_, host, credentials, _) =>
    {
        using HttpClient http = host.GetTestClient();
        (string? version, string expectedCode)[] cases = new (string?, string)[]
        {
            (null, "APP_VERSION_REQUIRED"),
            ("not-a-version", "APP_VERSION_INVALID"),
            ("0.2.0", "APP_VERSION_OUTDATED"),
        };
        foreach ((string? version, string expectedCode) in cases)
        {
            using HttpResponseMessage login = await W4AuthLoginRawAsync(http, W4AuthCodeA, "directeur", Password, version: version);
            Assert.Equal(HttpStatusCode.UpgradeRequired, login.StatusCode);
            ApiErrorResponse loginError = await W4AuthReadErrorAsync(login);
            Assert.Equal(expectedCode, loginError.Code);
            Assert.Contains(W4AuthVersion, loginError.Message, StringComparison.Ordinal);
            Assert.False(login.Headers.Contains(Pencil2HttpHeaders.ConfigVersion));

            using HttpResponseMessage change = await W4AuthChangePasswordRawAsync(http, W4AuthCodeA, new ChangePasswordRequest("directeur", Password, "Replacement#2026"), version: version);
            Assert.Equal(HttpStatusCode.UpgradeRequired, change.StatusCode);
            Assert.Equal(expectedCode, (await W4AuthReadErrorAsync(change)).Code);
        }

        using HttpResponseMessage me = await W4AuthSendAsync(http, HttpMethod.Get, "/api/v1/auth/me", W4AuthCodeA, "malformed-token", version: null, includeDestination: false);
        Assert.Equal(HttpStatusCode.UpgradeRequired, me.StatusCode);
        Assert.Equal("APP_VERSION_REQUIRED", (await W4AuthReadErrorAsync(me)).Code);
        Assert.Equal(0, credentials.Calls);

        using HttpResponseMessage okLogin = await W4AuthLoginRawAsync(http, W4AuthCodeA, "directeur", Password);
        Assert.Equal(HttpStatusCode.OK, okLogin.StatusCode);
        Assert.True(credentials.Calls > 0);
    });

    private static async Task W4AuthWithSchoolsAsync(
        Func<MultiSchoolFixture, WebApplication, TestCredentials, string, Task> check,
        int authRateLimitPermitLimit = 10000,
        int tenantLoginLimit = 10000,
        int tenantAccountLoginLimit = 10000)
    {
        await using MultiSchoolFixture db = await MultiSchoolFixture.CreateAsync();
        TestCredentials credentials = new(db.SchoolA, db.SchoolB);
        DirectoryInfo root = Directory.CreateTempSubdirectory("pencil2-synthetic-w4auth-");
        try
        {
            await using WebApplication host = await W4AuthOpenSchoolHostAsync(db, credentials, root.FullName, authRateLimitPermitLimit, tenantLoginLimit, tenantAccountLoginLimit);
            await check(db, host, credentials, root.FullName);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task<WebApplication> W4AuthOpenSchoolHostAsync(
        MultiSchoolFixture db, TestCredentials credentials, string storageRoot,
        int authRateLimitPermitLimit, int tenantLoginLimit, int tenantAccountLoginLimit)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration["InputProtection:DeploymentId"] = Guid.NewGuid().ToString();
        builder.Configuration["InputProtection:MasterKey"] = Convert.ToBase64String(
            System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        builder.Configuration["InputProtection:Enabled:students-movement"] = "true";
        builder.Configuration["Server:AuthRateLimitPermitLimit"] = authRateLimitPermitLimit.ToString(CultureInfo.InvariantCulture);
        builder.Configuration["Server:AuthRateLimitWindowSeconds"] = "60";
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(new FixedClock());
        builder.Services.Configure<ServerOptions>(options =>
        {
            options.TenantLoginLimit = tenantLoginLimit;
            options.TenantAccountLoginLimit = tenantAccountLoginLimit;
        });
        WebApplication host = SyntheticSchoolHost.Build(builder, db.RegistryReader, credentials, storageRoot);
        try
        {
            await host.StartAsync();
            await RegisterAsync(db.RegistryAdmin, db.IdA, W4AuthCodeA, db.SchoolA, "ref-a");
            await RegisterAsync(db.RegistryAdmin, db.IdB, W4AuthCodeB, db.SchoolB, "ref-b");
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

    private static HttpRequestMessage W4AuthRequest(HttpMethod method, string path, string? code, string? token,
        string? version = W4AuthVersion, object? body = null, bool includeDestination = true)
    {
        HttpRequestMessage request = new(method, path);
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

        if (includeDestination)
        {
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.CycleCode, CycleCodes.Collegial);
            request.Headers.TryAddWithoutValidation(Pencil2HttpHeaders.SchoolYear, Year);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: W4AuthJsonOptions);
        }

        return request;
    }

    private static async Task<HttpResponseMessage> W4AuthSendAsync(HttpClient http, HttpMethod method, string path, string? code, string? token,
        string? version = W4AuthVersion, object? body = null, bool includeDestination = true)
    {
        using HttpRequestMessage request = W4AuthRequest(method, path, code, token, version, body, includeDestination);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> W4AuthLoginRawAsync(HttpClient http, string? code, string userName, string password, string? version = W4AuthVersion)
    {
        using HttpRequestMessage request = W4AuthRequest(
            HttpMethod.Post, "/api/v1/auth/login", code, token: null, version: version, body: new LoginRequest(userName, password), includeDestination: false);
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> W4AuthChangePasswordRawAsync(HttpClient http, string? code, ChangePasswordRequest body, string? version = W4AuthVersion)
    {
        using HttpRequestMessage request = W4AuthRequest(
            HttpMethod.Post, "/api/v1/auth/change-password", code, token: null, version: version, body: body, includeDestination: false);
        return await http.SendAsync(request);
    }

    private static async Task<ApiErrorResponse> W4AuthReadErrorAsync(HttpResponseMessage response)
    {
        ApiErrorResponse? error = await response.Content.ReadFromJsonAsync<ApiErrorResponse>(W4AuthJsonOptions);
        Assert.NotNull(error);
        return error!;
    }

    private static void W4AuthAssertUniformCredentialFailure(ApiErrorResponse error)
    {
        Assert.Equal("INVALID_CREDENTIALS", error.Code);
        Assert.Equal("Authentication", error.FailureKind);
        Assert.Equal(W4AuthInvalidCredentialsMessage, error.Message);
        Assert.Null(error.PasswordChangeReference);
    }

    private static Pencil2HttpPilotClient W4AuthPilotWithToken(HttpClient http, string code, string? token)
    {
        Pencil2HttpPilotClient pilot = new(http)
        {
            AppVersion = W4AuthVersion,
            SchoolCode = code,
            SessionToken = token,
        };
        pilot.SetDestination(CycleCodes.Collegial, Year);
        return pilot;
    }

    private static async Task W4AuthExecuteSqlAsync(string admin, string sql)
    {
        await using NpgsqlConnection connection = new(admin);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task W4AuthInsertUserAsync(string admin, string passwordHash, long id, string name, string role, bool mustChangePassword)
    {
        await using NpgsqlConnection connection = new(admin);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new("""
            INSERT INTO users(id,name,full_name,email,role,password_hash,disabled,must_change_password,revision,created_at)
            VALUES (@id,@name,@full_name,@email,@role,@hash,false,@must_change,0,'2026-12-13T10:00:00.000Z')
            """, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("full_name", name);
        command.Parameters.AddWithValue("email", name + "@school.local");
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("hash", passwordHash);
        command.Parameters.AddWithValue("must_change", mustChangePassword);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<(bool Disabled, string Role, bool MustChangePassword)> W4AuthUserStateAsync(string admin, long userId)
    {
        await using NpgsqlConnection connection = new(admin);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new("SELECT disabled, role, must_change_password FROM users WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", userId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetBoolean(0), reader.GetString(1), reader.GetBoolean(2));
    }

    private static async Task<long> W4AuthActiveDirectorsAsync(string admin) =>
        (long)(await SchoolSqlAsync(admin, "SELECT count(*) FROM users WHERE NOT disabled AND role = 'directeur'") ?? 0L);

    private static async Task<string> W4AuthSnapshotAsync(string admin)
    {
        object? students = await SchoolSqlAsync(admin, "SELECT count(*) FROM students");
        object? users = await SchoolSqlAsync(admin, "SELECT count(*) FROM users");
        object? studentName = await SchoolSqlAsync(admin, "SELECT full_name FROM students WHERE id=100");
        return FormattableString.Invariant($"{students}|{users}|{studentName}");
    }
}
