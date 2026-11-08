using System.IO;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

/// <summary>
/// The partial-index migration must also work on a database created by the
/// previous baseline, not only on a fresh test database.
/// </summary>
public sealed class SoftDeleteUniqueIndexesMigrationTests
{
    private const string BaselineMigration = "20261021034657_0001_Baseline";
    private const string PartialIndexMigration = "20261021214653_SoftDeleteUniqueIndexes";
    private const string LevelAliasIndex = "IX_level_aliases_cycle_code_normalized_alias";

    [Fact]
    public async Task BaselineDatabaseMigratesToPartialIndexes()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(
            Path.GetTempPath(), $"pencil2-migration-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                IMigrator migrator = db.Database.GetService<IMigrator>();
                await migrator.MigrateAsync(BaselineMigration);
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(BaselineMigration, applied);
                Assert.DoesNotContain(PartialIndexMigration, applied);
            }

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
                Assert.Contains(PartialIndexMigration, applied);

                await db.Database.OpenConnectionAsync();
                await using System.Data.Common.DbCommand command =
                    db.Database.GetDbConnection().CreateCommand();
                command.CommandText =
                    "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = $name;";
                System.Data.Common.DbParameter parameter = command.CreateParameter();
                parameter.ParameterName = "$name";
                parameter.Value = LevelAliasIndex;
                command.Parameters.Add(parameter);

                object? sql = await command.ExecuteScalarAsync();
                Assert.IsType<string>(sql);
                Assert.Contains("deleted_at IS NULL", (string)sql, StringComparison.OrdinalIgnoreCase);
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
