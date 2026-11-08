// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Cycle codes mirror the Electron education catalog (js/shared/education/cycles.js).
namespace Pencil2.Domain.Grading;

/// <summary>Well-known school-cycle codes. No default: a missing cycle fails closed.</summary>
public static class CycleCodes
{
    public const string Qualifiant = "secondary_qualifiant";
    public const string Collegial = "secondary_collegial";
    public const string Primary = "primary";

    public static bool IsKnown(string? cycleCode) =>
        cycleCode is Qualifiant or Collegial or Primary;
}
