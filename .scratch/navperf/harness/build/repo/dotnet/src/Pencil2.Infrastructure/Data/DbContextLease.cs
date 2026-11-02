using Microsoft.EntityFrameworkCore;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// Lease over a <see cref="Pencil2DbContext"/>. Inside an active unit of work the
/// lease borrows the unit's context (and transaction); outside it owns a
/// short-lived context, preserving the previous per-operation behavior.
/// </summary>
public sealed class DbContextLease : IAsyncDisposable, IDisposable
{
    private readonly bool _ownsContext;
    private Pencil2DbContext? _context;

    internal DbContextLease(Pencil2DbContext context, bool ownsContext)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _ownsContext = ownsContext;
    }

    public Pencil2DbContext Context =>
        _context ?? throw new ObjectDisposedException(nameof(DbContextLease));

    public void Dispose()
    {
        Pencil2DbContext? context = _context;
        _context = null;
        if (_ownsContext)
        {
            context?.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        Pencil2DbContext? context = _context;
        _context = null;
        if (_ownsContext && context is not null)
        {
            await context.DisposeAsync().ConfigureAwait(false);
        }
    }
}
