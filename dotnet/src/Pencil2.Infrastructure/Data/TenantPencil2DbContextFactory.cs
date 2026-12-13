using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Tenant-aware <see cref="Pencil2DbContext"/> factory. Each context is built
/// from the verified <see cref="Npgsql.NpgsqlDataSource"/> of the destination
/// in the current <see cref="TenantOperationScope"/> operation and stamped with
/// that operation's identifier, so the school and operational factories of one
/// operation always target the same tenant database. Creating a context
/// without an active tenant scope fails closed before any connection opens.
/// </summary>
public sealed class TenantPencil2DbContextFactory : IDbContextFactory<Pencil2DbContext>
{
    private readonly TenantOperationScope _scope;
    private readonly TimeProvider _clock;
    private readonly Func<ICurrentUser> _currentUserAccessor;
    private readonly Func<ISchoolYearCalendarSnapshot?>? _snapshotAccessor;
    private readonly TenantOperationConnectionInterceptor _connectionInterceptor;
    private readonly TenantOperationCommandInterceptor _commandInterceptor;
    private readonly AuditSaveChangesInterceptor _auditInterceptor;

    public TenantPencil2DbContextFactory(
        TenantOperationScope scope,
        TimeProvider? clock = null,
        Func<ICurrentUser>? currentUserAccessor = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        _clock = clock ?? TimeProvider.System;
        _currentUserAccessor = currentUserAccessor ?? (() => SystemCurrentUser.Instance);
        _snapshotAccessor = snapshotAccessor;
        _connectionInterceptor = new TenantOperationConnectionInterceptor(scope);
        _commandInterceptor = new TenantOperationCommandInterceptor(scope);
        _auditInterceptor = new AuditSaveChangesInterceptor(_clock, _currentUserAccessor);
    }

    public Pencil2DbContext CreateDbContext()
    {
        (TenantDestination destination, Guid operationId) =
            TenantDestinationResolver.ResolveCurrent(_scope);

        var options = new DbContextOptionsBuilder<Pencil2DbContext>();
        options
            .UseNpgsql(
                destination.DataSource,
                npgsql => npgsql.MigrationsAssembly("Pencil2.Infrastructure.PostgreSql"))
            .AddInterceptors(_connectionInterceptor, _commandInterceptor, _auditInterceptor);

        ICurrentUser currentUser = _currentUserAccessor() ?? SystemCurrentUser.Instance;
        var context = new Pencil2DbContext(options.Options, _clock, currentUser, _snapshotAccessor);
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

    public Task<Pencil2DbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(CreateDbContext());
        }
        catch (Exception ex)
        {
            return Task.FromException<Pencil2DbContext>(ex);
        }
    }
}
