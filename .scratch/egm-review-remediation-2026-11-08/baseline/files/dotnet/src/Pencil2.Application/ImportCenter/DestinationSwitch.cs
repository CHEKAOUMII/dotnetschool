// Pencil2 — a one-click destination switch suggestion (design §4.1, R4.2).
// Null target values mean "keep the active value"; the App layer decides whether
// the user is allowed the target cycle and performs the switch.
namespace Pencil2.Application.ImportCenter;

public sealed record DestinationSwitch(
    string? TargetSchoolYear,
    string? TargetCycleCode,
    string TargetCycleLabelAr);
