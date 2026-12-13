using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pencil2.Application.Auth;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Server.Reliability;
using Pencil2.Server.Security;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Dependency injection registration extensions for durable <see cref="Pencil2.Server"/>
/// operational persistence backed by <see cref="ServerOperationalDbContext"/>.
/// </summary>
public static class ServerOperationalServiceExtensions
{
    public static IServiceCollection AddPencil2ServerOperationalPersistence(
        this IServiceCollection services,
        StructuredDatabaseOptions dbOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(dbOptions);

        services.AddOptions<ServerOptions>();
        services.TryAddSingleton(TimeProvider.System);

        switch (dbOptions.Provider)
        {
            case DatabaseProvider.PostgreSql:
            {
                string connectionString = dbOptions.BuildPostgreSqlConnectionString();
                services.AddDbContextFactory<ServerOperationalDbContext>(options =>
                    options.UseNpgsql(connectionString));
                break;
            }

            case DatabaseProvider.Sqlite:
            {
                if (string.IsNullOrWhiteSpace(dbOptions.ConnectionString))
                {
                    throw new InvalidOperationException(
                        "Database:ConnectionString must be configured when Database:Provider is Sqlite.");
                }

                SqliteConnectionFactory.EnsureInitialized();
                string connectionString = ResolveSqliteConnectionString(dbOptions.ConnectionString);
                services.AddDbContextFactory<ServerOperationalDbContext>(options =>
                    options
                        .UseSqlite(connectionString)
                        .AddInterceptors(new SqlitePragmaInterceptor(static () => null, encryptionEnabled: false)));
                break;
            }

            default:
                throw new InvalidOperationException($"Unsupported database provider '{dbOptions.Provider}'.");
        }

        services.AddSingleton<DbOpaqueSessionStore>();
        services.AddSingleton<IOpaqueSessionStore>(sp => sp.GetRequiredService<DbOpaqueSessionStore>());
        services.AddSingleton<IUserSessionRevocation>(sp => sp.GetRequiredService<DbOpaqueSessionStore>());

        services.AddSingleton<DbOperationIdempotencyStore>();
        services.AddSingleton<IOperationIdempotencyStore>(sp => sp.GetRequiredService<DbOperationIdempotencyStore>());

        services.AddSingleton<DbConfigVersionService>();
        services.AddSingleton<IConfigVersionService>(sp => sp.GetRequiredService<DbConfigVersionService>());

        return services;
    }

    private static string ResolveSqliteConnectionString(string configuredConnectionString)
    {
        string trimmed = configuredConnectionString.Trim();
        if (trimmed.Contains("Data Source=", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("DataSource=", StringComparison.OrdinalIgnoreCase)
            || trimmed.Contains("Filename=", StringComparison.OrdinalIgnoreCase))
        {
            return new SqliteConnectionStringBuilder(trimmed).ToString();
        }

        return SqliteConnectionFactory.BuildConnectionString(trimmed);
    }
}
