using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Migrations;

namespace Pencil2.Infrastructure.Data.Absences;

public static class AbsenceDayBackfill
{
    /// <summary>
    /// Executes the idempotent raw SQL backfill from legacy dated absences into absence_days.
    /// Used after Electron DB import and on every startup (D-RF32, D-SF4).
    /// </summary>
    public static Task<int> RunAsync(Pencil2DbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Database.ExecuteSqlRawAsync(
            _0012_AbsenceDaysAndClassSessionStatus.BackfillAbsenceDaysSql, ct);
    }
}
