using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>Task 6: audit rows must carry the real generated key and live inside the write transaction.</summary>
public sealed class AuditIdentityTests
{
    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private sealed class FailOnAuditInsertInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.ChangeTracker.Entries<AuditLogEntry>()
                .Any(e => e.State == EntityState.Added) == true)
            {
                throw new InvalidOperationException("simulated audit insert failure");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private static string NewDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-audit-identity-" + Guid.NewGuid().ToString("N") + ".db");

    private static Pencil2DbContextFactory Factory(string dbPath, long actorId = 42) =>
        new(dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(actorId));

    private static Absence NewAbsence(string code = "S-AUDIT") => new()
    {
        StudentCode = code,
        Month = "2025-10",
        SchoolYear = "2025/2026",
        CycleCode = CycleCodes.Collegial,
    };

    private static void Cleanup(string dbPath)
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
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }

    [Fact]
    public async Task CreatedAuditRowCarriesTheInsertedIdAndTheSignedInActor()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Cycles.Add(new Pencil2.Domain.Lookups.Cycle
                {
                    Code = CycleCodes.Collegial,
                    LabelAr = "الثانوي الإعدادي",
                    IsActive = true,
                });
                Absence absence = NewAbsence();
                db.Absences.Add(absence);
                await db.SaveChangesAsync();

                Assert.True(absence.Id > 0);
                AuditLogEntry created = await db.AuditLog.AsNoTracking().SingleAsync(
                    a => a.EntityType == nameof(Absence) && a.Action == AuditAction.Created,
                    CancellationToken.None);

                Assert.Equal(
                    absence.Id.ToString(CultureInfo.InvariantCulture),
                    created.EntityId);
                Assert.Equal(42L, created.ActorUserId);

                using JsonDocument json = JsonDocument.Parse(created.AfterJson!);
                Assert.Equal(absence.Id, json.RootElement.GetProperty("Id").GetInt64());
            }
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task FailureWhileSavingAuditRowsRollsBackTheEntityInsert()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await using (Pencil2DbContext setup = factory.CreateDbContext())
            {
                await setup.Database.MigrateAsync();
                setup.Cycles.Add(new Pencil2.Domain.Lookups.Cycle
                {
                    Code = CycleCodes.Collegial,
                    LabelAr = "الثانوي الإعدادي",
                    IsActive = true,
                });
                await setup.SaveChangesAsync();
            }

            var audit = new AuditSaveChangesInterceptor(TimeProvider.System, new FixedUser(42));
            var options = new DbContextOptionsBuilder<Pencil2DbContext>()
                .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
                .AddInterceptors(audit, new FailOnAuditInsertInterceptor())
                .Options;

            await using (var db = new Pencil2DbContext(options, TimeProvider.System, new FixedUser(42)))
            {
                db.Absences.Add(NewAbsence());
                await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            }

            await using (Pencil2DbContext verify = factory.CreateDbContext())
            {
                Assert.Equal(0, await verify.Absences.IgnoreQueryFilters().CountAsync());
                Assert.Equal(0, await verify.AuditLog.CountAsync());
            }
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task ExternalTransactionRollbackRemovesTheEntityAndItsAuditRow()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory factory = Factory(dbPath);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Cycles.Add(new Pencil2.Domain.Lookups.Cycle
                {
                    Code = CycleCodes.Collegial,
                    LabelAr = "الثانوي الإعدادي",
                    IsActive = true,
                });
                await db.SaveChangesAsync();
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx =
                    await db.Database.BeginTransactionAsync();
                db.Absences.Add(NewAbsence("S-ROLLBACK"));
                await db.SaveChangesAsync();

                Assert.Equal(1, await db.Absences.IgnoreQueryFilters().CountAsync());
                Assert.Equal(1, await db.AuditLog.CountAsync());

                await tx.RollbackAsync();
            }

            await using (Pencil2DbContext verify = factory.CreateDbContext())
            {
                Assert.Equal(0, await verify.Absences.IgnoreQueryFilters().CountAsync());
                Assert.Equal(0, await verify.AuditLog.CountAsync());
            }
        }
        finally
        {
            Cleanup(dbPath);
        }
    }
}
