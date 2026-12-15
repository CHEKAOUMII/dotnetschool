using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Contracts;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Server.Realtime;

/// <summary>
/// Reads a fingerprint of committed row versions in one PostgreSQL statement. This
/// also covers writes made by import and correction paths outside ordinary saves.
/// </summary>
public sealed class OfficeRevisionReader(IDbContextFactory<Pencil2DbContext> database)
{
    private const string Daily = """
        SELECT 1 AS source, s.id, s.xmin, s.ctid
          FROM students s
         WHERE s.school_year = @year AND s.cycle_code = @cycle AND s.section = @section AND s.deleted_at IS NULL
        UNION ALL
        SELECT 2, a.id, a.xmin, a.ctid
          FROM absence_days a
          JOIN students s ON s.code = a.student_code AND s.school_year = a.school_year AND s.cycle_code = a.cycle_code
         WHERE a.school_year = @year AND a.cycle_code = @cycle AND a.absence_date = @date
           AND a.deleted_at IS NULL AND s.section = @section AND s.deleted_at IS NULL
        UNION ALL
        SELECT 3, c.id, c.xmin, c.ctid
          FROM class_session_status c
         WHERE c.school_year = @year AND c.cycle_code = @cycle AND c.section = @section
           AND c.session_date = @date AND c.deleted_at IS NULL
        UNION ALL
        SELECT 4, h.id, h.xmin, h.ctid
          FROM school_holidays h
         WHERE h.school_year = @year AND h.holiday_date = @date AND h.deleted_at IS NULL
        """;

    private const string Grades = """
        SELECT 1 AS source, g.id, g.xmin, g.ctid
          FROM grades g
         WHERE g.school_year = @year AND g.cycle_code = @cycle AND g.section = @section
           AND g.subject = @subject AND g.semester = @semester AND g.deleted_at IS NULL
        UNION ALL
        SELECT 2, s.id, s.xmin, s.ctid
          FROM students s
         WHERE s.school_year = @year AND s.cycle_code = @cycle AND s.deleted_at IS NULL
           AND EXISTS (SELECT 1 FROM grades g WHERE g.school_year = @year AND g.cycle_code = @cycle
             AND g.section = @section AND g.subject = @subject AND g.semester = @semester
             AND g.student_code = s.code AND g.deleted_at IS NULL)
        """;

    private const string Movements = """
        SELECT 1 AS source, m.id, m.xmin, m.ctid
          FROM student_movements m
         WHERE m.school_year = @year AND m.cycle_code = @cycle AND m.deleted_at IS NULL
        UNION ALL
        SELECT 2, s.id, s.xmin, s.ctid
          FROM students s
         WHERE s.school_year = @year AND s.cycle_code = @cycle AND s.deleted_at IS NULL
           AND EXISTS (SELECT 1 FROM student_movements m WHERE m.school_year = @year
             AND m.cycle_code = @cycle AND m.student_id = s.id AND m.deleted_at IS NULL)
        UNION ALL
        SELECT 3, s.id, s.xmin, s.ctid
          FROM sections s
         WHERE s.school_year = @year AND s.cycle_code = @cycle AND s.deleted_at IS NULL
        """;

    public async Task<string> ReadAsync(OfficeWatch target, string year, string cycle, CancellationToken ct)
    {
        string rows = target.Screen switch
        {
            OfficeScreen.DailyAbsences => Daily,
            OfficeScreen.Grades => Grades,
            OfficeScreen.StudentMovements => Movements,
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

        await using Pencil2DbContext db = await database.CreateDbContextAsync(ct);
        await db.Database.OpenConnectionAsync(ct);
        await using NpgsqlCommand command = (NpgsqlCommand)db.Database.GetDbConnection().CreateCommand();
        // Only fixed SQL is interpolated. Identifiers and hashes stay inside the server.
        command.CommandText = $"""
            SELECT md5(coalesce(string_agg(
                source || ':' || id || ':' || xmin::text || ':' || ctid::text, ',' ORDER BY source, id), ''))
            FROM ({rows}) AS revisions
            """;
        command.CommandTimeout = db.Database.GetCommandTimeout() ?? 5;
        command.Parameters.AddWithValue("year", year);
        command.Parameters.AddWithValue("cycle", cycle);
        if (target.Section is { } section) { command.Parameters.AddWithValue("section", section); }
        if (target.Date is { } date) { command.Parameters.AddWithValue("date", NpgsqlDbType.Date, date); }
        if (target.Subject is { } subject) { command.Parameters.AddWithValue("subject", subject); }
        if (target.Semester is { } semester) { command.Parameters.AddWithValue("semester", semester); }
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }
}
