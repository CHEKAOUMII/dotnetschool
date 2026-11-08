using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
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
    private bool rowValidated;
    private bool auditValidated;
    private bool auditRegistered;
    private bool completed;
    private SavedRowState? savedRow;
    private SavedAuditState? savedAudit;

    private AssignmentCorrectionPlan(
        Pencil2DbContext context,
        TeacherTeachingAssignment assignment,
        PropertyValues persisted,
        AssignmentCorrectionRequest request,
        ConfirmedCorrection confirmation,
        string decisionSource,
        int? decidedByUserId,
        string decidedAt)
    {
        this.context = context;
        this.assignment = assignment;
        this.beforeValues = persisted.Clone();
        this.request = request;
        this.confirmation = confirmation;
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
            CycleCode = request.TargetCycleCode,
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

    internal static AssignmentCorrectionPlan Enter(
        Pencil2DbContext context,
        TeacherTeachingAssignment assignment,
        PropertyValues persisted,
        AssignmentCorrectionRequest request,
        ConfirmedCorrection confirmation,
        string decisionSource,
        int? decidedByUserId,
        string decidedAt)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(AssignmentCorrection.For(request, confirmation.Operation.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The assignment correction does not match its confirmation.");
        }

        var plan = new AssignmentCorrectionPlan(
            context, assignment, persisted, request, confirmation, decisionSource, decidedByUserId, decidedAt);
        Ambient.Value = plan;
        context.AssignmentCorrectionPlans.Add(plan);
        return plan;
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
        List<AuditLogEntry> persistedAudits = await context.AuditLog
            .AsNoTracking()
            .Where(a => a.EntityType == "TeacherTeachingAssignment"
                && a.EntityId == entityId
                && a.UtcAt >= writeTime)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (persistedAudits.Count != 1 || persistedAudits[0].Id != Audit.Id || !MatchesAudit(persistedAudits[0]))
        {
            throw new InvalidOperationException("The assignment correction evidence was not persisted exactly.");
        }

        AuditLogEntry audit = persistedAudits[0];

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

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The assignment correction left unsaved changes.");
        }

        savedRow = new SavedRowState(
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
            .Where(a => a.EntityType == "TeacherTeachingAssignment"
                && a.EntityId == entityId
                && a.UtcAt >= writeTime)
            .ToList();

        if (actualAudits.Count != 1 || actualAudits[0].Id != savedAudit.Id || !MatchesSavedAudit(actualAudits[0], savedAudit))
        {
            throw new InvalidOperationException("The persisted assignment audit changed before final commit.");
        }

        confirmation.RequireValid();
    }

    private static bool MatchesSavedRow(TeacherTeachingAssignment actual, SavedRowState saved) =>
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

    private bool MatchesAudit(AuditLogEntry audit) =>
        audit.UtcAt == writeTime
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == AuditAction.Updated
        && audit.EntityType == "TeacherTeachingAssignment"
        && audit.EntityId == request.AssignmentId.ToString(CultureInfo.InvariantCulture)
        && audit.CycleCode == request.TargetCycleCode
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

    private string AuditJson(
        string cycleCode,
        string confidence,
        string decisionSource,
        int? decidedByUserId,
        string? decidedAt,
        bool isActive,
        string stateHash) =>
        JsonSerializer.Serialize(new
        {
            operation = AssignmentCorrection.Operation,
            assignmentId = request.AssignmentId,
            schoolYear = request.SchoolYear,
            cycleCode,
            confidence,
            decisionSource,
            decidedByUserId,
            decidedAt,
            isActive,
            stateHash,
        });

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
    }

    private sealed record SavedRowState(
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
}
