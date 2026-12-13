using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Levels;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Importer.LookupResolve;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IStudentRepository"/> (students, movements,
/// files). Each operation leases a context from the ambient scope: a short-lived
/// context of its own, or the unit-of-work context when one is active. The global
/// filter excludes soft-deleted rows and the audit interceptor writes audit rows +
/// timestamps.
/// </summary>
public sealed class EfStudentRepository : IStudentRepository
{
    private readonly AmbientDbScope _db;
    private readonly IUnresolvedReferenceSink? _unresolved;

    public EfStudentRepository(
        IDbContextFactory<Pencil2DbContext> factory,
        IUnresolvedReferenceSink? unresolved = null,
        AmbientDbScope? ambient = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _db = ambient ?? new AmbientDbScope(factory);
        _unresolved = unresolved;
    }

    public async Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
        string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<Student> query = context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null);
        int total = await query.CountAsync(ct).ConfigureAwait(false);
        List<Student> rows = await query.OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .Skip(offset).Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
        return (rows, total);
    }

    public async Task<IReadOnlyList<Student>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentDashboardRow>> ListDashboardRowsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        // Keep the roster order: case-insensitive level groups retain their first spelling.
        return await lease.Context.Students.AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .Select(s => new StudentDashboardRow(s.Section, s.Level, s.Status, s.Gender, s.BirthDate))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentHistoricalEnrollment>> ListPriorEnrollmentsByCodesAsync(
        IReadOnlyCollection<string> codes,
        string beforeSchoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codes);
        if (codes.Count == 0)
        {
            return [];
        }

        if (!StudentAge.TryParseStartYear(beforeSchoolYear, out int beforeStartYear))
        {
            throw new ArgumentException("السنة الدراسية غير صالحة.", nameof(beforeSchoolYear));
        }

        string[] distinctCodes = codes.Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var rows = new List<StudentHistoricalEnrollment>();
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        foreach (string[] batch in distinctCodes.Chunk(400))
        {
            List<StudentHistoricalEnrollment> projected = await context.Students
                .AsNoTracking()
                .Where(student => batch.Contains(student.Code)
                    && student.CycleCode == cycleCode
                    && student.Status == StudentStatus.Active)
                .Select(student => new StudentHistoricalEnrollment(
                    student.Code, student.SchoolYear, student.Section, student.Level, student.Status))
                .ToListAsync(ct).ConfigureAwait(false);
            rows.AddRange(projected.Where(row =>
                StudentAge.TryParseStartYear(row.SchoolYear, out int startYear)
                && startYear < beforeStartYear));
        }

        return rows;
    }

    public async Task<IReadOnlyList<Student>> GetActiveCodesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null && s.Status == StudentStatus.Active)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<Student?> GetByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students.AsNoTracking().FirstOrDefaultAsync(
            s => s.Code == code && s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string Code, string Name)>> ListDisplayNamesAsync(
        IReadOnlyCollection<string> codes, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (codes.Count == 0)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        if (context.Database.IsNpgsql())
        {
            string[] normalizedCodes = codes
                .Select(c => c.ToUpperInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            // Npgsql 10.0.4 translates ToUpper() to SQL UPPER(); ToUpperInvariant() throws at translation.
#pragma warning disable CA1304, CA1311
            var names = await context.Students.AsNoTracking()
                .Where(student => student.SchoolYear == schoolYear && student.CycleCode == cycleCode
                    && student.ArchivedAt == null && normalizedCodes.Contains(student.Code.ToUpper()))
#pragma warning restore CA1304, CA1311
                .OrderBy(student => student.Section)
                .ThenBy(student => student.FullName)
                .Select(student => new { student.Code, student.FullName })
                .ToListAsync(ct).ConfigureAwait(false);
            return names.Select(student => (student.Code, student.FullName)).ToArray();
        }

        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            // Match the case-insensitive lookup formerly performed over the whole roster.
            const string codeCollation = "PENCIL2_ORDINAL_IGNORE_CASE";
            var connection = (SqliteConnection)context.Database.GetDbConnection();
            connection.CreateCollation(codeCollation, StringComparer.OrdinalIgnoreCase.Compare);
            var names = await context.Students.AsNoTracking()
                .Where(student => student.SchoolYear == schoolYear && student.CycleCode == cycleCode
                    && student.ArchivedAt == null && codes.Contains(EF.Functions.Collate(student.Code, codeCollation)))
                .OrderBy(student => student.Section)
                .ThenBy(student => student.FullName)
                .Select(student => new { student.Code, student.FullName })
                .ToListAsync(ct).ConfigureAwait(false);
            return names.Select(student => (student.Code, student.FullName)).ToArray();
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    public async Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        if (id <= 0 || id > int.MaxValue)
        {
            return null;
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        int key = (int)id;
        return await context.Students.AsNoTracking().FirstOrDefaultAsync(
            s => s.Id == key && s.CycleCode == cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentRecordYear>> ListRecordYearsByIdsAsync(
        IReadOnlyCollection<long> studentIds, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);
        int[] ids = studentIds
            .Where(id => id > 0 && id <= int.MaxValue)
            .Select(id => (int)id)
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        // AsNoTracking so this guard read does not pin the rows the batch
        // write loads next on the same ambient context.
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<StudentRecordYear> years = new(ids.Length);
        foreach (int[] chunk in ids.Chunk(500))
        {
            var rows = await context.Students
                .AsNoTracking()
                .Where(student => chunk.Contains(student.Id) && student.CycleCode == cycleCode)
                .Select(student => new { student.Id, student.SchoolYear })
                .ToListAsync(ct)
                .ConfigureAwait(false);
            years.AddRange(rows.Select(row => new StudentRecordYear(row.Id, row.SchoolYear)));
        }

        return years;
    }

    public async Task<IReadOnlyList<Student>> SearchAsync(
        string schoolYear, string cycleCode, string name, string className, string code,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<Student> query = context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null);
        bool isNpgsql = context.Database.IsNpgsql();
        string? normalizedPrefix = null;
        if (!string.IsNullOrWhiteSpace(name))
        {
            string normalized = LookupNormalizer.Normalize(name);
            if (normalized.Length == 0)
            {
                normalized = name.Trim();
            }

            string pattern = EscapeLike(normalized) + "%";
            normalizedPrefix = normalized;
            query = isNpgsql
                ? query.Where(s => s.NormalizedFullName == null || s.NormalizedFullName == ""
                    || EF.Functions.ILike(s.NormalizedFullName, pattern, "\\"))
                : query.Where(s => s.NormalizedFullName == null || s.NormalizedFullName == ""
                    || EF.Functions.Like(s.NormalizedFullName, pattern, "\\"));
        }

        if (!string.IsNullOrWhiteSpace(className))
        {
            string section = className.Trim();
            query = query.Where(s => s.Section == section);
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            string pattern = "%" + EscapeLike(code.Trim()) + "%";
            query = isNpgsql
                ? query.Where(s => EF.Functions.ILike(s.Code, pattern, "\\"))
                : query.Where(s => EF.Functions.Like(s.Code, pattern, "\\"));
        }

        List<Student> matches = await query.OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
        if (normalizedPrefix is not null)
        {
            // Old imports can lack the search key. Apply the same normalization without rewriting their history.
            matches.RemoveAll(s => string.IsNullOrEmpty(s.NormalizedFullName)
                && !LookupNormalizer.Normalize(s.FullName).StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase));
        }
        return matches;
    }

    public async Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null)
            .OrderBy(s => s.Code)
            .Select(s => new CodeIndexEntry(s.Id, s.Code) { Status = s.Status })
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
        string schoolYear, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // Live rows only: cleared students must not block a re-import as
        // "already in another cycle". The global filter supplies deleted_at IS NULL.
        List<(string Code, string CycleCode)> rows = await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear)
            .Select(s => new ValueTuple<string, string>(s.Code, s.CycleCode))
            .ToListAsync(ct).ConfigureAwait(false);
        var cyclesByCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string code, string cycle) in rows)
        {
            cyclesByCode[code] = cycle;
        }

        return cyclesByCode;
    }

    public async Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(
        string schoolYear, IReadOnlyCollection<string> studentCodes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(studentCodes);
        string[] codes = studentCodes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (codes.Length == 0)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        await using DbContextLease lease = _db.Lease();
        List<(string Code, string CycleCode)> rows = await lease.Context.Students
            .AsNoTracking()
            .Where(s =>
                s.SchoolYear == schoolYear
                && s.ArchivedAt == null
                && codes.Contains(s.Code))
            .Select(s => new ValueTuple<string, string>(s.Code, s.CycleCode))
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.ToDictionary(pair => pair.Code, pair => pair.CycleCode, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<bool> ExistsInAnyCycleAsync(
        string studentCode, string schoolYear, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AnyAsync(s => s.Code == studentCode && s.SchoolYear == schoolYear, ct).ConfigureAwait(false);
    }

    public async Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .CountAsync(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null)
            .GroupBy(s => s.Gender)
            .Select(g => new ValueTuple<string?, int>(g.Key, g.Count()))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null)
            .GroupBy(s => s.Section)
            .Select(g => new ValueTuple<string?, int>(g.Key, g.Count()))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<(string Section, string Level)> pairs = await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null &&
                s.Section != null && s.Section.Trim() != string.Empty)
            .Select(s => new ValueTuple<string, string>(s.Section!, s.Level))
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return pairs
            .GroupBy(p => p.Section, StringComparer.Ordinal)
            .Select(g => new ValueTuple<string, string?>(
                g.Key,
                g.Select(p => p.Level.Trim())
                    .Where(level => level.Length > 0)
                    .OrderByDescending(level => level, StringComparer.Ordinal)
                    .FirstOrDefault()))
            .OrderBy(r => r.Item1, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        return await context.Students
            .AsNoTracking()
            .Where(s => !string.IsNullOrEmpty(s.SchoolYear))
            .Select(s => s.SchoolYear)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<long> InsertAsync(Student student, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(student);
        StampNormalizedName(student);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? held = await context.Students.FirstOrDefaultAsync(
            row => row.Code == student.Code && row.SchoolYear == student.SchoolYear, ct).ConfigureAwait(false);
        if (held?.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForStudent(held.Id, held.Code, archivedAt);
        }

        context.Students.Add(student);
        await EnsureSectionsAsync(context, [student], student.CycleCode, ct).ConfigureAwait(false);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return student.Id;
    }

    public async Task<BulkUpsertResult> UpsertBulkAsync(
        IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        int applied = 0;
        List<SkippedRow> skipped = new();
        var appliedStudents = new List<Student>(items.Count);
        // M35: one batched SELECT per 500 (code, year) keys instead of one per
        // student. The year filter also keeps a cleared/older-year live row from
        // being mistaken for the row being imported in the current year.
        Dictionary<(string Code, string Year), Student> existingByKey = new();
        foreach ((string Code, string SchoolYear)[] chunk in items
            .Select(r => (r.Student.Code, r.Student.SchoolYear))
            .Distinct()
            .Chunk(500))
        {
            string[] codes = chunk.Select(p => p.Code).Distinct(StringComparer.Ordinal).ToArray();
            string[] years = chunk.Select(p => p.SchoolYear).Distinct(StringComparer.Ordinal).ToArray();
            List<Student> rows = await context.Students
                .Where(s => codes.Contains(s.Code) && years.Contains(s.SchoolYear))
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (Student row in rows)
            {
                existingByKey[(row.Code, row.SchoolYear)] = row;
            }
        }

        foreach (StudentBulkUpsert row in items)
        {
            Student item = row.Student;
            existingByKey.TryGetValue((item.Code, item.SchoolYear), out Student? existing);
            if (existing == null)
            {
                item.CycleCode = cycleCode;
                item.RegistrationType = string.IsNullOrWhiteSpace(item.RegistrationType) ? "new" : item.RegistrationType.Trim();
                StampNormalizedName(item);
                context.Students.Add(item);
                existingByKey[(item.Code, item.SchoolYear)] = item;
                appliedStudents.Add(item);
                applied++;
            }
            else if (!string.Equals(existing.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                skipped.Add(new SkippedRow(item.Code, item.SchoolYear, row.RowNumber));
            }
            else if (existing.ArchivedAt is DateTime archivedAt)
            {
                skipped.Add(new SkippedRow(
                    item.Code, item.SchoolYear, row.RowNumber, RosterArchiveCodes.IdentityConflict, existing.Id, archivedAt));
            }
            else
            {
                existing.FullName = item.FullName;
                StampNormalizedName(existing);
                existing.FamilyName = item.FamilyName;
                existing.BirthDate = item.BirthDate;
                existing.BirthPlace = item.BirthPlace;
                existing.Gender = item.Gender;
                existing.Section = item.Section;
                if (!string.IsNullOrWhiteSpace(item.Level))
                {
                    existing.Level = item.Level;
                }

                if (!string.IsNullOrWhiteSpace(item.SchoolName))
                {
                    existing.SchoolName = item.SchoolName;
                }

                // H10: null = the row did not provide a status, so keep the
                // existing one. An explicit Active may re-activate a dropout.
                if (row.Status is { } status)
                {
                    existing.Status = status;
                }

                if (!string.IsNullOrWhiteSpace(item.RegistrationType))
                {
                    existing.RegistrationType = item.RegistrationType.Trim();
                }
                else if (string.IsNullOrWhiteSpace(existing.RegistrationType))
                {
                    existing.RegistrationType = "new";
                }

                appliedStudents.Add(existing);
                applied++;
            }
        }

        await EnsureSectionsAsync(context, appliedStudents, cycleCode, ct).ConfigureAwait(false);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return new BulkUpsertResult(applied, skipped);
    }

    /// <summary>
    /// students (section, cycle, year) is an FK to sections: create any missing
    /// section rows (and restore soft-deleted ones) so imported students can be saved.
    /// sections.level_code is NOT NULL (FK to education_levels): it is resolved from the
    /// section prefix, then the level label, else a custom level row is created.
    /// </summary>
    private static async Task EnsureSectionsAsync(
        Pencil2DbContext context, IEnumerable<Student> students, string cycleCode, CancellationToken ct)
    {
        List<IGrouping<(string Section, string Year), Student>> groups = students
            .Where(s => !string.IsNullOrWhiteSpace(s.Section) && !string.IsNullOrWhiteSpace(s.SchoolYear))
            .GroupBy(s => (Section: s.Section!.Trim(), Year: s.SchoolYear))
            .ToList();
        if (groups.Count == 0)
        {
            return;
        }

        HashSet<string> years = groups.Select(g => g.Key.Year).ToHashSet(StringComparer.Ordinal);
        List<Section> existing = await context.Sections.IgnoreQueryFilters()
            .Where(s => s.CycleCode == cycleCode && years.Contains(s.SchoolYear))
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<(string, string), Section> byKey = existing
            .ToDictionary(s => (s.SectionCode, s.SchoolYear));
        List<EducationLevel> levels = await context.EducationLevels.IgnoreQueryFilters()
            .Where(l => l.CycleCode == cycleCode && !l.IsWildcard)
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<string, EducationLevel> levelsByCode = levels
            .GroupBy(l => l.LevelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        foreach (IGrouping<(string Section, string Year), Student> group in groups)
        {
            if (byKey.TryGetValue((group.Key.Section, group.Key.Year), out Section? found))
            {
                if (found.DeletedAt.HasValue)
                {
                    found.DeletedAt = null;
                    found.IsActive = true;
                }

                if (QualifiantLevels.IsCoarseLevelCode(found.LevelCode) && HasSpecificStudentLevel(group))
                {
                    found.LevelCode = ResolveLevel(
                        context, levels, levelsByCode, cycleCode, group.Key.Section, group);
                }

                continue;
            }

            string levelCode = ResolveLevel(context, levels, levelsByCode, cycleCode, group.Key.Section, group);

            context.Sections.Add(new Section
            {
                SectionCode = group.Key.Section,
                RawName = group.Key.Section,
                NormalizedName = LookupNormalizer.Normalize(group.Key.Section),
                CycleCode = cycleCode,
                LevelCode = levelCode,
                SchoolYear = group.Key.Year,
                IsActive = true,
                NormalizerVersion = LookupNormalizer.Version,
            });
        }
    }

    private static bool HasSpecificStudentLevel(IEnumerable<Student> sectionStudents) =>
        sectionStudents.Any(s =>
            !string.IsNullOrWhiteSpace(s.Level)
            && !QualifiantLevels.IsCoarseLevelLabel(s.Level));

    private static string ResolveLevel(
        Pencil2DbContext context,
        List<EducationLevel> levels,
        Dictionary<string, EducationLevel> levelsByCode,
        string cycleCode,
        string section,
        IEnumerable<Student> sectionStudents)
    {
        string prefix = System.Text.RegularExpressions.Regex
            .Replace(section.ToUpperInvariant(), @"[-_\s]?\d+$", string.Empty).Trim();
        if (prefix.Length == 0 || prefix == "*")
        {
            prefix = section.ToUpperInvariant();
        }

        string label = sectionStudents
            .Select(s => s.Level?.Trim() ?? string.Empty)
            .FirstOrDefault(level => level.Length > 0) ?? string.Empty;

        EducationLevel? match = levelsByCode.GetValueOrDefault(prefix)
            ?? levelsByCode.GetValueOrDefault(section);
        if (match is null && label.Length > 0 && !QualifiantLevels.IsCoarseLevelLabel(label))
        {
            match = levels.FirstOrDefault(l => string.Equals(l.LabelAr, label, StringComparison.Ordinal));
        }

        if (match is null)
        {
            bool hasSpecificTrack = QualifiantLevels.TryMatchSpecificTrack(section, out _, out string trackName);
            string resolvedLabel = label.Length > 0 && !QualifiantLevels.IsCoarseLevelLabel(label)
                ? label
                : hasSpecificTrack ? trackName : label.Length > 0 ? label : prefix;
            match = new EducationLevel
            {
                LevelCode = prefix,
                CycleCode = cycleCode,
                LabelAr = resolvedLabel,
                SortOrder = 99,
                IsActive = true,
                Source = Domain.Grading.RuleSource.Custom,
            };
            context.EducationLevels.Add(match);
            levels.Add(match);
            levelsByCode[prefix] = match;
        }
        else if (match.DeletedAt.HasValue)
        {
            match.DeletedAt = null;
        }

        return match.LevelCode;
    }

    public Task<int> UpdateFieldsAsync(
        long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
        CancellationToken ct = default) =>
        UpdateFieldsAsync(id, cycleCode, fields, null, ct);

    public async Task<int> UpdateFieldsAsync(
        long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
        DateTime? expectedUpdatedAt,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? student = await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
        if (student == null)
        {
            return 0;
        }

        ThrowIfArchived(student);
        foreach (KeyValuePair<string, object?> field in fields)
        {
            ApplyField(student, field.Key, field.Value);
        }

        if (TouchesFullName(fields))
        {
            StampNormalizedName(student);
        }

        // M28: a section edit must create/restore the sections row before the
        // UPDATE hits the FK, otherwise SaveChanges throws DbUpdateException.
        await EnsureSectionsAsync(context, [student], cycleCode, ct).ConfigureAwait(false);

        if (expectedUpdatedAt.HasValue)
        {
            context.Entry(student).Property(s => s.UpdatedAt).OriginalValue = expectedUpdatedAt.Value;
        }

        try
        {
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
            return 1;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new BusinessRuleException("تم تعديل بيانات التلميذ في جلسة أخرى", "CONCURRENT_CHANGE", ex);
        }
    }

    public async Task<IReadOnlyList<Student>> ListEnrollmentsByCodeAsync(
        string code, string cycleCode, CancellationToken ct = default)
    {
        using DbContextLease lease = _db.Lease();
        return await lease.Context.Students.AsNoTracking()
            .Where(student => student.Code == code && student.CycleCode == cycleCode)
            .OrderByDescending(student => student.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? student = await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
        if (student == null)
        {
            return 0;
        }

        await SoftDeleteCascadeAsync(context, [student], ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<Student> students = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToListAsync(ct).ConfigureAwait(false);
        await SoftDeleteCascadeAsync(context, students, ct).ConfigureAwait(false);
        var transfers = await context.StudentTransfers.Where(t => t.SchoolYear == schoolYear && t.CycleCode == cycleCode)
            .ToListAsync(ct).ConfigureAwait(false);
        if (transfers.Count > 0)
        {
            int[] transferIds = transfers.Select(transfer => transfer.Id).ToArray();
            var letters = await context.SchoolFileLetters.Where(letter => transferIds.Contains(letter.TransferId))
                .ToListAsync(ct).ConfigureAwait(false);
            context.SchoolFileLetters.RemoveRange(letters);
            context.StudentTransfers.RemoveRange(transfers);
            await context.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        return students.Count;
    }

    /// <summary>
    /// One soft-delete cascade for a single student and a year clear: dependent
    /// files, movements, absences and letters go with the student, then the pending
    /// worklist rows are withdrawn in one set-based update.
    /// </summary>
    private async Task SoftDeleteCascadeAsync(
        Pencil2DbContext context, List<Student> students, CancellationToken ct)
    {
        if (students.Count == 0)
        {
            return;
        }

        List<int> ids = students.Select(s => s.Id).ToList();
        HashSet<string> codes = students.Select(s => s.Code).ToHashSet(StringComparer.Ordinal);
        HashSet<string> years = students.Select(s => s.SchoolYear).ToHashSet(StringComparer.Ordinal);
        List<StudentFile> files = await context.StudentFiles
            .Where(f => ids.Contains(f.StudentId)).ToListAsync(ct).ConfigureAwait(false);
        List<StudentMovement> movements = await context.StudentMovements
            .Where(m => ids.Contains(m.StudentId)).ToListAsync(ct).ConfigureAwait(false);
        int[] movementIds = movements.Select(m => m.Id).ToArray();
        var transfers = await context.StudentTransfers.Where(t => t.MovementId.HasValue && movementIds.Contains(t.MovementId.Value))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (StudentTransfer transfer in transfers)
        {
            transfer.MovementId = null;
        }
        List<Domain.Absences.Absence> absences = await context.Absences
            .Where(a => years.Contains(a.SchoolYear) && codes.Contains(a.StudentCode))
            .ToListAsync(ct).ConfigureAwait(false);
        List<Domain.Absences.AbsenceDay> absenceDays = await context.AbsenceDays
            .Where(a => years.Contains(a.SchoolYear) && codes.Contains(a.StudentCode))
            .ToListAsync(ct).ConfigureAwait(false);
        List<Domain.Absences.CorrespondenceLetter> letters = await context.CorrespondenceLetters
            .Where(l => years.Contains(l.SchoolYear) && l.StudentCode != null && codes.Contains(l.StudentCode))
            .ToListAsync(ct).ConfigureAwait(false);
        var profiles = await context.StudentProfileData.Where(x => ids.Contains(x.StudentId)).ToListAsync(ct).ConfigureAwait(false);
        var snapshots = await context.StudentRiskSnapshots.Where(x => ids.Contains(x.StudentId)).ToListAsync(ct).ConfigureAwait(false);
        context.StudentProfileData.RemoveRange(profiles);
        context.StudentRiskSnapshots.RemoveRange(snapshots);
        context.StudentFiles.RemoveRange(files);
        context.StudentMovements.RemoveRange(movements);
        context.Absences.RemoveRange(absences);
        context.AbsenceDays.RemoveRange(absenceDays);
        context.CorrespondenceLetters.RemoveRange(letters);
        context.Students.RemoveRange(students);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        if (_unresolved is not null)
        {
            await _unresolved.WithdrawForOwnersAsync(
                "students", students.Select(s => (long)s.Id).ToList(), ct).ConfigureAwait(false);
        }
    }

    public async Task<StudentsByStatusResult> GetByStatusAsync(
        string schoolYear, string cycleCode, string status, string section, string searchTerm,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        IQueryable<Student> baseQuery = context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.ArchivedAt == null);

        // M36: let SQLite count the summary and return only the filtered page
        // instead of materializing every student and filtering in memory.
        var counts = await baseQuery
            .GroupBy(s => s.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        StudentStatus[] nonActive =
        [
            StudentStatus.Dropout, StudentStatus.Expelled,
            StudentStatus.NotEnrolled, StudentStatus.TransferredIn,
        ];
        StatusSummary summary = new(
            counts.Where(c => nonActive.Contains(c.Status)).Sum(c => c.Count),
            counts.FirstOrDefault(c => c.Status == StudentStatus.Dropout)?.Count ?? 0,
            counts.FirstOrDefault(c => c.Status == StudentStatus.Expelled)?.Count ?? 0,
            counts.FirstOrDefault(c => c.Status == StudentStatus.NotEnrolled)?.Count ?? 0,
            counts.FirstOrDefault(c => c.Status == StudentStatus.TransferredIn)?.Count ?? 0,
            counts.Sum(c => c.Count));

        IQueryable<Student> filtered = baseQuery.Where(s => nonActive.Contains(s.Status));
        string statusFilter = status.Trim();
        if (statusFilter.Length > 0 && StudentStatusCodes.NonActive.Contains(statusFilter))
        {
            StudentStatus wanted = StudentStatusCodes.Parse(statusFilter);
            filtered = filtered.Where(s => s.Status == wanted);
        }

        if (!string.IsNullOrWhiteSpace(section))
        {
            filtered = filtered.Where(s => s.Section == section);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            string pattern = "%" + EscapeLike(searchTerm.Trim()) + "%";
            filtered = context.Database.IsNpgsql()
                ? filtered.Where(s =>
                    EF.Functions.ILike(s.FullName, pattern, "\\") ||
                    EF.Functions.ILike(s.Code, pattern, "\\"))
                : filtered.Where(s =>
                    EF.Functions.Like(s.FullName, pattern, "\\") ||
                    EF.Functions.Like(s.Code, pattern, "\\"));
        }

        List<Student> rows = await filtered
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<int, StudentMovement> latest = await LatestEvidenceAsync(context, rows, ct).ConfigureAwait(false);
        List<StudentWithStatus> dtos = rows.Select(s =>
        {
            latest.TryGetValue(s.Id, out StudentMovement? movement);
            return new StudentWithStatus(
                StudentMapper.ToDto(s),
                movement?.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                movement?.Notes);
        }).ToList();
        return new StudentsByStatusResult(dtos, summary);
    }

    public async Task<int> UpdateStatusBulkAsync(
        IReadOnlyList<(long StudentId, string Status)> items, string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // M35: one batched SELECT (per 500 ids) instead of one per item.
        HashSet<int> ids = items
            .Where(i => i.StudentId > 0 && i.StudentId <= int.MaxValue)
            .Select(i => (int)i.StudentId)
            .ToHashSet();
        Dictionary<int, Student> studentsById = new();
        foreach (int[] chunk in ids.Chunk(500))
        {
            List<Student> rows = await context.Students
                .Where(s => chunk.Contains(s.Id) && s.CycleCode == cycleCode)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (Student row in rows)
            {
                studentsById[row.Id] = row;
            }
        }

        if (studentsById.Values.FirstOrDefault(student => student.ArchivedAt != null) is Student archived)
        {
            ThrowIfArchived(archived);
        }

        int updated = 0;
        foreach ((long StudentId, string Status) item in items)
        {
            if (item.StudentId <= 0 || item.StudentId > int.MaxValue || !StudentStatusCodes.IsValid(item.Status))
            {
                continue;
            }

            if (!studentsById.TryGetValue((int)item.StudentId, out Student? student))
            {
                continue;
            }

            student.Status = StudentStatusCodes.Parse(item.Status);
            updated++;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<StudentMovement> movements = await context.StudentMovements
            .AsNoTracking()
            .Where(m => m.SchoolYear == schoolYear && m.CycleCode == cycleCode)
            .OrderByDescending(m => m.MovementDate).ThenByDescending(m => m.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<int, Student> students = await context.Students
            .AsNoTracking()
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToDictionaryAsync(s => s.Id, ct).ConfigureAwait(false);
        return movements.Select(m =>
        {
            students.TryGetValue(m.StudentId, out Student? s);
            return new StudentMovementRow(
                m.Id, m.StudentId, s?.Code, s?.FullName,
                MovementTypeCodes.ToCode(m.MovementType), m.FromSection, m.ToSection,
                m.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), m.Notes, m.SchoolYear)
            {
                CurrentSection = s?.Section,
                Level = s?.Level,
            };
        }).ToList();
    }

    public async Task<MovementStats> GetMovementStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        List<MovementType> types = await context.StudentMovements
            .AsNoTracking()
            .Where(m => m.SchoolYear == schoolYear && m.CycleCode == cycleCode)
            .Select(m => m.MovementType)
            .ToListAsync(ct).ConfigureAwait(false);
        return new MovementStats(
            types.Count(t => t == MovementType.Arrival),
            types.Count(t => t == MovementType.Departure),
            types.Count(t => t == MovementType.Internal),
            types.Count(t => t == MovementType.Dropout));
    }

    public async Task AcquireStudentMovementLockAsync(
        long studentId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        await PostgresAdvisoryLocks.AcquireStudentRecordLockAsync(
            context, studentId, schoolYear, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentMovement>> ListMovementsByStudentAsync(
        long studentId, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        if (studentId <= 0 || studentId > int.MaxValue)
        {
            return [];
        }

        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        int id = (int)studentId;
        return await context.StudentMovements
            .AsNoTracking()
            .Where(m => m.StudentId == id && m.SchoolYear == schoolYear && m.CycleCode == cycleCode)
            .OrderBy(m => m.MovementDate).ThenBy(m => m.Id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task InsertMovementAsync(
        StudentMovement movement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(movement);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? owner = await context.Students.FirstOrDefaultAsync(
            student => student.Id == movement.StudentId && student.SchoolYear == movement.SchoolYear, ct).ConfigureAwait(false);
        if (owner is not null)
        {
            ThrowIfArchived(owner);
        }

        context.StudentMovements.Add(movement);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<int> UpdateSectionAsync(
        long id, string cycleCode, string section, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? student = await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
        if (student is null)
        {
            return 0;
        }

        ThrowIfArchived(student);
        student.Section = section;
        // M28: the target section may not exist yet; create it before the FK check.
        await EnsureSectionsAsync(context, [student], student.CycleCode, ct).ConfigureAwait(false);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<int> UpdateStatusAsync(
        long id, string cycleCode, StudentStatus status, CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        Student? student = await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
        if (student is null)
        {
            return 0;
        }

        ThrowIfArchived(student);
        student.Status = status;
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        // Step 4: single LEFT JOIN query instead of the O(students x files)
        // in-memory join (two full scans + per-student scan). Same filters,
        // same ordering, same docs-map semantics; grouping stays in memory
        // over one round trip.
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        var flat = await (
            from s in context.Students.AsNoTracking().Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            join f in context.StudentFiles.AsNoTracking().Where(f => f.SchoolYear == schoolYear && f.CycleCode == cycleCode)
                on s.Id equals f.StudentId into files
            orderby s.Section, s.FullName
            select new { Student = s, Files = files })
            .ToListAsync(ct).ConfigureAwait(false);
        return flat
            .OrderBy(x => x.Student.Section, StringComparer.Ordinal)
            .ThenBy(x => x.Student.FullName, StringComparer.Ordinal)
            .Select(x =>
            {
                Dictionary<string, bool> docs = x.Files
                    .ToDictionary(f => f.DocKey, f => f.IsPresent, StringComparer.Ordinal);
                return new StudentFileRow(StudentMapper.ToDto(x.Student), docs, docs.Values.Count(p => p));
            }).ToList();
    }

    public async Task SetDocumentStatusAsync(
        string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
        CancellationToken ct = default)
    {
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        // --- STEP3-CYCLE-WHERE-BEGIN (owned by Step 3; keep at merge) ---
        Student? student = await context.Students.FirstOrDefaultAsync(
            s => s.Code == studentCode && s.SchoolYear == schoolYear && s.CycleCode == cycleCode,
            ct).ConfigureAwait(false);
        if (student == null)
        {
            bool existsInAnotherCycle = await context.Students.AnyAsync(
                s => s.Code == studentCode && s.SchoolYear == schoolYear, ct).ConfigureAwait(false);
            if (existsInAnotherCycle)
            {
                throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
            }

            throw new StudentValidationException($"لا يوجد تلميذ بالرمز {studentCode}.");
        }
        // --- STEP3-CYCLE-WHERE-END ---

        StudentFile? row = await context.StudentFiles.FirstOrDefaultAsync(
            f => f.StudentId == student.Id && f.DocKey == docKey && f.SchoolYear == schoolYear, ct)
            .ConfigureAwait(false);
        if (row == null)
        {
            context.StudentFiles.Add(new StudentFile
            {
                StudentId = student.Id,
                DocKey = docKey,
                IsPresent = isPresent,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
            });
        }
        else
        {
            row.IsPresent = isPresent;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<FilesBulkResult> UpsertFilesBulkAsync(
        IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        await using DbContextLease lease = _db.Lease();
        Pencil2DbContext context = lease.Context;
        int applied = 0;
        List<SkippedRow> skipped = new();
        // M35: batch students by code and files by student id (two SELECTs)
        // instead of two queries per item.
        Dictionary<(string Code, string Year), Student> studentsByKey = new();
        foreach (string[] chunk in items.Select(i => i.StudentCode).Distinct(StringComparer.Ordinal).Chunk(500))
        {
            List<Student> rows = await context.Students
                .Where(s => chunk.Contains(s.Code)).ToListAsync(ct).ConfigureAwait(false);
            foreach (Student row in rows)
            {
                studentsByKey[(row.Code, row.SchoolYear)] = row;
            }
        }

        HashSet<int> studentIds = studentsByKey.Values.Select(s => s.Id).ToHashSet();
        Dictionary<(int StudentId, string DocKey, string Year), StudentFile> filesByKey = new();
        foreach (int[] chunk in studentIds.Chunk(500))
        {
            List<StudentFile> rows = await context.StudentFiles
                .Where(f => chunk.Contains(f.StudentId)).ToListAsync(ct).ConfigureAwait(false);
            foreach (StudentFile row in rows)
            {
                filesByKey[(row.StudentId, row.DocKey, row.SchoolYear)] = row;
            }
        }

        foreach (FileUpsertItem item in items)
        {
            if (!studentsByKey.TryGetValue((item.StudentCode, item.SchoolYear), out Student? student))
            {
                throw new StudentValidationException($"لا يوجد تلميذ بالرمز {item.StudentCode}.");
            }

            if (!string.Equals(student.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                skipped.Add(new SkippedRow(item.StudentCode, item.SchoolYear));
                continue;
            }

            if (!filesByKey.TryGetValue((student.Id, item.DocKey, item.SchoolYear), out StudentFile? row))
            {
                row = new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = item.DocKey,
                    IsPresent = item.IsPresent,
                    SchoolYear = item.SchoolYear,
                    CycleCode = cycleCode,
                };
                context.StudentFiles.Add(row);
                filesByKey[(student.Id, item.DocKey, item.SchoolYear)] = row;
            }
            else
            {
                row.IsPresent = item.IsPresent;
            }

            applied++;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return new FilesBulkResult(applied, skipped);
    }

    private static async Task<Dictionary<int, StudentMovement>> LatestEvidenceAsync(
        Pencil2DbContext context, List<Student> rows, CancellationToken ct)
    {
        List<int> ids = rows.Select(s => s.Id).ToList();
        List<StudentMovement> movements = await context.StudentMovements
            .AsNoTracking()
            .Where(m => ids.Contains(m.StudentId))
            .ToListAsync(ct).ConfigureAwait(false);
        return movements
            .Where(m => MovementTypeCodes.StatusEvidence.Contains(MovementTypeCodes.ToCode(m.MovementType)))
            .GroupBy(m => m.StudentId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id).First());
    }

    private static async Task<Student?> ByIdAsync(Pencil2DbContext context, long id, string cycleCode, CancellationToken ct)
    {
        if (id <= 0 || id > int.MaxValue)
        {
            return null;
        }

        int key = (int)id;
        return await context.Students.FirstOrDefaultAsync(
            s => s.Id == key && s.CycleCode == cycleCode, ct).ConfigureAwait(false);
    }

    private static void ApplyField(Student student, string key, object? value)
    {
        switch (key.Trim())
        {
            case "code":
                if (value is string code && !string.IsNullOrWhiteSpace(code))
                {
                    student.Code = code.Trim();
                }

                break;
            case "full_name":
                if (value is string fullName)
                {
                    student.FullName = fullName;
                }

                break;
            case "family_name":
                student.FamilyName = value as string;
                break;
            case "birth_date":
                if (value is DateOnly direct)
                {
                    student.BirthDate = direct;
                }
                else if (value is string birth && DateOnly.TryParseExact(
                    birth, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
                {
                    student.BirthDate = date;
                }

                break;
            case "birth_place":
                if (value is string birthPlace)
                {
                    student.BirthPlace = birthPlace;
                }

                break;
            case "gender":
                student.Gender = value as string;
                break;
            case "section":
                student.Section = value as string;
                break;
            case "level":
                if (value is string level)
                {
                    student.Level = level;
                }

                break;
            case "school_name":
                if (value is string schoolName)
                {
                    student.SchoolName = schoolName;
                }

                break;
            case "status":
                if (value is string status && StudentStatusCodes.IsValid(status))
                {
                    student.Status = StudentStatusCodes.Parse(status);
                }

                break;
            case "registration_type":
                if (value is string registrationType)
                {
                    student.RegistrationType = registrationType;
                }

                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Escapes LIKE metacharacters for SQLite with the single backslash escape
    /// character: <c>\</c> first, then <c>%</c> and <c>_</c>. Callers must pass
    /// <c>"\\"</c> to <see cref="EF.Functions.Like"/> for the clause to apply.
    /// </summary>
    private static void ThrowIfArchived(Student student)
    {
        if (student.ArchivedAt is DateTime archivedAt)
        {
            throw RosterArchiveException.ForStudent(student.Id, student.Code, archivedAt);
        }
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static void StampNormalizedName(Student student)
    {
        student.NormalizedFullName = LookupNormalizer.Normalize(student.FullName);
        student.NormalizerVersion = LookupNormalizer.Version;
    }

    private static bool TouchesFullName(IReadOnlyDictionary<string, object?> fields)
    {
        foreach (string key in fields.Keys)
        {
            if (string.Equals(key.Trim(), "full_name", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
