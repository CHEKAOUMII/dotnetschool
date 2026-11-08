namespace Pencil2.Application.Timetable;

/// <summary>
/// Severity levels for timetable validation violations and policy settings.
/// </summary>
public enum ViolationSeverity
{
    /// <summary>Informational notice; never blocks editing or saving.</summary>
    Info,

    /// <summary>Warning condition; alerted to user but does not block saving by default.</summary>
    Warning,

    /// <summary>Hard blocking condition; prevents saving or applying unless an existing non-worsened baseline violation.</summary>
    Blocking,

    /// <summary>Rule is disabled/ignored; no violation is reported.</summary>
    Ignore
}
