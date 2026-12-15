using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// Students-list page reads. The default page is a projected Skip/Take of at
/// most the requested size, ordered by section, full name, then id. Roster
/// status and search are applied before that count and page, ordered by full
/// name, then id. Filter choices are distinct section/level pairs and one
/// stored level per section, not the page and not the full student entities.
/// Gender, derived level, Arabic sort, and age risk are not applied here; the
/// application service owns those measured predicates.
/// </summary>
public sealed partial class EfStudentListPageStore : IStudentListPageStore
{
    private readonly AmbientDbScope _db;

    public EfStudentListPageStore(
        IDbContextFactory<Pencil2DbContext> factory, AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
    }

    public Task<StudentListScopeReadResult> ReadAsync(
        StudentListScopeRead request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return _db.ReadAsync(token => ReadCoreAsync(request, token), ct);
    }

    private async Task<StudentListScopeReadResult> ReadCoreAsync(
        StudentListScopeRead request, CancellationToken ct)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<Student> scope = context.Students.AsNoTracking()
            .Where(student => student.SchoolYear == request.SchoolYear
                && student.CycleCode == request.CycleCode
                && student.ArchivedAt == null);

        StudentListChoiceData choices = request.IncludeChoices
            ? await ReadChoicesAsync(context, scope, request, ct).ConfigureAwait(false)
            : EmptyChoices();

        if (!request.DatabasePage)
        {
            List<ProjectedStudent> projected = await SelectProjected(OrderRoster(scope))
                .ToListAsync(ct)
                .ConfigureAwait(false);
            return new StudentListScopeReadResult(
                projected.Select(ToDto).ToList(),
                projected.Count,
                Page: 1,
                request.PageSize,
                choices);
        }

        IQueryable<Student> paged = ApplySection(scope, request.ClassName);
        if (HasRosterFilter(request))
        {
            paged = ApplyStatus(paged, request.Status);
            return await ReadFilteredPageAsync(context, paged, request, choices, ct).ConfigureAwait(false);
        }

        return await CompletePageAsync(OrderRoster(paged), request, choices, clampPage: true, ct)
            .ConfigureAwait(false);
    }

    private static async Task<StudentListScopeReadResult> ReadFilteredPageAsync(
        Pencil2DbContext context,
        IQueryable<Student> scoped,
        StudentListScopeRead request,
        StudentListChoiceData choices,
        CancellationToken ct)
    {
        string search = (request.Search ?? string.Empty).Trim();
        if (search.Length == 0)
        {
            // Status-only keeps the roster list's name, then id order.
            return await CompletePageAsync(OrderByName(scoped), request, choices, clampPage: false, ct)
                .ConfigureAwait(false);
        }

        string normalizedQuery = LookupNormalizer.Normalize(search);
        // LookupNormalizer also removes Arabic marks. Stream only the missing
        // projections and let the database order and page the combined matches.
        List<int> fallbackIds = [];
        bool postgres = context.Database.IsNpgsql();
        if (!postgres && search.Any(ch => ch > 127 && char.ToUpperInvariant(ch) != char.ToLowerInvariant(ch)))
        {
            // SQLite's test provider folds only ASCII in LIKE.
            var names = scoped.Select(s => new { s.Id, s.Code, s.FullName, s.FamilyName, s.NormalizedFullName });
            await foreach (var row in names.AsAsyncEnumerable().WithCancellation(ct).ConfigureAwait(false))
            {
                if (RosterSearchMatch.IsMatch(row.Code, row.FullName, row.FamilyName,
                    row.NormalizedFullName, search, normalizedQuery))
                {
                    fallbackIds.Add(row.Id);
                }
            }

            return await CompletePageAsync(OrderByName(scoped.Where(s => fallbackIds.Contains(s.Id))),
                request, choices, clampPage: false, ct).ConfigureAwait(false);
        }

        if (normalizedQuery.Length != 0)
        {
            var missing = scoped.Where(s => s.NormalizedFullName == null || s.NormalizedFullName == "");
            if (postgres || await missing.CountAsync(ct).ConfigureAwait(false) != 0)
            {
                await foreach (var row in missing.Select(s => new { s.Id, s.FullName })
                    .AsAsyncEnumerable().WithCancellation(ct).ConfigureAwait(false))
                {
                    if (LookupNormalizer.Normalize(row.FullName)
                        .Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackIds.Add(row.Id);
                    }
                }
            }
        }

        IQueryable<Student> matches = ApplySearch(scoped, search, normalizedQuery,
            fallbackIds, postgres);
        return await CompletePageAsync(OrderByName(matches), request, choices, clampPage: false, ct)
            .ConfigureAwait(false);
    }

    private static async Task<StudentListScopeReadResult> CompletePageAsync(
        IOrderedQueryable<Student> ordered,
        StudentListScopeRead request,
        StudentListChoiceData choices,
        bool clampPage,
        CancellationToken ct)
    {
        int total = await ordered.CountAsync(ct).ConfigureAwait(false);
        int size = Math.Max(1, request.PageSize);
        int requested = request.Page <= 0 ? 1 : request.Page;
        int totalPages = total == 0 ? 1 : (int)Math.Ceiling(total / (double)size);
        int page = clampPage ? Math.Min(requested, totalPages) : requested;
        long start = (long)(page - 1) * size;
        // Skip/Take before the projection so LIMIT applies to the roster query
        // itself. An out-of-range filtered page returns no rows and keeps the
        // requested page number; the unfiltered page still clamps.
        List<ProjectedStudent> rows = start >= total
            ? []
            : await SelectProjected(ordered.Skip((int)start).Take(size)).ToListAsync(ct).ConfigureAwait(false);
        return new StudentListScopeReadResult(
            rows.Select(ToDto).ToList(), total, page, size, choices);
    }

    private static bool HasRosterFilter(StudentListScopeRead request) =>
        (request.Status ?? string.Empty).Trim().Length > 0
        || (request.Search ?? string.Empty).Trim().Length > 0;

    private static IQueryable<Student> ApplyStatus(IQueryable<Student> query, string? statusFilter)
    {
        string code = (statusFilter ?? string.Empty).Trim();
        if (code.Length == 0)
        {
            return query;
        }

        if (!TryParseStatus(code, out StudentStatus status))
        {
            return query.Where(student => false);
        }

        return query.Where(student => student.Status == status);
    }

    private static bool TryParseStatus(string code, out StudentStatus status)
    {
        foreach (StudentStatus candidate in Enum.GetValues<StudentStatus>())
        {
            if (string.Equals(StudentStatusCodes.ToCode(candidate), code, StringComparison.OrdinalIgnoreCase))
            {
                status = candidate;
                return true;
            }
        }

        status = default;
        return false;
    }

    private static IOrderedQueryable<Student> OrderByName(IQueryable<Student> query) =>
        query.OrderBy(student => student.FullName).ThenBy(student => student.Id);

    private static StudentListChoiceData EmptyChoices() =>
        new([], new Dictionary<string, string>(StringComparer.Ordinal));

    private static IQueryable<Student> ApplySection(IQueryable<Student> query, string? className)
    {
        string section = (className ?? string.Empty).Trim();
        if (section.Length == 0)
        {
            return query;
        }

        // Same trim-and-ordinal match as StudentListFiltering.Apply.
        return query.Where(student => student.Section != null && student.Section.Trim() == section);
    }

    private static IOrderedQueryable<Student> OrderRoster(IQueryable<Student> query) =>
        query
            .OrderBy(student => student.Section)
            .ThenBy(student => student.FullName)
            .ThenBy(student => student.Id);

    private static IQueryable<ProjectedStudent> SelectProjected(IQueryable<Student> query) =>
        query.Select(student => new ProjectedStudent(
                student.Id,
                student.Code,
                student.FullName,
                student.FamilyName,
                student.BirthDate,
                student.BirthPlace,
                student.Gender,
                student.Section,
                student.Level,
                student.SchoolName,
                student.SchoolYear,
                student.Status,
                student.RegistrationType,
                student.CycleCode,
                student.UpdatedAt));

    private static async Task<StudentListChoiceData> ReadChoicesAsync(
        Pencil2DbContext context,
        IQueryable<Student> scope,
        StudentListScopeRead request,
        CancellationToken ct)
    {
        List<RawPair> rawPairs = await scope
            .Select(student => new RawPair(student.Section, student.Level))
            .Distinct()
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var pairs = new List<StudentSectionLevel>(rawPairs.Count);
        var seen = new HashSet<StudentSectionLevel>();
        foreach (RawPair raw in rawPairs)
        {
            var pair = new StudentSectionLevel(
                (raw.Section ?? string.Empty).Trim(),
                (raw.Level ?? string.Empty).Trim());
            if (seen.Add(pair))
            {
                pairs.Add(pair);
            }
        }

        Dictionary<string, string> firstLevel = await ReadFirstStoredLevelAsync(context, scope, request, ct)
            .ConfigureAwait(false);
        return new StudentListChoiceData(pairs, firstLevel);
    }

    /// <summary>
    /// One row per section: the first non-empty stored level in section,
    /// full-name, id order. This is the roster map <c>SectionLevelMap</c>
    /// builds by walking that order. SQLite <c>trim</c> removes ASCII spaces;
    /// the in-memory map uses <see cref="string.Trim()"/>. Section codes are
    /// stored without surrounding whitespace, so the two agree for this table.
    /// </summary>
    private static async Task<Dictionary<string, string>> ReadFirstStoredLevelAsync(
        Pencil2DbContext context,
        IQueryable<Student> scope,
        StudentListScopeRead request,
        CancellationToken ct)
    {
        try
        {
            return await ReadFirstStoredLevelWindowAsync(context, request, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The window query is one row per section. If the provider rejects
            // it, walk the same order SectionLevelMap uses. This still reads
            // only section and level, and only rows that have a stored level.
            return await FoldFirstStoredLevelAsync(scope, ct).ConfigureAwait(false);
        }
    }

    private static async Task<Dictionary<string, string>> FoldFirstStoredLevelAsync(
        IQueryable<Student> scope, CancellationToken ct)
    {
        List<RawPair> ordered = await scope
            .Where(student => student.Section != null && student.Level != null && student.Level != "")
            .OrderBy(student => student.Section)
            .ThenBy(student => student.FullName)
            .ThenBy(student => student.Id)
            .Select(student => new RawPair(student.Section, student.Level))
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (RawPair row in ordered)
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

    private static async Task<Dictionary<string, string>> ReadFirstStoredLevelWindowAsync(
        Pencil2DbContext context, StudentListScopeRead request, CancellationToken ct)
    {
        FormattableString sql = $"""
            SELECT section AS "Section", level AS "Level"
            FROM (
                SELECT TRIM(section) AS section,
                       TRIM(level) AS level,
                       ROW_NUMBER() OVER (
                           PARTITION BY TRIM(section)
                           ORDER BY full_name, id) AS rn
                FROM students
                WHERE school_year = {request.SchoolYear}
                  AND cycle_code = {request.CycleCode}
                  AND archived_at IS NULL
                  AND deleted_at IS NULL
                  AND section IS NOT NULL
                  AND TRIM(section) <> ''
                  AND level IS NOT NULL
                  AND TRIM(level) <> ''
            ) ranked
            WHERE rn = 1
            """;
        List<StudentListSectionLevelRow> rows = await context.Database
            .SqlQuery<StudentListSectionLevelRow>(sql)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (StudentListSectionLevelRow row in rows)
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

    private static StudentDto ToDto(ProjectedStudent row) =>
        StudentMapper.ToDto(new Student
        {
            Id = row.Id,
            Code = row.Code,
            FullName = row.FullName,
            FamilyName = row.FamilyName,
            BirthDate = row.BirthDate,
            BirthPlace = row.BirthPlace ?? string.Empty,
            Gender = row.Gender,
            Section = row.Section,
            Level = row.Level ?? string.Empty,
            SchoolName = row.SchoolName ?? string.Empty,
            SchoolYear = row.SchoolYear,
            Status = row.Status,
            RegistrationType = row.RegistrationType ?? string.Empty,
            CycleCode = row.CycleCode,
            UpdatedAt = row.UpdatedAt,
        });

    private sealed record RawPair(string? Section, string? Level);

    private sealed record ProjectedStudent(
        int Id,
        string Code,
        string FullName,
        string? FamilyName,
        DateOnly? BirthDate,
        string? BirthPlace,
        string? Gender,
        string? Section,
        string? Level,
        string? SchoolName,
        string SchoolYear,
        StudentStatus Status,
        string? RegistrationType,
        string CycleCode,
        DateTime UpdatedAt);

}

/// <summary>Materialized by the first-stored-level query. Public so EF can construct it.</summary>
public sealed class StudentListSectionLevelRow
{
    public string? Section { get; set; }
    public string? Level { get; set; }
}
