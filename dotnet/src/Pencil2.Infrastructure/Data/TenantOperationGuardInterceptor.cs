using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Resolves the verified tenant destination for the current operation from
/// <see cref="TenantOperationScope"/>. Fails closed when the scope is missing
/// or the destination is incomplete; messages never carry connection details.
/// </summary>
public static class TenantDestinationResolver
{
    public static (TenantDestination Destination, Guid OperationId) ResolveCurrent(TenantOperationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);

        TenantDestination destination = scope.RequireCurrent()
            ?? throw new InvalidOperationException(
                "A tenant operation scope is required before creating a school database context.");
        if (destination.TenantId == Guid.Empty)
        {
            throw new InvalidOperationException("Tenant destination is missing its tenant identifier.");
        }

        if (string.IsNullOrWhiteSpace(destination.ClusterId))
        {
            throw new InvalidOperationException("Tenant destination is missing its cluster identifier.");
        }

        if (string.IsNullOrWhiteSpace(destination.DatabaseName))
        {
            throw new InvalidOperationException("Tenant destination is missing its database name.");
        }

        if (destination.DataSource is null)
        {
            throw new InvalidOperationException("Tenant destination is missing its verified data source.");
        }

        Guid operationId = scope.OperationId;
        if (operationId == Guid.Empty)
        {
            throw new InvalidOperationException("The tenant operation scope is missing its operation identifier.");
        }

        return (destination, operationId);
    }

    internal static void ValidateContext(TenantOperationScope scope, DbContext? context)
    {
        scope.Validate(context ?? throw new InvalidOperationException("Missing school context."));
    }
}

/// <summary>
/// Guards connection openings so a context that escaped its tenant operation
/// (retained past scope disposal or used inside another tenant's operation)
/// fails before any school database connection is opened.
/// </summary>
public sealed class TenantOperationConnectionInterceptor : DbConnectionInterceptor
{
    private readonly TenantOperationScope _scope;

    public TenantOperationConnectionInterceptor(TenantOperationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return new ValueTask<InterceptionResult>(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);

    public override Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Guards command execution so an escaped context whose connection was already
/// open cannot run further school SQL outside its tenant operation.
/// </summary>
public sealed class TenantOperationCommandInterceptor : DbCommandInterceptor
{
    private readonly TenantOperationScope _scope;

    public TenantOperationCommandInterceptor(TenantOperationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return new ValueTask<InterceptionResult<DbDataReader>>(result);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return new ValueTask<InterceptionResult<object>>(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        TenantDestinationResolver.ValidateContext(_scope, eventData.Context);
        return new ValueTask<InterceptionResult<int>>(result);
    }
}
