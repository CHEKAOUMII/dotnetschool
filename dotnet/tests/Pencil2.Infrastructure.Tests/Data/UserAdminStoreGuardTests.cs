using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Common;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// ADR 0004 store-level account guards (SQLite test database): the last active
/// Directeur cannot be demoted or disabled, stale revisions never overwrite,
/// identifiers stay reserved across disabled accounts, and only an active
/// Directeur recorded in the database may administer accounts.
/// </summary>
public sealed class UserAdminStoreGuardTests
{
    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "tester";
    }

    private static string NewDbPath() =>
        Path.Combine(Path.GetTempPath(), "pencil2-user-admin-guards-" + Guid.NewGuid().ToString("N") + ".db");

    private static Pencil2DbContextFactory Factory(string dbPath, long actorId) =>
        new(dbPath, () => null, encryptionEnabled: false, TimeProvider.System, new FixedUser(actorId));

    private static async Task<long> SeedUserAsync(
        Pencil2DbContextFactory factory, string name, string role, bool disabled = false)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        var user = new UserAccount
        {
            Name = name,
            FullName = name,
            Email = null,
            Role = role,
            PasswordHash = "seed-hash",
            Disabled = disabled,
            MustChangePassword = false,
            Revision = 0,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private static async Task<(string DbPath, Pencil2DbContextFactory Factory, EfUserAdminStore Store, long DirecteurId)>
        CreateStoreAsync()
    {
        string dbPath = NewDbPath();
        Pencil2DbContextFactory seedFactory = Factory(dbPath, 0);
        await using (Pencil2DbContext db = seedFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        long directeurId = await SeedUserAsync(seedFactory, "directeur", Roles.Directeur);
        Pencil2DbContextFactory factory = Factory(dbPath, directeurId);
        return (dbPath, factory, new EfUserAdminStore(factory, TimeProvider.System), directeurId);
    }

    private static void Cleanup(string dbPath) => TestDb.ClearPool(dbPath);

    [Fact]
    public async Task DemotingTheLastActiveDirecteurIsRejected()
    {
        (string dbPath, _, EfUserAdminStore store, long directeurId) = await CreateStoreAsync();
        try
        {
            UserAdminDto before = await store.GetByIdAsync(directeurId)
                ?? throw new InvalidOperationException("directeur missing");

            UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(() =>
                store.SetRoleAsync(directeurId, new ChangeUserRoleRequest(Roles.Censeur, before.Revision), directeurId));

            Assert.Equal(UserAdminException.LastDirecteurCode, ex.Code);
            Assert.Equal(Roles.Directeur, (await store.GetByIdAsync(directeurId))!.Role);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task SelfDisablementIsRejectedBeforeTheLastDirecteurGuard()
    {
        (string dbPath, _, EfUserAdminStore store, long directeurId) = await CreateStoreAsync();
        try
        {
            UserAdminDto before = await store.GetByIdAsync(directeurId)
                ?? throw new InvalidOperationException("directeur missing");

            UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(() =>
                store.SetDisabledAsync(directeurId, new SetUserDisabledRequest(true, before.Revision), directeurId));

            Assert.Equal(UserAdminException.SelfDisableCode, ex.Code);
            Assert.False((await store.GetByIdAsync(directeurId))!.Disabled);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task DemotingOneOfTwoDirecteursSucceedsAndAdvancesTheRevision()
    {
        (string dbPath, Pencil2DbContextFactory factory, EfUserAdminStore store, long directeurId) =
            await CreateStoreAsync();
        try
        {
            long secondId = await SeedUserAsync(factory, "directeur2", Roles.Directeur);
            UserAdminDto before = await store.GetByIdAsync(secondId)
                ?? throw new InvalidOperationException("second directeur missing");

            UserAdminDto changed = await store.SetRoleAsync(
                secondId, new ChangeUserRoleRequest(Roles.Specialiste, before.Revision), directeurId);

            Assert.Equal(Roles.Specialiste, changed.Role);
            Assert.Equal(before.Revision + 1, changed.Revision);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task StaleRevisionIsRejectedWithoutOverwritingNewerData()
    {
        (string dbPath, Pencil2DbContextFactory factory, EfUserAdminStore store, long directeurId) =
            await CreateStoreAsync();
        try
        {
            long userId = await SeedUserAsync(factory, "sara", Roles.Specialiste);
            UserAdminDto current = await store.GetByIdAsync(userId)
                ?? throw new InvalidOperationException("user missing");
            await store.SetRoleAsync(
                userId, new ChangeUserRoleRequest(Roles.Censeur, current.Revision), directeurId);

            UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(() =>
                store.SetRoleAsync(userId, new ChangeUserRoleRequest(Roles.Surveillant, current.Revision), directeurId));

            Assert.Equal(UserAdminException.RevisionConflictCode, ex.Code);
            Assert.Equal(Roles.Censeur, (await store.GetByIdAsync(userId))!.Role);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task IdentifierOfADisabledAccountStaysReserved()
    {
        (string dbPath, Pencil2DbContextFactory factory, EfUserAdminStore store, long directeurId) =
            await CreateStoreAsync();
        try
        {
            long userId = await store.CreateAsync(
                new NewUserAccount("Sara", "sara", Roles.Specialiste, null), "hash", directeurId);
            UserAdminDto created = await store.GetByIdAsync(userId)
                ?? throw new InvalidOperationException("created user missing");
            await store.SetDisabledAsync(
                userId, new SetUserDisabledRequest(true, created.Revision), directeurId);

            UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(() =>
                store.CreateAsync(
                    new NewUserAccount("Other Sara", "other", Roles.Specialiste, "SARA"),
                    "hash",
                    directeurId));

            Assert.Equal(UserAdminException.IdentifierTakenCode, ex.Code);
            Assert.Equal(2, (await store.ListAsync()).Count);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task NonDirecteurActorStoredInTheDatabaseIsForbidden()
    {
        (string dbPath, Pencil2DbContextFactory factory, EfUserAdminStore store, _) =
            await CreateStoreAsync();
        try
        {
            long specialisteId = await SeedUserAsync(factory, "sara", Roles.Specialiste);

            AuthorizationException ex = await Assert.ThrowsAsync<AuthorizationException>(() =>
                store.CreateAsync(
                    new NewUserAccount("New", "new-user", Roles.Specialiste, null),
                    "hash",
                    specialisteId));

            Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task RoleChangeOfAnUnknownAccountIsUserNotFound()
    {
        (string dbPath, _, EfUserAdminStore store, long directeurId) = await CreateStoreAsync();
        try
        {
            UserAdminException ex = await Assert.ThrowsAsync<UserAdminException>(() =>
                store.SetRoleAsync(999, new ChangeUserRoleRequest(Roles.Censeur, 0), directeurId));

            Assert.Equal(UserAdminException.UserNotFoundCode, ex.Code);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }
}
