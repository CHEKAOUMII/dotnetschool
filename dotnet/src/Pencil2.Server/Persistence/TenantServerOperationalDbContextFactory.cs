using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Persistence;

/// <summary>
/// Tenant-aware <see cref="ServerOperationalDbContext"/> factory. Each context
/// is built from the verified <see cref="Npgsql.NpgsqlDataSource"/> of the
/// destination in the current <see cref="TenantOperationScope"/> operation —
/// the same source the school-data factory uses for that operation — and
/// stamped with the operation identifier. Creating a context without an
/// active tenant scope fails closed before any connection opens.
/// </summary>
public sealed class TenantServerOperationalDbContextFactory : IDbContextFactory<ServerOperationalDbContext>
{
    private readonly TenantOperationScope _scope;
    private readonly TenantOperationConnectionInterceptor _connectionInterceptor;
    private readonly TenantOperationCommandInterceptor _commandInterceptor;

    public TenantServerOperationalDbContextFactory(TenantOperationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        _connectionInterceptor = new TenantOperationConnectionInterceptor(scope);
        _commandInterceptor = new TenantOperationCommandInterceptor(scope);
    }

    public ServerOperationalDbContext CreateDbContext()
    {
        (TenantDestination destination, Guid operationId) =
            TenantDestinationResolver.ResolveCurrent(_scope);

        var options = new DbContextOptionsBuilder<ServerOperationalDbContext>();
        options
            .UseNpgsql(destination.DataSource)
            .AddInterceptors(_connectionInterceptor, _commandInterceptor);

        var context = new ServerOperationalDbContext(options.Options);
        try
        {
            TenantOperationScope.Stamp(context, operationId);
        }
        catch
        {
            context.Dispose();
            throw;
        }

        return context;
    }

    public Task<ServerOperationalDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
        catch (Exception ex)
        {
            return Task.FromException<ServerOperationalDbContext>(ex);
        }
    }
}
