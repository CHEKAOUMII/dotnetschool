using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools;

internal static class SchoolConnections
{
    private static string Dedicated(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;

    internal static NpgsqlConnection Create(string connectionString) => new(Dedicated(connectionString));

    internal static NpgsqlDataSource CreateDataSource(string connectionString) =>
        NpgsqlDataSource.Create(Dedicated(connectionString));

    internal static Pencil2DbContextFactory Factory(string connectionString) =>
        Pencil2DbContextFactory.CreatePostgreSql(Dedicated(connectionString));
}
