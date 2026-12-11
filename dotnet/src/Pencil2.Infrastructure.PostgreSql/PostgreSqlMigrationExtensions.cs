using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Pencil2.Infrastructure.PostgreSql;

/// <summary>
/// Npgsql configuration helpers for binding the PostgreSQL migrations assembly.
/// </summary>
public static class PostgreSqlMigrationExtensions
{
    /// <summary>
    /// Configures Npgsql to load EF Core migrations from <see cref="PostgreSqlMigrationMarker"/>'s assembly.
    /// </summary>
    public static NpgsqlDbContextOptionsBuilder AddPostgreSqlMigrationsAssembly(
        this NpgsqlDbContextOptionsBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.MigrationsAssembly(PostgreSqlMigrationMarker.MigrationsAssemblyName);
    }
}
