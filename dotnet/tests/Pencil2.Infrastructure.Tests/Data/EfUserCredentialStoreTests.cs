using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>M29: login lookup ignores the casing stored by a legacy import.</summary>
public sealed class EfUserCredentialStoreTests
{
    [Fact]
    public async Task FindByNameIsCaseInsensitiveForNameAndEmail()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), "pencil2-login-" + Guid.NewGuid().ToString("N") + ".db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Users.Add(new UserAccount
                {
                    Name = "Legacy.Admin",
                    Email = "Mixed.Case@Example.Test",
                    Role = "admin",
                    PasswordHash = "x",
                });
                await db.SaveChangesAsync();
            }

            var store = new EfUserCredentialStore(factory, TimeProvider.System);

            Assert.NotNull(await store.FindByNameAsync("legacy.admin"));
            Assert.NotNull(await store.FindByNameAsync("MIXED.CASE@EXAMPLE.TEST"));
            Assert.Null(await store.FindByNameAsync("other"));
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
