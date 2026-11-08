namespace Pencil2.Application.Timetable;

/// <summary>
/// Explicit subject identity: canonical SubjectCode, display SubjectName, and original source name.
/// Unresolved mappings remain preserved.
/// </summary>
public sealed record SubjectIdentity
{
    public string? SubjectCode { get; }
    public string SubjectName { get; }
    public string SourceName { get; }
    public string MatchStatus { get; }
    public string? SuggestedCode { get; }

    public bool IsResolved => !string.IsNullOrWhiteSpace(SubjectCode);

    public SubjectIdentity(
        string? subjectCode,
        string subjectName,
        string? sourceName = null,
        string matchStatus = "unmatched",
        string? suggestedCode = null)
    {
        SubjectCode = string.IsNullOrWhiteSpace(subjectCode) ? null : subjectCode.Trim().ToUpperInvariant();
        SubjectName = (subjectName ?? string.Empty).Trim();
        SourceName = string.IsNullOrWhiteSpace(sourceName) ? SubjectName : sourceName.Trim();
        MatchStatus = string.IsNullOrWhiteSpace(matchStatus) ? (SubjectCode is not null ? "catalog" : "unmatched") : matchStatus.Trim();
        SuggestedCode = string.IsNullOrWhiteSpace(suggestedCode) ? null : suggestedCode.Trim().ToUpperInvariant();
    }

    public override string ToString() =>
        IsResolved ? $"{SubjectName} ({SubjectCode})" : $"{SubjectName} [unresolved]";
}
