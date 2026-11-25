// Staff-section rebuild plan §4.1 (migration 0006_TimetableData): interim read-only
// copy of the legacy `timetable_data` JSON store (schema.final.sql L986). Rows are
// scoped by school year and education cycle; the JSON payload feeds
// IStaffTimetableReader until the timetable module lands. Rows are written by the
// Electron importer and read by the staff pages; updated_at mirrors the legacy column
// (no created_at/deleted_at in the legacy shape, no audit).

namespace Pencil2.Domain.Teachers;

/// <summary>Timetable JSON payload for one school year and cycle (legacy <c>timetable_data</c>).</summary>
public sealed class TimetableDataRow
{
    public int Id { get; set; }

    public string SchoolYear { get; set; } = string.Empty;

    public string CycleCode { get; set; } = string.Empty;

    /// <summary>Verbatim legacy timetable JSON document.</summary>
    public string DataJson { get; set; } = string.Empty;

    public DateTime UpdatedAt { get; set; }

    /// <summary>Integer concurrency revision counter, incremented on every modification.</summary>
    public int Revision { get; set; } = 1;

    /// <summary>Unique document generation identity. Changes when a document is deleted and recreated.</summary>
    public string GenerationId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Authoritative timetable rule policy JSON for this school year and cycle.</summary>
    public string? PolicyJson { get; set; }
}
