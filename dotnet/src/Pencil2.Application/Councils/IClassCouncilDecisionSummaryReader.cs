namespace Pencil2.Application.Councils;

public sealed record StudentCouncilDecisionSummary(
    string StudentCode,
    string TermCode,
    string DecisionCode,
    string DecisionLabel,
    string Status,
    DateTime? ApprovedAt);

public interface IClassCouncilDecisionSummaryReader
{
    Task<IReadOnlyDictionary<string, StudentCouncilDecisionSummary>> ListApprovedByYearAsync(
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);
}
