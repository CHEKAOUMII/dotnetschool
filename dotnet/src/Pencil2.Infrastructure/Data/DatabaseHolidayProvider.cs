using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;

namespace Pencil2.Infrastructure.Data;

public sealed class DatabaseHolidayProvider : IHolidayProvider
{
    private readonly AmbientDbScope _db;

    public DatabaseHolidayProvider(IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    [ReadOnlyOperation]
    public bool IsHoliday(DateOnly targetDate)
    {
        using DbContextLease lease = _db.Lease();
        return lease.Context.SchoolHolidays
            .AsNoTracking()
            .Any(h => h.HolidayDate == targetDate);
    }

    [ReadOnlyOperation]
    public ISet<DateOnly> GetHolidays()
    {
        using DbContextLease lease = _db.Lease();
        return lease.Context.SchoolHolidays
            .AsNoTracking()
            .Select(h => h.HolidayDate)
            .ToHashSet();
    }
}
