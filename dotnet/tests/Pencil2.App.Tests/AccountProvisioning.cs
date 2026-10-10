using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Encryption;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.App.Tests;

public sealed class AccountProvisioning
{
    private readonly ITestOutputHelper _output;

    public AccountProvisioning(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task ProvisionLocalAppAccountIfNotExist()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string dataDir = Path.Combine(localAppData, "Pencil2");
        Directory.CreateDirectory(dataDir);
        string dbPath = Path.Combine(dataDir, "pencil2.db");

        SqliteConnectionFactory.EnsureInitialized();
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DbPath"] = dbPath,
            ["Encryption:Enabled"] = "true",
        }).Build();

        ServiceCollection services = new();
        AppHostFactory.ConfigureServices(services, config);
        using ServiceProvider sp = services.BuildServiceProvider();

        StartupCoordinator startup = sp.GetRequiredService<StartupCoordinator>();
        IFirstRunSetup setup = sp.GetRequiredService<IFirstRunSetup>();

        string recoveryKey = string.Empty;
        if (startup.KeyFileMissing)
        {
            await setup.CreateInitialAdminAsync("admin", "admin@pencil2.local", "AdminPassword123!");
            recoveryKey = await setup.GenerateRecoveryKeyAsync();
            await setup.ConfirmRecoveryKeySavedAsync();
            _output.WriteLine($"Admin account created. Recovery Key: {recoveryKey}");
        }
        else
        {
            Assert.True(await startup.UnlockAsync(_ => Task.FromResult<UnlockAttempt?>(null)));
            await startup.MigrateAsync();
        }

        LoginService login = sp.GetRequiredService<LoginService>();
        LoginResult adminLogin = await login.LoginAsync("admin", "AdminPassword123!");
        Assert.True(adminLogin.Succeeded);
        _output.WriteLine($"Admin login verified successfully for user: {adminLogin.User!.Name}");

        // Also provision a teacher account if not present
        UserAdminService userAdmin = sp.GetRequiredService<UserAdminService>();
        ActorContext adminActor = new(adminLogin.User!.Id, CycleCodes.Collegial, new HashSet<string> { WellKnownRoles.Admin });
        var existingUsers = await userAdmin.ListAsync(adminActor);
        if (!existingUsers.Any(u => u.Name == "teacher"))
        {
            long teacherId = await userAdmin.CreateAsync(
                new CreateUserRequest(
                    Name: "teacher",
                    Email: "teacher@pencil2.local",
                    Role: WellKnownRoles.Teacher,
                    Password: "TeacherPassword123!",
                    CycleAccess: [CycleCodes.Collegial, CycleCodes.Qualifiant]),
                adminActor);
            _output.WriteLine($"Teacher account created with ID: {teacherId}");
        }

        LoginResult teacherLogin = await login.LoginAsync("teacher", "TeacherPassword123!");
        Assert.True(teacherLogin.Succeeded);
        _output.WriteLine($"Teacher login verified successfully for user: {teacherLogin.User!.Name}");
    }
}
