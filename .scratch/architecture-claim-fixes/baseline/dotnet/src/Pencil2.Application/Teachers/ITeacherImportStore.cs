using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

/// <summary>Persistence port used by the PPR teacher importer.</summary>
public interface ITeacherImportStore
{
    Task<IReadOnlyList<Teacher>> ListByYearAsync(
        string schoolYear, CancellationToken ct = default);

    Task<int> AddAsync(Teacher teacher, CancellationToken ct = default);

    Task UpdateAsync(Teacher teacher, CancellationToken ct = default);

    Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(
        string schoolYear, CancellationToken ct = default);

    Task UpsertAliasAsync(
        int teacherId,
        string schoolYear,
        string aliasName,
        string source,
        CancellationToken ct = default);

    /// <summary>
    /// Transfers an existing alias from an old teacher owner to a new teacher owner in-place,
    /// preventing creation of duplicate alias rows for the same source name in that year.
    /// </summary>
    Task RetargetAliasAsync(
        int oldTeacherId,
        int newTeacherId,
        string schoolYear,
        string aliasName,
        string source,
        CancellationToken ct = default) =>
        UpsertAliasAsync(newTeacherId, schoolYear, aliasName, source, ct);
}
