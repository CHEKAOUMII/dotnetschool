// Correct attendance accounting is the default; explicit false values retain
// the legacy modes for compatibility checks.
namespace Pencil2.Application.Staff;

/// <summary>
/// Compensation seeding/lost-hours options. <c>HonorAbsencePeriod=true</c>
/// (default) honors <c>absence_period</c> when seeding.
/// </summary>
public sealed record CompensationOptions(bool HonorAbsencePeriod = true);

/// <summary>
/// Daily-report options. <c>DedupeSessions=true</c> (default) collapses duplicate
/// timetable rows when several keys match one lesson.
/// </summary>
public sealed record DailyReportOptions(bool DedupeSessions = true);
