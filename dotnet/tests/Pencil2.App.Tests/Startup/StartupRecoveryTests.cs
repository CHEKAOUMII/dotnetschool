using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Application.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Backup;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Serilog;
using Xunit;

namespace Pencil2.App.Tests.Startup;

public sealed class StartupRecoveryTests
{
    private const string Password = "Recovery-drill-only42!";
    private const string Year = "2026/2027";
    private static readonly TimeProvider DrillClock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 10, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task PortableRestoreIntoBlankDestinationCanStartAndSignInWithRestoredRecords()
    {
        using TestHost source = new(clock: DrillClock);
        (string backupPath, string recoveryKey) = await CreateBackupAsync(source);
        string sidecarPath = backupPath + ".keys.json";
        JsonObject sidecar = JsonNode.Parse(await File.ReadAllTextAsync(sidecarPath))!.AsObject();
        sidecar["DpapiWrappedKey"] = Convert.ToBase64String([0]);
        await File.WriteAllTextAsync(sidecarPath, sidecar.ToJsonString());
        using TestHost destination = new(clock: DrillClock);
        await RestoreAsync(destination, backupPath, recoveryKey);

        using TestHost reopened = new(destination.DataDir, keepFiles: true, clock: DrillClock);
        StartupCoordinator startup = reopened.Services.GetRequiredService<StartupCoordinator>();
        Assert.True(await startup.UnlockAsync(_ => throw new Xunit.Sdk.XunitException("Destination DPAPI unlock failed.")));
        await startup.MigrateAsync();
        Assert.False(await reopened.Services.GetRequiredService<IFirstRunSetup>().IsSetupRequiredAsync());
        Assert.True((await reopened.Services.GetRequiredService<LoginService>().LoginAsync("backup-admin", Password)).Succeeded);

        await using Pencil2DbContext db = await OpenAsync(reopened);
        Assert.True(await db.Students.AnyAsync(s => s.SchoolYear == Year && s.Code == "REC-01"));
        Assert.True(await db.Absences.AnyAsync(a => a.SchoolYear == Year && a.StudentCode == "REC-01" && a.Hours == 2));
        Assert.True(await db.Grades.AnyAsync(g => g.SchoolYear == Year && g.StudentCode == "REC-01" && g.Grade == 16));
    }

    [Fact]
    public async Task PortableRestoreRetiresTheReplacedDestinationsPasswordSlot()
    {
        using TestHost source = new(clock: DrillClock);
        (string backupPath, string recoveryKey) = await CreateBackupAsync(source);
        using TestHost destination = new(clock: DrillClock);
        IFirstRunSetup setup = destination.Services.GetRequiredService<IFirstRunSetup>();
        await setup.CreateInitialAdminAsync("destination-admin", string.Empty, Password);
        string destinationRecoveryKey = await setup.GenerateRecoveryKeyAsync();

        await RestoreAsync(destination, backupPath, recoveryKey);

        DatabaseKeyManager keys = destination.Services.GetRequiredService<DatabaseKeyManager>();
        Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword(Password));
        Assert.Equal(keys.UnlockWithDpapi(), keys.UnlockWithRecoveryKey(destinationRecoveryKey));
        Assert.Single(Directory.GetFiles(destination.DataDir, "pencil2.db.pre-restore-*"));
        Assert.True((await destination.Services.GetRequiredService<LoginService>().LoginAsync("backup-admin", Password)).Succeeded);
    }

    [Theory]
    [InlineData("wrong key")]
    [InlineData("corrupted backup")]
    [InlineData("cancelled")]
    public async Task FailedPortableRestorePreservesExistingEncryptedDestination(string failure)
    {
        using TestHost source = new(clock: DrillClock);
        (string backupPath, string recoveryKey) = await CreateBackupAsync(source);
        using TestHost destination = new(clock: DrillClock);
        await destination.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("destination-admin", string.Empty, Password);

        if (failure == "corrupted backup")
        {
            await File.AppendAllTextAsync(backupPath, "test corruption");
        }

        if (failure == "cancelled")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                RestoreAsync(destination, backupPath, recoveryKey, new CancellationToken(canceled: true)));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                RestoreAsync(destination, backupPath, failure == "wrong key" ? RecoveryKey.Format(RecoveryKey.Generate()) : recoveryKey));
        }

        using TestHost reopened = new(destination.DataDir, keepFiles: true, clock: DrillClock);
        StartupCoordinator startup = reopened.Services.GetRequiredService<StartupCoordinator>();
        Assert.True(await startup.UnlockAsync(_ => throw new Xunit.Sdk.XunitException("Original destination key failed.")));
        Assert.Equal(reopened.Services.GetRequiredService<DatabaseKeySource>().Key,
            reopened.Services.GetRequiredService<DatabaseKeyManager>().UnlockWithPassword(Password));
        Assert.True((await reopened.Services.GetRequiredService<LoginService>().LoginAsync("destination-admin", Password)).Succeeded);
        await using Pencil2DbContext db = await OpenAsync(reopened);
        Assert.False(await db.Students.AnyAsync(s => s.Code == "REC-01"));
    }

    private static async Task<(string Path, string Key)> CreateBackupAsync(TestHost host)
    {
        IFirstRunSetup setup = host.Services.GetRequiredService<IFirstRunSetup>();
        await setup.CreateInitialAdminAsync("backup-admin", string.Empty, Password);
        string recoveryKey = await setup.GenerateRecoveryKeyAsync();
        await using (Pencil2DbContext db = await OpenAsync(host))
        {
            db.Students.Add(new Student { Code = "REC-01", FullName = "Recovery Drill", SchoolYear = Year, CycleCode = CycleCodes.Collegial });
            await db.SaveChangesAsync();
            db.Absences.Add(new Absence { StudentCode = "REC-01", SchoolYear = Year, CycleCode = CycleCodes.Collegial, Month = "10", Hours = 2 });
            db.EducationSubjects.Add(new EducationSubject { SubjectCode = "DRILL-MATH", LabelAr = "رياضيات", IsActive = true });
            db.Grades.Add(new GradeRecord { StudentCode = "REC-01", SchoolYear = Year, CycleCode = CycleCodes.Collegial, Subject = "DRILL-MATH", Semester = "1", Grade = 16 });
            await db.SaveChangesAsync();
        }

        BackupManifest manifest = await host.Services.GetRequiredService<IBackupService>().CreateBackupAsync();
        return (Path.Combine(host.DataDir, "backups", manifest.FileName), recoveryKey);
    }

    private static Task RestoreAsync(TestHost host, string path, string key, CancellationToken ct = default) =>
        host.Services.GetRequiredService<EncryptedBackupService>()
            .RestorePortableBackupAsync(path, key, host.Services.GetRequiredService<DatabaseKeyManager>(), ct);

    private static Task<Pencil2DbContext> OpenAsync(TestHost host) =>
        host.Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();

    [Fact]
    public void KeyUnlockExceptionCarriesDistinctCodesAcrossFailureModes()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-unlock-codes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var keys = new DatabaseKeyManager(dir);
            string initialRecovery = keys.Initialize(Password);
            byte[] dbKey = keys.UnlockWithDpapi();

            KeyUnlockException wrongPassword = Assert.Throws<KeyUnlockException>(
                () => keys.UnlockWithPassword("wrong-password"));
            Assert.Equal("WRONG_PASSWORD", wrongPassword.Code);

            KeyUnlockException malformed = Assert.Throws<KeyUnlockException>(
                () => keys.UnlockWithRecoveryKey("not-a-valid-key"));
            Assert.Equal("MALFORMED_RECOVERY_KEY", malformed.Code);

            KeyUnlockException wrongRecovery = Assert.Throws<KeyUnlockException>(
                () => keys.UnlockWithRecoveryKey(RecoveryKey.Format(RecoveryKey.Generate())));
            Assert.Equal("WRONG_RECOVERY_KEY", wrongRecovery.Code);

            string staged = keys.StageRecoveryKey(dbKey);
            KeyUnlockException unconfirmed = Assert.Throws<KeyUnlockException>(
                () => keys.UnlockWithRecoveryKey(staged));
            Assert.Equal("RECOVERY_NOT_CONFIRMED", unconfirmed.Code);

            // Unlocking with the confirmed recovery key drops the unconfirmed stage; then clear password slot.
            _ = keys.UnlockWithRecoveryKey(initialRecovery);
            string keyJsonPath = Path.Combine(dir, "keys.json");
            var keyNode = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(keyJsonPath))!.AsObject();
            keyNode["Password"] = null;
            keyNode["RecoveryOnly"] = true;
            File.WriteAllText(keyJsonPath, keyNode.ToJsonString());
            KeyUnlockException noPassword = Assert.Throws<KeyUnlockException>(
                () => keys.UnlockWithPassword(Password));
            Assert.Equal("NO_PASSWORD_SLOT", noPassword.Code);

            File.WriteAllText(Path.Combine(dir, "keys.json"), "corrupt-json");
            KeyUnlockException corrupt = Assert.Throws<KeyUnlockException>(keys.UnlockWithDpapi);
            Assert.Equal("KEY_FILE_CORRUPT", corrupt.Code);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task CorruptKeyFileDuringDpapiUnlockThrowsBusinessRuleExceptionInsteadOfLoopingPrompt()
    {
        using TestHost host = new(clock: DrillClock);
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        await File.WriteAllTextAsync(Path.Combine(host.DataDir, "keys.json"), "{ invalid json");

        using TestHost reopened = new(host.DataDir, keepFiles: true, clock: DrillClock);
        StartupCoordinator startup = reopened.Services.GetRequiredService<StartupCoordinator>();
        bool promptCalled = false;

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            startup.UnlockAsync(_ =>
            {
                promptCalled = true;
                return Task.FromResult<UnlockAttempt?>(null);
            }));

        Assert.False(promptCalled);
        Assert.Equal("KEY_FILE_CORRUPT", ex.Code);
    }

    [Fact]
    public void StartupCoordinatorDescribesUnlockFailuresWithoutLeakingRawExceptionText()
    {
        var localizer = new ResxLocalizer();

        string wrongPwd = StartupCoordinator.DescribeUnlockFailure(
            new KeyUnlockException("Wrong password or corrupt key file.", "WRONG_PASSWORD"), localizer);
        string malformed = StartupCoordinator.DescribeUnlockFailure(
            new KeyUnlockException("Malformed recovery key.", "MALFORMED_RECOVERY_KEY"), localizer);
        string empty = StartupCoordinator.DescribeUnlockFailure(
            new ArgumentException("secret cannot be empty"), localizer);

        Assert.DoesNotContain("Wrong password", wrongPwd, StringComparison.Ordinal);
        Assert.DoesNotContain("Malformed", malformed, StringComparison.Ordinal);
        Assert.DoesNotContain("secret cannot be empty", empty, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(wrongPwd));
        Assert.False(string.IsNullOrWhiteSpace(malformed));
        Assert.False(string.IsNullOrWhiteSpace(empty));
    }

    [Fact]
    public void FormatRestoreFailureMessageHandlesKeyUnlockExpectedKnownAndUnexpectedFailures()
    {
        var localizer = new ResxLocalizer();
        Serilog.ILogger logger = new LoggerConfiguration().CreateLogger();

        string? wrongKey = StartupRecovery.FormatRestoreFailureMessage(
            new KeyUnlockException("Wrong recovery key or corrupt key file.", "WRONG_RECOVERY_KEY"),
            localizer,
            logger,
            () => "ERR00001");
        Assert.NotNull(wrongKey);
        Assert.DoesNotContain("Wrong recovery key", wrongKey, StringComparison.Ordinal);
        Assert.DoesNotContain("ERR00001", wrongKey, StringComparison.Ordinal);

        string? expected = StartupRecovery.FormatRestoreFailureMessage(
            new BusinessRuleException("نسخة احتياطية غير متوافقة"),
            localizer,
            logger,
            () => "ERR00002");
        Assert.Equal("نسخة احتياطية غير متوافقة", expected);

        string? known = StartupRecovery.FormatRestoreFailureMessage(
            new IOException("raw disk path", unchecked((int)0x80070070)),
            localizer,
            logger,
            () => "ERR00003");
        Assert.NotNull(known);
        Assert.Contains("ERR00003", known, StringComparison.Ordinal);
        Assert.Contains(localizer.GetString("Error.DiskFull"), known, StringComparison.Ordinal);
        Assert.DoesNotContain("raw disk path", known, StringComparison.Ordinal);

        string? unexpected = StartupRecovery.FormatRestoreFailureMessage(
            new InvalidOperationException("internal restore detail"),
            localizer,
            logger,
            () => "ERR00004");
        Assert.Equal(localizer.GetString("Backup.RestoreFailed", "ERR00004"), unexpected);
    }
}
