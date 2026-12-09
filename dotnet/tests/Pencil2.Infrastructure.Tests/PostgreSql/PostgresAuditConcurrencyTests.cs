using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

public sealed class PostgresAuditConcurrencyTests
{
    private sealed class TestUser(long id, string name) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => name;
    }

    private sealed class PauseOnceBeforePassOneSaveInterceptor(
        TaskCompletionSource enteredPassOne,
        Task releasePassOne) : SaveChangesInterceptor
    {
        private int _paused;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _paused, 1) == 0)
            {
                enteredPassOne.TrySetResult();
                await releasePassOne;
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task SharedFactoryWithAmbientCurrentUserIsolatesConcurrentAsyncActors()
    {
        string dbPath = Path.Combine(
            Path.GetTempPath(),
            "pencil2-ambient-audit-" + Guid.NewGuid().ToString("N") + ".db");

        var ambientUser = new AmbientCurrentUser();
        var factory = new Pencil2DbContextFactory(
            dbPath,
            () => null,
            encryptionEnabled: false,
            TimeProvider.System,
            ambientUser);

        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.Database.EnsureCreatedAsync();
                setup.Cycles.Add(new Cycle
                {
                    Code = CycleCodes.Collegial,
                    LabelAr = "الثانوي الإعدادي",
                    IsActive = true,
                });
                await setup.SaveChangesAsync();
            }

            var bothInScope = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var taskAEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var taskBEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var taskASaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var taskBSaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var userA = new TestUser(101, "actor-a");
            var userB = new TestUser(202, "actor-b");

            Task taskA = Task.Run(async () =>
            {
                using IDisposable scope = ambientUser.BeginScope(userA);
                await using Pencil2DbContext db = factory.CreateDbContext();
                taskAEntered.SetResult();
                await bothInScope.Task;

                db.Absences.Add(NewAbsence("S-ACTOR-A"));
                await db.SaveChangesAsync();
                taskASaved.SetResult();

                // Remain alive inside userA scope until Task B finishes saving.
                await taskBSaved.Task;
                Assert.Equal(101L, ambientUser.UserId);
            });

            Task taskB = Task.Run(async () =>
            {
                using IDisposable scope = ambientUser.BeginScope(userB);
                await using Pencil2DbContext db = factory.CreateDbContext();
                taskBEntered.SetResult();
                await bothInScope.Task;

                // Wait for Task A to finish saving while Task B is active in userB scope.
                await taskASaved.Task;
                Assert.Equal(202L, ambientUser.UserId);

                db.Absences.Add(NewAbsence("S-ACTOR-B"));
                await db.SaveChangesAsync();
                taskBSaved.SetResult();
            });

            await Task.WhenAll(taskAEntered.Task, taskBEntered.Task);
            bothInScope.SetResult();
            await Task.WhenAll(taskA, taskB);

            await using Pencil2DbContext verify = factory.CreateDbContext();
            List<AuditLogEntry> audits = await verify.AuditLog
                .AsNoTracking()
                .Where(a => a.EntityType == nameof(Absence) && a.Action == AuditAction.Created)
                .OrderBy(a => a.Id)
                .ToListAsync()
                ;

            Assert.Equal(2, audits.Count);
            AuditLogEntry auditA = Assert.Single(audits, a => a.AfterJson is not null && a.AfterJson.Contains("S-ACTOR-A", StringComparison.Ordinal));
            AuditLogEntry auditB = Assert.Single(audits, a => a.AfterJson is not null && a.AfterJson.Contains("S-ACTOR-B", StringComparison.Ordinal));

            Assert.Equal(101L, auditA.ActorUserId);
            Assert.Equal(202L, auditB.ActorUserId);
            Assert.Null(ambientUser.UserId);
        }
        finally
        {
            CleanupSqlite(dbPath);
        }
    }

    [Fact]
    public async Task SharedAuditSaveChangesInterceptorIsolatesInterleavedInMemorySaves()
    {
        var ambientUser = new AmbientCurrentUser();
        var sharedInterceptor = new AuditSaveChangesInterceptor(TimeProvider.System, () => ambientUser);

        await using var connA = new SqliteConnection("Data Source=:memory:");
        await using var connB = new SqliteConnection("Data Source=:memory:");
        await connA.OpenAsync();
        await connB.OpenAsync();

        var enteredPassOneA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePassOneA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseA = new PauseOnceBeforePassOneSaveInterceptor(enteredPassOneA, releasePassOneA.Task);

        DbContextOptions<Pencil2DbContext> setupOptionsA = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connA)
            .AddInterceptors(sharedInterceptor)
            .Options;

        DbContextOptions<Pencil2DbContext> optionsA = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connA)
            .AddInterceptors(sharedInterceptor, pauseA)
            .Options;

        DbContextOptions<Pencil2DbContext> optionsB = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(connB)
            .AddInterceptors(sharedInterceptor)
            .Options;

        await using (var setupA = new Pencil2DbContext(setupOptionsA, TimeProvider.System, ambientUser))
        {
            await setupA.Database.EnsureCreatedAsync();
            setupA.Cycles.Add(new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", IsActive = true });
            await setupA.SaveChangesAsync();
        }

        await using (var setupB = new Pencil2DbContext(optionsB, TimeProvider.System, ambientUser))
        {
            await setupB.Database.EnsureCreatedAsync();
            setupB.Cycles.Add(new Cycle { Code = CycleCodes.Collegial, LabelAr = "الثانوي الإعدادي", IsActive = true });
            await setupB.SaveChangesAsync();
        }

        var userA = new TestUser(101, "actor-a");
        var userB = new TestUser(202, "actor-b");

        Task saveTaskA = Task.Run(async () =>
        {
            using IDisposable scope = ambientUser.BeginScope(userA);
            await using var dbA = new Pencil2DbContext(optionsA, TimeProvider.System, ambientUser);
            dbA.Absences.Add(NewAbsence("S-MEM-A"));
            await dbA.SaveChangesAsync();
        });

        await enteredPassOneA.Task;

        Task saveTaskB = Task.Run(async () =>
        {
            using IDisposable scope = ambientUser.BeginScope(userB);
            await using var dbB = new Pencil2DbContext(optionsB, TimeProvider.System, ambientUser);
            dbB.Absences.Add(NewAbsence("S-MEM-B"));
            await dbB.SaveChangesAsync();
        });

        await saveTaskB;
        releasePassOneA.SetResult();
        await saveTaskA;

        await using (var verifyA = new Pencil2DbContext(optionsA, TimeProvider.System, ambientUser))
        {
            AuditLogEntry auditA = await verifyA.AuditLog.AsNoTracking()
                .SingleAsync(a => a.EntityType == nameof(Absence) && a.Action == AuditAction.Created)
                ;
            Assert.Equal(101L, auditA.ActorUserId);
            Assert.Contains("S-MEM-A", auditA.AfterJson, StringComparison.Ordinal);
        }

        await using (var verifyB = new Pencil2DbContext(optionsB, TimeProvider.System, ambientUser))
        {
            AuditLogEntry auditB = await verifyB.AuditLog.AsNoTracking()
                .SingleAsync(a => a.EntityType == nameof(Absence) && a.Action == AuditAction.Created)
                ;
            Assert.Equal(202L, auditB.ActorUserId);
            Assert.Contains("S-MEM-B", auditB.AfterJson, StringComparison.Ordinal);
        }
    }

    private static Absence NewAbsence(string studentCode) => new()
    {
        StudentCode = studentCode,
        Month = "2025-10",
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
    };

    private static void CleanupSqlite(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            try
            {
                File.Delete(dbPath + suffix);
            }
            catch (IOException)
            {
                // Best effort cleanup for transient SQLite file handles.
            }
        }
    }
}
