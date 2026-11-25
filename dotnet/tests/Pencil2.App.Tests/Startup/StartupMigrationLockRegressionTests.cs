using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Settings;
using Pencil2.App.Startup;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Xunit;

namespace Pencil2.App.Tests.Startup;

public sealed class StartupMigrationLockRegressionTests
{
    [Theory]
    [InlineData(false, "SCHEMA_MIGRATION_LOCKED")]
    [InlineData(true, "SCHEMA_MIGRATION_LOCK_UNKNOWN")]
    public async Task StartupClassifiesOccupiedAndUnknownMigrationLocks(
        bool malformed,
        string expectedCode)
    {
        using TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, "AdminPassword123!");
        byte[] key = host.Services.GetRequiredService<DatabaseKeySource>().Key!;

        await using (SqliteConnection connection = SqliteConnectionFactory.Create(host.DbPath))
        {
            await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(connection, key);
            await using SqliteCommand command = connection.CreateCommand();
            command.CommandText =
                """
                DELETE FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20261120193854_0027_ResultsManagementPages';
                """;
            await command.ExecuteNonQueryAsync();
            command.CommandText = malformed
                ? """
                  DROP TABLE "__EFMigrationsLock";
                  CREATE TABLE "__EFMigrationsLock" ("Mystery" TEXT);
                  INSERT INTO "__EFMigrationsLock" ("Mystery") VALUES ('unknown');
                  """
                : """
                  INSERT OR REPLACE INTO "__EFMigrationsLock" ("Id", "Timestamp")
                  VALUES (1, '2026-11-25T00:00:00+00:00');
                  """;
            await command.ExecuteNonQueryAsync();
        }

        BusinessRuleException failure = await Assert.ThrowsAsync<BusinessRuleException>(
            () => host.Services.GetRequiredService<StartupCoordinator>().MigrateAsync());

        Assert.Equal(expectedCode, failure.Code);
        Assert.IsType<SqliteMigrationLockException>(failure.InnerException);
        Assert.False(Directory.Exists(Path.Combine(host.DataDir, "backups")));
        await using SqliteConnection verify = SqliteConnectionFactory.Create(host.DbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(verify, key);
        await using SqliteCommand verifyCommand = verify.CreateCommand();
        verifyCommand.CommandText = malformed
            ? """SELECT COUNT(*) FROM "__EFMigrationsLock" WHERE "Mystery" = 'unknown';"""
            : """SELECT COUNT(*) FROM "__EFMigrationsLock" WHERE "Id" = 1;""";
        Assert.Equal(1L, await verifyCommand.ExecuteScalarAsync());
    }
}
