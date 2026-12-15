using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Server.Tests;

public sealed class AccountPhase2PostgreSqlAcceptanceTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task AccountWritesReplayOnceAndInvalidateSessionsOnPostgreSql()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using HttpClient adminHttp = session.CreateHttpClient(null);
        var admin = new Pencil2HttpPilotClient(adminHttp);
        var credentials = new LoginRequest(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword);
        admin.AppVersion = "0.1.0";
        var outdated = await Assert.ThrowsAsync<Pencil2ApiException>(() => admin.LoginAsync(credentials));
        Assert.Equal(HttpStatusCode.UpgradeRequired, outdated.StatusCode);
        Assert.Equal("APP_VERSION_OUTDATED", outdated.ErrorCode);
        admin.AppVersion = Pencil2HttpPilotClient.CurrentAppVersion;
        await admin.LoginAsync(credentials);
        admin.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);

        const string temporary = "Temp#2026Account!";
        const string replacement = "New#2026Account!";
        var request = new CreateUserRequest("حساب تجريبي", "pg-account", Roles.Specialiste, temporary, "pg@school.test");
        string operation = Op();
        long id = (await admin.CreateUserAsync(request, operation)).Id;
        Assert.Equal(id, (await admin.CreateUserAsync(request, operation)).Id);
        var mismatch = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            admin.CreateUserAsync(request with { FullName = "تعديل" }, operation));
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);

        await admin.CreateUserAsync(request with { Name = "accent", Email = "école@school.test" }, Op());
        var collision = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            admin.CreateUserAsync(request with { Name = "E\u0301COLE@school.test", Email = null }, Op()));
        Assert.Equal(UserAdminException.IdentifierTakenCode, collision.ErrorCode);

        using HttpClient userHttp = session.CreateHttpClient(null);
        using var change = await userHttp.PostAsJsonAsync("/api/v1/auth/change-password",
            new ChangePasswordRequest("PG@SCHOOL.TEST", temporary, replacement));
        change.EnsureSuccessStatusCode();
        var login = Assert.IsType<LoginResponse>(await change.Content.ReadFromJsonAsync<LoginResponse>());
        var user = new Pencil2HttpPilotClient(userHttp) { SessionToken = login.SessionToken };
        Assert.Equal(id, (await user.GetMeAsync()).UserId);
        await UserAccountLifecycleEndpointsTests.AssertSpecialisteWorkflowAsync(
            userHttp, user, login, session.CurrentSchoolYear);
        var current = Assert.IsType<UserAdminDto>(await admin.GetUserByIdAsync(id));
        Assert.False(current.MustChangePassword);
        var updated = await admin.SetUserRoleAsync(id, new(Roles.Censeur, current.Revision), Op());
        Assert.Equal(current.Revision + 1, updated.Revision);
        var rejected = await Assert.ThrowsAsync<Pencil2ApiException>(() => user.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        var stale = await Assert.ThrowsAsync<Pencil2ApiException>(() =>
            admin.SetUserDisabledAsync(id, new(true, current.Revision), Op()));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var disabled = await admin.SetUserDisabledAsync(id, new(true, updated.Revision), Op());
        var active = await admin.SetUserDisabledAsync(id, new(false, disabled.Revision, Roles.Surveillant), Op());
        Assert.False(active.Disabled);
        Assert.Equal(Roles.Surveillant, (await user.LoginAsync(new("PG-ACCOUNT", replacement))).Session.Role);
        var history = await admin.GetUserHistoryAsync(id);
        Assert.NotEmpty(history.Entries);
        string json = JsonSerializer.Serialize(history);
        Assert.DoesNotContain(temporary, json);
        Assert.DoesNotContain(replacement, json);
    }

    private static string Op() => Guid.NewGuid().ToString("N");
}
