// M6 teachers-list gap (§6.1): teaching-assignment review. Legacy contract
// teachers:getAssignments / teachers:getReviewQueue / teachers:reviewAssignment
// (main/ipc/staff.js + repos/staff.js reviewTeachingAssignment):
// - managers (admin / principal / developer) see every assignment and the
//   review_required queue; other roles only see confirmed + active rows;
// - a decision sets confidence (confirmed / rejected / review_required), the target
//   cycle (move), is_active = confidence != rejected, decision_source (admin_decision
//   for admin, principal_decision otherwise), decided_by_user_id and decided_at.
// Grades-derived suggestions (resolveUnresolvedGradeAssignment) are out of scope here:
// the target has no grade-level teacher_resolution column yet.
using System.Globalization;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;

namespace Pencil2.Application.Teachers;

/// <summary>One assignment with its teacher display name.</summary>
public sealed record AssignmentReviewRow(TeacherTeachingAssignment Assignment, string TeacherName);

/// <summary>Persistence seam for the review queue (EF adapter in Infrastructure).</summary>
public interface IAssignmentReviewRepository
{
    Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default);

    Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(
        string schoolYear, string cycleCode, CancellationToken ct = default);

    Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default);

    Task UpdateDecisionAsync(
        int id,
        string cycleCode,
        string confidence,
        string decisionSource,
        int? decidedByUserId,
        string decidedAt,
        bool isActive,
        CancellationToken ct = default);

    /// <summary>
    /// Inserts missing teaching assignments. An existing six-field identity is left
    /// unchanged, including a confirmed decision. Returns the number inserted.
    /// </summary>
    Task<int> AddSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default);

    /// <summary>
    /// Teachers in <paramref name="teacherIds"/> that can receive a suggestion in this
    /// data school year and education cycle: active, not archived, and affiliated.
    /// An inactive affiliation still counts.
    /// </summary>
    Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
        IReadOnlyCollection<int> teacherIds,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default);
}

/// <summary>One manager decision request.</summary>
public sealed record AssignmentDecisionRequest(
    int AssignmentId,
    string Confidence,
    string? TargetCycleCode = null);

/// <summary>Outcome: the updated row, or a user-facing Arabic error.</summary>
public sealed record AssignmentReviewResult(AssignmentReviewRow? Assignment, string? Error);

/// <summary>One unresolved grade-teacher group (raw imported name + subject + section).</summary>
public sealed record UnresolvedGradeGroup(string TeacherName, string Subject, string Section, int Count);

/// <summary>Manager request to map unresolved grade rows to a teacher.</summary>
public sealed record ResolveGradeRequest(
    int TeacherId,
    string TeacherName,
    string Subject,
    string? Section = null);

/// <summary>Resolution outcome: updated grade rows, created suggestions, or an error.</summary>
public sealed record ResolveGradeResult(int Updated, int SuggestionsCreated, string? Error);

/// <summary>How many teaching-assignment suggestions were inserted for one request.</summary>
public sealed record AssignmentSuggestionBatchResult(int InsertedCount, bool OutOfScope);

public sealed class AssignmentReviewService
{
    private readonly IAssignmentReviewRepository _repo;
    private readonly IActorProvider _actor;
    private readonly ISchoolYearProvider _schoolYears;
    private readonly IGradeStore? _grades;
    private readonly ITeacherRepository? _teachers;
    private readonly TimeProvider _clock;
    private readonly IAcademicWriteGuard _guard;
    private readonly IAssignmentCorrectionStore? _correctionStore;

    public AssignmentReviewService(
        IAssignmentReviewRepository repo,
        IActorProvider actor,
        ISchoolYearProvider schoolYears,
        IGradeStore? grades = null,
        ITeacherRepository? teachers = null,
        TimeProvider? clock = null,
        IAcademicWriteGuard? guard = null,
        IAssignmentCorrectionStore? correctionStore = null)
    {
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(schoolYears);
        _repo = repo;
        _actor = actor;
        _schoolYears = schoolYears;
        _grades = grades;
        _teachers = teachers;
        _clock = clock ?? TimeProvider.System;
        _guard = guard ?? new AcademicWriteGuard(actor, () => null, _clock);
        _correctionStore = correctionStore;
    }

    /// <summary>
    /// Only the Directeur works the review queue. The role is compared by its
    /// canonical slug because actor roles are normalized at the session boundary.
    /// </summary>
    public static bool IsManager(ActorContext actor) =>
        actor.Roles.Contains(Roles.Directeur);

    /// <summary>True when the signed-in actor may see/act on the review queue.</summary>
    public bool CanReview => IsManager(_actor.Current);

    public bool SupportsHistoricalCorrection => _correctionStore is not null;

    public async Task<AssignmentCorrectionSnapshot?> CaptureCorrectionAsync(
        int assignmentId, CancellationToken ct = default)
    {
        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Assignment correction persistence is not registered.");
        }

        ActorContext actor = _actor.Current;
        if (!IsManager(actor))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "لا تملك صلاحية مراجعة تعيينات الأساتذة");
        }

        AssignmentCorrectionSnapshot? snapshot = await _correctionStore.ReadSnapshotAsync(assignmentId, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return null;
        }

        CorrectionEligibility.RequireHistoricalCorrectionActor(
            _actor.Current, AcademicWriteIntent.ForYear(Capability.TeachersWrite, snapshot.Assignment.SchoolYear), _clock);
        CycleAccess.RequireActorCycle(actor, snapshot.Assignment.CycleCode);

        return snapshot;
    }

    public async Task<AssignmentReviewResult> CorrectHistoricalAssignmentAsync(
        AssignmentCorrectionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The assignment correction must run inside a confirmed operation.");

        if (!correction.Matches(AssignmentCorrection.For(request, correction.Operation.CycleCode))
            || request.Reason.Trim() != correction.Reason)
        {
            throw new InvalidOperationException("The assignment correction does not match the confirmed operation.");
        }

        AssignmentCorrection.Validate(request);
        ActorContext actor = CorrectionEligibility.RequireHistoricalCorrectionActor(
            _actor.Current, AcademicWriteIntent.ForYear(Capability.TeachersWrite, request.SchoolYear), _clock);
        if (!IsManager(actor))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "لا تملك صلاحية مراجعة تعيينات الأساتذة");
        }

        CycleAccess.RequireActorCycle(actor, request.SourceCycleCode);
        CycleAccess.RequireActorCycle(actor, request.TargetCycleCode);

        if (_correctionStore is null)
        {
            throw new InvalidOperationException("Assignment correction persistence is not registered.");
        }

        _guard.Require(new AcademicWriteIntent(Capability.TeachersWrite, request.SchoolYear,
            Operation: AssignmentCorrection.Operation, AssignmentId: request.AssignmentId,
            CycleCode: request.SourceCycleCode,
            TargetDigest: AssignmentCorrection.For(request, correction.Operation.CycleCode).Target.InputDigest));

        await _correctionStore.CorrectAsync(request, ct).ConfigureAwait(false);
        AssignmentReviewRow? updated = await _repo.FindAsync(request.AssignmentId, ct).ConfigureAwait(false);
        return new AssignmentReviewResult(updated, null);
    }

    /// <summary>Drawer list: managers see all rows, other roles confirmed + active only.</summary>
    public async Task<IReadOnlyList<AssignmentReviewRow>> GetForTeacherAsync(
        int teacherId, string schoolYear, CancellationToken ct = default)
    {
        IReadOnlyList<AssignmentReviewRow> rows =
            await _repo.ListForTeacherAsync(teacherId, schoolYear.Trim(), ct).ConfigureAwait(false);
        if (IsManager(_actor.Current))
        {
            return rows;
        }

        return rows
            .Where(row => row.Assignment.IsActive
                && string.Equals(
                    row.Assignment.Confidence, AssignmentConfidence.Confirmed, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>Review queue for the active year/cycle; non-managers get an empty list.</summary>
    public async Task<IReadOnlyList<AssignmentReviewRow>> GetReviewQueueAsync(
        CancellationToken ct = default)
    {
        if (!IsManager(_actor.Current))
        {
            return [];
        }

        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        return await _repo.ListReviewQueueAsync(year, cycle, ct).ConfigureAwait(false);
    }

    /// <summary>Confirm / reject / move an assignment (managers only).</summary>
    public async Task<AssignmentReviewResult> ReviewAsync(
        AssignmentDecisionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsManager(_actor.Current))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, "لا تملك صلاحية مراجعة تعيينات الأساتذة");
        }

        if (request.AssignmentId <= 0)
        {
            return new AssignmentReviewResult(null, "معرف التعيين غير صالح");
        }

        string confidence = (request.Confidence ?? string.Empty).Trim();
        if (!AssignmentConfidence.IsValid(confidence))
        {
            return new AssignmentReviewResult(null, "حالة التعيين غير صالحة");
        }

        AssignmentReviewRow? current = await _repo.FindAsync(request.AssignmentId, ct).ConfigureAwait(false);
        if (current is null)
        {
            return new AssignmentReviewResult(null, "التعيين غير موجود");
        }
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, current.Assignment.SchoolYear));

        string targetCycle = (request.TargetCycleCode ?? current.Assignment.CycleCode ?? string.Empty).Trim();
        if (targetCycle.Length == 0)
        {
            return new AssignmentReviewResult(null, "السلك المستهدف مطلوب");
        }
        CycleAccess.RequireActorCycle(_actor.Current, current.Assignment.CycleCode ?? string.Empty);
        CycleAccess.RequireActorCycle(_actor.Current, targetCycle);

        // Both former decision roles are the Directeur now; earlier admin_decision
        // rows stay as they were written.
        string actor = AssignmentDecisionSource.PrincipalDecision;
        string decidedAt = _clock.GetUtcNow().UtcDateTime
            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        int? decidedBy = _actor.Current.UserId is > 0 and <= int.MaxValue
            ? (int)_actor.Current.UserId
            : null;

        await _repo.UpdateDecisionAsync(
            request.AssignmentId,
            targetCycle,
            confidence,
            actor,
            decidedBy,
            decidedAt,
            isActive: !string.Equals(confidence, AssignmentConfidence.Rejected, StringComparison.Ordinal),
            ct).ConfigureAwait(false);

        AssignmentReviewRow? updated =
            await _repo.FindAsync(request.AssignmentId, ct).ConfigureAwait(false);
        return new AssignmentReviewResult(updated, null);
    }

    /// <summary>Manager queue of unresolved grade-teacher identities (raw import names).</summary>
    public async Task<IReadOnlyList<UnresolvedGradeGroup>> GetUnresolvedGradesAsync(
        CancellationToken ct = default)
    {
        if (!IsManager(_actor.Current) || _grades is null)
        {
            return [];
        }

        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        IReadOnlyList<GradeRecord> rows =
            await _grades.ListUnresolvedTeacherAsync(year, cycle, ct).ConfigureAwait(false);
        return rows
            .GroupBy(row => new
            {
                Name = (row.TeacherName ?? string.Empty).Trim(),
                Subject = row.Subject.Trim(),
                Section = (row.Section ?? string.Empty).Trim(),
            })
            .Where(group => group.Key.Name.Length > 0)
            .Select(group => new UnresolvedGradeGroup(
                group.Key.Name, group.Key.Subject, group.Key.Section, group.Count()))
            .OrderBy(group => group.TeacherName, StringComparer.Ordinal)
            .ThenBy(group => group.Subject, StringComparer.Ordinal)
            .ThenBy(group => group.Section, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Legacy resolveUnresolvedGradeAssignment: maps unresolved grade rows of one raw
    /// teacher name + subject (+ optional section) to the chosen teacher, then creates
    /// manager-review assignment suggestions for the resolved rows.
    /// </summary>
    public async Task<ResolveGradeResult> ResolveGradesAsync(
        ResolveGradeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsManager(_actor.Current))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, "لا تملك صلاحية حسم مطابقة الأستاذ");
        }

        if (_grades is null || _teachers is null)
        {
            return new ResolveGradeResult(0, 0, "خدمة النقط غير متاحة");
        }

        string teacherName = (request.TeacherName ?? string.Empty).Trim();
        string subject = (request.Subject ?? string.Empty).Trim();
        if (request.TeacherId <= 0 || teacherName.Length == 0 || subject.Length == 0)
        {
            return new ResolveGradeResult(0, 0, "بيانات المطابقة غير مكتملة");
        }

        string year = await _schoolYears.RequireActiveAsync(ct).ConfigureAwait(false);
        _guard.Require(AcademicWriteIntent.ForYear(Capability.GradesWrite, year));
        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, year));
        string cycle = AccessPolicy.RequireCycle(_actor.Current);
        Teacher? teacher = _teachers.Find(request.TeacherId, ct);
        if (teacher is null
            || !string.Equals(teacher.SchoolYear, year, StringComparison.Ordinal))
        {
            return new ResolveGradeResult(0, 0, "الأستاذ المحدد غير موجود في السنة الدراسية");
        }

        IReadOnlyList<GradeRecord> resolved = await _grades.ResolveTeacherAsync(
            new ResolveGradeTeacherRequest(
                year, cycle, teacherName, subject,
                string.IsNullOrWhiteSpace(request.Section) ? null : request.Section.Trim(),
                teacher.Id, teacher.FullName), ct).ConfigureAwait(false);
        if (resolved.Count == 0)
        {
            return new ResolveGradeResult(0, 0, "لا توجد سجلات نقط غير محسومة بهذه المواصفات");
        }

        List<TeacherTeachingAssignment> suggestions = resolved
            .Select(row => new
            {
                Section = string.IsNullOrWhiteSpace(row.Section) ? null : row.Section.Trim(),
                Subject = row.Subject.Trim(),
            })
            .Distinct()
            .Select(item => new TeacherTeachingAssignment
            {
                TeacherId = teacher.Id,
                SchoolYear = year,
                CycleCode = cycle,
                LevelCode = null,
                Section = item.Section,
                SubjectCode = item.Subject,
                SubjectLabel = item.Subject,
                Source = "manager_review",
                DecisionSource = AssignmentDecisionSource.ImportSuggestion,
                Confidence = AssignmentConfidence.ReviewRequired,
                IsActive = true,
            })
            .ToList();
        int created = await InsertUniqueSuggestionsAsync(suggestions, ct).ConfigureAwait(false);
        return new ResolveGradeResult(resolved.Count, created, null);
    }

    /// <summary>
    /// Saves import suggestions for the caller's data school year and education cycle.
    /// Client-supplied year, cycle, and decision fields are replaced. The whole batch
    /// is rejected before any write when a teacher is outside that scope.
    /// </summary>
    public async Task<AssignmentSuggestionBatchResult> AddImportSuggestionsAsync(
        IReadOnlyList<TeacherTeachingAssignment> suggestions,
        string schoolYear,
        string cycleCode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(suggestions);
        ArgumentNullException.ThrowIfNull(schoolYear);
        ArgumentNullException.ThrowIfNull(cycleCode);
        if (!IsManager(_actor.Current))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden, "لا تملك صلاحية إضافة تعيينات الأساتذة");
        }

        _guard.Require(AcademicWriteIntent.ForYear(Capability.TeachersWrite, schoolYear));
        CycleAccess.RequireActorCycle(_actor.Current, cycleCode);

        if (suggestions.Count == 0)
        {
            return new AssignmentSuggestionBatchResult(0, false);
        }

        var stamped = new List<TeacherTeachingAssignment>(suggestions.Count);
        foreach (TeacherTeachingAssignment suggestion in suggestions)
        {
            ArgumentNullException.ThrowIfNull(suggestion);
            stamped.Add(new TeacherTeachingAssignment
            {
                TeacherId = suggestion.TeacherId,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                LevelCode = suggestion.LevelCode,
                Section = suggestion.Section,
                SubjectCode = suggestion.SubjectCode,
                SubjectLabel = suggestion.SubjectLabel,
                Source = suggestion.Source,
                SourceFileName = suggestion.SourceFileName,
                DecisionSource = AssignmentDecisionSource.ImportSuggestion,
                Confidence = AssignmentConfidence.ReviewRequired,
                IsActive = true,
            });
        }

        int[] teacherIds = stamped.Select(row => row.TeacherId).Distinct().ToArray();
        IReadOnlySet<int> inScope = await _repo.FindSuggestionTeachersInScopeAsync(
            teacherIds, schoolYear, cycleCode, ct).ConfigureAwait(false);
        if (teacherIds.Any(id => !inScope.Contains(id)))
        {
            return new AssignmentSuggestionBatchResult(0, true);
        }

        int inserted = await InsertUniqueSuggestionsAsync(stamped, ct).ConfigureAwait(false);
        return new AssignmentSuggestionBatchResult(inserted, false);
    }

    private Task<int> InsertUniqueSuggestionsAsync(
        List<TeacherTeachingAssignment> suggestions, CancellationToken ct) =>
        suggestions.Count == 0
            ? Task.FromResult(0)
            : _repo.AddSuggestionsAsync(TeachingAssignmentIdentity.Dedupe(suggestions), ct);
}
