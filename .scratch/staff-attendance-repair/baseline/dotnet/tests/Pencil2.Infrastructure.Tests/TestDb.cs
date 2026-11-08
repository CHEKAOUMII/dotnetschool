using Microsoft.Data.Sqlite;
using Pencil2.Infrastructure.Encryption;

namespace Pencil2.Infrastructure.Tests;

/// <summary>
/// M21: scoped SQLite pool resets. <c>ClearAllPools()</c> is process-wide and
/// races other test classes that are using their own databases in parallel.
/// </summary>
internal static class TestDb
{
    public static void ClearPool(string dbPath)
    {
        using var connection = new SqliteConnection(SqliteConnectionFactory.BuildConnectionString(dbPath));
        SqliteConnection.ClearPool(connection);
    }

    public static void ClearPoolsIn(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        foreach (string dbPath in Directory.EnumerateFiles(directory, "*.db", SearchOption.AllDirectories))
        {
            ClearPool(dbPath);
        }
    }
}
