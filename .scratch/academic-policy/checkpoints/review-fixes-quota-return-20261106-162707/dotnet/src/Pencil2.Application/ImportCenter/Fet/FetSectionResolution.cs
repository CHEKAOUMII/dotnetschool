namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Resolution result for a FET class / section source name against canonical institution sections.
/// </summary>
public sealed record FetSectionResolution(
    string SourceName,
    string? SectionCode,
    string MatchStatus,
    string? SuggestedCode,
    IReadOnlyList<string> CandidateSectionCodes)
{
    public bool IsMatched => !string.IsNullOrEmpty(SectionCode) && (MatchStatus is "exact" or "manual" or "confirmed");
}
