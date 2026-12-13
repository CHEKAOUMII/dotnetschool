using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.Application.Auth;
using Pencil2.Application.Common;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>
/// End-to-end account administration against a real (test-only) database:
/// creation with a forced password change, Directeur-only writes guarded by the
/// loaded revision, disable/reactivate with an explicit role, and role change
/// plus password reset (ADR 0004). Email is optional; sign-in works by username
/// or by email once the temporary password has been changed.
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

    private static async Task<UserAdminDto> GetAccountAsync(UserAdminService userAdmin, long id) =>
        (await userAdmin.ListAsync()).Single(user => user.Id == id);

    private static async Task SignInAfterForcedChangeAsync(
        LoginService login, string identifier, string temporaryPassword, string finalPassword)
    {
        LoginResult challenge = await login.LoginAsync(identifier, temporaryPassword);
        Assert.False(challenge.Succeeded);
        Assert.True(challenge.PasswordChangeRequired);
        Assert.Equal(LoginService.PasswordChangeRequiredCode, challenge.ErrorCode);

        LoginResult changed = await login.CompletePasswordChangeAsync(
            challenge.UserId, temporaryPassword, finalPassword);
        Assert.True(changed.Succeeded);
    }

    [Fact]
    public async Task AdminCreatesAccountsWithFourRolesAndTheySignInAfterForcedChange()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();

            // 1. Create a Censeur account with an email.
            long censeurId = await userAdmin.CreateAsync(new CreateUserRequest(
                FullName: "الأستاذ الأول",
                Name: "censeur1",
                Role: Roles.Censeur,
                Password: "Censeur-Passw0rd!",
                Email: "censeur1@school.test"));
            Assert.True(censeurId > 0);

            // 2. Create a Spécialiste account without an email (optional now).
            long specialisteId = await userAdmin.CreateAsync(new CreateUserRequest(
                FullName: "المختص",
                Name: "specialiste1",
                Role: Roles.Specialiste,
                Password: "Specialiste-Passw0rd!"));
            Assert.True(specialisteId > 0);

            // 3. Directory state: full name kept, email nullable, change forced.
            IReadOnlyList<UserAdminDto> users = await userAdmin.ListAsync();
            Assert.Equal(3, users.Count); // admin + censeur1 + specialiste1

            UserAdminDto censeurDto = Assert.Single(users, u => u.Id == censeurId);
            Assert.Equal("الأستاذ الأول", censeurDto.FullName);
            Assert.Equal("censeur1", censeurDto.Name);
            Assert.Equal("censeur1@school.test", censeurDto.Email);
            Assert.Equal(Roles.Censeur, censeurDto.Role);
            Assert.False(censeurDto.Disabled);
            Assert.True(censeurDto.MustChangePassword);

            UserAdminDto specialisteDto = Assert.Single(users, u => u.Id == specialisteId);
            Assert.Equal(Roles.Specialiste, specialisteDto.Role);
            Assert.Null(specialisteDto.Email);

            // 4. The temporary password only opens the change step, then sign-in
            //    works by username and by email.
            LoginService login = host.Services.GetRequiredService<LoginService>();
            await SignInAfterForcedChangeAsync(
                login, "censeur1", "Censeur-Passw0rd!", "Censeur-Final123!");
            LoginResult byEmail = await login.LoginAsync("censeur1@school.test", "Censeur-Final123!");
            Assert.True(byEmail.Succeeded);
            Assert.Equal("censeur1", byEmail.User!.Name);
            Assert.Equal(Roles.Censeur, byEmail.User.Role);

            await SignInAfterForcedChangeAsync(
                login, "specialiste1", "Specialiste-Passw0rd!", "Specialiste-Final1!");
            Assert.True((await login.LoginAsync("specialiste1", "Specialiste-Final1!")).Succeeded);

            // 5. Test wrong password fails
            LoginResult failLogin = await login.LoginAsync("censeur1", "Wrong-Pass!");
            Assert.False(failLogin.Succeeded);
            Assert.Equal("INVALID_CREDENTIALS", failLogin.ErrorCode);
        }
    }

    [Fact]
    public async Task AdminCanDisableAndReactivateWithExplicitRole()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
            LoginService login = host.Services.GetRequiredService<LoginService>();
            long adminId = host.Services.GetRequiredService<AppSession>().Current.UserId;

            long surveillantId = await userAdmin.CreateAsync(new CreateUserRequest(
                FullName: "الحارس العام",
                Name: "surveillant1",
                Role: Roles.Surveillant,
                Password: "Surveillant-Pass1!",
                Email: "surveillant1@school.test"));

            // The temporary password reaches the change step, proving the account works.
            Assert.True((await login.LoginAsync("surveillant1", "Surveillant-Pass1!"))
                .PasswordChangeRequired);

            // Disable the account, then sign-in is refused entirely.
            UserAdminDto before = await GetAccountAsync(userAdmin, surveillantId);
            await userAdmin.SetDisabledAsync(surveillantId,
                new SetUserDisabledRequest(Disabled: true, before.Revision));
            Assert.False((await login.LoginAsync("surveillant1", "Surveillant-Pass1!")).Succeeded);

            // Reactivation without an explicit role is refused: the stored role
            // (even a real one) never enables an account on its own.
            UserAdminDto disabled = await GetAccountAsync(userAdmin, surveillantId);
            UserAdminException missingRole = await Assert.ThrowsAsync<UserAdminException>(() =>
                userAdmin.SetDisabledAsync(surveillantId,
                    new SetUserDisabledRequest(Disabled: false, disabled.Revision)));
            Assert.Equal(UserAdminException.RoleRequiredCode, missingRole.Code);

            // Reactivation with an explicit role applies both together.
            await userAdmin.SetDisabledAsync(surveillantId,
                new SetUserDisabledRequest(Disabled: false, disabled.Revision, Role: Roles.Surveillant));
            UserAdminDto reactivated = await GetAccountAsync(userAdmin, surveillantId);
            Assert.False(reactivated.Disabled);
            Assert.Equal(Roles.Surveillant, reactivated.Role);

            // Admin cannot disable their own account.
            UserAdminDto admin = await GetAccountAsync(userAdmin, adminId);
            UserAdminException selfDisable = await Assert.ThrowsAsync<UserAdminException>(() =>
                userAdmin.SetDisabledAsync(adminId,
                    new SetUserDisabledRequest(Disabled: true, admin.Revision)));
            Assert.Equal(UserAdminException.SelfDisableCode, selfDisable.Code);
        }
    }

    [Fact]
    public async Task AdminCanChangeRoleAndResetPassword()
    {
        TestHost host = await CreateAdminAndSignInAsync();
        using (host)
        {
            UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
            LoginService login = host.Services.GetRequiredService<LoginService>();

            long userId = await userAdmin.CreateAsync(new CreateUserRequest(
                FullName: "المستخدم الأول",
                Name: "staff1",
                Role: Roles.Specialiste,
                Password: "Staff-OldPass123!",
                Email: "staff1@school.test"));

            // Change role to Censeur, guarded by the loaded revision.
            UserAdminDto before = await GetAccountAsync(userAdmin, userId);
            await userAdmin.SetRoleAsync(userId,
                new ChangeUserRoleRequest(Roles.Censeur, before.Revision));

            // Reset password to a new temporary one.
            UserAdminDto afterRole = await GetAccountAsync(userAdmin, userId);
            await userAdmin.ResetPasswordAsync(userId,
                new ResetUserPasswordRequest("Staff-NewPass456!", afterRole.Revision));

            // Old password must fail; the reset password only opens the change step.
            Assert.False((await login.LoginAsync("staff1", "Staff-OldPass123!")).Succeeded);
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
            Assert.Equal(Roles.Censeur, changed.User!.Role);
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

            UserAdminDto first = await GetAccountAsync(userAdmin, adminId);
            PasswordResetResult firstResult = await userAdmin.ResetPasswordAsync(adminId,
                new ResetUserPasswordRequest("Adm1n-NewPass1!", first.Revision));
            Assert.True(firstResult.KeySlotRewrapped);

            // P1: a fresh context must open with the newly provisioned live key.
            IDbContextFactory<Pencil2DbContext> factory =
                host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
            await using (Pencil2DbContext db = await factory.CreateDbContextAsync())
            {
                Assert.True(await db.Users.AnyAsync(user => user.Id == adminId));
            }

            // A second rotation in the same session must not compare against the
            // stale pre-reset key (and must carry the advanced revision).
            UserAdminDto second = await GetAccountAsync(userAdmin, adminId);
            PasswordResetResult secondResult = await userAdmin.ResetPasswordAsync(adminId,
                new ResetUserPasswordRequest("Adm1n-NewPass2!", second.Revision));
            Assert.True(secondResult.KeySlotRewrapped);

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

            // 1. Missing full name
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(new CreateUserRequest(
                    FullName: "",
                    Name: "validuser",
                    Role: Roles.Specialiste,
                    Password: "ValidPass123!",
                    Email: "valid@email.test")));

            // 2. Missing username
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(new CreateUserRequest(
                    FullName: "Valid Name",
                    Name: "",
                    Role: Roles.Specialiste,
                    Password: "ValidPass123!",
                    Email: "valid@email.test")));

            // 3. Short password (< 8 characters)
            await Assert.ThrowsAsync<ApplicationValidationException>(() =>
                userAdmin.CreateAsync(new CreateUserRequest(
                    FullName: "Valid Name",
                    Name: "validuser",
                    Role: Roles.Specialiste,
                    Password: "short",
                    Email: "valid@email.test")));

            // 4. Internal role can never be stored on an account.
            UserAdminException invalidRole = await Assert.ThrowsAsync<UserAdminException>(() =>
                userAdmin.CreateAsync(new CreateUserRequest(
                    FullName: "Valid Name",
                    Name: "validuser",
                    Role: "developer",
                    Password: "ValidPass123!",
                    Email: "valid@email.test")));
            Assert.Equal(UserAdminException.InvalidRoleCode, invalidRole.Code);

            // 5. A blank email is accepted and stored as null.
            long noEmailId = await userAdmin.CreateAsync(new CreateUserRequest(
                FullName: "No Email",
                Name: "noemailuser",
                Role: Roles.Specialiste,
                Password: "ValidPass123!",
                Email: "  "));
            Assert.Null((await GetAccountAsync(userAdmin, noEmailId)).Email);

            // 6. Non-Directeur actors cannot create users: only the Directeur
            //    holds UserAdmin in the fixed matrix.
            SessionContext session = host.Services.GetRequiredService<SessionContext>();
            session.SignIn(new SessionUser(999, "specialiste", null, Roles.Specialiste));
            await Assert.ThrowsAsync<AuthorizationException>(() =>
                userAdmin.CreateAsync(new CreateUserRequest(
                    FullName: "Valid Name",
                    Name: "anotheruser",
                    Role: Roles.Specialiste,
                    Password: "ValidPass123!",
                    Email: "valid@email.test")));
        }
    }
}
