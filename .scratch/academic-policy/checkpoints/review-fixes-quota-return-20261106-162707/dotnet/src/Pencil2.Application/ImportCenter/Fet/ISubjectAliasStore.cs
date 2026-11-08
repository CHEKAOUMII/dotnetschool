using Pencil2.Domain.Lookups;

namespace Pencil2.Application.ImportCenter.Fet;

/// <summary>
/// Persistence port for education-cycle-scoped subject aliases (subject_aliases).
/// Maps raw FET / Massar subject names to official SubjectCatalog codes.
/// </summary>
public interface ISubjectAliasStore
{
    Task<IReadOnlyList<SubjectAlias>> ListByCycleAsync(string cycleCode, CancellationToken ct = default);

    Task UpsertAsync(
        string cycleCode,
        string rawAlias,
        string subjectCode,
        string source = "manual:fet",
        CancellationToken ct = default);
}
