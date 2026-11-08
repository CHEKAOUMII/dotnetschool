using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Encryption;

/// <summary>R4: DB key rotation is crash-safe and invalidates old secrets.</summary>
public sealed class DatabaseKeyRotationTests
{
    private static string NewDataDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "p2-rotate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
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
    public void PasswordChangeRotatesTheKeySoOldSecretsNoLongerOpenTheDatabase()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            keys.ChangePassword(oldKey, "New-passw0rd!");

            byte[] newKey = keys.UnlockWithPassword("New-passw0rd!");
            Assert.NotEqual(oldKey, newKey);
            Assert.True(OpensWith(dbPath, newKey));
            Assert.False(OpensWith(dbPath, oldKey));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("Old-passw0rd!"));
            Assert.False(File.Exists(Path.Combine(dir, "keys.json.bak")));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void StagedRecoveryKeyIsNotAdoptedUntilItIsConfirmed()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            string oldRecovery = keys.Initialize("First-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            string newRecovery = keys.StageRecoveryKey(oldKey);

            // Simulate a restart before the user confirms the new key.
            var restarted = new DatabaseKeyManager(dir, dbPath: dbPath);
            Assert.Throws<KeyUnlockException>(() => restarted.UnlockWithRecoveryKey(newRecovery));
            Assert.Equal(oldKey, restarted.UnlockWithRecoveryKey(oldRecovery));
            Assert.Equal(oldKey, restarted.UnlockWithPassword("First-passw0rd!"));

            // The old unlock dropped the unconfirmed staged slot.
            JsonNode after = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "keys.json")))!;
            Assert.Null(after["Pending"]);
            Assert.Throws<KeyUnlockException>(() => restarted.UnlockWithRecoveryKey(newRecovery));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConfirmedRecoveryKeyRotatesTheDatabaseKeyAndRetiresTheOldKey()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            string oldRecovery = keys.Initialize("First-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            string newRecovery = keys.StageRecoveryKey(oldKey);
            byte[] rotated = keys.ConfirmRecoveryKey(oldKey);

            Assert.NotEqual(oldKey, rotated);
            Assert.True(OpensWith(dbPath, rotated));
            Assert.False(OpensWith(dbPath, oldKey));
            Assert.Equal(rotated, keys.UnlockWithRecoveryKey(newRecovery));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithRecoveryKey(oldRecovery));
            // The password slot is preserved: password unlock still works.
            Assert.Equal(rotated, keys.UnlockWithPassword("First-passw0rd!"));
            JsonNode after = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "keys.json")))!;
            Assert.Null(after["Pending"]);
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
    [InlineData("promoted")]
    public void ConfirmCrashAtEachStepStillUnlocksWithTheConfirmedKey(string crashStep)
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            string oldRecovery = keys.Initialize("First-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);
            string newRecovery = keys.StageRecoveryKey(oldKey);

            keys.FaultInjection = stage =>
            {
                if (stage == crashStep)
                {
                    throw new InvalidOperationException("simulated crash at " + crashStep);
                }
            };
            Assert.Throws<InvalidOperationException>(() => keys.ConfirmRecoveryKey(oldKey));
            keys.FaultInjection = null;

            // Simulate the restart: the confirmed key is valid in every crash state.
            var restarted = new DatabaseKeyManager(dir, dbPath: dbPath);
            byte[] opened = restarted.UnlockWithDpapi();
            Assert.True(OpensWith(dbPath, opened));
            Assert.Equal(opened, restarted.UnlockWithRecoveryKey(newRecovery));
            Assert.Throws<KeyUnlockException>(() => restarted.UnlockWithRecoveryKey(oldRecovery));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CrashAfterWritingPendingBeforeTheRekeyStillUnlocksAndPromotesTheNewPassword()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            keys.FaultInjection = stage =>
            {
                if (stage == "pending-written")
                {
                    throw new InvalidOperationException("simulated crash before rekey");
                }
            };
            Assert.Throws<InvalidOperationException>(() => keys.ChangePassword(oldKey, "New-passw0rd!"));
            keys.FaultInjection = null;

            // The database was never rekeyed. The new password is recoverable
            // through the pending slot, and promoting only the slots keeps the key.
            byte[] opened = keys.UnlockWithPassword("New-passw0rd!");
            Assert.Equal(oldKey, opened);
            Assert.True(OpensWith(dbPath, opened));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CrashAfterTheRekeyPromotesThePendingKeyOnUnlock()
    {
        string dir = NewDataDir();
        string dbPath = Path.Combine(dir, "pencil2.db");
        try
        {
            var keys = new DatabaseKeyManager(dir, dbPath: dbPath);
            keys.Initialize("Old-passw0rd!");
            byte[] oldKey = keys.UnlockWithDpapi();
            CreateDatabase(dbPath, oldKey);

            keys.FaultInjection = stage =>
            {
                if (stage == "rekeyed")
                {
                    throw new InvalidOperationException("simulated crash before promote");
                }
            };
            Assert.Throws<InvalidOperationException>(() => keys.ChangePassword(oldKey, "New-passw0rd!"));
            keys.FaultInjection = null;

            byte[] opened = keys.UnlockWithDpapi();
            Assert.NotEqual(oldKey, opened);
            Assert.True(OpensWith(dbPath, opened));
            // The pending record was promoted: the new password is current.
            Assert.Equal(opened, keys.UnlockWithPassword("New-passw0rd!"));
            Assert.Throws<KeyUnlockException>(() => keys.UnlockWithPassword("Old-passw0rd!"));
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void VersionOneFileStillLoadsAndUpgradesOnTheNextSave()
    {
        string dir = NewDataDir();
        try
        {
            var keys = new DatabaseKeyManager(dir);
            keys.Initialize("First-passw0rd!");
            string path = Path.Combine(dir, "keys.json");

            // Shape a genuine v1 record: slots wrap the data key and there is no
            // DataKey/Pending field. In a v1 file the slot payload is the DB key.
            JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
            root["Version"] = 1;
            root.AsObject().Remove("DataKey");
            root.AsObject().Remove("Pending");
            File.WriteAllText(path, root.ToJsonString());

            var upgraded = new DatabaseKeyManager(dir);
            byte[] v1Key = upgraded.UnlockWithDpapi();
            upgraded.SetPasswordOwner(5);

            JsonNode after = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal(2, after["Version"]!.GetValue<int>());
            Assert.NotNull(after["DataKey"]);
            Assert.Equal(v1Key, upgraded.UnlockWithPassword("First-passw0rd!"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
