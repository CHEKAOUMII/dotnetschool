using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// End-to-end integration tests for user account creation, directory administration,
/// role assignments, cycle access, and authentication against a real SQLCipher database.
/// </summary>
public sealed class UserAccountTests
{
    private const string AdminPassword = "Adm1n-passw0rd!";

    private static async Task<(TestHost Host, ActorContext AdminActor)> CreateAdminAndSignInAsync()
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

        return (host, session.Current);
    }

    [Fact]
    public async Task AdminCanCreateUserAccountsAndTheyCanLogin()
    {
        (TestHost host, ActorContext adminActor) = await CreateAdminAndSignInAsync();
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
                    CycleAccess: [CycleCodes.Collegial]),
                adminActor);
            Assert.True(teacherId > 0);

            // 2. Create a Viewer account
            long viewerId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "viewer1",
                    Email: "viewer1@school.test",
                    Role: WellKnownRoles.Viewer,
                    Password: "Viewer-Passw0rd!",
                    CycleAccess: [CycleCodes.Qualifiant]),
                adminActor);
            Assert.True(viewerId > 0);

            // 3. List users and verify directory state
            IReadOnlyList<UserAdminDto> users = await userAdmin.ListAsync(adminActor);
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
        (TestHost host, ActorContext adminActor) = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
            long teacherId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "teacher2",
                    Email: "teacher2@school.test",
                    Role: WellKnownRoles.Teacher,
                    Password: "Teacher2-Passw0rd!",
                    CycleAccess: [CycleCodes.Collegial]),
                adminActor);

            LoginService login = host.Services.GetRequiredService<LoginService>();

            // Confirm active login works
            Assert.True((await login.LoginAsync("teacher2", "Teacher2-Passw0rd!")).Succeeded);

            // Disable the account
            await userAdmin.SetDisabledAsync(teacherId, true, adminActor);

            // Login must now fail (disabled users cannot authenticate)
            LoginResult disabledLogin = await login.LoginAsync("teacher2", "Teacher2-Passw0rd!");
            Assert.False(disabledLogin.Succeeded);

            // Re-enable the account
            await userAdmin.SetDisabledAsync(teacherId, false, adminActor);
            Assert.True((await login.LoginAsync("teacher2", "Teacher2-Passw0rd!")).Succeeded);

            // Admin cannot disable their own account
            await Assert.ThrowsAsync<StudentValidationException>(() =>
                userAdmin.SetDisabledAsync(adminActor.UserId, true, adminActor));
        }
    }

    [Fact]
    public async Task AdminCanChangeRoleAndResetPassword()
    {
        (TestHost host, ActorContext adminActor) = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
            long userId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "staff1",
                    Email: "staff1@school.test",
                    Role: WellKnownRoles.AdminAssistant,
                    Password: "Staff-OldPass123!",
                    CycleAccess: [CycleCodes.Primary]),
                adminActor);

            LoginService login = host.Services.GetRequiredService<LoginService>();

            // Change role to Supervisor
            await userAdmin.SetRoleAsync(userId, WellKnownRoles.Supervisor, adminActor);

            // Reset password
            await userAdmin.ResetPasswordAsync(userId, "Staff-NewPass456!", adminActor);

            // Old password must fail
            Assert.False((await login.LoginAsync("staff1", "Staff-OldPass123!")).Succeeded);

            // New password must succeed with updated role
            LoginResult newLogin = await login.LoginAsync("staff1", "Staff-NewPass456!");
            Assert.True(newLogin.Succeeded);
            Assert.Equal(WellKnownRoles.Supervisor, newLogin.User!.Role);
        }
    }

    [Fact]
    public async Task AccountCreationValidationEnforcesSecurityRules()
    {
        (TestHost host, ActorContext adminActor) = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();

            // 1. Missing name
            await Assert.ThrowsAsync<StudentValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("", "valid@email.test", WellKnownRoles.Teacher, "ValidPass123!", [CycleCodes.Collegial]),
                    adminActor));

            // 2. Missing email
            await Assert.ThrowsAsync<StudentValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "", WellKnownRoles.Teacher, "ValidPass123!", [CycleCodes.Collegial]),
                    adminActor));

            // 3. Short password (< 8 characters)
            await Assert.ThrowsAsync<StudentValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", WellKnownRoles.Teacher, "short", [CycleCodes.Collegial]),
                    adminActor));

            // 4. Invalid / non-storable role
            await Assert.ThrowsAsync<StudentValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", "developer", "ValidPass123!", [CycleCodes.Collegial]),
                    adminActor));

            // 5. Empty cycle access (user must have at least one cycle)
            await Assert.ThrowsAsync<StudentValidationException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", WellKnownRoles.Teacher, "ValidPass123!", []),
                    adminActor));

            // 6. Non-admin actor cannot create users
            ActorContext teacherActor = new(999, CycleCodes.Collegial, new HashSet<string> { WellKnownRoles.Teacher });
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                userAdmin.CreateAsync(
                    new CreateUserRequest("ValidName", "valid@email.test", WellKnownRoles.Teacher, "ValidPass123!", [CycleCodes.Collegial]),
                    teacherActor));
        }
    }
}
