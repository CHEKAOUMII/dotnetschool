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

    [Fact]
    public async Task PersonallyManagedDirectorBlocksLocalDirecteurCreatePromoteReactivateAndPasswordReset()
    {
        (string dbPath, Pencil2DbContextFactory factory, EfUserAdminStore store, long directeurId) =
            await CreateStoreAsync();
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                UserAccount director = await db.Users.FirstAsync(u => u.Id == directeurId);
                director.IsPersonallyManagedDirector = true;
                await db.SaveChangesAsync();
            }

            long staffId = await store.CreateAsync(
                new NewUserAccount("Censeur One", "censeur1", Roles.Censeur, null), "hash", directeurId);
            UserAdminDto staffBefore = await store.GetByIdAsync(staffId)
                ?? throw new InvalidOperationException("staff missing");
            UserAdminDto directeurBefore = await store.GetByIdAsync(directeurId)
                ?? throw new InvalidOperationException("directeur missing");

            AuthorizationException createEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                store.CreateAsync(
                    new NewUserAccount("Second Dir", "dir2", Roles.Directeur, null),
                    "hash",
                    directeurId));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", createEx.Code);

            AuthorizationException promoteEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                store.SetRoleAsync(
                    staffId, new ChangeUserRoleRequest(Roles.Directeur, staffBefore.Revision), directeurId));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", promoteEx.Code);

            UserAdminDto disabledStaff = await store.SetDisabledAsync(
                staffId, new SetUserDisabledRequest(true, staffBefore.Revision), directeurId);
            AuthorizationException reactivateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                store.SetDisabledAsync(
                    staffId,
                    new SetUserDisabledRequest(false, disabledStaff.Revision, Roles.Directeur),
                    directeurId));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", reactivateEx.Code);

            AuthorizationException resetEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                store.ResetPasswordAsync(
                    directeurId, "new-hash", directeurBefore.Revision, directeurId));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", resetEx.Code);

            // Normal staff administration continues working cleanly.
            UserAdminDto reenabledStaff = await store.SetDisabledAsync(
                staffId,
                new SetUserDisabledRequest(false, disabledStaff.Revision, Roles.Surveillant),
                directeurId);
            Assert.False(reenabledStaff.Disabled);
            Assert.Equal(Roles.Surveillant, reenabledStaff.Role);
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    [Fact]
    public async Task UserAdminServicePolicyBlocksDirecteurAdminInPersonalModeAndAllowsStaffAndLegacy()
    {
        (string dbPath, Pencil2DbContextFactory factory, EfUserAdminStore store, long directeurId) =
            await CreateStoreAsync();
        try
        {
            long staffId = await SeedUserAsync(factory, "staff1", Roles.Censeur);
            long disabledStaffId = await SeedUserAsync(factory, "staff2", Roles.Specialiste, disabled: true);
            UserAdminDto staffBefore = await store.GetByIdAsync(staffId)
                ?? throw new InvalidOperationException("staff missing");
            UserAdminDto disabledBefore = await store.GetByIdAsync(disabledStaffId)
                ?? throw new InvalidOperationException("disabled staff missing");
            UserAdminDto directeurBefore = await store.GetByIdAsync(directeurId)
                ?? throw new InvalidOperationException("directeur missing");

            var personalService = new UserAdminService(
                store,
                new StubActorProvider(directeurId),
                hasher: new StubHasher(),
                localDirectorPolicy: new PersonalModePolicy(directeurId));

            AuthorizationException createEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                personalService.CreateAsync(new CreateUserRequest("D2", "dir2", Roles.Directeur, "ValidPass!1")));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", createEx.Code);

            AuthorizationException promoteEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                personalService.SetRoleAsync(staffId, new ChangeUserRoleRequest(Roles.Directeur, staffBefore.Revision)));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", promoteEx.Code);

            AuthorizationException reactivateEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                personalService.SetDisabledAsync(
                    disabledStaffId, new SetUserDisabledRequest(false, disabledBefore.Revision, Roles.Directeur)));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", reactivateEx.Code);

            AuthorizationException resetEx = await Assert.ThrowsAsync<AuthorizationException>(() =>
                personalService.ResetPasswordAsync(
                    directeurId, new ResetUserPasswordRequest("NewValidPass!1", directeurBefore.Revision)));
            Assert.Equal("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", resetEx.Code);

            // Staff creation succeeds under personal mode policy.
            long createdStaffId = await personalService.CreateAsync(
                new CreateUserRequest("Staff Three", "staff3", Roles.Surveillant, "ValidPass!1"));
            Assert.True(createdStaffId > 0);

            // Legacy mode preserves ADR 0004 last-directeur guard.
            var legacyService = new UserAdminService(
                store,
                new StubActorProvider(directeurId),
                hasher: new StubHasher(),
                localDirectorPolicy: new AllowAllPolicy());
            await Assert.ThrowsAsync<UserAdminException>(() =>
                legacyService.SetRoleAsync(
                    directeurId, new ChangeUserRoleRequest(Roles.Censeur, directeurBefore.Revision)));
        }
        finally
        {
            Cleanup(dbPath);
        }
    }

    private sealed class StubActorProvider(long userId) : IActorProvider
    {
        public ActorContext Current => new(userId, "secondary_collegial", new HashSet<string> { Roles.Directeur }, "directeur");
    }

    private sealed class StubHasher : IPasswordHasher
    {
        public string Hash(string password) => "hash:" + password;

        public bool Verify(string password, string? storedHash) => storedHash == "hash:" + password;

        public bool NeedsRehash(string? storedHash) => false;
    }

    private sealed class PersonalModePolicy(long personalDirectorUserId) : ILocalDirectorAdminPolicy
    {
        public Task EnsureLocalDirectorCreateAllowedAsync(CancellationToken ct = default) =>
            throw new AuthorizationException("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", "Managed by personal identity.");

        public Task EnsureLocalDirectorRoleTransitionAllowedAsync(long targetUserId, string canonicalRole, CancellationToken ct = default) =>
            string.Equals(canonicalRole, Roles.Directeur, StringComparison.Ordinal) || targetUserId == personalDirectorUserId
                ? throw new AuthorizationException("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", "Managed by personal identity.")
                : Task.CompletedTask;

        public Task EnsureLocalDirectorPasswordResetAllowedAsync(long targetUserId, CancellationToken ct = default) =>
            targetUserId == personalDirectorUserId
                ? throw new AuthorizationException("DIRECTOR_LOCAL_ADMIN_FORBIDDEN", "Managed by personal identity.")
                : Task.CompletedTask;
    }

    private sealed class AllowAllPolicy : ILocalDirectorAdminPolicy
    {
        public Task EnsureLocalDirectorCreateAllowedAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task EnsureLocalDirectorRoleTransitionAllowedAsync(long targetUserId, string canonicalRole, CancellationToken ct = default) => Task.CompletedTask;

        public Task EnsureLocalDirectorPasswordResetAllowedAsync(long targetUserId, CancellationToken ct = default) => Task.CompletedTask;
    }
}
