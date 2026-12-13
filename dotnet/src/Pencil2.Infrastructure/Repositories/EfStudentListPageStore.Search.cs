using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Students;

namespace Pencil2.Infrastructure.Repositories;

public sealed partial class EfStudentListPageStore
{
    private static IQueryable<Student> ApplySearch(
        IQueryable<Student> rows, string query, string normalized, List<int> fallbackIds, bool postgres)
    {
        string rawPattern = "%" + EscapeLike(query) + "%";
        string normalizedPattern = "%" + EscapeLike(normalized) + "%";
        bool hasNormalized = normalized.Length > 0;
        if (postgres)
        {
            // The database uses C for ordering. Fold Unicode case only for
            // matching so that French names work without changing pagination.
            const string fold = "pg_unicode_fast";
            return rows.Where(s =>
                EF.Functions.ILike(EF.Functions.Collate(s.Code, fold), rawPattern, "\\")
                || EF.Functions.ILike(EF.Functions.Collate(s.FullName, fold), rawPattern, "\\")
                || (s.FamilyName != null && EF.Functions.ILike(EF.Functions.Collate(s.FamilyName, fold), rawPattern, "\\"))
                || (hasNormalized && s.NormalizedFullName != null
                    && EF.Functions.ILike(EF.Functions.Collate(s.NormalizedFullName, fold), normalizedPattern, "\\"))
                || fallbackIds.Contains(s.Id));
        }

        return rows.Where(s =>
            EF.Functions.Like(s.Code, rawPattern, "\\")
            || EF.Functions.Like(s.FullName, rawPattern, "\\")
            || EF.Functions.Like(s.FamilyName, rawPattern, "\\")
            || (hasNormalized && EF.Functions.Like(s.NormalizedFullName, normalizedPattern, "\\"))
            || fallbackIds.Contains(s.Id));
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
}
