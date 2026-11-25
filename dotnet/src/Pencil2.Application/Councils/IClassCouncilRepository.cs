using Pencil2.Domain.Councils;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Councils;

public interface IClassCouncilRepository
{
    Task<IReadOnlyList<ClassCouncilDecision>> ListByScopeAsync(
        string schoolYear,
        string cycleCode,
        string termCode,
        string? sectionCode = null,
        bool includeSuperseded = false,
        CancellationToken ct = default);

    Task<ClassCouncilDecision?> GetCurrentAsync(
        string schoolYear,
        string cycleCode,
        string termCode,
        string studentCode,
        CancellationToken ct = default);

    Task<IReadOnlyList<ClassCouncilDecision>> ListHistoryForStudentsAsync(
        IReadOnlyCollection<string> studentCodes,
        string cycleCode,
        CancellationToken ct = default);

    Task<IReadOnlyList<Student>> ListEnrollmentsForStudentsAsync(
        IReadOnlyCollection<string> studentCodes,
        string cycleCode,
        CancellationToken ct = default);

    Task<ClassCouncilDecision> UpsertDraftAsync(
        ClassCouncilDecision draft,
        CancellationToken ct = default);

    Task ApproveBatchAsync(
        IReadOnlyList<ClassCouncilDecision> decisionsToApprove,
        CancellationToken ct = default);

    Task<ClassCouncilDecision> SupersedeAndCreateRevisionAsync(
        int approvedDecisionId,
        ClassCouncilDecision newRevision,
        CancellationToken ct = default);
}
