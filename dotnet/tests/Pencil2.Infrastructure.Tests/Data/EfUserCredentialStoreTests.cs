using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>M29/N11: login lookup, atomic attempt counting and lockout expiry.</summary>
public sealed class EfUserCredentialStoreTests
{
    private static string NewDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-login-" + Guid.NewGuid().ToString("N") + ".db");

    private static async Task<long> SeedUserAsync(Pencil2DbContextFactory factory, string name)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.MigrateAsync();
        UserAccount user = new()
        {
            Name = name,
            FullName = name,
            Email = name + "@Example.Test",
            Role = Roles.Specialiste,
            PasswordHash = "x",
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static void Cleanup(string dbPath)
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

    [Fact]
    public async Task FindByNameIsCaseInsensitiveForNameAndEmail()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = NewDbPath();
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await SeedUserAsync(factory, "Legacy.Admin");
            var store = new EfUserCredentialStore(factory, TimeProvider.System);

            Assert.Single(await store.FindByNameAsync("legacy.admin"));
            Assert.Single(await store.FindByNameAsync("LEGACY.ADMIN@EXAMPLE.TEST"));
            Assert.Empty(await store.FindByNameAsync("other"));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task ConcurrentFailedAttemptsBothCount()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = NewDbPath();
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            long userId = await SeedUserAsync(factory, "teacher");
            var store = new EfUserCredentialStore(factory, TimeProvider.System);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            Task<LockoutPolicy.AttemptRecord> first =
                store.RegisterFailedAttemptAsync(userId, nowMs);
            Task<LockoutPolicy.AttemptRecord> second =
                store.RegisterFailedAttemptAsync(userId, nowMs);
            LockoutPolicy.AttemptRecord[] results = await Task.WhenAll(first, second);

            LockoutPolicy.AttemptRecord stored =
                Assert.IsType<LockoutPolicy.AttemptRecord>(await store.GetAttemptsAsync(userId));
            Assert.Equal(2, stored.Attempts);
            Assert.Contains(results, record => record.Attempts == 1);
            Assert.Contains(results, record => record.Attempts == 2);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task FailedAttemptsExpireAfterTheAttemptTtl()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = NewDbPath();
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            long userId = await SeedUserAsync(factory, "teacher");
            var store = new EfUserCredentialStore(factory, TimeProvider.System);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            await store.RegisterFailedAttemptAsync(userId, nowMs);
            await store.RegisterFailedAttemptAsync(userId, nowMs + 1);
            LockoutPolicy.AttemptRecord restarted = await store.RegisterFailedAttemptAsync(
                userId, nowMs + 2 + LockoutPolicy.AttemptTtlMs);

            Assert.Equal(1, restarted.Attempts);
            Assert.Equal(0, restarted.LockedUntilMs);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task FifthFailedAttemptStartsTheLockoutSchedule()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = NewDbPath();
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            long userId = await SeedUserAsync(factory, "teacher");
            var store = new EfUserCredentialStore(factory, TimeProvider.System);
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            LockoutPolicy.AttemptRecord record = new(0, 0, 0);
            for (int attempt = 1; attempt <= LockoutPolicy.MaxAttemptsBeforeLock; attempt++)
            {
                record = await store.RegisterFailedAttemptAsync(userId, nowMs + attempt);
            }

            Assert.Equal(LockoutPolicy.MaxAttemptsBeforeLock, record.Attempts);
            Assert.Equal(
                nowMs + LockoutPolicy.MaxAttemptsBeforeLock
                    + LockoutPolicy.NextLockoutDurationMs(record.Attempts),
                record.LockedUntilMs);

            LockoutPolicy.AttemptRecord sixth =
                await store.RegisterFailedAttemptAsync(userId, nowMs + 6);
            Assert.Equal(6, sixth.Attempts);
            Assert.Equal(
                nowMs + 6 + LockoutPolicy.NextLockoutDurationMs(6), sixth.LockedUntilMs);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }
}
