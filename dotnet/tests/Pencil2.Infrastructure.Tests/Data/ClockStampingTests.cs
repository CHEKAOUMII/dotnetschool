using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Identity;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>M24: CreatedAt defaults are stamped by the context's TimeProvider.</summary>
public sealed class ClockStampingTests
{
    private sealed class FixedClock : TimeProvider
    {
        public static readonly DateTimeOffset Now = new(2030, 5, 6, 7, 8, 9, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task SoftDeleteStampsUpdatedAtWithTheInjectedClock()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-clock-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, new FixedClock());
        DateTime old = new(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        try
        {
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Cycles.Add(new Cycle
                {
                    Code = "clock-cycle",
                    LabelAr = "clock",
                    CreatedAt = old,
                    UpdatedAt = old,
                });
                await context.SaveChangesAsync();
            }

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                Cycle cycle = await context.Cycles.SingleAsync(c => c.Code == "clock-cycle");
                context.Cycles.Remove(cycle);
                await context.SaveChangesAsync();
            }

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                Cycle deleted = await context.Cycles
                    .IgnoreQueryFilters()
                    .SingleAsync(c => c.Code == "clock-cycle");
                Assert.Equal(FixedClock.Now.UtcDateTime, deleted.DeletedAt);
                Assert.Equal(FixedClock.Now.UtcDateTime, deleted.UpdatedAt);
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }

    [Fact]
    public async Task UserCreatedAtUsesTheInjectedClock()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-clock-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true, new FixedClock());
        try
        {
            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                await context.Database.MigrateAsync();
                context.Users.Add(new UserAccount { Name = "clock", FullName = "clock", Role = "directeur" });
                await context.SaveChangesAsync();
            }

            await using (Pencil2DbContext context = factory.CreateDbContext())
            {
                UserAccount user = await context.Users.SingleAsync(u => u.Name == "clock");
                Assert.Equal(FixedClock.Now.UtcDateTime, user.CreatedAt);
            }
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }
}
