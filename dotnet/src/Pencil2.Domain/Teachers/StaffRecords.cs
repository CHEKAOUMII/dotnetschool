// M6 staff records: teacher absences, staff attendance, compensation, performance.
// Spec: main/ipc/teacher-absences.js, staffAttendance.js, compensation.js, daily-report.js.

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

public sealed class StaffAttendanceDay
{
    public int Id { get; set; }
    public int TeacherId { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public TimeOnly? CheckIn { get; set; }
    public TimeOnly? CheckOut { get; set; }
    public string Status { get; set; } = "present";
    public string? Note { get; set; }
}

public sealed class CompensationEntry
{
    public int Id { get; set; }
    public int TeacherId { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public double Hours { get; set; }
    public string Kind { get; set; } = string.Empty;
    public decimal? Amount { get; set; }
    public string Status { get; set; } = "pending";
}

public sealed class TeacherPerformance
{
    public int Id { get; set; }
    public int TeacherId { get; set; }
    public string SchoolYear { get; set; } = string.Empty;
    public string Period { get; set; } = string.Empty;
    public double? Score { get; set; }
    public string? Grade { get; set; }
    public string? Comment { get; set; }
    public string? Evaluator { get; set; }
}
