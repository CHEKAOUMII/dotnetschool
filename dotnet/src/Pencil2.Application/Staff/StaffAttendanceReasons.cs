// Shared staff attendance reason constants (extracted from StaffAttendanceService
// so presentation and application layers share the contract without coupling to
// the concrete service type).
namespace Pencil2.Application.Staff;

public static class StaffAttendanceReasons
{
    /// <summary>Legacy reason dropdown (staff-attendance.html L117-126); the form
    /// additionally injects a dynamic <see cref="MedicalValue"/> option.</summary>
    public static readonly IReadOnlyList<string> Options =
    [
        "رخصة", "تكوين", "لقاء تربوي", "إضراب", "بدون", "أخرى",
    ];

    /// <summary>Option value of the dynamic medical option (staff-attendance.js L27/L242).</summary>
    public const string MedicalValue = "medical";

    /// <summary>Label stored for the medical reason (staff-attendance.js L27, PQ-A3).</summary>
    public const string MedicalCertificateLabel = "شهادة طبية";
}
