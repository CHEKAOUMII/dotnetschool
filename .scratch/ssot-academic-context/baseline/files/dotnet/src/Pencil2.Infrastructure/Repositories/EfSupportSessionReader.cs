// Staff-section rebuild plan §4.2: read-only support_sessions copy (performance page).
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

public sealed class EfSupportSessionReader : ISupportSessionReader
{
    private readonly AmbientDbScope _db;

    public EfSupportSessionReader(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public async Task<IReadOnlyList<SupportSession>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schoolYear);
        using DbContextLease lease = _db.Lease();
        List<SupportSession> rows = await lease.Context.SupportSessions.AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear)
            .OrderBy(s => s.SessionDate).ThenBy(s => s.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        return rows;
    }
}
