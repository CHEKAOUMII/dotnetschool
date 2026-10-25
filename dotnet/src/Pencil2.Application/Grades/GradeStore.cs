// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Grade-entry queries mirror main/repos/grades.js (listByYear, listPaginated,
// getByStudentCode, zero-grade cases). <see cref="GradeService"/> is the
// Application boundary: it binds the actor/cycle from <see cref="IActorProvider"/>,
// enforces the write capability, and stamps every record it persists. The store
// below is the persistence port and must not be called directly by views.
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

public sealed class GradeFilter
{
    public string SchoolYear { get; set; } = string.Empty;
    public string CycleCode { get; set; } = string.Empty;
    public string? ClassName { get; set; }
    public string? Subject { get; set; }
    public string? Semester { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class GradePage
{
    public int Total { get; set; }
    public IReadOnlyList<GradeRecord> Rows { get; set; } = Array.Empty<GradeRecord>();
}

/// <summary>Persistence port for grade records (implemented by Infrastructure).</summary>
public interface IGradeStore
{
    Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default);
    Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default);

    /// <summary>
    /// Unpaged live rows for one (schoolYear, cycleCode) in the legacy
    /// <c>listByYear</c> order (section, student_code, subject, semester) — the
    /// teacher-performance page's input (plan §5.7 step 0; Q6).
    /// </summary>
    Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);
    Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default);
    Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default);

    /// <summary>
    /// Saves a whole grade sheet as one unit. Implementations must persist every
    /// record or none of them, so an invalid row can never leave a partial sheet.
    /// </summary>
    Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default);

    Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default);
}

/// <summary>
/// Actor-scoped application boundary over <see cref="IGradeStore"/>. The cycle is
/// never caller-supplied: reads overwrite <see cref="GradeFilter.CycleCode"/> and
/// writes stamp <see cref="GradeRecord.CycleCode"/> from the signed-in actor.
/// A record that names another cycle is refused rather than silently rewritten.
/// </summary>
public sealed class GradeService
{
    private readonly IGradeStore _store;
    private readonly IActorProvider _actor;

    public GradeService(IGradeStore store, IActorProvider actor)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _actor = actor;
    }

    public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        filter.CycleCode = AccessPolicy.RequireCycle(_actor.Current);
        return _store.ListAsync(filter, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
        string studentCode, string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return _store.ListByStudentAsync(studentCode, schoolYear, cycle, ct);
    }

    public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
        GradeFilter filter, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        filter.CycleCode = AccessPolicy.RequireCycle(_actor.Current);
        return _store.ListZeroGradesAsync(filter, ct);
    }

    public Task SaveAsync(GradeRecord record, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        BindCycle(record, actor);
        return _store.SaveAsync(record, ActorId(actor), ct);
    }

    public Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        foreach (GradeRecord record in records)
        {
            BindCycle(record, actor);
        }

        return _store.SaveManyAsync(records, ActorId(actor), ct);
    }

    public Task DeleteAsync(int id, string? reason, CancellationToken ct = default)
    {
        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        return _store.DeleteAsync(id, ActorId(actor), reason, ct);
    }

    private static void BindCycle(GradeRecord record, ActorContext actor)
    {
        ArgumentNullException.ThrowIfNull(record);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.IsNullOrWhiteSpace(record.CycleCode)
            && !string.Equals(record.CycleCode.Trim(), cycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        record.CycleCode = cycle;
    }

    private static string ActorId(ActorContext actor) =>
        actor.UserId.ToString(CultureInfo.InvariantCulture);
}

public static class GradeEntryValidation
{
    /// <summary>Grade entry must be entered and within 0–20; null when valid.</summary>
    public static string? Validate(GradeRecord record)
    {
        if (record is null
            || string.IsNullOrWhiteSpace(record.SchoolYear)
            || string.IsNullOrWhiteSpace(record.CycleCode)
            || string.IsNullOrWhiteSpace(record.StudentCode)
            || string.IsNullOrWhiteSpace(record.Subject))
        {
            return StageRuleErrorCodes.RulesInputInvalid;
        }

        if (!CycleCodes.IsKnown(record.CycleCode.Trim()))
        {
            return StageRuleErrorCodes.RulesInputInvalid;
        }

        if (!GradeValues.IsGradeEntered(record.Grade))
        {
            return StageRuleErrorCodes.RulesInputInvalid;
        }

        double? value = GradeValues.CoerceEntered(record.Grade);
        return value is { } v && GradeValues.IsInRange(v)
            ? null
            : StageRuleErrorCodes.InvalidAverage;
    }
}
