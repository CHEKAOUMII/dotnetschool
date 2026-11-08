using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class AssignmentCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<AssignmentCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly TeacherTeachingAssignment assignment;
    private readonly PropertyValues beforeValues;
    private readonly AssignmentCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly DateTime writeTime;
    private readonly string expectedDecisionSource;
    private readonly int? expectedDecidedByUserId;
    private readonly string expectedDecidedAt;
    private readonly bool expectedIsActive;
    private readonly string postStateHash;
    private readonly int initialAssignmentCount;
    private readonly IReadOnlyList<SavedOtherAssignmentState> otherAssignmentsBaseline;
    private readonly HashSet<int> priorAuditIds;
    private readonly IReadOnlyList<SavedAuditState> priorAuditsBaseline;
    private readonly SavedTeacherState? teacherBaseline;
    private readonly IReadOnlyList<SavedGradeFingerprint> initialGradesBaseline;

    private bool rowValidated;
    private bool auditValidated;
    private bool auditRegistered;
    private bool completed;
    private SavedAssignmentRowState? savedRow;
    private SavedAuditState? savedAudit;

    private AssignmentCorrectionPlan(
        Pencil2DbContext context,
        TeacherTeachingAssignment assignment,
        PropertyValues persisted,
        AssignmentCorrectionRequest request,
        ConfirmedCorrection confirmation,
        string decisionSource,
        int? decidedByUserId,
        string decidedAt,
        int initialAssignmentCount,
        IReadOnlyList<SavedOtherAssignmentState> otherAssignmentsBaseline,
        HashSet<int> priorAuditIds,
        IReadOnlyList<SavedAuditState> priorAuditsBaseline,
        SavedTeacherState? teacherBaseline,
        IReadOnlyList<SavedGradeFingerprint> initialGradesBaseline)
    {
        this.context = context;
        this.assignment = assignment;
        this.beforeValues = persisted.Clone();
        this.request = request;
        this.confirmation = confirmation;
        this.initialAssignmentCount = initialAssignmentCount;
        this.otherAssignmentsBaseline = otherAssignmentsBaseline;
        this.priorAuditIds = priorAuditIds;
        this.priorAuditsBaseline = priorAuditsBaseline;
        this.teacherBaseline = teacherBaseline;
        this.initialGradesBaseline = initialGradesBaseline;
        writeTime = context.UtcNow;

        expectedDecisionSource = decisionSource;
        expectedDecidedByUserId = decidedByUserId;
        expectedDecidedAt = decidedAt;
        expectedIsActive = !string.Equals(request.Confidence, AssignmentConfidence.Rejected, StringComparison.Ordinal);

        var postEntity = new TeacherTeachingAssignment
        {
            Id = assignment.Id,
            TeacherId = assignment.TeacherId,
            SchoolYear = assignment.SchoolYear,
            CycleCode = request.TargetCycleCode,
            LevelCode = assignment.LevelCode,
            Section = assignment.Section,
            SubjectCode = assignment.SubjectCode,
            SubjectLabel = assignment.SubjectLabel,
            Source = assignment.Source,
            SourceFileName = assignment.SourceFileName,
            DecisionSource = expectedDecisionSource,
            DecidedByUserId = expectedDecidedByUserId,
            DecidedAt = expectedDecidedAt,
            Confidence = request.Confidence,
            IsActive = expectedIsActive,
        };
        postStateHash = AssignmentCorrection.Fingerprint(postEntity);

        Audit = new AuditLogEntry
        {
            UtcAt = writeTime,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Updated,
            EntityType = "TeacherTeachingAssignment",
            EntityId = request.AssignmentId.ToString(CultureInfo.InvariantCulture),
            CycleCode = request.SourceCycleCode,
            Reason = confirmation.Reason,
            BeforeJson = AuditJson(
                (string)beforeValues[nameof(TeacherTeachingAssignment.CycleCode)]!,
                (string)beforeValues[nameof(TeacherTeachingAssignment.Confidence)]!,
                (string)beforeValues[nameof(TeacherTeachingAssignment.DecisionSource)]!,
                (int?)beforeValues[nameof(TeacherTeachingAssignment.DecidedByUserId)],
                (string?)beforeValues[nameof(TeacherTeachingAssignment.DecidedAt)],
                (bool)beforeValues[nameof(TeacherTeachingAssignment.IsActive)]!,
                request.ExpectedStateHash),
            AfterJson = AuditJson(
                request.TargetCycleCode,
                request.Confidence,
                expectedDecisionSource,
                expectedDecidedByUserId,
                expectedDecidedAt,
                expectedIsActive,
                postStateHash),
        };
    }

    internal AuditLogEntry Audit { get; }
    internal DateTime WriteTime => writeTime;

    internal static async Task<AssignmentCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        TeacherTeachingAssignment assignment,
        PropertyValues persisted,
        AssignmentCorrectionRequest request,
        ConfirmedCorrection confirmation,
        string decisionSource,
        int? decidedByUserId,
        string decidedAt,
        CancellationToken ct = default)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(AssignmentCorrection.For(request, confirmation.Operation.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The assignment correction does not match its confirmation.");
        }

        string targetEntityId = request.AssignmentId.ToString(CultureInfo.InvariantCulture);

        // Freeze prior audits baseline
        List<AuditLogEntry> priorAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == targetEntityId)
            .ToListAsync(ct).ConfigureAwait(false);
        var priorAuditIds = priorAudits.Select(a => a.Id).ToHashSet();
        var priorAuditsBaseline = priorAudits.Select(a => new SavedAuditState(
            a.Id, a.UtcAt, a.ActorUserId, a.Action, a.EntityType, a.EntityId, a.CycleCode, a.Reason, a.BeforeJson, a.AfterJson)).ToList();

        // Freeze other assignments for this teacher and year
        List<TeacherTeachingAssignment> teacherAssignments = await context.Set<TeacherTeachingAssignment>().AsNoTracking()
            .Where(a => a.TeacherId == assignment.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToListAsync(ct).ConfigureAwait(false);
        var otherAssignments = teacherAssignments
            .Where(a => a.Id != request.AssignmentId)
            .Select(a => new SavedOtherAssignmentState(
                a.Id, a.TeacherId, a.SchoolYear, a.CycleCode, a.LevelCode, a.Section, a.SubjectCode,
                a.SubjectLabel, a.Source, a.SourceFileName, a.DecisionSource, a.DecidedByUserId,
                a.DecidedAt, a.Confidence, a.IsActive))
            .ToList();

        // Freeze teacher baseline with full mapped state using IgnoreQueryFilters
        Teacher? teacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == assignment.TeacherId && t.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
        var teacherBaseline = teacher is null ? null : FromTeacher(teacher);

        // Freeze bounded related annual teacher-grade scope baseline using full mapped state fingerprints
        List<Pencil2.Domain.Grading.GradeRecord> initialGrades = await context.Grades.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.SchoolYear == request.SchoolYear && g.TeacherId == assignment.TeacherId)
            .OrderBy(g => g.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var initialGradesBaseline = initialGrades
            .Select(g => new SavedGradeFingerprint(g.Id, Pencil2.Application.Grades.GradeCorrection.Fingerprint(g)))
            .ToList();

        var plan = new AssignmentCorrectionPlan(
            context, assignment, persisted, request, confirmation, decisionSource, decidedByUserId, decidedAt,
            teacherAssignments.Count, otherAssignments, priorAuditIds, priorAuditsBaseline, teacherBaseline, initialGradesBaseline);
        context.AssignmentCorrectionPlans.Add(plan);
        return plan;
    }

    internal void Activate()
    {
        if (Ambient.Value is not null || !ReferenceEquals(ConfirmedCorrection.Current, confirmation))
        {
            throw new InvalidOperationException("The correction scope cannot be activated.");
        }

        confirmation.RequireValid();
        Ambient.Value = this;
    }

    public static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        AssignmentCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(AssignmentCorrection.For(plan.request, correction.Operation.CycleCode))
            && plan.Allows(entry);
    }

    internal void RegisterModified(TeacherTeachingAssignment row)
    {
        if (!ReferenceEquals(row, assignment))
        {
            throw new InvalidOperationException("Unexpected row modified in assignment correction plan.");
        }
    }

    internal void RegisterAudit()
    {
        auditRegistered = true;
    }

    internal bool Allows(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, assignment))
        {
            if (entry.State != EntityState.Modified || beforeValues is null)
            {
                return false;
            }

            // Invariant columns that must NOT change
            string[] immutableColumns =
            [
                nameof(TeacherTeachingAssignment.Id),
                nameof(TeacherTeachingAssignment.TeacherId),
                nameof(TeacherTeachingAssignment.SchoolYear),
                nameof(TeacherTeachingAssignment.LevelCode),
                nameof(TeacherTeachingAssignment.Section),
                nameof(TeacherTeachingAssignment.SubjectCode),
                nameof(TeacherTeachingAssignment.SubjectLabel),
                nameof(TeacherTeachingAssignment.Source),
                nameof(TeacherTeachingAssignment.SourceFileName),
            ];

            foreach (string col in immutableColumns)
            {
                if (!Equals(entry.OriginalValues[col], beforeValues[col])
                    || !Equals(entry.CurrentValues[col], beforeValues[col]))
                {
                    return false;
                }
            }

            if (!Equals(entry.CurrentValues[nameof(TeacherTeachingAssignment.CycleCode)], request.TargetCycleCode)
                || !Equals(entry.CurrentValues[nameof(TeacherTeachingAssignment.Confidence)], request.Confidence)
                || !Equals(entry.CurrentValues[nameof(TeacherTeachingAssignment.DecisionSource)], expectedDecisionSource)
                || !Equals(entry.CurrentValues[nameof(TeacherTeachingAssignment.DecidedByUserId)], expectedDecidedByUserId)
                || !Equals(entry.CurrentValues[nameof(TeacherTeachingAssignment.DecidedAt)], expectedDecidedAt)
                || !Equals(entry.CurrentValues[nameof(TeacherTeachingAssignment.IsActive)], expectedIsActive))
            {
                return false;
            }

            rowValidated = true;
            return true;
        }

        if (ReferenceEquals(entry.Entity, Audit))
        {
            if (entry.State == EntityState.Added
                && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                && Audit.Id == 0
                && MatchesAudit(Audit))
            {
                auditValidated = true;
                return true;
            }
            return false;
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
            throw new InvalidOperationException("The assignment correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!rowValidated || !auditValidated || !auditRegistered)
        {
            throw new InvalidOperationException("The assignment correction requires exactly one assignment and audit effect.");
        }

        string entityId = request.AssignmentId.ToString(CultureInfo.InvariantCulture);

        // 1. Audit verification against baseline
        List<AuditLogEntry> currentAudits = await context.AuditLog
            .AsNoTracking()
            .Where(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == entityId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        foreach (SavedAuditState baseline in priorAuditsBaseline)
        {
            AuditLogEntry? existing = currentAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null || !MatchesSavedAudit(existing, baseline))
            {
                throw new InvalidOperationException("Prior assignment audit evidence was altered or removed.");
            }
        }

        List<AuditLogEntry> newAudits = currentAudits.Where(a => !priorAuditIds.Contains(a.Id)).ToList();
        if (newAudits.Count != 1 || newAudits[0].Id != Audit.Id || !MatchesAudit(newAudits[0]))
        {
            throw new InvalidOperationException("The assignment correction evidence was not persisted exactly.");
        }

        if (currentAudits.Count != priorAuditIds.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected.");
        }

        AuditLogEntry audit = newAudits[0];

        // 2. Target row verification
        PropertyValues? storedAssignment = await context.Entry(assignment).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        if (storedAssignment is null)
        {
            throw new InvalidOperationException("The assignment record was not found after saving.");
        }

        int storedId = (int)storedAssignment[nameof(TeacherTeachingAssignment.Id)]!;
        int storedTeacherId = (int)storedAssignment[nameof(TeacherTeachingAssignment.TeacherId)]!;
        string storedSchoolYear = (string)storedAssignment[nameof(TeacherTeachingAssignment.SchoolYear)]!;
        string storedCycleCode = (string)storedAssignment[nameof(TeacherTeachingAssignment.CycleCode)]!;
        string storedDecisionSource = (string)storedAssignment[nameof(TeacherTeachingAssignment.DecisionSource)]!;
        int? storedDecidedByUserId = (int?)storedAssignment[nameof(TeacherTeachingAssignment.DecidedByUserId)];
        string? storedDecidedAt = (string?)storedAssignment[nameof(TeacherTeachingAssignment.DecidedAt)];
        string storedConfidence = (string)storedAssignment[nameof(TeacherTeachingAssignment.Confidence)]!;
        bool storedIsActive = (bool)storedAssignment[nameof(TeacherTeachingAssignment.IsActive)]!;

        int expectedTeacherId = (int)beforeValues[nameof(TeacherTeachingAssignment.TeacherId)]!;

        if (storedId != request.AssignmentId
            || storedTeacherId != expectedTeacherId
            || storedSchoolYear != request.SchoolYear
            || storedCycleCode != request.TargetCycleCode
            || storedConfidence != request.Confidence
            || storedDecisionSource != expectedDecisionSource
            || storedDecidedByUserId != expectedDecidedByUserId
            || storedDecidedAt != expectedDecidedAt
            || storedIsActive != expectedIsActive)
        {
            throw new InvalidOperationException("The persisted assignment differs from the confirmed correction.");
        }

        string[] immutableColumns =
        [
            nameof(TeacherTeachingAssignment.TeacherId),
            nameof(TeacherTeachingAssignment.SchoolYear),
            nameof(TeacherTeachingAssignment.LevelCode),
            nameof(TeacherTeachingAssignment.Section),
            nameof(TeacherTeachingAssignment.SubjectCode),
            nameof(TeacherTeachingAssignment.SubjectLabel),
            nameof(TeacherTeachingAssignment.Source),
            nameof(TeacherTeachingAssignment.SourceFileName),
        ];

        foreach (string col in immutableColumns)
        {
            if (!Equals(storedAssignment[col], beforeValues[col]))
            {
                throw new InvalidOperationException("An unpermitted assignment property was modified.");
            }
        }

        // 3. Verify scoped rows (other assignments, teacher, grades)
        await VerifyScopeAsync(ct).ConfigureAwait(false);

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The assignment correction left unsaved changes.");
        }

        savedRow = new SavedAssignmentRowState(
            request.AssignmentId,
            expectedTeacherId,
            request.SchoolYear,
            request.TargetCycleCode,
            (string?)beforeValues[nameof(TeacherTeachingAssignment.LevelCode)],
            (string?)beforeValues[nameof(TeacherTeachingAssignment.Section)],
            (string?)beforeValues[nameof(TeacherTeachingAssignment.SubjectCode)],
            (string?)beforeValues[nameof(TeacherTeachingAssignment.SubjectLabel)],
            (string)beforeValues[nameof(TeacherTeachingAssignment.Source)]!,
            (string?)beforeValues[nameof(TeacherTeachingAssignment.SourceFileName)],
            expectedDecisionSource,
            expectedDecidedByUserId,
            expectedDecidedAt,
            request.Confidence,
            expectedIsActive);

        savedAudit = new SavedAuditState(
            audit.Id,
            audit.UtcAt,
            audit.ActorUserId,
            audit.Action,
            audit.EntityType,
            audit.EntityId,
            audit.CycleCode,
            audit.Reason,
            audit.BeforeJson,
            audit.AfterJson);

        completed = true;
        confirmation.RequireValid();
    }

    private async Task VerifyScopeAsync(CancellationToken ct)
    {
        List<TeacherTeachingAssignment> currentAssignments = await context.Set<TeacherTeachingAssignment>()
            .AsNoTracking()
            .Where(a => a.TeacherId == assignment.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (currentAssignments.Count != initialAssignmentCount)
        {
            throw new InvalidOperationException("The number of assignments changed unexpectedly.");
        }

        foreach (SavedOtherAssignmentState baseline in otherAssignmentsBaseline)
        {
            TeacherTeachingAssignment? current = currentAssignments.SingleOrDefault(a => a.Id == baseline.Id);
            if (current is null
                || current.TeacherId != baseline.TeacherId
                || current.SchoolYear != baseline.SchoolYear
                || current.CycleCode != baseline.CycleCode
                || current.LevelCode != baseline.LevelCode
                || current.Section != baseline.Section
                || current.SubjectCode != baseline.SubjectCode
                || current.SubjectLabel != baseline.SubjectLabel
                || current.Source != baseline.Source
                || current.SourceFileName != baseline.SourceFileName
                || current.DecisionSource != baseline.DecisionSource
                || current.DecidedByUserId != baseline.DecidedByUserId
                || current.DecidedAt != baseline.DecidedAt
                || current.Confidence != baseline.Confidence
                || current.IsActive != baseline.IsActive)
            {
                throw new InvalidOperationException("An unpermitted other teaching assignment was modified.");
            }
        }

        if (teacherBaseline is not null)
        {
            Teacher? teacher = await context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(t => t.Id == assignment.TeacherId && t.SchoolYear == request.SchoolYear, ct).ConfigureAwait(false);
            if (teacher is null || !MatchesSavedTeacher(teacher, teacherBaseline))
            {
                throw new InvalidOperationException("The teacher entity was unexpectedly modified.");
            }
        }

        List<Pencil2.Domain.Grading.GradeRecord> currentGrades = await context.Grades.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.SchoolYear == request.SchoolYear && g.TeacherId == assignment.TeacherId)
            .OrderBy(g => g.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        if (currentGrades.Count != initialGradesBaseline.Count)
        {
            throw new InvalidOperationException("Grade rows were modified during assignment review.");
        }

        foreach (SavedGradeFingerprint baseline in initialGradesBaseline)
        {
            Pencil2.Domain.Grading.GradeRecord? current = currentGrades.SingleOrDefault(g => g.Id == baseline.Id);
            if (current is null || Pencil2.Application.Grades.GradeCorrection.Fingerprint(current) != baseline.Fingerprint)
            {
                throw new InvalidOperationException("Grade rows were modified during assignment review.");
            }
        }

        if (currentGrades.Any(g => initialGradesBaseline.All(b => b.Id != g.Id)))
        {
            throw new InvalidOperationException("Grade rows were modified during assignment review.");
        }
    }

    internal void RequireFinalCommit()
    {
        confirmation.RequireValid();
        if (!completed || savedRow is null || savedAudit is null)
        {
            throw new InvalidOperationException("The assignment correction was not complete at final commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        TeacherTeachingAssignment? actualRow = context.Set<TeacherTeachingAssignment>()
            .AsNoTracking()
            .SingleOrDefault(r => r.Id == savedRow.Id);
        if (actualRow is null || !MatchesSavedRow(actualRow, savedRow))
        {
            throw new InvalidOperationException("The persisted assignment changed before final commit.");
        }

        string entityId = request.AssignmentId.ToString(CultureInfo.InvariantCulture);
        List<AuditLogEntry> actualAudits = context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "TeacherTeachingAssignment" && a.EntityId == entityId)
            .ToList();

        foreach (SavedAuditState baseline in priorAuditsBaseline)
        {
            AuditLogEntry? existing = actualAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null || !MatchesSavedAudit(existing, baseline))
            {
                throw new InvalidOperationException("Prior assignment audit evidence changed before final commit.");
            }
        }

        List<AuditLogEntry> newAudits = actualAudits.Where(a => !priorAuditIds.Contains(a.Id)).ToList();
        if (newAudits.Count != 1 || newAudits[0].Id != savedAudit.Id || !MatchesSavedAudit(newAudits[0], savedAudit))
        {
            throw new InvalidOperationException("The persisted assignment audit changed before final commit.");
        }

        if (actualAudits.Count != priorAuditIds.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected before final commit.");
        }

        List<TeacherTeachingAssignment> finalAssignments = context.Set<TeacherTeachingAssignment>()
            .AsNoTracking()
            .Where(a => a.TeacherId == assignment.TeacherId && a.SchoolYear == request.SchoolYear)
            .ToList();

        if (finalAssignments.Count != initialAssignmentCount)
        {
            throw new InvalidOperationException("Assignment count changed before final commit.");
        }

        foreach (SavedOtherAssignmentState baseline in otherAssignmentsBaseline)
        {
            TeacherTeachingAssignment? current = finalAssignments.SingleOrDefault(a => a.Id == baseline.Id);
            if (current is null
                || current.TeacherId != baseline.TeacherId
                || current.SchoolYear != baseline.SchoolYear
                || current.CycleCode != baseline.CycleCode
                || current.LevelCode != baseline.LevelCode
                || current.Section != baseline.Section
                || current.SubjectCode != baseline.SubjectCode
                || current.SubjectLabel != baseline.SubjectLabel
                || current.Source != baseline.Source
                || current.SourceFileName != baseline.SourceFileName
                || current.DecisionSource != baseline.DecisionSource
                || current.DecidedByUserId != baseline.DecidedByUserId
                || current.DecidedAt != baseline.DecidedAt
                || current.Confidence != baseline.Confidence
                || current.IsActive != baseline.IsActive)
            {
                throw new InvalidOperationException("An unpermitted other teaching assignment changed before final commit.");
            }
        }

        if (teacherBaseline is not null)
        {
            Teacher? finalTeacher = context.Teachers.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefault(t => t.Id == assignment.TeacherId && t.SchoolYear == request.SchoolYear);
            if (finalTeacher is null || !MatchesSavedTeacher(finalTeacher, teacherBaseline))
            {
                throw new InvalidOperationException("The teacher entity changed before final commit.");
            }
        }

        List<Pencil2.Domain.Grading.GradeRecord> finalGrades = context.Grades.IgnoreQueryFilters().AsNoTracking()
            .Where(g => g.SchoolYear == request.SchoolYear && g.TeacherId == assignment.TeacherId)
            .OrderBy(g => g.Id)
            .ToList();
        if (finalGrades.Count != initialGradesBaseline.Count)
        {
            throw new InvalidOperationException("Grade rows changed before final commit.");
        }

        foreach (SavedGradeFingerprint baseline in initialGradesBaseline)
        {
            Pencil2.Domain.Grading.GradeRecord? current = finalGrades.SingleOrDefault(g => g.Id == baseline.Id);
            if (current is null || Pencil2.Application.Grades.GradeCorrection.Fingerprint(current) != baseline.Fingerprint)
            {
                throw new InvalidOperationException("Grade rows changed before final commit.");
            }
        }

        if (finalGrades.Any(g => initialGradesBaseline.All(b => b.Id != g.Id)))
        {
            throw new InvalidOperationException("Grade rows changed before final commit.");
        }

        confirmation.RequireValid();
    }

    private static bool MatchesSavedRow(TeacherTeachingAssignment actual, SavedAssignmentRowState saved) =>
        actual.Id == saved.Id
        && actual.TeacherId == saved.TeacherId
        && actual.SchoolYear == saved.SchoolYear
        && actual.CycleCode == saved.CycleCode
        && string.Equals(actual.LevelCode, saved.LevelCode, StringComparison.Ordinal)
        && string.Equals(actual.Section, saved.Section, StringComparison.Ordinal)
        && string.Equals(actual.SubjectCode, saved.SubjectCode, StringComparison.Ordinal)
        && string.Equals(actual.SubjectLabel, saved.SubjectLabel, StringComparison.Ordinal)
        && string.Equals(actual.Source, saved.Source, StringComparison.Ordinal)
        && string.Equals(actual.SourceFileName, saved.SourceFileName, StringComparison.Ordinal)
        && string.Equals(actual.DecisionSource, saved.DecisionSource, StringComparison.Ordinal)
        && actual.DecidedByUserId == saved.DecidedByUserId
        && string.Equals(actual.DecidedAt, saved.DecidedAt, StringComparison.Ordinal)
        && string.Equals(actual.Confidence, saved.Confidence, StringComparison.Ordinal)
        && actual.IsActive == saved.IsActive;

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

    private static SavedTeacherState FromTeacher(Teacher t) =>
        new(
            t.Id,
            t.SchoolYear,
            t.FullName,
            t.Ppr,
            t.Subject,
            t.FunctionCode,
            t.Phone,
            t.Email,
            t.FullNameFr,
            t.Cin,
            t.Gender,
            t.Cadre,
            t.Grade,
            t.Echelon,
            t.FunctionTitle,
            t.SpecialtySubject,
            t.BirthDate,
            t.BirthPlace,
            t.HireDate,
            t.MaritalStatus,
            t.Address,
            t.Source,
            t.IsSurplus,
            t.Position,
            t.Statut,
            t.ScopeType,
            t.IsAssigned,
            t.Active,
            t.CreatedAt,
            t.UpdatedAt,
            t.DeletedAt);

    private static bool MatchesSavedTeacher(Teacher actual, SavedTeacherState saved) =>
        actual.Id == saved.Id
        && string.Equals(actual.SchoolYear, saved.SchoolYear, StringComparison.Ordinal)
        && string.Equals(actual.FullName, saved.FullName, StringComparison.Ordinal)
        && string.Equals(actual.Ppr, saved.Ppr, StringComparison.Ordinal)
        && string.Equals(actual.Subject, saved.Subject, StringComparison.Ordinal)
        && string.Equals(actual.FunctionCode, saved.FunctionCode, StringComparison.Ordinal)
        && string.Equals(actual.Phone, saved.Phone, StringComparison.Ordinal)
        && string.Equals(actual.Email, saved.Email, StringComparison.Ordinal)
        && string.Equals(actual.FullNameFr, saved.FullNameFr, StringComparison.Ordinal)
        && string.Equals(actual.Cin, saved.Cin, StringComparison.Ordinal)
        && string.Equals(actual.Gender, saved.Gender, StringComparison.Ordinal)
        && string.Equals(actual.Cadre, saved.Cadre, StringComparison.Ordinal)
        && string.Equals(actual.Grade, saved.Grade, StringComparison.Ordinal)
        && actual.Echelon == saved.Echelon
        && string.Equals(actual.FunctionTitle, saved.FunctionTitle, StringComparison.Ordinal)
        && string.Equals(actual.SpecialtySubject, saved.SpecialtySubject, StringComparison.Ordinal)
        && string.Equals(actual.BirthDate, saved.BirthDate, StringComparison.Ordinal)
        && string.Equals(actual.BirthPlace, saved.BirthPlace, StringComparison.Ordinal)
        && string.Equals(actual.HireDate, saved.HireDate, StringComparison.Ordinal)
        && string.Equals(actual.MaritalStatus, saved.MaritalStatus, StringComparison.Ordinal)
        && string.Equals(actual.Address, saved.Address, StringComparison.Ordinal)
        && string.Equals(actual.Source, saved.Source, StringComparison.Ordinal)
        && actual.IsSurplus == saved.IsSurplus
        && string.Equals(actual.Position, saved.Position, StringComparison.Ordinal)
        && string.Equals(actual.Statut, saved.Statut, StringComparison.Ordinal)
        && string.Equals(actual.ScopeType, saved.ScopeType, StringComparison.Ordinal)
        && actual.IsAssigned == saved.IsAssigned
        && actual.Active == saved.Active
        && actual.CreatedAt == saved.CreatedAt
        && actual.UpdatedAt == saved.UpdatedAt
        && actual.DeletedAt == saved.DeletedAt;

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == writeTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == AuditAction.Updated
        && audit.EntityType == "TeacherTeachingAssignment"
        && audit.EntityId == request.AssignmentId.ToString(CultureInfo.InvariantCulture)
        && audit.CycleCode == request.SourceCycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == AuditJson(
            (string)beforeValues[nameof(TeacherTeachingAssignment.CycleCode)]!,
            (string)beforeValues[nameof(TeacherTeachingAssignment.Confidence)]!,
            (string)beforeValues[nameof(TeacherTeachingAssignment.DecisionSource)]!,
            (int?)beforeValues[nameof(TeacherTeachingAssignment.DecidedByUserId)],
            (string?)beforeValues[nameof(TeacherTeachingAssignment.DecidedAt)],
            (bool)beforeValues[nameof(TeacherTeachingAssignment.IsActive)]!,
            request.ExpectedStateHash)
        && audit.AfterJson == AuditJson(
            request.TargetCycleCode,
            request.Confidence,
            expectedDecisionSource,
            expectedDecidedByUserId,
            expectedDecidedAt,
            expectedIsActive,
            postStateHash);

    private static string AuditJson(
        string cycleCode,
        string confidence,
        string decisionSource,
        int? decidedByUserId,
        string? decidedAt,
        bool isActive,
        string stateHash)
    {
        return JsonSerializer.Serialize(new
        {
            operation = AssignmentCorrection.Operation,
            cycleCode,
            confidence,
            decisionSource,
            decidedByUserId,
            decidedAt,
            isActive,
            stateHash,
        });
    }

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        if (!completed)
        {
            context.AssignmentCorrectionPlans.Remove(this);
        }
    }

    private sealed record SavedAssignmentRowState(
        int Id,
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        string? LevelCode,
        string? Section,
        string? SubjectCode,
        string? SubjectLabel,
        string Source,
        string? SourceFileName,
        string DecisionSource,
        int? DecidedByUserId,
        string? DecidedAt,
        string Confidence,
        bool IsActive);

    private sealed record SavedAuditState(
        int Id,
        DateTime UtcAt,
        long? ActorUserId,
        AuditAction Action,
        string EntityType,
        string EntityId,
        string? CycleCode,
        string? Reason,
        string? BeforeJson,
        string? AfterJson);

    private sealed record SavedOtherAssignmentState(
        int Id,
        int TeacherId,
        string SchoolYear,
        string CycleCode,
        string? LevelCode,
        string? Section,
        string? SubjectCode,
        string? SubjectLabel,
        string Source,
        string? SourceFileName,
        string DecisionSource,
        int? DecidedByUserId,
        string? DecidedAt,
        string Confidence,
        bool IsActive);

    private sealed record SavedGradeFingerprint(
        int Id,
        string Fingerprint);

    private sealed record SavedTeacherState(
        int Id,
        string SchoolYear,
        string FullName,
        string? Ppr,
        string? Subject,
        string? FunctionCode,
        string? Phone,
        string? Email,
        string? FullNameFr,
        string? Cin,
        string? Gender,
        string? Cadre,
        string? Grade,
        int? Echelon,
        string? FunctionTitle,
        string? SpecialtySubject,
        string? BirthDate,
        string? BirthPlace,
        string? HireDate,
        string? MaritalStatus,
        string? Address,
        string? Source,
        bool IsSurplus,
        string? Position,
        string? Statut,
        string? ScopeType,
        bool IsAssigned,
        bool Active,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);
}
