using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Infrastructure.Repositories;

/// <summary>
/// EF implementation of <see cref="IStudentRepository"/> (students, movements,
/// files). Short-lived contexts per operation; the global filter excludes
/// soft-deleted rows and the audit interceptor writes audit rows + timestamps.
/// </summary>
public sealed class EfStudentRepository : IStudentRepository
{
    private readonly IDbContextFactory<Pencil2DbContext> _factory;

    public EfStudentRepository(IDbContextFactory<Pencil2DbContext> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _factory = factory;
    }

    public async Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(
        string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        IQueryable<Student> query = context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode);
        int total = await query.CountAsync(ct).ConfigureAwait(false);
        List<Student> rows = await query.OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .Skip(offset).Take(pageSize)
            .ToListAsync(ct).ConfigureAwait(false);
        return (rows, total);
    }

    public async Task<IReadOnlyList<Student>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Student>> GetActiveCodesAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Status == StudentStatus.Active)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<Student?> GetByCodeAsync(
        string code, string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students.FirstOrDefaultAsync(
            s => s.Code == code && s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Student>> SearchAsync(
        string schoolYear, string cycleCode, string name, string className, string code,
        CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        IQueryable<Student> query = context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode);
        if (!string.IsNullOrWhiteSpace(name))
        {
            string pattern = "%" + EscapeLike(name.Trim()) + "%";
            query = query.Where(s =>
                EF.Functions.Like(s.FullName, pattern) ||
                (s.FamilyName != null && EF.Functions.Like(s.FamilyName, pattern)) ||
                EF.Functions.Like(s.Code, pattern));
        }

        if (!string.IsNullOrWhiteSpace(className))
        {
            string section = className.Trim();
            query = query.Where(s => s.Section == section);
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            string pattern = "%" + EscapeLike(code.Trim()) + "%";
            query = query.Where(s => EF.Functions.Like(s.Code, pattern));
        }

        return await query.OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .OrderBy(s => s.Code)
            .Select(s => new CodeIndexEntry(s.Id, s.Code))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlySet<string>> ListCodesAnyCycleAsync(string schoolYear, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<string> codes = await context.Students.IgnoreQueryFilters()
            .Where(s => s.SchoolYear == schoolYear)
            .Select(s => s.Code)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        return new HashSet<string>(codes, StringComparer.Ordinal);
    }

    public async Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .CountAsync(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .GroupBy(s => s.Gender)
            .Select(g => new ValueTuple<string?, int>(g.Key, g.Count()))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .GroupBy(s => s.Section)
            .Select(g => new ValueTuple<string?, int>(g.Key, g.Count()))
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<(string Section, string Level)> pairs = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode &&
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
        using Pencil2DbContext context = _factory.CreateDbContext();
        return await context.Students
            .Where(s => !string.IsNullOrEmpty(s.SchoolYear))
            .Select(s => s.SchoolYear)
            .Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<long> InsertAsync(Student student, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(student);
        using Pencil2DbContext context = _factory.CreateDbContext();
        context.Students.Add(student);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return student.Id;
    }

    public async Task<BulkUpsertResult> UpsertBulkAsync(
        IReadOnlyList<Student> students, string cycleCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(students);
        using Pencil2DbContext context = _factory.CreateDbContext();
        int applied = 0;
        List<SkippedRow> skipped = new();
        foreach (Student item in students)
        {
            Student? existing = await context.Students.FirstOrDefaultAsync(
                s => s.Code == item.Code && s.SchoolYear == item.SchoolYear, ct).ConfigureAwait(false);
            if (existing == null)
            {
                item.CycleCode = cycleCode;
                context.Students.Add(item);
                applied++;
            }
            else if (!string.Equals(existing.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                skipped.Add(new SkippedRow(item.Code, item.SchoolYear));
            }
            else
            {
                existing.FullName = item.FullName;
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

                if (item.Status != StudentStatus.Active || existing.Status == StudentStatus.Active)
                {
                    existing.Status = item.Status;
                }

                existing.RegistrationType = item.RegistrationType;
                applied++;
            }
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return new BulkUpsertResult(applied, skipped);
    }

    public async Task<int> UpdateFieldsAsync(
        long id, string cycleCode, IReadOnlyDictionary<string, object?> fields,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fields);
        using Pencil2DbContext context = _factory.CreateDbContext();
        Student? student = await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
        if (student == null)
        {
            return 0;
        }

        foreach (KeyValuePair<string, object?> field in fields)
        {
            ApplyField(student, field.Key, field.Value);
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        Student? student = await ByIdAsync(context, id, cycleCode, ct).ConfigureAwait(false);
        if (student == null)
        {
            return 0;
        }

        context.Students.Remove(student);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return 1;
    }

    public async Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<Student> students = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToListAsync(ct).ConfigureAwait(false);
        List<int> ids = students.Select(s => s.Id).ToList();
        List<string> codes = students.Select(s => s.Code).ToList();
        List<StudentFile> files = await context.StudentFiles
            .Where(f => ids.Contains(f.StudentId)).ToListAsync(ct).ConfigureAwait(false);
        List<StudentMovement> movements = await context.StudentMovements
            .Where(m => ids.Contains(m.StudentId)).ToListAsync(ct).ConfigureAwait(false);
        List<Domain.Absences.Absence> absences = await context.Absences
            .Where(a => a.SchoolYear == schoolYear && codes.Contains(a.StudentCode)).ToListAsync(ct).ConfigureAwait(false);
        List<Domain.Absences.CorrespondenceLetter> letters = await context.CorrespondenceLetters
            .Where(l => l.SchoolYear == schoolYear && l.StudentCode != null && codes.Contains(l.StudentCode))
            .ToListAsync(ct).ConfigureAwait(false);
        context.StudentFiles.RemoveRange(files);
        context.StudentMovements.RemoveRange(movements);
        context.Absences.RemoveRange(absences);
        context.CorrespondenceLetters.RemoveRange(letters);
        context.Students.RemoveRange(students);
        await context.SaveChangesAsync(ct).ConfigureAwait(false);
        return students.Count;
    }

    public async Task<StudentsByStatusResult> GetByStatusAsync(
        string schoolYear, string cycleCode, string status, string section, string searchTerm,
        CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<Student> all = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
        StatusSummary summary = Summarize(all);
        IEnumerable<Student> filtered = all.Where(IsNonActive);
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
            filtered = filtered.Where(s =>
                s.FullName.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                s.Code.Contains(searchTerm, StringComparison.OrdinalIgnoreCase));
        }

        List<Student> rows = filtered.ToList();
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
        using Pencil2DbContext context = _factory.CreateDbContext();
        int updated = 0;
        foreach ((long StudentId, string Status) item in items)
        {
            if (item.StudentId <= 0 || item.StudentId > int.MaxValue || !StudentStatusCodes.IsValid(item.Status))
            {
                continue;
            }

            Student? student = await ByIdAsync(context, item.StudentId, cycleCode, ct).ConfigureAwait(false);
            if (student == null)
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
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<StudentMovement> movements = await context.StudentMovements
            .Where(m => m.SchoolYear == schoolYear && m.CycleCode == cycleCode)
            .OrderByDescending(m => m.MovementDate).ThenByDescending(m => m.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        Dictionary<int, Student> students = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .ToDictionaryAsync(s => s.Id, ct).ConfigureAwait(false);
        return movements.Select(m =>
        {
            students.TryGetValue(m.StudentId, out Student? s);
            return new StudentMovementRow(
                m.Id, m.StudentId, s?.Code, s?.FullName,
                MovementTypeCodes.ToCode(m.MovementType), m.FromSection, m.ToSection,
                m.MovementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), m.Notes, m.SchoolYear);
        }).ToList();
    }

    public async Task<MovementStats> GetMovementStatsAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<MovementType> types = await context.StudentMovements
            .Where(m => m.SchoolYear == schoolYear && m.CycleCode == cycleCode)
            .Select(m => m.MovementType)
            .ToListAsync(ct).ConfigureAwait(false);
        return new MovementStats(
            types.Count(t => t == MovementType.Arrival),
            types.Count(t => t == MovementType.Departure),
            types.Count(t => t == MovementType.Internal),
            types.Count(t => t == MovementType.Dropout));
    }

    public async Task AddMovementAsync(
        StudentMovement movement, string studentCode, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(movement);
        string requestedCycle = movement.CycleCode;
        using Pencil2DbContext context = _factory.CreateDbContext();
        Student? student = await context.Students.FirstOrDefaultAsync(
            s => s.Code == studentCode && s.SchoolYear == movement.SchoolYear, ct).ConfigureAwait(false);
        if (student == null)
        {
            throw new StudentValidationException($"Unknown student code: {studentCode}");
        }

        if (!string.Equals(student.CycleCode, requestedCycle, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Movement write for a foreign-cycle student.");
        }

        movement.StudentId = student.Id;
        movement.CycleCode = student.CycleCode;
        context.StudentMovements.Add(movement);
        if (movement.MovementType == MovementType.Internal && movement.ToSection != null)
        {
            student.Section = movement.ToSection;
        }
        else if (movement.MovementType is MovementType.Departure or MovementType.Dropout)
        {
            student.Status = StudentStatus.Inactive;
        }
        else if (movement.MovementType == MovementType.Arrival)
        {
            student.Status = StudentStatus.Active;
        }

        await context.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        List<Student> students = await context.Students
            .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
            .OrderBy(s => s.Section).ThenBy(s => s.FullName)
            .ToListAsync(ct).ConfigureAwait(false);
        List<StudentFile> files = await context.StudentFiles
            .Where(f => f.SchoolYear == schoolYear && f.CycleCode == cycleCode)
            .ToListAsync(ct).ConfigureAwait(false);
        return students.Select(s =>
        {
            Dictionary<string, bool> docs = files
                .Where(f => f.StudentId == s.Id)
                .ToDictionary(f => f.DocKey, f => f.IsPresent, StringComparer.Ordinal);
            return new StudentFileRow(StudentMapper.ToDto(s), docs, docs.Values.Count(p => p));
        }).ToList();
    }

    public async Task SetDocumentStatusAsync(
        string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent,
        CancellationToken ct = default)
    {
        using Pencil2DbContext context = _factory.CreateDbContext();
        Student? student = await context.Students.FirstOrDefaultAsync(
            s => s.Code == studentCode && s.SchoolYear == schoolYear, ct).ConfigureAwait(false);
        if (student == null)
        {
            throw new StudentValidationException($"Unknown student code: {studentCode}");
        }

        if (!string.Equals(student.CycleCode, cycleCode, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("Document write for a foreign-cycle student.");
        }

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
        using Pencil2DbContext context = _factory.CreateDbContext();
        int applied = 0;
        List<SkippedRow> skipped = new();
        foreach (FileUpsertItem item in items)
        {
            Student? student = await context.Students.FirstOrDefaultAsync(
                s => s.Code == item.StudentCode && s.SchoolYear == item.SchoolYear, ct).ConfigureAwait(false);
            if (student == null)
            {
                throw new StudentValidationException($"Unknown student code: {item.StudentCode}");
            }

            if (!string.Equals(student.CycleCode, cycleCode, StringComparison.Ordinal))
            {
                skipped.Add(new SkippedRow(item.StudentCode, item.SchoolYear));
                continue;
            }

            StudentFile? row = await context.StudentFiles.FirstOrDefaultAsync(
                f => f.StudentId == student.Id && f.DocKey == item.DocKey && f.SchoolYear == item.SchoolYear, ct)
                .ConfigureAwait(false);
            if (row == null)
            {
                context.StudentFiles.Add(new StudentFile
                {
                    StudentId = student.Id,
                    DocKey = item.DocKey,
                    IsPresent = item.IsPresent,
                    SchoolYear = item.SchoolYear,
                    CycleCode = cycleCode,
                });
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

    private static StatusSummary Summarize(List<Student> students) => new(
        students.Count(IsNonActive),
        students.Count(s => s.Status == StudentStatus.Dropout),
        students.Count(s => s.Status == StudentStatus.Expelled),
        students.Count(s => s.Status == StudentStatus.NotEnrolled),
        students.Count(s => s.Status == StudentStatus.TransferredIn),
        students.Count);

    private static bool IsNonActive(Student student) =>
        StudentStatusCodes.NonActive.Contains(StudentStatusCodes.ToCode(student.Status));

    private static async Task<Dictionary<int, StudentMovement>> LatestEvidenceAsync(
        Pencil2DbContext context, List<Student> rows, CancellationToken ct)
    {
        List<int> ids = rows.Select(s => s.Id).ToList();
        List<StudentMovement> movements = await context.StudentMovements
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
            case "school_year":
                if (value is string schoolYear)
                {
                    student.SchoolYear = schoolYear;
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

    private static string EscapeLike(string value) =>
        value.Replace("[", "[[]", StringComparison.Ordinal)
            .Replace("%", "[%]", StringComparison.Ordinal)
            .Replace("_", "[_]", StringComparison.Ordinal);
}
