using System.Globalization;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>One section and the level a student in it effectively belongs to.</summary>
public sealed record StudentSectionLevel(string Section, string Level);

/// <summary>
/// Screen request for the students list. Empty strings mean "all".
/// <see cref="CanonicalLevel"/> and <see cref="AgeRisk"/> are applied to the
/// whole scoped roster before paging; they are not columns SQLite can filter.
/// </summary>
public sealed record StudentListPageRequest(
    string SchoolYear,
    string Text = "",
    string Level = "",
    string ClassName = "",
    string Gender = "",
    string? SortColumn = null,
    bool SortDescending = false,
    int Page = 1,
    int PageSize = 25,
    string? CanonicalLevel = null,
    string AgeRisk = "");

/// <summary>
/// One page of the students list. <see cref="DatabaseBounded"/> is true only
/// when the row query itself stopped at <see cref="PageSize"/> in the database.
/// Filter choices always describe the scoped roster, not the page slice.
/// </summary>
public sealed record StudentListBoundedPage(
    IReadOnlyList<StudentDto> Rows,
    int Total,
    int Page,
    int PageSize,
    int TotalPages,
    StudentListFilterOptions Options,
    IReadOnlyDictionary<string, StudentAgeEvaluation> AgeEvaluations,
    LevelAgePolicy? Policy,
    string CycleCode,
    bool DatabaseBounded);

/// <summary>Every matching row, in list order, for print and export.</summary>
public sealed record StudentListMatchSet(
    IReadOnlyList<StudentDto> Rows,
    IReadOnlyDictionary<string, StudentAgeEvaluation> Evaluations,
    LevelAgePolicy? Policy,
    string CycleCode);

/// <summary>
/// Distinct stored section/level pairs plus the first non-empty stored level
/// per section. Both are scoped to the year and cycle and exclude archived rows.
/// </summary>
public sealed record StudentListChoiceData(
    IReadOnlyList<StudentSectionLevel> StoredPairs,
    IReadOnlyDictionary<string, string> FirstStoredLevelBySection);

/// <summary>
/// What the database page is allowed to do. The December 2026 timings justify
/// bounding the default read; they are not a cold-start causal claim.
/// </summary>
public static class StudentListPagePlan
{
    /// <summary>Students-list screen page size (students-list.js PAGE_SIZE).</summary>
    public const int ScreenPageSize = 25;

    /// <summary>
    /// Text search (ordinal ignore-case, plus the birth-date fallback that
    /// runs only when no name or code matches), derived level, Arabic
    /// <c>CompareInfo</c> sort, canonical level, and age risk have no proved
    /// SQLite equivalent. Those requests project the scoped roster and then
    /// use <see cref="StudentListFiltering"/>. An exact section and the
    /// default section/full-name/id order are applied in SQL, and the default
    /// page stops at <see cref="ScreenPageSize"/> rows.
    /// Gender stays on the measured path: <see cref="StudentGender"/> folds
    /// case with <c>ToLowerInvariant</c>, and SQLite <c>lower</c> is not that
    /// function.
    /// </summary>
    public static bool RequiresMeasuredMatch(StudentListPageRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if ((request.Text ?? string.Empty).Trim().Length > 0)
        {
            return true;
        }

        if ((request.Level ?? string.Empty).Trim().Length > 0)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(request.CanonicalLevel))
        {
            return true;
        }

        if ((request.AgeRisk ?? string.Empty).Trim().Length > 0)
        {
            return true;
        }

        if ((request.Gender ?? string.Empty).Trim().Length > 0)
        {
            return true;
        }

        return StudentListSortColumns.IsSortable(request.SortColumn);
    }

    public static int NormalizePageSize(int pageSize) =>
        pageSize <= 0
            ? ScreenPageSize
            : Math.Min(StudentValidation.MaxPageSize, pageSize);
}

/// <summary>
/// Database seam for the students-list page. Implementations must not return
/// archived or soft-deleted rows, and must scope every read by year and cycle.
/// </summary>
public interface IStudentListPageStore
{
    Task<StudentListScopeReadResult> ReadAsync(
        StudentListScopeRead request, CancellationToken ct = default);
}

/// <summary>
/// <see cref="DatabasePage"/> reads at most one page. With no
/// <see cref="Status"/> or <see cref="Search"/>, the page is ordered by
/// section, full name, then id. A roster status or search uses full name,
/// then id, and applies those predicates before the count and the page.
/// Otherwise the result is every scoped row in section, full name, id order,
/// so the caller can filter and sort with the in-memory rules. Status and
/// search are ignored unless <see cref="DatabasePage"/> is true: the
/// students-list screen uses a different text predicate.
/// <see cref="IncludeChoices"/> defaults to true so filter dropdowns still
/// describe the whole scoped roster. The filtered roster response omits them.
/// </summary>
public sealed record StudentListScopeRead(
    string SchoolYear,
    string CycleCode,
    string ClassName,
    int Page,
    int PageSize,
    bool DatabasePage,
    string Status = "",
    string Search = "",
    bool IncludeChoices = true);

public sealed record StudentListScopeReadResult(
    IReadOnlyList<StudentDto> Rows,
    int Total,
    int Page,
    int PageSize,
    StudentListChoiceData Choices);

/// <summary>
/// Rebuilds level and class choices from concise pair data so the dropdowns
/// match <see cref="StudentListFiltering"/> without a page-sized truncation.
/// </summary>
public static class StudentListChoices
{
    public static StudentListFilterOptions Build(
        StudentListChoiceData choices,
        IReadOnlyDictionary<string, string>? derived,
        string selectedLevel,
        IReadOnlyList<StudentDto>? canonicalMatches)
    {
        ArgumentNullException.ThrowIfNull(choices);
        Dictionary<string, string> map = new(choices.FirstStoredLevelBySection, StringComparer.Ordinal);
        List<StudentDto> synthetic = SyntheticRoster(choices.StoredPairs, derived);
        IReadOnlyList<string> classes = canonicalMatches is null
            ? StudentListFiltering.DistinctClasses(synthetic, selectedLevel, map, derived)
            : StudentListFiltering.DistinctClasses(canonicalMatches, string.Empty, map, derived);
        List<StudentSectionLevel> sectionLevels = synthetic
            .Select(row => new StudentSectionLevel(
                (row.Section ?? string.Empty).Trim(),
                StudentListFiltering.EffectiveLevel(row, map, derived)))
            .Where(pair => pair.Section.Length > 0)
            .Distinct()
            .ToList();
        return new StudentListFilterOptions(
            StudentListFiltering.DistinctLevels(synthetic, map, derived),
            classes,
            map,
            derived,
            sectionLevels);
    }

    public static IReadOnlyList<string> ClassesFor(
        IReadOnlyList<StudentSectionLevel>? pairs, string? level)
    {
        if (pairs is null || pairs.Count == 0)
        {
            return [];
        }

        string levelName = (level ?? string.Empty).Trim();
        CompareInfo compare = CultureInfo.GetCultureInfo("ar").CompareInfo;
        return pairs
            .Where(pair => pair.Section.Length > 0
                && (levelName.Length == 0
                    || string.Equals(pair.Level, levelName, StringComparison.Ordinal)))
            .Select(pair => pair.Section)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(
                section => section,
                Comparer<string>.Create((a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase)))
            .ToList();
    }

    private static List<StudentDto> SyntheticRoster(
        IReadOnlyList<StudentSectionLevel> pairs,
        IReadOnlyDictionary<string, string>? derived)
    {
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<StudentDto>();
        foreach (string section in pairs.Select(pair => pair.Section).Distinct(StringComparer.Ordinal))
        {
            if (section.Length == 0
                || derived is null
                || !derived.TryGetValue(section, out string? level)
                || level.Length == 0)
            {
                continue;
            }

            covered.Add(section);
            rows.Add(Stub(section, string.Empty));
        }

        foreach (StudentSectionLevel pair in pairs)
        {
            if (covered.Contains(pair.Section))
            {
                continue;
            }

            rows.Add(Stub(pair.Section, pair.Level));
        }

        return rows;
    }

    private static StudentDto Stub(string section, string level) =>
        new(0, string.Empty, string.Empty, null, null, string.Empty, null,
            section.Length == 0 ? null : section, level, string.Empty, string.Empty,
            "active", "new", string.Empty);
}

/// <summary>
/// Roster list text match. Code, full name, and family name use the raw
/// query. The normalized full name is the fallback, and a missing stored
/// value is computed with <see cref="LookupNormalizer"/> without being written.
/// </summary>
public static class RosterSearchMatch
{
    public static bool IsMatch(
        string code,
        string fullName,
        string? familyName,
        string? normalizedFullName,
        string query,
        string normalizedQuery)
    {
        if (code.Contains(query, StringComparison.OrdinalIgnoreCase)
            || fullName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(familyName)
                && familyName.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (normalizedQuery.Length == 0)
        {
            return false;
        }

        string normalizedName = !string.IsNullOrEmpty(normalizedFullName)
            ? normalizedFullName
            : LookupNormalizer.Normalize(fullName);
        return normalizedName.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase);
    }
}
