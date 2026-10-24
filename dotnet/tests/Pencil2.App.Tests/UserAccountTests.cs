using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// End-to-end integration tests for user account creation, directory administration,
/// role assignments, cycle access, and authentication against a real SQLCipher database.
/// </summary>
public sealed class UserAccountTests
{
    private const string AdminPassword = "Adm1n-passw0rd!";

    private static async Task<TestHost> CreateAdminAndSignInAsync()
    {
        TestHost host = new();
        IFirstRunSetup setup = host.Services.GetRequiredService<IFirstRunSetup>();
        await setup.CreateInitialAdminAsync("admin", "admin@school.test", AdminPassword);
        await setup.ConfirmRecoveryKeySavedAsync();

        LoginService login = host.Services.GetRequiredService<LoginService>();
        LoginResult result = await login.LoginAsync("admin", AdminPassword);
        Assert.True(result.Succeeded);

        AppSession session = host.Services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();

        return host;
    }

    [Fact]
    public async Task AdminCanCreateUserAccountsAndTheyCanLogin()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();

            // 1. Create a Teacher account
            long teacherId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "teacher1",
                    Email: "teacher1@school.test",
                    Role: WellKnownRoles.Teacher,
                    Password: "Teacher-Passw0rd!",
                    CycleAccess: [CycleCodes.Collegial]));
            Assert.True(teacherId > 0);

            // 2. Create a Viewer account
            long viewerId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "viewer1",
                    Email: "viewer1@school.test",
                    Role: WellKnownRoles.Viewer,
                    Password: "Viewer-Passw0rd!",
                    CycleAccess: [CycleCodes.Qualifiant]));
            Assert.True(viewerId > 0);

            // 3. List users and verify directory state
            IReadOnlyList<UserAdminDto> users = await userAdmin.ListAsync();
            Assert.Equal(3, users.Count); // admin + teacher1 + viewer1

            UserAdminDto teacherDto = Assert.Single(users, u => u.Id == teacherId);
            Assert.Equal("teacher1", teacherDto.Name);
            Assert.Equal("teacher1@school.test", teacherDto.Email);
            Assert.Equal(WellKnownRoles.Teacher, teacherDto.Role);
            Assert.False(teacherDto.Disabled);
            Assert.Contains(CycleCodes.Collegial, teacherDto.CycleAccess);

            UserAdminDto viewerDto = Assert.Single(users, u => u.Id == viewerId);
            Assert.Equal("viewer1", viewerDto.Name);
            Assert.Equal(WellKnownRoles.Viewer, viewerDto.Role);
            Assert.Contains(CycleCodes.Qualifiant, viewerDto.CycleAccess);

            // 4. Test login for Teacher with username
            LoginService login = host.Services.GetRequiredService<LoginService>();
            LoginResult teacherLogin = await login.LoginAsync("teacher1", "Teacher-Passw0rd!");
            Assert.True(teacherLogin.Succeeded);
            Assert.Equal("teacher1", teacherLogin.User!.Name);
            Assert.Equal(WellKnownRoles.Teacher, teacherLogin.User.Role);

            // 5. Test login for Viewer with email address
            LoginResult viewerLogin = await login.LoginAsync("viewer1@school.test", "Viewer-Passw0rd!");
            Assert.True(viewerLogin.Succeeded);
            Assert.Equal("viewer1", viewerLogin.User!.Name);
            Assert.Equal(WellKnownRoles.Viewer, viewerLogin.User.Role);

            // 6. Test wrong password fails
            LoginResult failLogin = await login.LoginAsync("teacher1", "Wrong-Pass!");
            Assert.False(failLogin.Succeeded);
            Assert.Equal("INVALID_CREDENTIALS", failLogin.ErrorCode);
        }
    }

    [Fact]
    public async Task AdminCanDisableUserAccountPreventingLogin()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
            long teacherId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "teacher2",
                    Email: "teacher2@school.test",
                    Role: WellKnownRoles.Teacher,
                    Password: "Teacher2-Passw0rd!",
                    CycleAccess: [CycleCodes.Collegial]));

            LoginService login = host.Services.GetRequiredService<LoginService>();
            long adminId = host.Services.GetRequiredService<AppSession>().Current.UserId;

            // Confirm active login works
            Assert.True((await login.LoginAsync("teacher2", "Teacher2-Passw0rd!")).Succeeded);

            // Disable the account (the service reads the current session, so sign back in)
            Assert.True((await login.LoginAsync("admin", AdminPassword)).Succeeded);
            await userAdmin.SetDisabledAsync(teacherId, true);

            // Login must now fail (disabled users cannot authenticate)
            LoginResult disabledLogin = await login.LoginAsync("teacher2", "Teacher2-Passw0rd!");
            Assert.False(disabledLogin.Succeeded);

            // Re-enable the account
            Assert.True((await login.LoginAsync("admin", AdminPassword)).Succeeded);
            await userAdmin.SetDisabledAsync(teacherId, false);
            Assert.True((await login.LoginAsync("teacher2", "Teacher2-Passw0rd!")).Succeeded);

            // Admin cannot disable their own account
            Assert.True((await login.LoginAsync("admin", AdminPassword)).Succeeded);
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.SetDisabledAsync(adminId, true));
        }
    }

    [Fact]
    public async Task AdminCanChangeRoleAndResetPassword()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
            long userId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "staff1",
                    Email: "staff1@school.test",
                    Role: WellKnownRoles.AdminAssistant,
                    Password: "Staff-OldPass123!",
                    CycleAccess: [CycleCodes.Primary]));

            LoginService login = host.Services.GetRequiredService<LoginService>();

            // Change role to Supervisor
            await userAdmin.SetRoleAsync(userId, WellKnownRoles.Supervisor);

            // Reset password
            await userAdmin.ResetPasswordAsync(userId, "Staff-NewPass456!");

            // Old password must fail
            Assert.False((await login.LoginAsync("staff1", "Staff-OldPass123!")).Succeeded);

            // The reset password is temporary: it only opens the change step.
            LoginResult challenge = await login.LoginAsync("staff1", "Staff-NewPass456!");
            Assert.False(challenge.Succeeded);
            Assert.True(challenge.PasswordChangeRequired);
            Assert.Equal(LoginService.PasswordChangeRequiredCode, challenge.ErrorCode);
            Assert.Null(challenge.User);
            Assert.Equal(userId, challenge.UserId);

            // Completing the change signs in with the updated role.
            LoginResult changed = await login.CompletePasswordChangeAsync(
                challenge.UserId, "Staff-NewPass456!", "Staff-FinalPass789!");
            Assert.True(changed.Succeeded);
            Assert.Equal(WellKnownRoles.Supervisor, changed.User!.Role);
            Assert.False((await login.LoginAsync("staff1", "Staff-NewPass456!")).Succeeded);
            Assert.True((await login.LoginAsync("staff1", "Staff-FinalPass789!")).Succeeded);
        }
    }

    [Fact]
    public async Task OwnerPasswordResetUpdatesTheLiveKeyAndAllowsASecondRotation()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            AppSession session = host.Services.GetRequiredService<AppSession>();
            long adminId = session.Current.UserId;
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();

            PasswordResetResult first = await userAdmin.ResetPasswordAsync(adminId, "Adm1n-NewPass1!");
            Assert.True(first.KeySlotRewrapped);

            // P1: a fresh context must open with the newly provisioned live key.
            IDbContextFactory<Pencil2DbContext> factory =
                host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            await using (Pencil2DbContext db = await factory.CreateDbContextAsync())
            {
                Assert.True(await db.Users.AnyAsync(user => user.Id == adminId));
            }

            // A second rotation in the same session must not compare against the
            // stale pre-reset key.
            PasswordResetResult second = await userAdmin.ResetPasswordAsync(adminId, "Adm1n-NewPass2!");
            Assert.True(second.KeySlotRewrapped);

            LoginService login = host.Services.GetRequiredService<LoginService>();
            Assert.False((await login.LoginAsync("admin", "Adm1n-NewPass1!")).Succeeded);

            // The last reset left a temporary password; finish the change before
            // the account opens normally again.
            LoginResult challenge = await login.LoginAsync("admin", "Adm1n-NewPass2!");
            Assert.True(challenge.PasswordChangeRequired);
            LoginResult changed = await login.CompletePasswordChangeAsync(
                challenge.UserId, "Adm1n-NewPass2!", "Adm1n-NewPass3!");
            Assert.True(changed.Succeeded);
            Assert.True((await login.LoginAsync("admin", "Adm1n-NewPass3!")).Succeeded);
        }
    }

    [Fact]
    public async Task AccountCreationValidationEnforcesSecurityRules()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();

            // 1. Missing name
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("", "valid@email.test", WellKnownRoles.Teacher, "ValidPass123!", [CycleCodes.Collegial])));

            // 2. Missing email
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "", WellKnownRoles.Teacher, "ValidPass123!", [CycleCodes.Collegial])));

            // 3. Short password (< 8 characters)
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", WellKnownRoles.Teacher, "short", [CycleCodes.Collegial])));

            // 4. Invalid / non-storable role
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", "developer", "ValidPass123!", [CycleCodes.Collegial])));

            // 5. Empty cycle access (user must have at least one cycle)
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", WellKnownRoles.Teacher, "ValidPass123!", [])));

            // 6. Non-admin actor cannot create users
            SessionContext session = host.Services.GetRequiredService<SessionContext>();
            session.SignIn(new SessionUser(999, "teacher", null, WellKnownRoles.Teacher));
            await Assert.ThrowsAsync<AuthorizationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", WellKnownRoles.Teacher, "ValidPass123!", [CycleCodes.Collegial])));
        }
    }
}
