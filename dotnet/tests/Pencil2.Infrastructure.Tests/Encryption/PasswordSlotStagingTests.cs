using System.IO;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Infrastructure.Auth;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>D-RF18: password-slot staging never leaves the key file and hash apart.</summary>
public sealed class PasswordSlotStagingTests
{
    private sealed class AdminActor : IActorProvider
    {
        private static readonly ActorContext Admin =
            new(1, "collegial", new HashSet<string> { Roles.Directeur });

        public ActorContext Current => Admin;
    }

    private sealed class FailingResetStore : IUserAdminStore
    {
        public Task<IReadOnlyList<UserAdminDto>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<UserAdminDto>>([]);

        public Task<UserAdminDto?> GetByIdAsync(long id, CancellationToken ct = default) =>
            Task.FromResult<UserAdminDto?>(new UserAdminDto(
                id, "owner", "Owner", "owner@example.test", WellKnownRoles.Directeur, false, false, null, 0));

        public Task<long> CreateAsync(
            NewUserAccount account, string passwordHash, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> UpdateProfileAsync(
            long id, UpdateUserProfileRequest request, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> SetRoleAsync(
            long id, ChangeUserRoleRequest request, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> SetDisabledAsync(
            long id, SetUserDisabledRequest request, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<UserAdminDto> ResetPasswordAsync(
            long id, string passwordHash, long expectedRevision, long actorUserId,
            Func<CancellationToken, Task>? stageWithinUnit = null, CancellationToken ct = default) =>
            throw new IOException("simulated hash write failure");

        public Task RevokeSessionsAsync(long id, long actorUserId, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static void CreateDatabase(string dbPath, byte[] key)
    {
        using SqliteConnection connection = SqliteConnectionFactory.Create(dbPath);
        SqliteConnectionFactory.ApplyKeyAndPragmas(connection, key);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE probe (id INTEGER PRIMARY KEY);";
        command.ExecuteNonQuery();
    }

    private static bool OpensWith(string dbPath, byte[] key) =>
        SqliteConnectionFactory.TryValidateKey(dbPath, key);

    [Fact]
    public void AStagedPasswordIsNotAdoptedByAnOldPasswordUnlock()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);
            keys.StagePassword(oldKey, "New-passw0rd!");

            // A restart that still has the old password must not silently adopt
            // the staged slot: the reset may have rolled back in the database.
            var afterRestart = new DatabaseKeyManager(dir, dbPath: dbPath);
            byte[] viaOld = afterRestart.UnlockWithPassword("Old-passw0rd!");
            Assert.Equal(oldKey, viaOld);
            Assert.True(OpensWith(dbPath, viaOld));

            // The staged secret is promoted on its own first successful use.
            byte[] viaNew = afterRestart.UnlockWithPassword("New-passw0rd!");
            Assert.Equal(oldKey, viaNew);
            Assert.True(OpensWith(dbPath, viaNew));
            Assert.Throws<KeyUnlockException>(
                () => afterRestart.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("pending-written")]
    [InlineData("rekeyed")]
    public void PromotionFailureIsRecoveredOnTheNextNewPasswordUnlock(string failureStage)
    {
        string dir = RecoveryKeyTests.NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);
            keys.StagePassword(oldKey, "New-passw0rd!");
            keys.FaultInjection = stage =>
            {
                if (stage == failureStage)
                {
                    throw new InvalidOperationException("simulated promotion failure");
                }
            };
            Assert.Throws<InvalidOperationException>(() => keys.PromoteStagedPassword(oldKey));
            keys.FaultInjection = null;

            var afterRestart = new DatabaseKeyManager(dir, dbPath: dbPath);
            byte[] recovered = afterRestart.UnlockWithPassword("New-passw0rd!");
            Assert.True(OpensWith(dbPath, recovered));
            Assert.Throws<KeyUnlockException>(
                () => afterRestart.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void RecoveryStagingRefusesToOverwriteAPendingPasswordReset()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);
            keys.StagePassword(oldKey, "New-passw0rd!");

            // A recovery regeneration must not silently discard the staged reset.
            Assert.Throws<InvalidOperationException>(() => keys.StageRecoveryKey(oldKey));

            // The staged password still promotes on its first successful use.
            var afterRestart = new DatabaseKeyManager(dir, dbPath: dbPath);
            Assert.Equal(oldKey, afterRestart.UnlockWithPassword("New-passw0rd!"));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task AFailedHashWriteLeavesTheKeyFileAndOldPasswordUntouched()
    {
        string dir = RecoveryKeyTests.NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);
            keys.SetPasswordOwner(7);
            string keyPath = Path.Combine(dir, "keys.json");
            byte[] before = File.ReadAllBytes(keyPath);

            var service = new UserAdminService(
                new FailingResetStore(),
                new AdminActor(),
                new DatabaseKeySlotPasswordSync(keys, new DatabaseKeySource()),
                new PasswordHasher());

            await Assert.ThrowsAsync<IOException>(
                () => service.ResetPasswordAsync(7, new ResetUserPasswordRequest("New-passw0rd!", 0)));

            Assert.Equal(before, File.ReadAllBytes(keyPath));
            Assert.Equal(oldKey, keys.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }
}
