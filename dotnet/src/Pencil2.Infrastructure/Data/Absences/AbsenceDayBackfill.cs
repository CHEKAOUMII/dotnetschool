using Microsoft.EntityFrameworkCore;
using Pencil2.Infrastructure.Migrations;

namespace Pencil2.Infrastructure.Data.Absences;

public static class AbsenceDayBackfill
{
    private const string PostgresBackfillAbsenceDaysSql =
        """
        INSERT INTO absence_days (
            student_id,
            student_code,
            absence_date,
            is_full_day,
            slots,
            hours,
            absence_type,
            reason,
            source,
            school_year,
            cycle_code,
            created_at,
            deleted_at
        )
        WITH ranked AS (
            SELECT
                id,
                student_id,
                student_code,
                absence_date,
                days,
                hours,
                absence_type,
                reason,
                school_year,
                cycle_code,
                created_at,
                ROW_NUMBER() OVER (
                    PARTITION BY student_code, absence_date, school_year
                    ORDER BY id ASC
                ) AS rn
            FROM absences
            WHERE absence_date IS NOT NULL AND deleted_at IS NULL
        ),
        aggregated AS (
            SELECT
                student_code,
                absence_date,
                school_year,
                CASE WHEN SUM(hours) > 11.0 THEN 11.0::double precision ELSE SUM(hours) END AS hours,
                CASE WHEN MAX(CASE WHEN days >= 1.0 THEN 1 ELSE 0 END) = 1 THEN TRUE ELSE FALSE END AS is_full_day,
                CASE WHEN MAX(CASE WHEN LOWER(absence_type) = 'unjustified' THEN 1 ELSE 0 END) = 1 THEN 'unjustified' ELSE 'justified' END AS absence_type
            FROM absences
            WHERE absence_date IS NOT NULL AND deleted_at IS NULL
            GROUP BY student_code, absence_date, school_year
        )
        SELECT
            r.student_id,
            r.student_code,
            r.absence_date,
            a.is_full_day,
            '',
            a.hours,
            a.absence_type,
            r.reason,
            'manual',
            r.school_year,
            r.cycle_code,
            r.created_at,
            NULL
        FROM ranked r
        INNER JOIN aggregated a
            ON r.student_code = a.student_code
            AND r.absence_date = a.absence_date
            AND r.school_year = a.school_year
        WHERE r.rn = 1
          AND NOT EXISTS (
              SELECT 1
              FROM absence_days ad
              WHERE ad.student_code = r.student_code
                AND ad.absence_date = r.absence_date
                AND ad.school_year = r.school_year
                AND ad.deleted_at IS NULL
          );
        """;

    /// <summary>
    /// Executes the idempotent raw SQL backfill from legacy dated absences into absence_days.
    /// Used after Electron DB import and on every startup (D-RF32, D-SF4).
    /// </summary>
    public static Task<int> RunAsync(Pencil2DbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        string sql = db.Database.IsNpgsql()
            ? PostgresBackfillAbsenceDaysSql
            : _0012_AbsenceDaysAndClassSessionStatus.BackfillAbsenceDaysSql;
        return db.Database.ExecuteSqlRawAsync(sql, ct);
    }
}
