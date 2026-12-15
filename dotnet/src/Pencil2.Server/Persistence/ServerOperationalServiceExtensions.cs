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

        RegisterOperationalStores(services);

        return services;
    }

    /// <summary>
    /// Registers multi-school (tenant) persistence without any startup database:
    /// both the school-data and server-operational context factories resolve the
    /// verified destination of the current <see cref="TenantOperationScope"/>
    /// operation on every creation, sharing one data source per operation.
    /// Also registers the ambient scope, unit of work and
    /// the durable operational stores. No database is contacted during
    /// registration or factory resolution; contexts fail closed without an
    /// active tenant operation.
    /// </summary>
    public static IServiceCollection AddTenantSchoolPersistence(
        this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<ServerOptions>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<TenantOperationScope>();

        services.AddSingleton<IDbContextFactory<ServerOperationalDbContext>>(sp =>
            new TenantServerOperationalDbContextFactory(
                sp.GetRequiredService<TenantOperationScope>()));

        services.AddPencil2TenantPostgreSqlData();

        RegisterOperationalStores(services);

        return services;
    }

    private static void RegisterOperationalStores(IServiceCollection services)
    {
        services.AddSingleton<DbOpaqueSessionStore>();
        services.AddSingleton<IOpaqueSessionStore>(sp => sp.GetRequiredService<DbOpaqueSessionStore>());
        services.AddSingleton<IUserSessionRevocation>(sp => sp.GetRequiredService<DbOpaqueSessionStore>());

        services.AddSingleton<DbPasswordChangeReferenceStore>();
        services.AddSingleton<IPasswordChangeReferenceStore>(sp => sp.GetRequiredService<DbPasswordChangeReferenceStore>());

        services.AddSingleton<DbOperationIdempotencyStore>();
        services.AddSingleton<IOperationIdempotencyStore>(sp => sp.GetRequiredService<DbOperationIdempotencyStore>());

        services.AddSingleton<DbConfigVersionService>();
        services.AddSingleton<IConfigVersionService>(sp => sp.GetRequiredService<DbConfigVersionService>());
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
