namespace Pencil2.Application.ImportCenter.Fet;

public sealed record FetTimetableSummary
{
    public int TotalTeachers { get; init; }

    public int MatchedByCin { get; init; }

    public int MatchedByName { get; init; }

    public int Ambiguous { get; init; }

    public int Unmatched { get; init; }

    public int Placeholders { get; init; }

    public int KeptSlots { get; init; }

    public int SkippedOtherCycleSlots { get; init; }

    public IReadOnlyList<string> SkippedOtherCycleCodes { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Subjects { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Classes { get; init; } = Array.Empty<string>();
}
