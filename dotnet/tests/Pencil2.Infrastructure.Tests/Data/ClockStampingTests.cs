using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Identity;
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
                context.Users.Add(new UserAccount { Name = "clock", Role = "admin" });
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
