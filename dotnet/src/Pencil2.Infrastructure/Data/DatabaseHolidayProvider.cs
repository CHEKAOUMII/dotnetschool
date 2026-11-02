using Microsoft.Data.Sqlite;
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
        try
        {
            using DbContextLease lease = _db.Lease();
            return lease.Context.SchoolHolidays
                .AsNoTracking()
                .Any(h => h.HolidayDate == targetDate);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            return false;
        }
    }

    [ReadOnlyOperation]
    public ISet<DateOnly> GetHolidays()
    {
        try
        {
            using DbContextLease lease = _db.Lease();
            return lease.Context.SchoolHolidays
                .AsNoTracking()
                .Select(h => h.HolidayDate)
                .ToHashSet();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 1)
        {
            return new HashSet<DateOnly>();
        }
    }
}
