// M6 staff records: teacher absences (the only staff-transaction table the M6
// check-in concept really owned — teacher_absences is a real legacy table). The
// speculative check-in shapes (StaffAttendanceDay, CompensationEntry,
// TeacherPerformance) never had tables: the staff-section rebuild replaces them
// with StaffAttendanceRecord/CompensationSession/GradeRecord identity
// (rebuild plan §4.1, "the unmapped speculative types have no tables, so
// replacing them is a code-only change").

namespace Pencil2.Domain.Teachers;

public sealed class TeacherAbsence
{
    public int Id { get; set; }
    public int TeacherId { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public double Hours { get; set; }
    public bool Justified { get; set; }
    public string? Reason { get; set; }
    public string? CertificateRef { get; set; }
}
