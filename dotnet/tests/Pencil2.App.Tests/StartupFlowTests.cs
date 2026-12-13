using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>G1 exit criteria on a real encrypted SQLite file: first-run, login, restart, backup.</summary>
public sealed class StartupFlowTests
{
    private const string AdminPassword = "Adm1n-passw0rd!";

    [Fact]
    public async Task FirstRunCreatesEncryptedDbAdminAndRecoveryKeyThenLoginAndRestartWork()
    {
        using TestHost host = new();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();
        IFirstRunSetup setup = host.Services.GetRequiredService<IFirstRunSetup>();

        Assert.True(startup.KeyFileMissing);
        Assert.True(await setup.IsSetupRequiredAsync());

        await setup.CreateInitialAdminAsync("admin", "admin@example.test", AdminPassword);
        string recoveryKey = await setup.GenerateRecoveryKeyAsync();
        Assert.False(string.IsNullOrWhiteSpace(recoveryKey));
        await setup.ConfirmRecoveryKeySavedAsync();
        Assert.False(await setup.IsSetupRequiredAsync());

        // The file really is SQLCipher, not plaintext SQLite.
        byte[] header = new byte[16];
        await using (FileStream fs = new(host.DbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await fs.ReadExactlyAsync(header);
        }

        Assert.NotEqual("SQLite format 3\0", System.Text.Encoding.ASCII.GetString(header));

        LoginService login = host.Services.GetRequiredService<LoginService>();
        Assert.False((await login.LoginAsync("admin", "wrong-password")).Succeeded);
        LoginResult ok = await login.LoginAsync("admin", AdminPassword);
        Assert.True(ok.Succeeded);
        Assert.Equal(Roles.Directeur, ok.User!.Role);

        AppSession session = host.Services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        Assert.Equal(CycleCodes.Collegial, session.ActiveCycle);
        Assert.Contains(await session.ListAsync(), c => c.CycleCode == CycleCodes.Qualifiant);

        // A page VM works end to end on the encrypted DB (empty list, no throw).
        StudentQueryService students = host.Services.GetRequiredService<StudentQueryService>();
        PagedResult<StudentDto> page = await students.ListPagedAsync("2025/2026", 1, 20);
        Assert.Equal(0, page.Total);
    }

    [Fact]
    public async Task RecoveryKeyGenerationStagesUntilConfirmedThenRotatesWithABackup()
    {
        using TestHost host = new();
        IFirstRunSetup setup = host.Services.GetRequiredService<IFirstRunSetup>();
        DatabaseKeyManager keys = host.Services.GetRequiredService<DatabaseKeyManager>();
        DatabaseKeySource source = host.Services.GetRequiredService<DatabaseKeySource>();
        string backupDir = Path.Combine(host.DataDir, "backups");

        await setup.CreateInitialAdminAsync("admin", string.Empty, AdminPassword);
        byte[] before = source.Key!;

        // First-run generate returns the key already committed by Initialize.
        string initialRecoveryKey = await setup.GenerateRecoveryKeyAsync();
        Assert.Equal(before, source.Key);
        Assert.Equal(before, keys.UnlockWithRecoveryKey(initialRecoveryKey));
        await setup.ConfirmRecoveryKeySavedAsync();
        Assert.Equal(before, source.Key);
        Assert.False(Directory.Exists(backupDir));

        // A second generate now regenerates: it stages without rotating the key.
        string recoveryKey = await setup.GenerateRecoveryKeyAsync();
        Assert.NotEqual(initialRecoveryKey, recoveryKey);
        Assert.Equal(before, source.Key);
        Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(recoveryKey));
        Assert.False(Directory.Exists(backupDir));

        await setup.ConfirmRecoveryKeySavedAsync();

        // Confirmation takes a pre-rotation backup, then rotates and provisions
        // the new live key.
        byte[] after = source.Key!;
        Assert.NotEqual(before, after);
        Assert.Equal(after, keys.UnlockWithRecoveryKey(recoveryKey));
        Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(initialRecoveryKey));
        Assert.True(Directory.Exists(backupDir));
        Assert.NotEmpty(Directory.GetFiles(backupDir, "*.db"));
    }

    [Fact]
    public async Task SecondLaunchUnlocksViaDpapiAndSkipsSetup()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pencil2-apptests-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (TestHost first = new(dir, keepFiles: true))
            {
                await first.Services.GetRequiredService<IFirstRunSetup>()
                    .CreateInitialAdminAsync("admin", string.Empty, AdminPassword);
            }

            using TestHost second = new(dir);
            StartupCoordinator startup = second.Services.GetRequiredService<StartupCoordinator>();
            Assert.False(startup.KeyFileMissing);
            Assert.True(await startup.UnlockAsync(_ => Task.FromResult<UnlockAttempt?>(null)));
            await startup.MigrateAsync();
            Assert.False(await second.Services.GetRequiredService<IFirstRunSetup>().IsSetupRequiredAsync());
            Assert.True((await second.Services.GetRequiredService<LoginService>().LoginAsync("admin", AdminPassword)).Succeeded);
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task SecondAdminCannotBeCreatedByRerunningSetup()
    {
        using TestHost host = new();
        IFirstRunSetup setup = host.Services.GetRequiredService<IFirstRunSetup>();
        await setup.CreateInitialAdminAsync("admin", string.Empty, AdminPassword);
        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            setup.CreateInitialAdminAsync("other", string.Empty, AdminPassword));
        Assert.Equal("SETUP_ALREADY_DONE", ex.Code);
    }

    [Fact]
    public async Task ShortPasswordIsRejectedBeforeAnyKeyMaterialIsWritten()
    {
        using TestHost host = new();
        StartupCoordinator startup = host.Services.GetRequiredService<StartupCoordinator>();
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            host.Services.GetRequiredService<IFirstRunSetup>().CreateInitialAdminAsync("admin", string.Empty, "short"));
        Assert.True(startup.KeyFileMissing);
    }
}
