using Pencil2.Application.Auth;
using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed partial class StudentListQueryService
{
    /// <summary>
    /// Database-bounded page when a page store is registered. Null keeps the
    /// caller's in-memory roster path. Age risk and canonical level, when
    /// active, are resolved across every remaining match before the page is cut.
    /// The page can show before the caller requests visible-row age annotations.
    /// </summary>
    [ReadOnlyOperation]
    public async Task<StudentListBoundedPage?> TryQueryBoundedPageAsync(
        StudentListPageRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_pages is null)
        {
            return null;
        }

        (string year, string cycle, int pageSize, bool measured) =
            BeginBounded(request);
        StudentListScopeReadResult read = await ReadScopeAsync(
            year, cycle, request.ClassName, request.Page, pageSize, measured, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, string>? derived =
            await LoadDerivedLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        return await FinishPageAsync(request, year, cycle, pageSize, measured, read, derived, ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Complete match set for print and export. Age analysis covers every
    /// matched row, including when the on-screen filter did not need it.
    /// </summary>
    [ReadOnlyOperation]
    public async Task<StudentListMatchSet?> TryListMatchesAsync(
        StudentListPageRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_pages is null)
        {
            return null;
        }

        (string year, string cycle, int pageSize, bool _) = BeginBounded(request);
        StudentListScopeReadResult read = await ReadScopeAsync(
            year, cycle, request.ClassName, page: 1, pageSize, measured: true, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, string>? derived =
            await LoadDerivedLevelsAsync(year, cycle, ct).ConfigureAwait(false);
        List<StudentDto> matched = ApplyListFilters(read.Rows, request, read.Choices, derived);
        (Dictionary<string, StudentAgeEvaluation> evaluations, LevelAgePolicy? policy) =
            await AnnotateForFiltersAsync(year, request, matched, force: true, ct).ConfigureAwait(false);
        ApplyCanonicalAndAge(request, matched, evaluations);
        List<StudentDto> sorted = StudentListFiltering.Sort(
            matched, request.SortColumn, request.SortDescending);
        return new StudentListMatchSet(sorted, evaluations, policy, cycle);
    }

    private (string Year, string Cycle, int PageSize, bool Measured) BeginBounded(
        StudentListPageRequest request)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        string year = StudentValidation.NormalizeYear(request.SchoolYear);
        return (year, cycle, StudentListPagePlan.NormalizePageSize(request.PageSize),
            StudentListPagePlan.RequiresMeasuredMatch(request));
    }

    private async Task<StudentListScopeReadResult> ReadScopeAsync(
        string year,
        string cycle,
        string className,
        int page,
        int pageSize,
        bool measured,
        CancellationToken ct)
    {
        // Exact section is SQL-equivalent (trim, ordinal). It is pushed down
        // only for the database page; the measured path re-applies it in
        // StudentListFiltering so a broader projection cannot drop a match.
        return await _pages!.ReadAsync(
            new StudentListScopeRead(
                year,
                cycle,
                measured ? string.Empty : className ?? string.Empty,
                page,
                pageSize,
                DatabasePage: !measured),
            ct).ConfigureAwait(false);
    }

    private async Task<StudentListBoundedPage> FinishPageAsync(
        StudentListPageRequest request,
        string year,
        string cycle,
        int pageSize,
        bool measured,
        StudentListScopeReadResult read,
        IReadOnlyDictionary<string, string>? derived,
        CancellationToken ct)
    {
        if (!measured)
        {
            int totalPages = read.Total == 0
                ? 1
                : (int)Math.Ceiling(read.Total / (double)read.PageSize);
            return new StudentListBoundedPage(
                read.Rows,
                read.Total,
                read.Page,
                read.PageSize,
                totalPages,
                StudentListChoices.Build(read.Choices, derived, request.Level, canonicalMatches: null),
                new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal),
                Policy: null,
                cycle,
                DatabaseBounded: true);
        }

        List<StudentDto> matched = ApplyListFilters(read.Rows, request, read.Choices, derived);
        (Dictionary<string, StudentAgeEvaluation> evaluations, LevelAgePolicy? policy) =
            await AnnotateForFiltersAsync(year, request, matched, force: false, ct).ConfigureAwait(false);
        ApplyCanonical(request, matched, evaluations);
        IReadOnlyList<StudentDto>? canonicalRows = string.IsNullOrWhiteSpace(request.CanonicalLevel)
            ? null
            : matched.ToList();
        ApplyAge(request, matched, evaluations);
        List<StudentDto> sorted = StudentListFiltering.Sort(
            matched, request.SortColumn, request.SortDescending);
        PagedResult<StudentDto> paged = StudentListFiltering.Page(sorted, request.Page, pageSize);
        var pageEvaluations = new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal);
        foreach (StudentDto row in paged.Rows)
        {
            if (evaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation))
            {
                pageEvaluations[row.Code] = evaluation;
            }
        }

        return new StudentListBoundedPage(
            paged.Rows,
            paged.Total,
            paged.Page,
            paged.PageSize,
            paged.TotalPages,
            StudentListChoices.Build(read.Choices, derived, request.Level, canonicalRows),
            pageEvaluations,
            policy,
            cycle,
            DatabaseBounded: false);
    }

    private static List<StudentDto> ApplyListFilters(
        IReadOnlyList<StudentDto> rows,
        StudentListPageRequest request,
        StudentListChoiceData choices,
        IReadOnlyDictionary<string, string>? derived)
    {
        Dictionary<string, string> map = new(choices.FirstStoredLevelBySection, StringComparer.Ordinal);
        string level = string.IsNullOrWhiteSpace(request.CanonicalLevel) ? request.Level : string.Empty;
        return StudentListFiltering.Apply(
            rows, request.Text, level, request.ClassName, request.Gender, map, derived).ToList();
    }

    private async Task<(Dictionary<string, StudentAgeEvaluation> Evaluations, LevelAgePolicy? Policy)> AnnotateForFiltersAsync(
        string year,
        StudentListPageRequest request,
        List<StudentDto> matched,
        bool force,
        CancellationToken ct)
    {
        bool canonical = !string.IsNullOrWhiteSpace(request.CanonicalLevel);
        bool age = (request.AgeRisk ?? string.Empty).Trim().Length > 0;
        if (_ageRisk is null || (!canonical && !age && !force))
        {
            return (new Dictionary<string, StudentAgeEvaluation>(StringComparer.Ordinal), null);
        }

        AgeRiskVisibleAnnotation annotation =
            await _ageRisk.AnnotateAsync(year, matched, ct).ConfigureAwait(false);
        return (
            new Dictionary<string, StudentAgeEvaluation>(annotation.ByStudentCode, StringComparer.Ordinal),
            annotation.Policy);
    }

    private static void ApplyCanonicalAndAge(
        StudentListPageRequest request,
        List<StudentDto> matched,
        IReadOnlyDictionary<string, StudentAgeEvaluation> evaluations)
    {
        ApplyCanonical(request, matched, evaluations);
        ApplyAge(request, matched, evaluations);
    }

    private static void ApplyCanonical(
        StudentListPageRequest request,
        List<StudentDto> matched,
        IReadOnlyDictionary<string, StudentAgeEvaluation> evaluations)
    {
        if (string.IsNullOrWhiteSpace(request.CanonicalLevel))
        {
            return;
        }

        matched.RemoveAll(row =>
            !evaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation)
            || !string.Equals(
                evaluation.CanonicalLevelKey,
                request.CanonicalLevel,
                StringComparison.OrdinalIgnoreCase));
    }

    private static void ApplyAge(
        StudentListPageRequest request,
        List<StudentDto> matched,
        IReadOnlyDictionary<string, StudentAgeEvaluation> evaluations)
    {
        string filter = (request.AgeRisk ?? string.Empty).Trim();
        if (filter.Length == 0)
        {
            return;
        }
        matched.RemoveAll(row =>
            !evaluations.TryGetValue(row.Code, out StudentAgeEvaluation? evaluation)
            || !StudentAgeRiskFilter.Matches(evaluation, filter));
    }
}
