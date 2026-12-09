using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.PostgreSql;

/// <summary>
/// Design-time factory for <c>dotnet ef migrations</c> targeting PostgreSQL in
/// <c>Pencil2.Infrastructure.PostgreSql</c>.
/// </summary>
public sealed class PostgreSqlDesignTimeDbContextFactory : IDesignTimeDbContextFactory<Pencil2DbContext>
{
    private const string DefaultConnectionString =
        "Host=localhost;Port=5432;Database=pencil2_design_time;Username=postgres;Password=postgres";

    public Pencil2DbContext CreateDbContext(string[] args)
    {
        string connectionString =
            Environment.GetEnvironmentVariable("PENCIL2_DESIGN_TIME_PG_CS") ?? DefaultConnectionString;

        DbContextOptions<Pencil2DbContext> options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.AddPostgreSqlMigrationsAssembly())
            .Options;

        return new Pencil2DbContext(options, TimeProvider.System, SystemCurrentUser.Instance);
    }
}
