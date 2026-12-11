// Pencil2 — M3/M4 stage rules + grades (package rules-grades-core).
// Grade-entry queries mirror main/repos/grades.js (listByYear, listPaginated,
// getByStudentCode, zero-grade cases). <see cref="GradeService"/> is the
// Application boundary: it binds the actor/cycle from <see cref="IActorProvider"/>,
// enforces the write capability, and stamps every record it persists. The store
// below is the persistence port and must not be called directly by views.
using System.Globalization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;

namespace Pencil2.Application.Grades;

public sealed class GradeFilter : INotifyPropertyChanged
{
    private string schoolYear = string.Empty;
    private string cycleCode = string.Empty;
    private string? className;
    private string? subject;
    private string? semester;
    private int page = 1;
    private int pageSize = 20;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SchoolYear
    {
        get => schoolYear;
        set => SetProperty(ref schoolYear, value ?? string.Empty);
    }

    public string CycleCode
    {
        get => cycleCode;
        set => SetProperty(ref cycleCode, value ?? string.Empty);
    }

    public string? ClassName
    {
        get => className;
        set => SetProperty(ref className, value);
    }

    public string? Subject
    {
        get => subject;
        set => SetProperty(ref subject, value);
    }

    public string? Semester
    {
        get => semester;
        set => SetProperty(ref semester, value);
    }

    public int Page
    {
        get => page;
        set => SetProperty(ref page, value);
    }

    public int PageSize
    {
        get => pageSize;
        set => SetProperty(ref pageSize, value);
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

public sealed class GradePage
{
    public int Total { get; set; }
    public IReadOnlyList<GradeRecord> Rows { get; set; } = Array.Empty<GradeRecord>();
}

/// <summary>
/// One cell that a batch save inserted or updated. <see cref="Action"/> is
/// <see cref="GradeImportChangeActions.Insert"/> or <see cref="GradeImportChangeActions.Update"/>;
/// the old values are the stored values before the write and the new values are the
/// values actually persisted (so an absent cell that was not written keeps its value).
/// <see cref="UpdatedAt"/> is the persisted revision stamp after the write, so a sheet
/// caller can carry it into the next edit instead of conflicting with its own save.
/// </summary>
public sealed record GradeWriteResult(
    int GradeId,
    string Action,
    double? OldGrade,
    string? OldAbsence,
    double? NewGrade,
    string? NewAbsence,
    DateTime? UpdatedAt = null);

/// <summary>One manager resolution of unresolved grade teacher identities.</summary>
public sealed record ResolveGradeTeacherRequest(
    string SchoolYear,
    string CycleCode,
    string TeacherName,
    string Subject,
    string? Section,
    int TeacherId,
    string CanonicalTeacherName);

/// <summary>
/// A stored grade cell resolved to its canonical subject/assessment key, including
/// legacy suffix-only rows (design §5). <see cref="Absence"/> is null or
/// <see cref="GradeValues.JustifiedAbsence"/>.
/// </summary>
public sealed record GradeImportCell(
    int GradeId,
    string StudentCode,
    string Assessment,
    double? Grade,
    string? Absence);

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

    /// <summary>
    /// Complete, unpaged read of the grade records in one scope: data school year and
    /// education cycle, plus the optional section when one is selected. The section filter
    /// uses the same scope and trimming semantics as the paged <see cref="ListAsync"/>
    /// adapter (trimmed filter value, exact match). When no section is selected the
    /// existing year-and-cycle read is reused. The result carries the total in scope
    /// alongside the rows so a caller can detect a partial load and fail closed.
    /// Pagination stays with the paged <see cref="ListAsync"/> callers.
    /// </summary>
    async Task<GradePage> ListScopedAsync(
        string schoolYear, string cycleCode, string? section, CancellationToken ct = default)
    {
        IReadOnlyList<GradeRecord> rows =
            await ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(section))
        {
            string className = section.Trim();
            rows = rows
                .Where(g => string.Equals(g.Section, className, StringComparison.Ordinal))
                .ToList();
        }

        return new GradePage { Total = rows.Count, Rows = rows };
    }

    /// <summary>Number of stored grade cells for a destination (Import Center card).</summary>
    async Task<int> CountAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        (await ListByYearAsync(schoolYear, cycleCode, ct).ConfigureAwait(false)).Count;

    Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default);

    /// <summary>
    /// Bulk cell lookup for the NotesCC validator: one query for the year/cycle,
    /// filtered to the file's student codes, subject code and semester, with legacy
    /// suffix rows resolved to their canonical subject/assessment. A store that does
    /// not implement it returns no cells, so the validator treats every cell as new.
    /// </summary>
    Task<IReadOnlyList<GradeImportCell>> ListImportCellsAsync(
        string schoolYear,
        string cycleCode,
        IReadOnlyCollection<string> studentCodes,
        string subjectCode,
        string semester,
        CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GradeImportCell>>(Array.Empty<GradeImportCell>());

    /// <summary>Rows whose teacher identity is still unresolved (no teacher_id).</summary>
    Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GradeRecord>>([]);

    /// <summary>
    /// Legacy resolveUnresolvedGradeAssignment: stamps teacher_id/teacher_name and
    /// teacher_resolution='resolved' on the matching unresolved rows; returns them.
    /// </summary>
    Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
        ResolveGradeTeacherRequest request, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GradeRecord>>([]);

    Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default);

    /// <summary>
    /// Saves a whole grade sheet as one unit. Implementations must persist every
    /// record or none of them, so an invalid row can never leave a partial sheet.
    /// </summary>
    Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default);

    /// <summary>
    /// Same unit-of-work save as <see cref="SaveManyAsync"/>, returning one result per
    /// written cell so the caller can record the previous value for undo. C# cannot
    /// overload only by return type, hence the distinct name (design §6.4).
    /// </summary>
    async Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
    {
        await SaveManyAsync(records, actor, ct).ConfigureAwait(false);
        return Array.Empty<GradeWriteResult>();
    }

    Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default);

    Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
        Task.FromResult<GradeRecord?>(null);

    /// <summary>
    /// Narrowly scoped teacher-identity update for matching grade records during timetable redistribution.
    /// Updates ONLY teacher metadata (teacher ID, teacher name, teacher resolution) for matching
    /// records. NEVER touches student grades, marks, absence values, student IDs, or unselected records.
    /// </summary>
    Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request, CancellationToken ct = default) =>
        Task.FromResult(new ReassignGradeTeacherResult(0, 0, []));

    /// <summary>
    /// Preview query finding matching grade records for potential reassignment.
    /// Used to display affected records and counts for user review before confirming grade synchronization.
    /// </summary>
    Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GradeRecord>>([]);

    /// <summary>
    /// Returns true when <paramref name="teacherId"/> refers to a live, active teacher in
    /// <paramref name="schoolYear"/> with an active <c>TeacherCycleAffiliation</c> in
    /// <paramref name="cycleCode"/>.
    /// </summary>
    Task<bool> IsTeacherEligibleForCycleAsync(
        int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
        Task.FromResult(false);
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
    private readonly IAcademicWriteGuard _guard;
    private readonly IGradeCorrectionStore? _correctionStore;
    private readonly IGradeTeacherCorrectionStore? _teacherCorrectionStore;
    private readonly TimeProvider _clock;

    public GradeService(
        IGradeStore store,
        IActorProvider actor,
        IAcademicWriteGuard? guard = null,
        IGradeCorrectionStore? correctionStore = null,
        TimeProvider? clock = null,
        IGradeTeacherCorrectionStore? teacherCorrectionStore = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(actor);
        _store = store;
        _actor = actor;
        _correctionStore = correctionStore;
        _teacherCorrectionStore = teacherCorrectionStore;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => new PermissiveCalendarSnapshot(), _clock);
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

    public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
        string schoolYear,
        CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return _store.ListByYearAsync(schoolYear, cycle, ct);
    }

    /// <summary>Marks stored for the signed-in cycle (Import Center card, R11.3).</summary>
    public Task<int> CountAsync(string schoolYear, CancellationToken ct = default)
    {
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return _store.CountAsync(schoolYear, cycle, ct);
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
        ArgumentNullException.ThrowIfNull(record);
        string cycle = _guard.Require(AcademicWriteIntent.ForGradeEntry(
            record.SchoolYear,
            section: record.Section,
            subjectCode: record.Subject,
            termCode: record.Semester));
        BindCycle(record, cycle);
        return _store.SaveAsync(record, ActorId(_actor.Current), ct);
    }

    public Task SaveManyAsync(
        IReadOnlyList<GradeRecord> records, CancellationToken ct = default)
    {
        BindRecords(records);
        return _store.SaveManyAsync(records, ActorId(_actor.Current), ct);
    }

    public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
        IReadOnlyList<GradeRecord> records, CancellationToken ct = default)
    {
        BindRecords(records);
        return _store.SaveManyWithResultsAsync(records, ActorId(_actor.Current), ct);
    }

    public async Task DeleteAsync(int id, string? reason, CancellationToken ct = default)
    {
        GradeRecord? record = await _store.FindByIdAsync(id, ct).ConfigureAwait(false);
        if (record is null)
        {
            ActorContext actor = _actor.Current;
            AccessPolicy.Require(actor, Capability.GradesWrite);
            AccessPolicy.RequireCycle(actor);
            return;
        }

        string cycle = _guard.Require(AcademicWriteIntent.ForGrade(
            record.SchoolYear,
            section: record.Section,
            subjectCode: record.Subject,
            termCode: record.Semester));

        if (!string.IsNullOrWhiteSpace(record.CycleCode)
            && !string.Equals(record.CycleCode.Trim(), cycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        await _store.DeleteAsync(id, ActorId(_actor.Current), reason, ct).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(
        ReassignGradeTeacherRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        var boundRequest = request with { CycleCode = cycle };
        return _store.PreviewReassignmentAsync(boundRequest, ct);
    }

    public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(
        ReassignGradeTeacherRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        foreach (string semester in request.Semesters)
        {
            _guard.Require(AcademicWriteIntent.ForGrade(
                request.SchoolYear,
                section: request.ClassName,
                subjectCode: request.Subject,
                termCode: semester));
        }

        var boundRequest = request with { CycleCode = cycle };
        return _store.ReassignTeacherAsync(boundRequest, ct);
    }

    public async Task<GradeCorrectionSnapshot?> GetCorrectionSnapshotAsync(int gradeId, CancellationToken ct = default)
    {
        if (gradeId <= 0)
        {
            return null;
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        string cycle = AccessPolicy.RequireCycle(actor);

        if (_correctionStore is null)
        {
            return null;
        }

        GradeCorrectionSnapshot? snapshot = await _correctionStore.ReadSnapshotAsync(gradeId, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return null;
        }

        if (!string.Equals(snapshot.CycleCode, cycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, AcademicWriteGuard.DefaultForbiddenReason);
        }

        return snapshot;
    }

    public async Task CorrectHistoricalGradeAsync(GradeCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeCorrection.Validate(request);

        string currentYear = Domain.Calendar.SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException("التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.GradesWrite);
        string cycle = AccessPolicy.RequireCycle(actor);
        if (cycle != request.CycleCode)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultCycleRequiredReason,
                AuthorizationErrorCodes.CycleRequired);
        }

        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The grade correction must run inside a confirmed operation.");
        CorrectionOperation operation = GradeCorrection.For(request, cycle);
        ConfirmedCorrectionMatching.RequireExactMatch(
            correction,
            operation,
            request.Reason,
            "The grade correction does not match the confirmed operation.");

        _guard.Require(new AcademicWriteIntent(
            Capability.GradesWrite,
            request.SchoolYear,
            Section: request.Section,
            SubjectCode: request.SubjectCode ?? request.Subject,
            TermCode: request.Semester,
            GradeId: request.GradeId,
            Operation: GradeCorrection.Operation,
            TargetDigest: operation.Target.InputDigest));

        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Grade correction store is not configured.");
        }

        await _correctionStore.CorrectAsync(request, ct).ConfigureAwait(false);
    }

    public async Task<GradeTeacherCorrectionSnapshot?> GetTeacherCorrectionSnapshotAsync(int gradeId, CancellationToken ct = default)
    {
        if (gradeId <= 0)
        {
            return null;
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actor))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, AcademicWriteGuard.DefaultForbiddenReason);
        }

        string cycle = AccessPolicy.RequireCycle(actor);

        if (_teacherCorrectionStore is null)
        {
            return null;
        }

        GradeTeacherCorrectionSnapshot? snapshot = await _teacherCorrectionStore.ReadSnapshotAsync(gradeId, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return null;
        }

        if (!string.Equals(snapshot.CycleCode, cycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, AcademicWriteGuard.DefaultForbiddenReason);
        }

        return snapshot;
    }

    public async Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schoolYear);
        ArgumentException.ThrowIfNullOrWhiteSpace(cycleCode);

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.GradesWrite);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actor))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, AcademicWriteGuard.DefaultForbiddenReason);
        }

        string cycle = AccessPolicy.RequireCycle(actor);
        if (!string.Equals(cycleCode, cycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, AcademicWriteGuard.DefaultForbiddenReason);
        }

        if (_teacherCorrectionStore is null)
        {
            return Array.Empty<EligibleTeacherOption>();
        }

        return await _teacherCorrectionStore.ListEligibleTeachersAsync(schoolYear, cycleCode, ct).ConfigureAwait(false);
    }

    public async Task CorrectHistoricalGradeTeacherAsync(GradeTeacherCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        GradeTeacherCorrection.Validate(request);

        string currentYear = Domain.Calendar.SchoolYearCalendar.FromTimeProvider(_clock);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException("التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        ActorContext actor = _actor.Current;
        AccessPolicy.Require(actor, Capability.YearReopen);
        AccessPolicy.Require(actor, Capability.GradesWrite);
        AccessPolicy.Require(actor, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actor))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, "التصحيح مخصص للمديرين فقط.");
        }

        string cycle = AccessPolicy.RequireCycle(actor);
        if (cycle != request.CycleCode)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultCycleRequiredReason,
                AuthorizationErrorCodes.CycleRequired);
        }

        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The grade teacher correction must run inside a confirmed operation.");
        ConfirmedCorrectionMatching.RequireExactMatch(
            correction,
            GradeTeacherCorrection.For(request, cycle),
            request.Reason,
            "The grade teacher correction does not match the confirmed operation.");

        _guard.Require(new AcademicWriteIntent(
            Capability.GradesWrite,
            request.SchoolYear,
            Section: request.Section,
            SubjectCode: request.SubjectCode ?? request.Subject,
            TermCode: request.Semester,
            GradeId: request.GradeId,
            Operation: GradeTeacherCorrection.Operation,
            CycleCode: request.CycleCode,
            TargetDigest: GradeTeacherCorrection.For(request, cycle).Target.InputDigest));

        if (_teacherCorrectionStore is null)
        {
            throw new InvalidOperationException("Grade teacher correction store is not configured.");
        }

        await _teacherCorrectionStore.CorrectAsync(request, ct).ConfigureAwait(false);
    }

    private void BindRecords(IReadOnlyList<GradeRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        foreach (GradeRecord record in records)
        {
            string cycle = _guard.Require(AcademicWriteIntent.ForGradeEntry(
                record.SchoolYear,
                section: record.Section,
                subjectCode: record.Subject,
                termCode: record.Semester));
            BindCycle(record, cycle);
        }
    }

    private static void BindCycle(GradeRecord record, string cycle)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!string.IsNullOrWhiteSpace(record.CycleCode)
            && !string.Equals(record.CycleCode.Trim(), cycle, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuthorizationException(AuthorizationErrorCodes.Forbidden, string.Empty);
        }

        record.CycleCode = cycle;
        if (!GradeValues.IsValidEntry(record.Grade, record.Absence, cycle))
        {
            throw new BusinessRuleException($"أدخل نقطة بين 0 و{GradeValues.MaximumForCycle(cycle)} أو غياباً مبرراً.", StageRuleErrorCodes.InvalidAverage);
        }
    }

    private static string ActorId(ActorContext actor) =>
        actor.UserId.ToString(CultureInfo.InvariantCulture);
}

file sealed class PermissiveCalendarSnapshot : Pencil2.Application.Calendar.ISchoolYearCalendarSnapshot
{
    public bool IsClosed(string schoolYear) => false;
}

public static class GradeEntryValidation
{
    /// <summary>Validates a mark or justified absence against the selected cycle.</summary>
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

        if (record.Grade is null && record.Absence is null)
        {
            return StageRuleErrorCodes.RulesInputInvalid;
        }

        return GradeValues.IsValidEntry(record.Grade, record.Absence, record.CycleCode.Trim())
            ? null
            : StageRuleErrorCodes.InvalidAverage;
    }
}
