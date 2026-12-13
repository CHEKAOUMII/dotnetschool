using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Grading;
using Xunit;
using static Pencil2.Server.Tests.CorrespondenceReplayPostgreSqlTests;

namespace Pencil2.Server.Tests;

public sealed class AccountReplayPostgreSqlTests(Phase2PostgreSqlAcceptanceFixture fixture)
    : IClassFixture<Phase2PostgreSqlAcceptanceFixture>
{
    [PostgreSql19Fact]
    public async Task AccountReceiptsRollBackWithRevisionsAndCannotRevokeANewerLogin()
    {
        var session = Assert.IsType<Phase2AcceptanceSession>(fixture.Session);
        using var http = session.CreateHttpClient(null);
        var admin = new Pencil2HttpPilotClient(http);
        await admin.LoginAsync(new(Pencil2ServerTestFactory.PrincipalUserName, Pencil2ServerTestFactory.TestPassword));
        admin.SetDestination(CycleCodes.Collegial, session.CurrentSchoolYear);
        const string op = FailedSaveOperationId;
        const string name = "test-replay";
        const string temporary = "Synthetic#2026Temp!";
        const string changed = "Synthetic#2026Changed!";
        const string reset = "Synthetic#2026Reset!";
        await using var db = session.CreateDbContext();
        Task<AdminCreateUserResponse> Create() => admin.CreateUserAsync(new("Synthetic", name, Roles.Specialiste, temporary), op);
        await RejectOutcomeAsync(session, "admin.users.create", Create);
        Assert.False(await db.Users.AnyAsync(x => x.Name == name));
        long id = (await Create()).Id;
        Assert.Equal(id, (await Create()).Id);
        Assert.Equal(1, await db.Users.CountAsync(x => x.Name == name));

        // A first-login password change returns a session, never a cached receipt.
        // Discard the response and verify by logging in, without a second change.
        using var userHttp = session.CreateHttpClient(null);
        using (var response = await userHttp.PostAsJsonAsync("/api/v1/auth/change-password",
            new ChangePasswordRequest(name, temporary, changed)))
        {
            response.EnsureSuccessStatusCode();
        }
        var user = new Pencil2HttpPilotClient(userHttp);
        Assert.Equal(id, (await user.LoginAsync(new(name, changed))).Session.UserId);
        Task<RevokeUserSessionsResponse> Revoke() => admin.RevokeUserSessionsAsync(id, op);
        long version = (await admin.GetSettingsBootstrapAsync()).ConfigVersion;
        await RejectOutcomeAsync(session, "admin.users.revoke-sessions", Revoke);
        Assert.Equal(version, (await admin.GetSettingsBootstrapAsync()).ConfigVersion);
        Assert.Equal(id, (await user.GetMeAsync()).UserId);
        var revoked = await Revoke();
        var invalid = await Assert.ThrowsAsync<Pencil2ApiException>(() => user.GetMeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);
        await user.LoginAsync(new(name, changed));
        Assert.Equal(revoked, await Revoke());
        Assert.Equal(id, (await user.GetMeAsync()).UserId);

        async Task<UserAdminDto> Read() => Assert.IsType<UserAdminDto>(await admin.GetUserByIdAsync(id));
        async Task VerifyAsync(string route, Func<Task> write)
        {
            var before = await Read();
            int history = (await admin.GetUserHistoryAsync(id)).Entries.Count;
            await RejectOutcomeAsync(session, route, write);
            Assert.Equal(before.Revision, (await Read()).Revision);
            Assert.Equal(history, (await admin.GetUserHistoryAsync(id)).Entries.Count);
            await write();
            int after = (await admin.GetUserHistoryAsync(id)).Entries.Count;
            Assert.True(after > history);
            await write();
            Assert.Equal(after, (await admin.GetUserHistoryAsync(id)).Entries.Count);
            Assert.Equal(before.Revision + 1, (await Read()).Revision);
        }

        var profile = new UpdateUserProfileRequest("Updated synthetic", name, null, (await Read()).Revision);
        await VerifyAsync("admin.users.profile", () => admin.UpdateUserProfileAsync(id, profile, op));
        var role = new ChangeUserRoleRequest(Roles.Censeur, (await Read()).Revision);
        await VerifyAsync("admin.users.role", () => admin.SetUserRoleAsync(id, role, op));
        var password = new ResetUserPasswordRequest(reset, (await Read()).Revision);
        await VerifyAsync("admin.users.reset-password", () => admin.ResetUserPasswordAsync(id, password, op));
        var disabled = new SetUserDisabledRequest(true, (await Read()).Revision);
        await VerifyAsync("admin.users.disabled", () => admin.SetUserDisabledAsync(id, disabled, op));
        Assert.True((await Read()).Disabled);
        await using var ledger = session.CreateOperationalDbContext();
        var receipts = await ledger.IdempotencyOutcomes.Where(x => x.OperationId == op).ToListAsync();
        Assert.Equal(6, receipts.Count);
        foreach (var row in receipts)
        {
            Assert.False(row.IsInFlight);
            Assert.DoesNotContain(temporary, row.ResponseBodyJson);
            Assert.DoesNotContain(changed, row.ResponseBodyJson);
            Assert.DoesNotContain(reset, row.ResponseBodyJson);
            Assert.DoesNotContain(user.SessionToken!, row.ResponseBodyJson);
        }
    }
}
