using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer.Benchmarks;

/// <summary>
/// Task 20 throughput guard: the target must compile one upsert (plus one probe
/// per natural key) per table, never per row. Assertions use the command counters,
/// not wall-clock time, so the test is deterministic on slow CI machines.
/// </summary>
public sealed class ImportCommandBenchmarkTests : IDisposable
{
    private const int RowCount = 500;

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "pencil2-import-bench-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public ImportCommandBenchmarkTests()
    {
        SqliteConnectionFactory.EnsureInitialized();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        TestDb.ClearPoolsIn(_dir);
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task PreparedCommandsDoNotScaleWithRowCount()
    {
        var factory = new Pencil2DbContextFactory(
            Path.Combine(_dir, "target.db"), () => (byte[])_key.Clone(), true);
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            db.Cycles.Add(new Cycle { Code = "secondary_qualifiant", LabelAr = "Qualifiant" });
            await db.SaveChangesAsync();
        }

        string[] columns =
        [
            "id", "code", "full_name", "birth_place", "level", "school_name",
            "school_year", "status", "registration_type", "cycle_code",
        ];
        var rows = new List<IReadOnlyDictionary<string, object?>>(RowCount);
        for (int i = 1; i <= RowCount; i++)
        {
            rows.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = i,
                ["code"] = "S-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["full_name"] = "Student " + i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["birth_place"] = "Here",
                ["level"] = "TCS",
                ["school_name"] = "School",
                ["school_year"] = "2025/2026",
                ["status"] = "active",
                ["registration_type"] = "new",
                ["cycle_code"] = "secondary_qualifiant",
            });
        }

        await using var target = new SqliteImportTarget(factory, TimeProvider.System);
        await target.BeginTableAsync("students", columns);
        ImportBatchResult result = await target.WriteBatchAsync("students", rows);

        Assert.Equal(RowCount, result.WrittenRows);
        Assert.Empty(result.Rejects);

        // One upsert + one natural-key probe for (code, school_year); the count
        // must not grow with the 500 rows.
        Assert.True(
            target.CommandBuildCount <= 4,
            $"expected a fixed command count per table, got {target.CommandBuildCount}");
        Assert.True(
            target.CommandBuildCount * 2 <= RowCount,
            $"expected at least 2x fewer commands than rows, got {target.CommandBuildCount}");
        Assert.Equal(target.CommandBuildCount, target.PrepareCallCount);

        await target.CommitAsync();

        await using Pencil2DbContext verify = factory.CreateDbContext();
        Assert.Equal(RowCount, await verify.Students.CountAsync());
    }
}
