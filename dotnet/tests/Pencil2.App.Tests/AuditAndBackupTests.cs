using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Backup;
using Xunit;

namespace Pencil2.App.Tests;

/// <summary>G1 exit criteria: audit row for a soft delete (with actor) and encrypted backup/restore.</summary>
public sealed class AuditAndBackupTests
{
    private const string Password = "Adm1n-passw0rd!";
    private const string Year = "2026/2027";

    private static async Task<(TestHost Host, long StudentId)> SignedInHostWithStudentAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        await host.Services.GetRequiredService<AppSession>().InitializeAfterLoginAsync();

        IStudentRepository students = host.Services.GetRequiredService<IStudentRepository>();
        long id = await students.InsertAsync(new Student
        {
            Code = "S-001",
            FullName = "Synthetic Student",
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            Level = "1",
            SchoolName = "Synthetic School",
        });
        return (host, id);
    }

    [Fact]
    public async Task SoftDeleteWritesAuditRowAttributedToTheSignedInUserAndCanBeRestored()
    {
        (TestHost host, long id) = await SignedInHostWithStudentAsync();
        using (host)
        {
            IStudentRepository students = host.Services.GetRequiredService<IStudentRepository>();
            Assert.Equal(1, await students.SoftDeleteByIdAsync(id, CycleCodes.Collegial));
            Assert.Null(await students.GetByCodeAsync("S-001", Year, CycleCodes.Collegial));

            IAuditReader audit = host.Services.GetRequiredService<IAuditReader>();
            IReadOnlyList<AuditLogEntry> rows = await audit.ListAsync(entityType: nameof(Student));
            AuditLogEntry deleted = Assert.Single(rows, r => r.Action == AuditAction.Deleted);
            Assert.Equal(id.ToString(System.Globalization.CultureInfo.InvariantCulture), deleted.EntityId);
            AppSession session = host.Services.GetRequiredService<AppSession>();
            Assert.Equal(session.User!.Id, deleted.ActorUserId);
            Assert.Contains(rows, r => r.Action == AuditAction.Created);

            Assert.True(await audit.RestoreAsync(nameof(Student), deleted.EntityId, "test restore"));
            Assert.NotNull(await students.GetByCodeAsync("S-001", Year, CycleCodes.Collegial));
        }
    }

    [Fact]
    public async Task EncryptedBackupValidatesAndRestoresDeletedData()
    {
        (TestHost host, long id) = await SignedInHostWithStudentAsync();
        using (host)
        {
            IBackupService backup = host.Services.GetRequiredService<IBackupService>();
            BackupManifest manifest = await backup.CreateBackupAsync();
            Assert.True(manifest.Encrypted);

            string path = Path.Combine(
                Directory.GetFiles(host.DataDir, manifest.FileName, SearchOption.AllDirectories).Single());
            byte[] header = new byte[16];
            await using (FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                await fs.ReadExactlyAsync(header);
            }

            Assert.NotEqual("SQLite format 3\0", System.Text.Encoding.ASCII.GetString(header));
            Assert.True((await backup.ValidateBackupAsync(path)).IsValid);

            IStudentRepository students = host.Services.GetRequiredService<IStudentRepository>();
            await students.SoftDeleteByIdAsync(id, CycleCodes.Collegial);
            Assert.Null(await students.GetByCodeAsync("S-001", Year, CycleCodes.Collegial));

            await backup.RestoreBackupAsync(path);
            Assert.NotNull(await students.GetByCodeAsync("S-001", Year, CycleCodes.Collegial));
        }
    }

    [Fact]
    public async Task RestoreWaitsForReadersAndRefusesNewWorkAfterTheSwap()
    {
        (TestHost host, _) = await SignedInHostWithStudentAsync();
        using (host)
        {
            IBackupService backup = host.Services.GetRequiredService<IBackupService>();
            BackupManifest manifest = await backup.CreateBackupAsync();
            string path = Directory.GetFiles(host.DataDir, manifest.FileName, SearchOption.AllDirectories).Single();
            IUnitOfWork unit = host.Services.GetRequiredService<IUnitOfWork>();
            var readerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task reader = unit.ExecuteAsync(async ct =>
            {
                readerEntered.SetResult();
                await releaseReader.Task.WaitAsync(ct);
            });

            await readerEntered.Task;
            Task restore = backup.RestoreBackupAsync(path);
            Task blockedReader = unit.ExecuteAsync(_ => Task.CompletedTask);

            Assert.False(restore.IsCompleted);
            Assert.False(blockedReader.IsCompleted);

            releaseReader.SetResult();
            await reader;
            await restore.WaitAsync(TimeSpan.FromSeconds(30));

            // The swap is final: queued work is refused because the app must relaunch.
            await Assert.ThrowsAsync<InvalidOperationException>(() => blockedReader);
            Assert.Equal(1, host.Restart.Calls);
        }
    }

    [Fact]
    public async Task BackupWithTamperedFileIsRejected()
    {
        (TestHost host, _) = await SignedInHostWithStudentAsync();
        using (host)
        {
            IBackupService backup = host.Services.GetRequiredService<IBackupService>();
            BackupManifest manifest = await backup.CreateBackupAsync();
            string path = Directory.GetFiles(host.DataDir, manifest.FileName, SearchOption.AllDirectories).Single();
            await using (FileStream fs = new(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                fs.Seek(4096, SeekOrigin.Begin);
                int b = fs.ReadByte();
                fs.Seek(4096, SeekOrigin.Begin);
                fs.WriteByte((byte)(b ^ 0xFF));
            }

            Assert.False((await backup.ValidateBackupAsync(path)).IsValid);
        }
    }

    [Fact]
    public async Task ExportBackupWritesPortableSetToChosenFolderUnderExclusiveGate()
    {
        (TestHost host, _) = await SignedInHostWithStudentAsync();
        string externalDir = Path.Combine(Path.GetTempPath(), "p2-app-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (host)
            {
                IBackupService backup = host.Services.GetRequiredService<IBackupService>();
                IUnitOfWork unit = host.Services.GetRequiredService<IUnitOfWork>();
                var readerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                Task reader = unit.ExecuteAsync(async ct =>
                {
                    readerEntered.SetResult();
                    await releaseReader.Task.WaitAsync(ct);
                });

                await readerEntered.Task;
                Task<BackupManifest> exportTask = backup.ExportBackupAsync(externalDir);
                Assert.False(exportTask.IsCompleted);

                releaseReader.SetResult();
                await reader;
                BackupManifest manifest = await exportTask.WaitAsync(TimeSpan.FromSeconds(30));

                string exportedPath = Path.Combine(externalDir, manifest.FileName);
                Assert.Equal(BackupReason.Manual, manifest.Reason);
                Assert.True(File.Exists(exportedPath));
                Assert.True(File.Exists(exportedPath + ".manifest.json"));
                Assert.True(File.Exists(exportedPath + ".keys.json"));
                Assert.True((await backup.ValidateBackupAsync(exportedPath)).IsValid);
            }
        }
        finally
        {
            if (Directory.Exists(externalDir))
            {
                Directory.Delete(externalDir, recursive: true);
            }
        }
    }
}
