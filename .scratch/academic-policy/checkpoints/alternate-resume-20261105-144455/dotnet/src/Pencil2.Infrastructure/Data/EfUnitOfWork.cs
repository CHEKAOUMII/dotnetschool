using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Application.Data;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// EF unit of work: opens one context and one transaction, publishes both through
/// <see cref="AmbientDbScope"/> so repositories join them, then commits when the
/// work returns. Nested calls simply run inside the outer unit.
/// </summary>
public sealed class EfUnitOfWork : IUnitOfWork
{
    private readonly AmbientDbScope _scope;

    public EfUnitOfWork(AmbientDbScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
    }

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_scope.HasActiveUnit)
        {
            await work(ct).ConfigureAwait(false);
            return;
        }

        await using Pencil2DbContext context = _scope.CreateContext();
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using AmbientDbScope.UnitScope ambient = _scope.Enter(context, transaction);
        await work(ct).ConfigureAwait(false);
        context.RequireValidCorrections();
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (_scope.HasActiveUnit)
        {
            return await work(ct).ConfigureAwait(false);
        }

        await using Pencil2DbContext context = _scope.CreateContext();
        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using AmbientDbScope.UnitScope ambient = _scope.Enter(context, transaction);
        T result = await work(ct).ConfigureAwait(false);
        context.RequireValidCorrections();
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return result;
    }
}
