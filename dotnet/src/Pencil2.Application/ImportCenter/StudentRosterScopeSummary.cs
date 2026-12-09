namespace Pencil2.Application.ImportCenter;

public sealed record StudentRosterCycleExclusion(
    string CycleCode,
    int RowCount,
    int SectionCount);

public sealed record StudentRosterScopeSummary(
    IReadOnlyList<StudentRosterCycleExclusion> ExcludedCycles);
