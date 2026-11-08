// Shared staff/students reconstruction (§6 governing principle): parity
// settings for the staff pages. Legacy behavior is preserved by default so
// counts match legacy/imported databases; each fix ships behind a named
// setting, defaults to off, and its tests run in both modes.
namespace Pencil2.Application.Staff;

/// <summary>
/// Compensation seeding/lost-hours options. <c>HonorAbsencePeriod=false</c>
/// (default) ignores <c>absence_period</c> when seeding, like legacy (PF-C1).
/// </summary>
public sealed record CompensationOptions(bool HonorAbsencePeriod = false);

/// <summary>
/// Daily-report options. <c>DedupeSessions=false</c> (default) keeps the legacy
/// double count when several timetable keys match one lesson (PF-D1).
/// </summary>
public sealed record DailyReportOptions(bool DedupeSessions = false);
