// M1 Students — read use-cases. Reads are session-aware: the cycle comes from
// the ActorContext resolved by the host, never from query input.

using Pencil2.Domain.Students;

namespace Pencil2.Application.Students;

public sealed class StudentQueryService
{
    private readonly IStudentRepository _repo;

    public StudentQueryService(IStudentRepository repo) => _repo = repo;

    /// <summary>students:list — server-paged, ordered by section, full_name.</summary>
    public async Task<PagedResult<StudentDto>> ListPagedAsync(
        string schoolYear, int page, int pageSize, ActorContext actor,
        CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        string year = StudentValidation.NormalizeYear(schoolYear);
        var (p, size, offset) = StudentValidation.NormalizePagination(page, pageSize);
        var (rows, total) = await _repo.ListPagedAsync(year, cycle, size, offset, ct);
        return StudentValidation.BuildPaged(rows.Select(StudentMapper.ToDto).ToList(), total, p, size);
    }

    /// <summary>students:getAll — full year roster, ordered by section, full_name.</summary>
    public async Task<IReadOnlyList<StudentDto>> ListByYearAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        var rows = await _repo.ListByYearAsync(StudentValidation.NormalizeYear(schoolYear), cycle, ct);
        return rows.Select(StudentMapper.ToDto).ToList();
    }

    /// <summary>students:getCodesByYear — active students, id/code/name/section/status.</summary>
    public async Task<IReadOnlyList<StudentDto>> GetActiveCodesAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        var rows = await _repo.GetActiveCodesAsync(StudentValidation.NormalizeYear(schoolYear), cycle, ct);
        return rows.Select(StudentMapper.ToDto).ToList();
    }

    /// <summary>students:getByCode — blank code resolves to null (never throws).</summary>
    public async Task<StudentDto?> GetByCodeAsync(
        string code, string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        string codeQ = code?.Trim() ?? string.Empty;
        if (codeQ.Length == 0)
        {
            return null;
        }

        var row = await _repo.GetByCodeAsync(codeQ, StudentValidation.NormalizeYear(schoolYear), cycle, ct);
        return row is null ? null : StudentMapper.ToDto(row);
    }

    /// <summary>
    /// students:search — name is a normalized-prefix match over full_name
    /// (step 4: sargable, via the indexed normalized_full_name column),
    /// className is an exact section match, code is LIKE.
    /// </summary>
    public async Task<IReadOnlyList<StudentDto>> SearchAsync(
        string name, string className, string code, string schoolYear, ActorContext actor,
        CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        var rows = await _repo.SearchAsync(StudentValidation.NormalizeYear(schoolYear), cycle,
            name ?? string.Empty, className ?? string.Empty, code ?? string.Empty, ct);
        return rows.Select(StudentMapper.ToDto).ToList();
    }

    /// <summary>
    /// students:getByStatus — non-active students with latest status-evidence movement
    /// (dropout/expulsion/not_enrolled/transferred_in) plus summary counts.
    /// </summary>
    public async Task<StudentsByStatusResult> GetByStatusAsync(
        string schoolYear, string status, string section, string searchTerm,
        ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        return await _repo.GetByStatusAsync(StudentValidation.NormalizeYear(schoolYear), cycle,
            status ?? string.Empty, section ?? string.Empty, searchTerm ?? string.Empty, ct);
    }

    /// <summary>studentMovements:getAll — newest first (movement_date, id).</summary>
    public async Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        return await _repo.ListMovementsAsync(StudentValidation.NormalizeYear(schoolYear), cycle, ct);
    }

    public async Task<MovementStats> GetMovementStatsAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        return await _repo.GetMovementStatsAsync(StudentValidation.NormalizeYear(schoolYear), cycle, ct);
    }

    /// <summary>studentFiles:getByYear — students projected with docs map + docsCount.</summary>
    public async Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        return await _repo.ListFilesByYearAsync(StudentValidation.NormalizeYear(schoolYear), cycle, ct);
    }

    public async Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(
        string schoolYear, ActorContext actor, CancellationToken ct = default)
    {
        string cycle = actor.RequireCycle();
        return await _repo.ListCodeIndexAsync(StudentValidation.NormalizeYear(schoolYear), cycle, ct);
    }
}
