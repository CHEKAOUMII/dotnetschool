namespace Pencil2.Infrastructure.PostgreSql;

/// <summary>
/// Assembly marker used by EF Core to discover PostgreSQL migrations in
/// <c>Pencil2.Infrastructure.PostgreSql</c>.
/// </summary>
public static class PostgreSqlMigrationMarker
{
    /// <summary>Gets the assembly name containing PostgreSQL EF Core migrations.</summary>
    public static string MigrationsAssemblyName => typeof(PostgreSqlMigrationMarker).Assembly.GetName().Name!;
}
