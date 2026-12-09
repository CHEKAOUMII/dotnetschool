// M5 students-list — list/search/filter/sort/paging for the read-only roster page.
// Ports js/pages/students-list.js: one free-text box (name / Massar code, with a
// birth-date fallback when nothing matches), exact section match, client level
// filter (official level, else section→level map), M/F gender filter
// (js/shared/gender.js), header sort with the 'ar' locale ('#' unsortable),
// PAGE_SIZE 25, totalPages 1 when empty (PQ-4).

using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

/// <summary>Legacy sort keys (th[data-sort]) for the students-list grid.</summary>
public static class StudentListSortColumns
{
    public const string Index = "index";
    public const string Code = "massar_code";
    public const string FullName = "full_name";
    public const string ClassName = "class_name";
    public const string Gender = "gender";
    public const string BirthDate = "birth_date";

    /// <summary>Index (#) is a row number, not a data column: sorting by it is a no-op.</summary>
    public static bool IsSortable(string? column) =>
        column is Code or FullName or ClassName or Gender or BirthDate;
}

/// <summary>Gender predicates for student string values, ported from js/shared/gender.js.</summary>
public static class StudentGender
{
    public const string MaleFilter = "M";
    public const string FemaleFilter = "F";

    public static bool IsMale(string? gender) =>
        Normalize(gender) is "m" or "male" or "ذكر";

    public static bool IsFemale(string? gender) =>
        Normalize(gender) is "f" or "female" or "أنثى";

    public static string Label(string? gender)
    {
        if (IsMale(gender))
        {
            return "ذكر";
        }

        if (IsFemale(gender))
        {
            return "أنثى";
        }

        return "-";
    }

    /// <summary>Legacy client filter: M → male, F → female, anything else → all rows.</summary>
    public static bool Matches(string? gender, string? filter) => filter switch
    {
        MaleFilter => IsMale(gender),
        FemaleFilter => IsFemale(gender),
        _ => true,
    };

    private static string Normalize(string? gender) =>
        (gender ?? string.Empty).Trim().ToLowerInvariant();
}

/// <summary>Grade colour bands, ported from gradeColor() in students-list.js.</summary>
public enum StudentGradeBand
{
    Excellent,
    Good,
    Average,
    Pass,
    Poor,
}

public static class StudentGradeBands
{
    /// <summary>Thresholds: ≥16 excellent, ≥14 good, ≥12 average, ≥10 pass, else poor. Delegates to domain GradeBands (D-SF7).</summary>
    public static StudentGradeBand Classify(double value) =>
        GradeBands.Classify(value) switch
        {
            GradeBand.Excellent => StudentGradeBand.Excellent,
            GradeBand.Good => StudentGradeBand.Good,
            GradeBand.Average => StudentGradeBand.Average,
            GradeBand.Pass => StudentGradeBand.Pass,
            _ => StudentGradeBand.Poor,
        };
}

/// <summary>One students-list query: filters + sort + page (empty string = "all").</summary>
public sealed record StudentListFilter(
    string Text = "",
    string Level = "",
    string ClassName = "",
    string Gender = "",
    string? SortColumn = null,
    bool SortDescending = false,
    int Page = 1,
    int PageSize = StudentListQueryService.DefaultListPageSize);

/// <summary>Level/class dropdown content derived from the year roster.</summary>
/// <param name="DerivedLevels">
/// Section → level map from the sections table (Step 3 read-time derivation),
/// or null when no provider is wired. Pages must thread this into filtering
/// and row display: the stored <c>students.level</c> alone is empty for rows
/// whose level only exists as a sections-table derivation.
/// </param>
public sealed record StudentListFilterOptions(
    IReadOnlyList<string> Levels,
    IReadOnlyList<string> Classes,
    IReadOnlyDictionary<string, string> SectionToLevel,
    IReadOnlyDictionary<string, string>? DerivedLevels = null,
    IReadOnlyList<StudentSectionLevel>? SectionLevels = null);

/// <summary>
/// One scoped roster load: the production rows together with the derived
/// levels and initial filter options computed from that same read
/// (architecture candidate 07). A caller gets everything it needs for a
/// refresh from a single application load — one roster read and one
/// derived-level read — and then filters, sorts, and pages locally.
/// </summary>
public sealed record StudentListLoad(
    IReadOnlyList<StudentDto> Roster,
    StudentListFilterOptions Options);

/// <summary>Pure filter/sort/page helpers shared by the service and its tests.</summary>
public static class StudentListFiltering
{
    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar");

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd", "yyyy/M/d",
        "dd-MM-yyyy", "d-M-yyyy", "dd/MM/yyyy", "d/M/yyyy",
    ];

    /// <summary>
    /// Legacy searchStudents(): exact section match, free text over name/family/code
    /// with a birth-date fallback when no name/code row matches, official-level
    /// match (else section→level map), M/F gender match.
    /// </summary>
    public static IReadOnlyList<StudentDto> Apply(
        IReadOnlyList<StudentDto> rows,
        string text,
        string level,
        string className,
        string gender,
        IReadOnlyDictionary<string, string> sectionToLevel,
        IReadOnlyDictionary<string, string>? sectionsDerived = null)
    {
        string query = (text ?? string.Empty).Trim();
        string levelName = (level ?? string.Empty).Trim();
        string section = (className ?? string.Empty).Trim();
        string genderFilter = (gender ?? string.Empty).Trim();

        List<StudentDto> scoped = rows
            .Where(s => section.Length == 0 || string.Equals((s.Section ?? string.Empty).Trim(), section, StringComparison.Ordinal))
            .ToList();

        List<StudentDto> matched = scoped;
        if (query.Length > 0)
        {
            List<StudentDto> nameMatches = scoped.Where(s => MatchesText(s, query)).ToList();
            matched = nameMatches.Count > 0
                ? nameMatches
                : scoped.Where(s => MatchesBirthDate(s, query)).ToList();
        }

        if (levelName.Length > 0)
        {
            // --- STEP3-DERIVE-LEVEL: thread the sections-derived map (null = legacy) ---
            matched = matched.Where(s => MatchesLevel(s, levelName, sectionToLevel, sectionsDerived)).ToList();
        }

        if (genderFilter.Length > 0)
        {
            matched = matched.Where(s => StudentGender.Matches(s.Gender, genderFilter)).ToList();
        }

        return matched;
    }

    /// <summary>Legacy applySortToData(): 'ar' compare, '#' and unknown columns are no-ops.</summary>
    public static List<StudentDto> Sort(IEnumerable<StudentDto> rows, string? column, bool descending)
    {
        List<StudentDto> list = rows.ToList();
        if (!StudentListSortColumns.IsSortable(column))
        {
            return list;
        }

        CompareInfo compare = ArabicCulture.CompareInfo;
        string key = column!;
        Comparer<string> comparer = Comparer<string>.Create(
            (a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase));
        // M: LINQ OrderBy is stable; List.Sort is not, so equal keys reordered
        // rows between renders (JS Array.prototype.sort is stable).
        // Equal keys break by student id, ascending in both directions, so a
        // page boundary cannot duplicate or drop a tied row. CompareInfo "ar"
        // is not a SQLite collation; the id is the decisive key the database
        // page uses as well (section, full name, id).
        IOrderedEnumerable<StudentDto> ordered = descending
            ? list.OrderByDescending(row => SortKey(row, key), comparer)
            : list.OrderBy(row => SortKey(row, key), comparer);
        return ordered.ThenBy(row => row.Id).ToList();
    }

    /// <summary>Legacy renderStudents(): clamps the page into range, PQ-4 empty total.</summary>
    public static PagedResult<StudentDto> Page(IReadOnlyList<StudentDto> rows, int page, int pageSize)
    {
        int size = pageSize <= 0 ? StudentListQueryService.DefaultListPageSize : pageSize;
        size = Math.Min(StudentValidation.MaxPageSize, Math.Max(1, size));
        int total = rows.Count;
        int totalPages = total == 0 ? 1 : (int)Math.Ceiling(total / (double)size);
        int current = Math.Min(Math.Max(1, page <= 0 ? 1 : page), totalPages);
        List<StudentDto> slice = rows.Skip((current - 1) * size).Take(size).ToList();
        return new PagedResult<StudentDto>(slice, total, current, size, totalPages);
    }

    /// <summary>section → level map from roster rows (first non-empty level wins).</summary>
    public static Dictionary<string, string> SectionLevelMap(IEnumerable<StudentDto> rows)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (StudentDto row in rows)
        {
            string section = (row.Section ?? string.Empty).Trim();
            string level = (row.Level ?? string.Empty).Trim();
            if (section.Length > 0 && level.Length > 0 && !map.ContainsKey(section))
            {
                map[section] = level;
            }
        }

        return map;
    }

    // --- STEP3-DERIVE-LEVEL-BEGIN (owned by Step 3; keep at merge) ---
    /// <summary>
    /// Builds a section → level map from <c>sections</c> rows (Step 3: level is
    /// derived from the sections table at read time). First row wins per section;
    /// blank codes are skipped. Scoping by year/cycle happens at the query site.
    /// </summary>
    public static Dictionary<string, string> SectionLevelMapFromSections(
        IEnumerable<(string SectionCode, string LevelCode)> sections)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach ((string sectionCode, string levelCode) in sections)
        {
            string section = (sectionCode ?? string.Empty).Trim();
            string level = (levelCode ?? string.Empty).Trim();
            if (section.Length > 0 && level.Length > 0 && !map.ContainsKey(section))
            {
                map[section] = level;
            }
        }

        return map;
    }
    // --- STEP3-DERIVE-LEVEL-END ---

    public static IReadOnlyList<string> DistinctLevels(
        IEnumerable<StudentDto> rows,
        IReadOnlyDictionary<string, string> sectionToLevel,
        IReadOnlyDictionary<string, string>? sectionsDerived = null)
    {
        CompareInfo compare = ArabicCulture.CompareInfo;
        return rows
            .Select(s => EffectiveLevel(s, sectionToLevel, sectionsDerived))
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(l => l, Comparer<string>.Create((a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase)))
            .ToList();
    }

    public static IReadOnlyList<string> DistinctClasses(
        IEnumerable<StudentDto> rows,
        string level,
        IReadOnlyDictionary<string, string> sectionToLevel,
        IReadOnlyDictionary<string, string>? sectionsDerived = null)
    {
        string levelName = (level ?? string.Empty).Trim();
        CompareInfo compare = ArabicCulture.CompareInfo;
        return rows
            .Where(s => levelName.Length == 0 || string.Equals(EffectiveLevel(s, sectionToLevel, sectionsDerived), levelName, StringComparison.Ordinal))
            .Select(s => (s.Section ?? string.Empty).Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(c => c, Comparer<string>.Create((a, b) => compare.Compare(a, b, CompareOptions.IgnoreCase)))
            .ToList();
    }

    /// <summary>
    /// The level a row effectively belongs to: sections-table derivation
    /// first, then the stored official level, then the roster-built map.
    /// Empty when no source knows the row's section.
    /// </summary>
    public static string EffectiveLevel(
        StudentDto row,
        IReadOnlyDictionary<string, string> sectionToLevel,
        IReadOnlyDictionary<string, string>? sectionsDerived)
    {
        // --- STEP3-DERIVE-LEVEL-BEGIN (owned by Step 3; keep at merge) ---
        // Precedence: sections-table derivation (FK-backed truth) wins, then the
        // stored official level, then the legacy roster-built map. A null map
        // preserves legacy behavior exactly.
        string section = (row.Section ?? string.Empty).Trim();
        if (sectionsDerived is not null
            && section.Length > 0
            && sectionsDerived.TryGetValue(section, out string? derived)
            && derived.Length > 0)
        {
            return derived;
        }
        // --- STEP3-DERIVE-LEVEL-END ---

        string official = (row.Level ?? string.Empty).Trim();
        if (official.Length > 0)
        {
            return official;
        }

        return sectionToLevel.TryGetValue(section, out string? mapped) ? mapped : string.Empty;
    }

    private static bool MatchesText(StudentDto row, string query) =>
        Contains(row.FullName, query) || Contains(row.FamilyName, query) || Contains(row.Code, query);

    private static bool Contains(string? value, string query) =>
        !string.IsNullOrEmpty(value) &&
        value.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Birth-date fallback (PF-4): normalized date equality when the query parses
    /// as a date, plain substring match otherwise (legacy behavior).
    /// </summary>
    private static bool MatchesBirthDate(StudentDto row, string query)
    {
        if (string.IsNullOrEmpty(row.BirthDate))
        {
            return false;
        }

        if (TryParseDate(query, out DateOnly wanted) && TryParseDate(row.BirthDate, out DateOnly actual))
        {
            return wanted == actual;
        }

        return Contains(row.BirthDate, query);
    }

    private static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static bool MatchesLevel(
        StudentDto row,
        string level,
        IReadOnlyDictionary<string, string> sectionToLevel,
        IReadOnlyDictionary<string, string>? sectionsDerived) =>
        string.Equals(EffectiveLevel(row, sectionToLevel, sectionsDerived), level, StringComparison.Ordinal);

    private static string SortKey(StudentDto row, string column) => column switch
    {
        StudentListSortColumns.Code => row.Code ?? string.Empty,
        StudentListSortColumns.FullName => row.FullName ?? string.Empty,
        StudentListSortColumns.ClassName => row.Section ?? string.Empty,
        StudentListSortColumns.Gender => row.Gender ?? string.Empty,
        StudentListSortColumns.BirthDate => row.BirthDate ?? string.Empty,
        _ => string.Empty,
    };
}

// --- STEP3-DERIVE-LEVEL-BEGIN (owned by Step 3; keep at merge) ---
/// <summary>
/// Sections-table level source for read-time level derivation (Step 3).
/// Returns section_code → level_code pairs scoped by year + cycle. The
/// production implementation is <c>SectionLevelProvider</c> (Infrastructure),
/// registered in AppComposition.
/// </summary>
public interface ISectionLevelProvider
{
    Task<IReadOnlyDictionary<string, string>> GetLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
}
// --- STEP3-DERIVE-LEVEL-END ---

public interface IStudentListQueryService
{
    /// <summary>
    /// One scoped application load: roster rows, derived levels, and the
    /// initial filter options in a single result, backed by exactly one
    /// roster read and one derived-level read per call. Use this for page
    /// loads/refreshes; filter, sort, and page changes then run locally on
    /// the returned rows.
    /// </summary>
    Task<StudentListLoad> LoadListAsync(
        string schoolYear, CancellationToken ct = default);

    Task<PagedResult<StudentDto>> QueryAsync(
        StudentListFilter filter, string schoolYear, CancellationToken ct = default);

    /// <summary>All filtered + sorted rows (print preview prints every filtered row).</summary>
    Task<IReadOnlyList<StudentDto>> ListAllAsync(
        StudentListFilter filter, string schoolYear, CancellationToken ct = default);

    Task<StudentListFilterOptions> GetFilterOptionsAsync(
        string schoolYear, CancellationToken ct = default);

    /// <summary>
    /// One screen page. The default returns null so existing doubles keep
    /// loading the roster through <see cref="LoadListAsync"/> and paging it
    /// in memory. The production service returns a database-bounded page.
    /// </summary>
    Task<StudentListBoundedPage?> TryQueryBoundedPageAsync(
        StudentListPageRequest request, CancellationToken ct = default) =>
        Task.FromResult<StudentListBoundedPage?>(null);

    /// <summary>
    /// Every row that matches the request, in list order, for export and
    /// print. Null when the caller should keep using its in-memory roster.
    /// </summary>
    Task<StudentListMatchSet?> TryListMatchesAsync(
        StudentListPageRequest request, CancellationToken ct = default) =>
        Task.FromResult<StudentListMatchSet?>(null);
}

/// <summary>
/// students-list queries over the year roster. Filtering/sorting/paging mirror
/// the legacy client logic exactly (see <see cref="StudentListFiltering"/>);
/// roster loads stay cycle-scoped through the repository.
/// </summary>
public sealed partial class StudentListQueryService : IStudentListQueryService
{
    /// <summary>Default list page size: aligned to 20 per ux-rules and PagerControl.</summary>
    public const int DefaultListPageSize = 20;

    private readonly IStudentRepository? _repo;
    private readonly StudentQueryService? _queries;
    private readonly IActorProvider _actor;

    // --- STEP3-DERIVE-LEVEL-BEGIN (owned by Step 3; keep at merge) ---
    private readonly ISectionLevelProvider? _sections;
    private readonly IStudentListPageStore? _pages;
    private readonly IStudentAgeRiskQueryService? _ageRisk;

    public StudentListQueryService(
        IStudentRepository repo,
        IActorProvider actor,
        ISectionLevelProvider? sections = null,
        IStudentListPageStore? pages = null,
        IStudentAgeRiskQueryService? ageRisk = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        _repo = repo;
        _actor = actor;
        _sections = sections;
        _pages = pages;
        _ageRisk = ageRisk;
    }

    /// <summary>Loads the roster through <see cref="StudentQueryService"/> (same scope).</summary>
    public StudentListQueryService(
        StudentQueryService queries,
        IActorProvider actor,
        ISectionLevelProvider? sections = null,
        IStudentListPageStore? pages = null,
        IStudentAgeRiskQueryService? ageRisk = null)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(actor);
        _queries = queries;
        _actor = actor;
        _sections = sections;
        _pages = pages;
        _ageRisk = ageRisk;
    }
    // --- STEP3-DERIVE-LEVEL-END ---

    [ReadOnlyOperation]
    public async Task<StudentListLoad> LoadListAsync(
        string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = StudentValidation.NormalizeYear(schoolYear);
        List<StudentDto> roster = await LoadRosterAsync(year, cycle, ct).ConfigureAwait(false);
        StudentListFilterOptions options = await BuildOptionsAsync(roster, year, cycle, ct).ConfigureAwait(false);
        return new StudentListLoad(roster, options);
    }

    [ReadOnlyOperation]
    public async Task<PagedResult<StudentDto>> QueryAsync(
        StudentListFilter filter, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        List<StudentDto> sorted = await QuerySortedAsync(filter, schoolYear, ct).ConfigureAwait(false);
        return StudentListFiltering.Page(sorted, filter.Page, filter.PageSize);
    }

    public async Task<IReadOnlyList<StudentDto>> ListAllAsync(
        StudentListFilter filter, string schoolYear, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return await QuerySortedAsync(filter, schoolYear, ct).ConfigureAwait(false);
    }

    public async Task<StudentListFilterOptions> GetFilterOptionsAsync(
        string schoolYear, CancellationToken ct = default)
    {
        return (await LoadListAsync(schoolYear, ct).ConfigureAwait(false)).Options;
    }

    /// <summary>Derives the initial filter options from one already-loaded roster.</summary>
    private async Task<StudentListFilterOptions> BuildOptionsAsync(
        List<StudentDto> roster, string year, string cycle, CancellationToken ct)
    {
        Dictionary<string, string> map = StudentListFiltering.SectionLevelMap(roster);
        // --- STEP3-DERIVE-LEVEL: sections-derived map when a provider is wired ---
        IReadOnlyDictionary<string, string>? derived = await LoadDerivedLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        return new StudentListFilterOptions(
            StudentListFiltering.DistinctLevels(roster, map, derived),
            StudentListFiltering.DistinctClasses(roster, string.Empty, map, derived),
            map,
            derived);
    }

    private async Task<List<StudentDto>> QuerySortedAsync(
        StudentListFilter filter, string schoolYear, CancellationToken ct)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = StudentValidation.NormalizeYear(schoolYear);
        List<StudentDto> roster = await LoadRosterAsync(year, cycle, ct).ConfigureAwait(false);
        Dictionary<string, string> map = StudentListFiltering.SectionLevelMap(roster);
        // --- STEP3-DERIVE-LEVEL: sections-derived map when a provider is wired ---
        IReadOnlyDictionary<string, string>? derived = await LoadDerivedLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        IReadOnlyList<StudentDto> filtered = StudentListFiltering.Apply(
            roster, filter.Text, filter.Level, filter.ClassName, filter.Gender, map, derived);
        return StudentListFiltering.Sort(filtered, filter.SortColumn, filter.SortDescending);
    }

    // --- STEP3-DERIVE-LEVEL-BEGIN (owned by Step 3; keep at merge) ---
    private async Task<IReadOnlyDictionary<string, string>?> LoadDerivedLevelsAsync(
        string year, string cycle, CancellationToken ct)
    {
        if (_sections is null)
        {
            return null;
        }

        return await _sections.GetLevelsAsync(year, cycle, ct).ConfigureAwait(false);
    }
    // --- STEP3-DERIVE-LEVEL-END ---

    private async Task<List<StudentDto>> LoadRosterAsync(
        string year, string cycle, CancellationToken ct)
    {
        if (_repo is not null)
        {
            IReadOnlyList<Student> rows = await _repo
                .ListByYearAsync(year, cycle, ct)
                .ConfigureAwait(false);
            return rows.Select(StudentMapper.ToDto).ToList();
        }

        return (await _queries!.ListByYearInScopeAsync(year, cycle, ct).ConfigureAwait(false)).ToList();
    }
}
