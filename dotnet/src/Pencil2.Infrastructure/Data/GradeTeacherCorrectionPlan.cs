using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class GradeTeacherCorrectionPlan : IDisposable, ICorrectionPlan
{
    private static readonly AsyncLocal<GradeTeacherCorrectionPlan?> Ambient = new();

    private readonly Pencil2DbContext context;
    private readonly GradeRecord grade;
    private readonly PropertyValues before;
    private readonly GradeTeacherCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly IActorProvider actor;
    private readonly TimeProvider clock;
    private readonly Teacher targetTeacher;
    private readonly TeacherCycleAffiliation affiliation;
    private readonly DateTime startUtc;
    private readonly IReadOnlyList<SavedAuditState> priorAudits;
    private readonly IReadOnlyList<GradeBaseline> siblingGrades;
    private readonly IReadOnlyList<StudentBaseline> students;
    private readonly TeacherBaseline targetTeacherBaseline;
    private readonly AffiliationBaseline affiliationBaseline;
    private readonly IReadOnlyList<AssignmentBaseline> assignments;

    private bool gradeValidated;
    private bool auditValidated;
    private bool completed;
    private SavedGradeState? savedGrade;
    private SavedAuditState? savedAudit;
    private DateTime frozenAuditUtcAt;

    internal sealed record SavedAuditState(
        long Id,
        DateTime UtcAt,
        long? ActorUserId,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? Reason,
        string? BeforeJson,
        string? AfterJson);

    private sealed record GradeBaseline(
        int Id, string SchoolYear, string? CycleCode, int? StudentId, string StudentCode,
        string? Section, string Subject, double? Grade, string? Semester, string? SubjectCode,
        string? Assessment, string? Absence, long? MassarStudentId, string? SourceFileName,
        string? SourceSha256, int? ImportBatchId, int? TeacherId, string? TeacherName,
        string? TeacherResolution, DateTime CreatedAt, DateTime UpdatedAt, DateTime? DeletedAt);

    private sealed record StudentBaseline(
        int Id, string Code, string FullName, string? FamilyName, string? NormalizedFullName,
        int? NormalizerVersion, DateOnly? BirthDate, string BirthPlace, string? Gender,
        string? Section, string Level, string SchoolName, string SchoolYear, StudentStatus Status,
        string RegistrationType, string CycleCode, DateTime CreatedAt, DateTime UpdatedAt,
        DateTime? DeletedAt);

    private sealed record TeacherBaseline(
        int Id, string SchoolYear, string FullName, string? Ppr, string? Subject, string? FunctionCode,
        string? Phone, string? Email, string? FullNameFr, string? Cin, string? Gender, string? Cadre,
        string? Grade, int? Echelon, string? FunctionTitle, string? SpecialtySubject, string? BirthDate,
        string? BirthPlace, string? HireDate, string? MaritalStatus, string? Address, string? Source,
        bool IsSurplus, string? Position, string? Statut, string? ScopeType, bool IsAssigned,
        bool Active, DateTime CreatedAt, DateTime UpdatedAt, DateTime? DeletedAt);

    private sealed record AffiliationBaseline(
        int Id, int TeacherId, string SchoolYear, string CycleCode, AffiliationSource Source,
        bool IsActive, string? Reason, string? Note);

    private sealed record AssignmentBaseline(
        int Id, int TeacherId, string SchoolYear, string CycleCode, string? LevelCode, string? Section,
        string? SubjectCode, string? SubjectLabel, string Source, string? SourceFileName,
        string DecisionSource, int? DecidedByUserId, string? DecidedAt, string Confidence, bool IsActive);

    private sealed record SavedGradeState(
        int Id, string SchoolYear, string? CycleCode, int? StudentId, string StudentCode,
        string? Section, string Subject, double? Grade, string? Semester, string? SubjectCode,
        string? Assessment, string? Absence, long? MassarStudentId, string? SourceFileName,
        string? SourceSha256, int? ImportBatchId, int? TeacherId, string? TeacherName,
        string? TeacherResolution, DateTime CreatedAt, DateTime UpdatedAt, DateTime? DeletedAt);

    private GradeTeacherCorrectionPlan(
        Pencil2DbContext context,
        GradeRecord grade,
        PropertyValues before,
        GradeTeacherCorrectionRequest request,
        ConfirmedCorrection confirmation,
        IActorProvider actor,
        TimeProvider clock,
        Teacher targetTeacher,
        TeacherCycleAffiliation affiliation,
        IReadOnlyList<SavedAuditState> priorAudits,
        IReadOnlyList<GradeBaseline> siblingGrades,
        IReadOnlyList<StudentBaseline> students,
        TeacherBaseline targetTeacherBaseline,
        AffiliationBaseline affiliationBaseline,
        IReadOnlyList<AssignmentBaseline> assignments)
    {
        this.context = context;
        this.grade = grade;
        this.before = before.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.actor = actor;
        this.clock = clock;
        this.targetTeacher = targetTeacher;
        this.affiliation = affiliation;
        this.priorAudits = priorAudits;
        this.siblingGrades = siblingGrades;
        this.students = students;
        this.targetTeacherBaseline = targetTeacherBaseline;
        this.affiliationBaseline = affiliationBaseline;
        this.assignments = assignments;

        startUtc = context.UtcNow;

        Audit = new AuditLogEntry
        {
            UtcAt = startUtc,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Updated,
            EntityType = nameof(GradeRecord),
            EntityId = grade.Id.ToString(CultureInfo.InvariantCulture),
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = GradeTeacherCorrection.TeacherAuditJson(
                grade.Id,
                request.SchoolYear,
                request.CycleCode,
                request.ExpectedTeacherId,
                request.ExpectedTeacherName,
                request.ExpectedTeacherResolution),
            AfterJson = GradeTeacherCorrection.TeacherAuditJson(
                grade.Id,
                request.SchoolYear,
                request.CycleCode,
                request.ProposedTeacherId,
                request.ProposedTeacherName,
                GradeTeacherCorrection.ResolvedResolution),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime => startUtc;
    public static GradeTeacherCorrectionPlan? Current => Ambient.Value;

    internal static async Task<GradeTeacherCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        GradeRecord grade,
        PropertyValues persisted,
        GradeTeacherCorrectionRequest request,
        ConfirmedCorrection confirmation,
        IActorProvider actor,
        TimeProvider clock,
        Teacher targetTeacher,
        TeacherCycleAffiliation affiliation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(grade);
        ArgumentNullException.ThrowIfNull(persisted);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmation);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(targetTeacher);
        ArgumentNullException.ThrowIfNull(affiliation);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another grade teacher correction plan is already active.");
        }

        confirmation.RequireValid();

        ConfirmedCorrectionMatching.RequireExactMatch(
            confirmation,
            GradeTeacherCorrection.For(request, request.CycleCode),
            request.Reason,
            "The grade teacher correction does not match its confirmation.");

        // Genuine historical year from the same injected authority the store uses.
        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        RequireManager(actor, request);

        string gradeIdStr = grade.Id.ToString(CultureInfo.InvariantCulture);
        var priorAuditEntities = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(GradeRecord) && a.EntityId == gradeIdStr)
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var priorAuditsList = priorAuditEntities
            .Select(a => new SavedAuditState(
                a.Id, a.UtcAt, a.ActorUserId, a.Action, a.EntityType, a.EntityId,
                a.CycleCode, a.Reason, a.BeforeJson, a.AfterJson))
            .ToList();

        // Bounded relevant identity/full-state sets. Deleted rows are included via
        // IgnoreQueryFilters so visibility cannot drift between gates.
        List<GradeRecord> siblingRows = await context.Grades.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.Id != grade.Id && g.StudentCode == request.StudentCode
                && g.SchoolYear == request.SchoolYear && g.CycleCode == request.CycleCode)
            .OrderBy(g => g.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var siblingBaselines = siblingRows.Select(BaselineOf).ToList();

        List<Student> studentRows = await context.Students.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.Code == request.StudentCode && s.SchoolYear == request.SchoolYear
                && s.CycleCode == request.CycleCode)
            .OrderBy(s => s.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var studentBaselines = studentRows.Select(BaselineOf).ToList();

        Teacher frozenTeacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(t => t.Id == targetTeacher.Id, ct).ConfigureAwait(false);
        TeacherCycleAffiliation frozenAffiliation = await context.TeacherCycleAffiliations
            .AsNoTracking()
            .SingleAsync(a => a.Id == affiliation.Id, ct).ConfigureAwait(false);

        var teacherIds = new List<int> { request.ProposedTeacherId };
        if (request.ExpectedTeacherId is > 0)
        {
            teacherIds.Add(request.ExpectedTeacherId.Value);
        }

        List<TeacherTeachingAssignment> assignmentRows = await context.Set<TeacherTeachingAssignment>()
            .AsNoTracking()
            .Where(a => a.SchoolYear == request.SchoolYear && a.CycleCode == request.CycleCode
                && teacherIds.Contains(a.TeacherId))
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var assignmentBaselines = assignmentRows.Select(BaselineOf).ToList();

        var plan = new GradeTeacherCorrectionPlan(
            context,
            grade,
            persisted,
            request,
            confirmation,
            actor,
            clock,
            targetTeacher,
            affiliation,
            priorAuditsList,
            siblingBaselines,
            studentBaselines,
            BaselineOf(frozenTeacher),
            BaselineOf(frozenAffiliation),
            assignmentBaselines);

        context.CorrectionPlans.Add(plan);
        return plan;
    }

    internal void Activate()
    {
        if (Ambient.Value is not null || !ReferenceEquals(ConfirmedCorrection.Current, confirmation))
        {
            throw new InvalidOperationException("The grade teacher correction scope cannot be activated.");
        }

        confirmation.RequireValid();
        Ambient.Value = this;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        GradeTeacherCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && ConfirmedCorrectionMatching.MatchesOperation(
                correction, GradeTeacherCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    internal static bool IsManagedCorrectionEffect(DbContext db, EntityEntry entry, ConfirmedCorrection correction) =>
        IsConfirmed(db, entry, correction);

    private bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, grade) && entry.State == EntityState.Modified)
        {
            foreach (var property in before.Properties)
            {
                if (!Equals(entry.OriginalValues[property.Name], before[property.Name]))
                {
                    return false;
                }

                object? expected = Expected(property.Name, entry.CurrentValues[property.Name]);
                if (!Equals(entry.CurrentValues[property.Name], expected))
                {
                    return false;
                }
            }

            gradeValidated = true;
            return true;
        }

        if (ReferenceEquals(entry.Entity, Audit) && entry.State == EntityState.Added
            && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary && Audit.Id == 0
            && MatchesAudit(Audit))
        {
            auditValidated = true;
            return true;
        }

        return false;
    }

    internal void RequirePendingEffectsUnchanged()
    {
        List<EntityEntry> pending = context.ChangeTracker.Entries()
            .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();

        if (pending.Count != 2 || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The grade teacher correction has pending unrelated effects.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        RequireManagerAndDestination();
        confirmation.RequireValid();

        if (!gradeValidated || !auditValidated)
        {
            throw new InvalidOperationException("The grade teacher correction requires exactly one grade and audit effect.");
        }

        PropertyValues? storedGrade = await context.Entry(grade).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        PropertyValues? storedAudit = await context.Entry(Audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (storedGrade is null || storedAudit?.ToObject() is not AuditLogEntry audit
            || audit.Id <= 0 || audit.Id != Audit.Id || !MatchesAudit(audit))
        {
            throw new InvalidOperationException("The grade teacher correction evidence was not persisted exactly.");
        }

        // GradeRecord is IAudited but not AuditableEntity. The managed interceptor
        // skips it (see hook patch); Pencil2DbContext.StampPropertyNamedTimestamps
        // stamps UpdatedAt by property name on Modify, so the persisted stamp is the
        // framework stamp, not plan.WriteTime. Validate it once (Utc, ms-aligned,
        // within the write window) and freeze it; never adopt mutable DB effects.
        DateTime stamped = (DateTime)storedGrade[nameof(GradeRecord.UpdatedAt)]!;
        if (!IsLegitimateStamp(stamped))
        {
            throw new InvalidOperationException("The grade correction timestamp is invalid.");
        }

        if (!IsLegitimateStamp(audit.UtcAt))
        {
            throw new InvalidOperationException("The audit timestamp is invalid.");
        }

        frozenAuditUtcAt = audit.UtcAt;

        foreach (var property in before.Properties)
        {
            if (!Equals(storedGrade[property.Name], Expected(property.Name, stamped)))
            {
                throw new InvalidOperationException("The persisted grade exceeds the confirmed correction.");
            }
        }

        await VerifyAuditSetAsync(ct).ConfigureAwait(false);
        await VerifyScopeAsync(ct).ConfigureAwait(false);

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The grade teacher correction left unsaved changes.");
        }

        savedGrade = new SavedGradeState(
            (int)storedGrade[nameof(GradeRecord.Id)]!,
            (string)storedGrade[nameof(GradeRecord.SchoolYear)]!,
            (string?)storedGrade[nameof(GradeRecord.CycleCode)],
            (int?)storedGrade[nameof(GradeRecord.StudentId)],
            (string)storedGrade[nameof(GradeRecord.StudentCode)]!,
            (string?)storedGrade[nameof(GradeRecord.Section)],
            (string)storedGrade[nameof(GradeRecord.Subject)]!,
            (double?)storedGrade[nameof(GradeRecord.Grade)],
            (string?)storedGrade[nameof(GradeRecord.Semester)],
            (string?)storedGrade[nameof(GradeRecord.SubjectCode)],
            (string?)storedGrade[nameof(GradeRecord.Assessment)],
            (string?)storedGrade[nameof(GradeRecord.Absence)],
            (long?)storedGrade[nameof(GradeRecord.MassarStudentId)],
            (string?)storedGrade[nameof(GradeRecord.SourceFileName)],
            (string?)storedGrade[nameof(GradeRecord.SourceSha256)],
            (int?)storedGrade[nameof(GradeRecord.ImportBatchId)],
            (int?)storedGrade[nameof(GradeRecord.TeacherId)],
            (string?)storedGrade[nameof(GradeRecord.TeacherName)],
            (string?)storedGrade[nameof(GradeRecord.TeacherResolution)],
            (DateTime)storedGrade[nameof(GradeRecord.CreatedAt)]!,
            stamped,
            (DateTime?)storedGrade[nameof(GradeRecord.DeletedAt)]);

        savedAudit = new SavedAuditState(
            audit.Id, audit.UtcAt, audit.ActorUserId, audit.Action, audit.EntityType,
            audit.EntityId, audit.CycleCode, audit.Reason, audit.BeforeJson, audit.AfterJson);

        completed = true;
        RequireManagerAndDestination();
        confirmation.RequireValid();
    }

    private async Task VerifyAuditSetAsync(CancellationToken ct)
    {
        string gradeIdStr = grade.Id.ToString(CultureInfo.InvariantCulture);
        List<AuditLogEntry> currentAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == nameof(GradeRecord) && a.EntityId == gradeIdStr)
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        if (currentAudits.Count != priorAudits.Count + 1)
        {
            throw new InvalidOperationException("Extraneous or missing audit rows detected.");
        }

        foreach (SavedAuditState prior in priorAudits)
        {
            AuditLogEntry? current = currentAudits.SingleOrDefault(a => a.Id == prior.Id);
            if (current is null || !MatchesSavedAudit(current, prior))
            {
                throw new InvalidOperationException("A prior audit record was modified or replaced.");
            }
        }

        AuditLogEntry correctionAudit = currentAudits.Single(a => a.Id == Audit.Id);
        if (!MatchesAudit(correctionAudit) || correctionAudit.UtcAt != frozenAuditUtcAt)
        {
            throw new InvalidOperationException("The correction audit differs from the frozen expectations.");
        }
    }

    private async Task VerifyScopeAsync(CancellationToken ct)
    {
        // Target teacher + affiliation: full mapped equality (covers Active/IsActive,
        // year, cycle and identity) plus an explicit real-directory eligibility
        // re-read. No subject restriction is invented; the directory covers annual
        // active teacher x active affiliation for the grade cycle.
        await VerifyTargetEligibilityAsync(ct).ConfigureAwait(false);

        List<GradeRecord> currentSiblings = await context.Grades.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.Id != grade.Id && g.StudentCode == request.StudentCode
                && g.SchoolYear == request.SchoolYear && g.CycleCode == request.CycleCode)
            .OrderBy(g => g.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        if (currentSiblings.Count != siblingGrades.Count)
        {
            throw new InvalidOperationException("Sibling grade rows drifted during correction.");
        }

        foreach (GradeBaseline baseline in siblingGrades)
        {
            GradeRecord? current = currentSiblings.SingleOrDefault(g => g.Id == baseline.Id);
            if (current is null || BaselineOf(current) != baseline)
            {
                throw new InvalidOperationException("A sibling grade row was modified.");
            }
        }

        List<Student> currentStudents = await context.Students.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.Code == request.StudentCode && s.SchoolYear == request.SchoolYear
                && s.CycleCode == request.CycleCode)
            .OrderBy(s => s.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        if (currentStudents.Count != students.Count)
        {
            throw new InvalidOperationException("The annual student row drifted during correction.");
        }

        foreach (StudentBaseline baseline in students)
        {
            Student? current = currentStudents.SingleOrDefault(s => s.Id == baseline.Id);
            if (current is null || BaselineOf(current) != baseline)
            {
                throw new InvalidOperationException("The annual student row was modified.");
            }
        }

        var teacherIds = new List<int> { request.ProposedTeacherId };
        if (request.ExpectedTeacherId is > 0)
        {
            teacherIds.Add(request.ExpectedTeacherId.Value);
        }

        List<TeacherTeachingAssignment> currentAssignments = await context.Set<TeacherTeachingAssignment>()
            .AsNoTracking()
            .Where(a => a.SchoolYear == request.SchoolYear && a.CycleCode == request.CycleCode
                && teacherIds.Contains(a.TeacherId))
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        if (currentAssignments.Count != assignments.Count)
        {
            throw new InvalidOperationException("Relevant teaching assignments drifted during correction.");
        }

        foreach (AssignmentBaseline baseline in assignments)
        {
            TeacherTeachingAssignment? current = currentAssignments.SingleOrDefault(a => a.Id == baseline.Id);
            if (current is null || BaselineOf(current) != baseline)
            {
                throw new InvalidOperationException("A relevant teaching assignment was modified.");
            }
        }
    }

    private async Task VerifyTargetEligibilityAsync(CancellationToken ct)
    {
        Teacher? currentTeacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == targetTeacher.Id, ct).ConfigureAwait(false);
        if (currentTeacher is null || BaselineOf(currentTeacher) != targetTeacherBaseline
            || !currentTeacher.Active || currentTeacher.DeletedAt is not null
            || currentTeacher.SchoolYear != request.SchoolYear
            || currentTeacher.FullName != request.ProposedTeacherName)
        {
            throw new InvalidOperationException("Target teacher state drifted during correction.");
        }

        TeacherCycleAffiliation? currentAffiliation = await context.TeacherCycleAffiliations
            .AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == affiliation.Id, ct).ConfigureAwait(false);
        if (currentAffiliation is null || BaselineOf(currentAffiliation) != affiliationBaseline
            || !currentAffiliation.IsActive
            || currentAffiliation.TeacherId != request.ProposedTeacherId
            || currentAffiliation.SchoolYear != request.SchoolYear
            || currentAffiliation.CycleCode != request.CycleCode)
        {
            throw new InvalidOperationException("Target teacher affiliation drifted during correction.");
        }

        // Directory re-read: an active teacher of the annual directory affiliated
        // (active affiliation) for the grade cycle must exist for the reviewed target.
        bool eligible = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(t => t.Id == request.ProposedTeacherId && t.SchoolYear == request.SchoolYear
                    && t.Active && t.DeletedAt == null, ct)
            && await context.TeacherCycleAffiliations.AsNoTracking()
                .AnyAsync(a => a.TeacherId == request.ProposedTeacherId
                    && a.SchoolYear == request.SchoolYear && a.CycleCode == request.CycleCode
                    && a.IsActive, ct);
        if (!eligible)
        {
            throw new InvalidOperationException("The reviewed target is no longer directory-eligible.");
        }
    }

    public void RequireFinalCommit()
    {
        RequireManagerAndDestination();
        confirmation.RequireValid();

        if (!completed || savedGrade is null || savedAudit is null)
        {
            throw new InvalidOperationException("The grade teacher correction was not completed before commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        // Independently verify ALL 22 mapped grade values against the frozen
        // expected state, including the frozen legitimate UpdatedAt (exact
        // equality, not a moving clock range).
        GradeRecord? storedGrade = context.Grades.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(g => g.Id == savedGrade.Id);
        if (storedGrade is null || ToGradeState(storedGrade) != savedGrade)
        {
            throw new InvalidOperationException("The committed grade exceeds the confirmed correction.");
        }

        AuditLogEntry? storedAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);
        if (storedAudit is null || !MatchesSavedAudit(storedAudit, savedAudit)
            || !MatchesAudit(storedAudit) || storedAudit.UtcAt != frozenAuditUtcAt)
        {
            throw new InvalidOperationException("The committed audit log entry differs from expectations.");
        }

        // Repeat the complete audit set (prior + exactly one) and full scope at
        // final commit: mutations after completion must fail here.
        VerifyAuditSetAsync(CancellationToken.None).GetAwaiter().GetResult();
        VerifyScopeAsync(CancellationToken.None).GetAwaiter().GetResult();

        RequireManagerAndDestination();
        confirmation.RequireValid();
    }

    private void RequireManagerAndDestination()
    {
        RequireManager(actor, request);
        confirmation.RequireValid();

        if (actor.Current.UserId != confirmation.ActorId)
        {
            throw new InvalidOperationException("The correction actor does not match the confirmed operation.");
        }

        string cycle = AccessPolicy.RequireCycle(actor.Current);
        if (!string.Equals(cycle, request.CycleCode, StringComparison.Ordinal))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultCycleRequiredReason,
                AuthorizationErrorCodes.CycleRequired);
        }

        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }
    }

    private static void RequireManager(IActorProvider actor, GradeTeacherCorrectionRequest request)
    {
        ActorContext actorContext = actor.Current;
        AccessPolicy.Require(actorContext, Capability.YearReopen);
        AccessPolicy.Require(actorContext, Capability.GradesWrite);
        AccessPolicy.Require(actorContext, Capability.TeachersWrite);
        if (!AssignmentReviewService.IsManager(actorContext))
        {
            throw new AuthorizationException(
                AuthorizationErrorCodes.Forbidden,
                "التصحيح مخصص للمديرين فقط.");
        }
    }

    private bool IsLegitimateStamp(DateTime value) =>
        value.Kind == DateTimeKind.Utc
        && value.Ticks % TimeSpan.TicksPerMillisecond == 0
        && value >= startUtc
        && value <= context.UtcNow;

    // UpdatedAt is stamped by Pencil2DbContext.StampPropertyNamedTimestamps on
    // Modify (property-name path), so at Backstop time it still holds the store's
    // write time and at interceptor time the framework stamp. Accept the current
    // framework-stamped value here; completion freezes the persisted stamp once.
    private object? Expected(string property, object? currentValue) => property switch
    {
        nameof(GradeRecord.TeacherId) => request.ProposedTeacherId,
        nameof(GradeRecord.TeacherName) => request.ProposedTeacherName,
        nameof(GradeRecord.TeacherResolution) => GradeTeacherCorrection.ResolvedResolution,
        nameof(GradeRecord.UpdatedAt) => currentValue,
        _ => before[property],
    };

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == startUtc
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == AuditAction.Updated
        && audit.EntityType == nameof(GradeRecord)
        && audit.EntityId == request.GradeId.ToString(CultureInfo.InvariantCulture)
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == GradeTeacherCorrection.TeacherAuditJson(
            grade.Id,
            request.SchoolYear,
            request.CycleCode,
            request.ExpectedTeacherId,
            request.ExpectedTeacherName,
            request.ExpectedTeacherResolution)
        && audit.AfterJson == GradeTeacherCorrection.TeacherAuditJson(
            grade.Id,
            request.SchoolYear,
            request.CycleCode,
            request.ProposedTeacherId,
            request.ProposedTeacherName,
            GradeTeacherCorrection.ResolvedResolution);

    private static bool MatchesSavedAudit(AuditLogEntry actual, SavedAuditState saved) =>
        actual.Id == saved.Id
        && actual.UtcAt == saved.UtcAt
        && actual.ActorUserId == saved.ActorUserId
        && actual.Action == saved.Action
        && actual.EntityType == saved.EntityType
        && actual.EntityId == saved.EntityId
        && actual.CycleCode == saved.CycleCode
        && actual.Reason == saved.Reason
        && actual.BeforeJson == saved.BeforeJson
        && actual.AfterJson == saved.AfterJson;

    private static GradeBaseline BaselineOf(GradeRecord g) => new(
        g.Id, g.SchoolYear, g.CycleCode, g.StudentId, g.StudentCode, g.Section, g.Subject, g.Grade,
        g.Semester, g.SubjectCode, g.Assessment, g.Absence, g.MassarStudentId, g.SourceFileName,
        g.SourceSha256, g.ImportBatchId, g.TeacherId, g.TeacherName, g.TeacherResolution,
        g.CreatedAt, g.UpdatedAt, g.DeletedAt);

    private static SavedGradeState ToGradeState(GradeRecord g) => new(
        g.Id, g.SchoolYear, g.CycleCode, g.StudentId, g.StudentCode, g.Section, g.Subject, g.Grade,
        g.Semester, g.SubjectCode, g.Assessment, g.Absence, g.MassarStudentId, g.SourceFileName,
        g.SourceSha256, g.ImportBatchId, g.TeacherId, g.TeacherName, g.TeacherResolution,
        g.CreatedAt, g.UpdatedAt, g.DeletedAt);

    private static StudentBaseline BaselineOf(Student s) => new(
        s.Id, s.Code, s.FullName, s.FamilyName, s.NormalizedFullName, s.NormalizerVersion, s.BirthDate,
        s.BirthPlace, s.Gender, s.Section, s.Level, s.SchoolName, s.SchoolYear, s.Status,
        s.RegistrationType, s.CycleCode, s.CreatedAt, s.UpdatedAt, s.DeletedAt);

    private static TeacherBaseline BaselineOf(Teacher t) => new(
        t.Id, t.SchoolYear, t.FullName, t.Ppr, t.Subject, t.FunctionCode, t.Phone, t.Email, t.FullNameFr,
        t.Cin, t.Gender, t.Cadre, t.Grade, t.Echelon, t.FunctionTitle, t.SpecialtySubject, t.BirthDate,
        t.BirthPlace, t.HireDate, t.MaritalStatus, t.Address, t.Source, t.IsSurplus, t.Position,
        t.Statut, t.ScopeType, t.IsAssigned, t.Active, t.CreatedAt, t.UpdatedAt, t.DeletedAt);

    private static AffiliationBaseline BaselineOf(TeacherCycleAffiliation a) => new(
        a.Id, a.TeacherId, a.SchoolYear, a.CycleCode, a.Source, a.IsActive, a.Reason, a.Note);

    private static AssignmentBaseline BaselineOf(TeacherTeachingAssignment a) => new(
        a.Id, a.TeacherId, a.SchoolYear, a.CycleCode, a.LevelCode, a.Section, a.SubjectCode,
        a.SubjectLabel, a.Source, a.SourceFileName, a.DecisionSource, a.DecidedByUserId, a.DecidedAt,
        a.Confidence, a.IsActive);

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        // Completed plans stay registered through the outer commit (final gate);
        // an uncompleted plan must not trip the outer final gate after a
        // savepoint rollback.
        if (!completed)
        {
            context.CorrectionPlans.Remove(this);
        }
    }
}
