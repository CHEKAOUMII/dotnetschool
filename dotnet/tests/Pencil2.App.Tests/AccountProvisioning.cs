using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.App.Tests;

/// <summary>
/// H13: account provisioning runs against a throw-away <see cref="TestHost"/> data dir,
/// never the developer's real %LocalAppData%\Pencil2 database.
/// </summary>
public sealed class AccountProvisioning
{
    private readonly ITestOutputHelper _output;

    public AccountProvisioning(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task ProvisionAccountsOnFreshDataDirAndVerifyLogins()
    {
        using TestHost host = new();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();
        IFirstRunSetup setup = host.Services.GetRequiredService<IFirstRunSetup>();

        Assert.True(startup.KeyFileMissing);
        await setup.CreateInitialAdminAsync("admin", "admin@pencil2.local", "AdminPassword123!");
        string recoveryKey = await setup.GenerateRecoveryKeyAsync();
        await setup.ConfirmRecoveryKeySavedAsync();
        _output.WriteLine($"Admin account created. Recovery Key: {recoveryKey}");

        LoginService login = host.Services.GetRequiredService<LoginService>();
        LoginResult adminLogin = await login.LoginAsync("admin", "AdminPassword123!");
        Assert.True(adminLogin.Succeeded);
        _output.WriteLine($"Admin login verified successfully for user: {adminLogin.User!.Name}");

        // Also provision a teacher account. Creation forces a password change,
        // so sign-in completes only after the temporary password is replaced.
        UserAdminService userAdmin = host.Services.GetRequiredService<UserAdminService>();
        long teacherId = await userAdmin.CreateAsync(
            new CreateUserRequest(
                FullName: "Teacher",
                Name: "teacher",
                Email: "teacher@pencil2.local",
                Role: WellKnownRoles.Censeur,
                Password: "TeacherPassword123!"));
        _output.WriteLine($"Teacher account created with ID: {teacherId}");

        LoginResult challenge = await login.LoginAsync("teacher", "TeacherPassword123!");
        Assert.True(challenge.PasswordChangeRequired);
        LoginResult teacherLogin = await login.CompletePasswordChangeAsync(
            challenge.UserId, "TeacherPassword123!", "Teacher-FinalPass123!");
        Assert.True(teacherLogin.Succeeded);
        _output.WriteLine($"Teacher login verified successfully for user: {teacherLogin.User!.Name}");
    }
}
