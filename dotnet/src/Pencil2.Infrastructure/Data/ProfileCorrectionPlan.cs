using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Profile;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal enum ProfileCorrectionPhase
{
    UpdatingRow,
    InsertingRow,
    InsertingAudit,
}

internal sealed class ProfileCorrectionPlan : IDisposable, ICorrectionPlan
{
    private static readonly AsyncLocal<ProfileCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext context;
    private readonly StudentProfileData profileData;
    private readonly PropertyValues? beforeValues;
    private readonly bool isNew;
    private readonly ProfileCorrectionRequest request;
    private readonly ConfirmedCorrection confirmation;
    private readonly DateTime startTime;
    private readonly string? oldSanitizedJsonHash;
    private readonly string proposedSanitizedJsonHash;
    private readonly string expectedUpdatedBy;
    private readonly DateTime? beforeUpdatedAt;
    private readonly int initialTabsCount;
    private readonly IReadOnlyList<OtherTabState> otherTabsBaseline;
    private readonly IReadOnlyList<AuditBaselineEntry> initialAuditsBaseline;
    private readonly IReadOnlyList<RiskState> initialRisksBaseline;
    private readonly AnnualStudentState annualStudentBaseline;

    private ProfileCorrectionPhase phase;
    private AuditLogEntry? _audit;
    private string? postStateHash;
    private string? expectedBeforeJson;
    private string? expectedAfterJson;
    private int permittedGeneratedId;
    private DateTime permittedGeneratedCreatedAt;
    private DateTime permittedGeneratedUpdatedAt;
    private bool rowValidated;
    private bool auditValidated;
    private bool completed;
    private SavedRowState? savedRow;
    private SavedAuditState? savedAudit;

    private ProfileCorrectionPlan(
        Pencil2DbContext context,
        StudentProfileData profileData,
        PropertyValues? persisted,
        ProfileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew,
        int initialTabsCount,
        IReadOnlyList<OtherTabState> otherTabsBaseline,
        IReadOnlyList<AuditBaselineEntry> initialAuditsBaseline,
        IReadOnlyList<RiskState> initialRisksBaseline,
        AnnualStudentState annualStudentBaseline)
    {
        this.context = context;
        this.profileData = profileData;
        this.beforeValues = persisted?.Clone();
        this.isNew = isNew;
        this.request = request;
        this.confirmation = confirmation;
        this.initialTabsCount = initialTabsCount;
        this.otherTabsBaseline = otherTabsBaseline;
        this.initialAuditsBaseline = initialAuditsBaseline;
        this.initialRisksBaseline = initialRisksBaseline;
        this.annualStudentBaseline = annualStudentBaseline;
        startTime = context.UtcNow;
        expectedUpdatedBy = confirmation.ActorId.ToString(CultureInfo.InvariantCulture);

        if (!isNew && persisted is not null)
        {
            beforeUpdatedAt = (DateTime?)persisted[nameof(StudentProfileData.UpdatedAt)];
            string oldJson = (string)persisted[nameof(StudentProfileData.DataJson)]!;
            SaveTabResult oldSanitizeResult = ProfileTabSanitizer.Sanitize(request.TabKey, oldJson, out string sanitizedOld);
            if (!oldSanitizeResult.Ok)
            {
                throw new InvalidOperationException("Persisted tab data is corrupt.");
            }
            oldSanitizedJsonHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sanitizedOld)));
            phase = ProfileCorrectionPhase.UpdatingRow;
        }
        else
        {
            phase = ProfileCorrectionPhase.InsertingRow;
        }

        proposedSanitizedJsonHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(request.ProposedDataJson)));
    }

    internal AuditLogEntry Audit => _audit ?? throw new InvalidOperationException("Audit entry has not been initialized.");
    internal DateTime StartTime => startTime;
    internal string ExpectedUpdatedBy => expectedUpdatedBy;

    internal static async Task<ProfileCorrectionPlan> EnterAsync(
        Pencil2DbContext context,
        StudentProfileData profileData,
        PropertyValues? persisted,
        ProfileCorrectionRequest request,
        ConfirmedCorrection confirmation,
        bool isNew,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        if (Ambient.Value is not null
            || !confirmation.Matches(ProfileCorrection.For(request, request.CycleCode))
            || confirmation.Reason != request.Reason.Trim())
        {
            throw new InvalidOperationException("The profile correction does not match its confirmation.");
        }

        SchoolYearCalendar.ValidateSchoolYear(request.SchoolYear);
        string currentYear = SchoolYearCalendar.FromTimeProvider(clock ?? TimeProvider.System);
        if (string.CompareOrdinal(request.SchoolYear, currentYear) >= 0)
        {
            throw new BusinessRuleException(
                "التصحيح مخصص للسنوات السابقة فقط.", AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        // Capture immutable before-scope baseline using IgnoreQueryFilters so deleted rows are preserved consistently.
        // Exclude ONLY the exact live target row modified (if not new); on create exclude NONE of pre-existing rows (including deleted same-key rows).
        int? targetRowIdToExclude = isNew ? null : (persisted is not null ? (int)persisted[nameof(StudentProfileData.Id)]! : profileData.Id);

        string targetEntityId = $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}";
        List<StudentProfileData> currentTabs = await context.StudentProfileData
            .IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StudentCode == request.StudentCode && x.SchoolYear == request.SchoolYear && x.CycleCode == request.CycleCode)
            .ToListAsync(ct).ConfigureAwait(false);

        var otherTabs = currentTabs
            .Where(t => targetRowIdToExclude is null || t.Id != targetRowIdToExclude.Value)
            .Select(t => new OtherTabState(
                t.Id,
                t.StudentId,
                t.StudentCode,
                t.SchoolYear,
                t.CycleCode,
                t.TabKey,
                t.DataJson,
                t.UpdatedBy,
                t.CreatedAt,
                t.UpdatedAt,
                t.DeletedAt))
            .ToList();

        List<AuditBaselineEntry> initialAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "StudentProfileData" && a.EntityId == targetEntityId)
            .OrderBy(a => a.Id)
            .Select(a => new AuditBaselineEntry(
                a.Id,
                a.UtcAt,
                a.ActorUserId,
                a.Action,
                a.EntityType,
                a.EntityId,
                a.CycleCode,
                a.Reason,
                a.BeforeJson,
                a.AfterJson))
            .ToListAsync(ct).ConfigureAwait(false);

        List<StudentRiskSnapshot> riskRows = await context.StudentRiskSnapshots
            .IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.StudentCode == request.StudentCode && r.SchoolYear == request.SchoolYear)
            .OrderBy(r => r.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var initialRisks = riskRows
            .Select(r => new RiskState(
                r.Id,
                r.StudentId,
                r.StudentCode,
                r.SchoolYear,
                r.RiskScore,
                r.RiskLevel,
                r.UpdatedBy,
                r.CreatedAt,
                r.UpdatedAt,
                r.DeletedAt))
            .ToList();

        // Capture the full linked annual Student baseline from an independent
        // persisted read (not the mutable tracked entity). SQL plus Reload can
        // leave the tracker Unchanged, so only a fresh AsNoTracking comparison
        // at completion and final commit can prove enrollment immutability.
        Student? annualStudent = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Id == request.StudentId, ct)
            .ConfigureAwait(false);

        if (annualStudent is null
            || annualStudent.Code != request.StudentCode
            || annualStudent.SchoolYear != request.SchoolYear
            || annualStudent.CycleCode != request.CycleCode)
        {
            throw new InvalidOperationException("The linked annual student record does not match trusted database state.");
        }

        var annualStudentBaseline = new AnnualStudentState(
            annualStudent.Id,
            annualStudent.Code,
            annualStudent.FullName,
            annualStudent.FamilyName,
            annualStudent.NormalizedFullName,
            annualStudent.NormalizerVersion,
            annualStudent.BirthDate,
            annualStudent.BirthPlace,
            annualStudent.Gender,
            annualStudent.Section,
            annualStudent.Level,
            annualStudent.SchoolName,
            annualStudent.SchoolYear,
            annualStudent.Status,
            annualStudent.RegistrationType,
            annualStudent.CycleCode,
            annualStudent.CreatedAt,
            annualStudent.UpdatedAt,
            annualStudent.DeletedAt);

        var plan = new ProfileCorrectionPlan(
            context, profileData, persisted, request, confirmation, isNew,
            currentTabs.Count, otherTabs, initialAudits, initialRisks, annualStudentBaseline);

        context.CorrectionPlans.Add(plan);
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
        ProfileCorrectionPlan? plan = Ambient.Value;
        return plan is not null
            && ReferenceEquals(db, plan.context)
            && ReferenceEquals(correction, plan.confirmation)
            && correction.Matches(ProfileCorrection.For(plan.request, plan.request.CycleCode))
            && plan.Allows(entry);
    }

    internal void SetPhase(ProfileCorrectionPhase nextPhase)
    {
        phase = nextPhase;
    }

    internal void InitializeUpdateAudit(DateTime actualUpdatedAt)
    {
        if (isNew || phase != ProfileCorrectionPhase.InsertingAudit)
        {
            throw new InvalidOperationException("Cannot initialize update audit in current phase.");
        }

        if (actualUpdatedAt.Kind != DateTimeKind.Utc
            || actualUpdatedAt.Ticks % TimeSpan.TicksPerMillisecond != 0
            || actualUpdatedAt < startTime
            || actualUpdatedAt > context.UtcNow)
        {
            throw new InvalidOperationException("Persisted update timestamp violates documented UTC-ms/time-range constraints.");
        }

        int existingId = (int)beforeValues![nameof(StudentProfileData.Id)]!;
        DateTime existingCreatedAt = (DateTime)beforeValues[nameof(StudentProfileData.CreatedAt)]!;

        permittedGeneratedId = existingId;
        permittedGeneratedCreatedAt = existingCreatedAt;
        permittedGeneratedUpdatedAt = actualUpdatedAt;

        var postEntity = new StudentProfileData
        {
            Id = existingId,
            StudentId = request.StudentId,
            StudentCode = request.StudentCode,
            SchoolYear = request.SchoolYear,
            CycleCode = request.CycleCode,
            TabKey = request.TabKey,
            DataJson = request.ProposedDataJson,
            UpdatedBy = expectedUpdatedBy,
            CreatedAt = existingCreatedAt,
            UpdatedAt = actualUpdatedAt,
            DeletedAt = null,
        };
        postStateHash = ProfileCorrection.Fingerprint(postEntity);

        expectedBeforeJson = AuditJson(beforeUpdatedAt, request.ExpectedStateHash, oldSanitizedJsonHash);
        expectedAfterJson = AuditJson(actualUpdatedAt, postStateHash, proposedSanitizedJsonHash);

        _audit = new AuditLogEntry
        {
            UtcAt = actualUpdatedAt,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Updated,
            EntityType = "StudentProfileData",
            EntityId = $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}",
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = expectedBeforeJson,
            AfterJson = expectedAfterJson,
        };
    }

    internal void InitializeNewRowAudit(int generatedId, DateTime generatedCreatedAt, DateTime generatedUpdatedAt)
    {
        if (!isNew || phase != ProfileCorrectionPhase.InsertingAudit)
        {
            throw new InvalidOperationException("Cannot initialize new row audit in current phase.");
        }

        if (generatedId <= 0)
        {
            throw new InvalidOperationException("Generated identity must be positive.");
        }

        if (generatedCreatedAt.Kind != DateTimeKind.Utc
            || generatedCreatedAt.Ticks % TimeSpan.TicksPerMillisecond != 0
            || generatedCreatedAt < startTime
            || generatedCreatedAt > context.UtcNow)
        {
            throw new InvalidOperationException("Generated CreatedAt violates documented UTC-ms/time-range constraints.");
        }

        if (generatedUpdatedAt.Kind != DateTimeKind.Utc
            || generatedUpdatedAt.Ticks % TimeSpan.TicksPerMillisecond != 0
            || generatedUpdatedAt < generatedCreatedAt
            || generatedUpdatedAt > context.UtcNow)
        {
            throw new InvalidOperationException("Generated UpdatedAt violates documented UTC-ms/time-range constraints.");
        }

        permittedGeneratedId = generatedId;
        permittedGeneratedCreatedAt = generatedCreatedAt;
        permittedGeneratedUpdatedAt = generatedUpdatedAt;

        var postEntity = new StudentProfileData
        {
            Id = generatedId,
            StudentId = request.StudentId,
            StudentCode = request.StudentCode,
            SchoolYear = request.SchoolYear,
            CycleCode = request.CycleCode,
            TabKey = request.TabKey,
            DataJson = request.ProposedDataJson,
            UpdatedBy = expectedUpdatedBy,
            CreatedAt = generatedCreatedAt,
            UpdatedAt = generatedUpdatedAt,
            DeletedAt = null,
        };
        postStateHash = ProfileCorrection.Fingerprint(postEntity);

        expectedBeforeJson = AuditJson(null, request.ExpectedStateHash, null);
        expectedAfterJson = AuditJson(generatedUpdatedAt, postStateHash, proposedSanitizedJsonHash);

        _audit = new AuditLogEntry
        {
            UtcAt = generatedUpdatedAt,
            ActorUserId = confirmation.ActorId,
            Action = AuditAction.Created,
            EntityType = "StudentProfileData",
            EntityId = $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}",
            CycleCode = request.CycleCode,
            Reason = confirmation.Reason,
            BeforeJson = expectedBeforeJson,
            AfterJson = expectedAfterJson,
        };
    }

    internal bool Allows(EntityEntry entry)
    {
        if (phase == ProfileCorrectionPhase.InsertingRow)
        {
            if (ReferenceEquals(entry.Entity, profileData))
            {
                if (entry.State != EntityState.Added)
                {
                    return false;
                }
                if (profileData.StudentId != request.StudentId
                    || profileData.StudentCode != request.StudentCode
                    || profileData.SchoolYear != request.SchoolYear
                    || profileData.CycleCode != request.CycleCode
                    || profileData.TabKey != request.TabKey
                    || profileData.DataJson != request.ProposedDataJson
                    || profileData.UpdatedBy != expectedUpdatedBy
                    || profileData.DeletedAt is not null)
                {
                    return false;
                }
                rowValidated = true;
                return true;
            }
            return false;
        }

        if (phase == ProfileCorrectionPhase.UpdatingRow)
        {
            if (ReferenceEquals(entry.Entity, profileData))
            {
                if (entry.State != EntityState.Modified || beforeValues is null)
                {
                    return false;
                }

                foreach (var property in beforeValues.Properties)
                {
                    string name = property.Name;
                    if (name is nameof(StudentProfileData.DataJson)
                        or nameof(StudentProfileData.UpdatedBy)
                        or nameof(StudentProfileData.UpdatedAt))
                    {
                        continue;
                    }

                    if (!Equals(entry.OriginalValues[name], beforeValues[name])
                        || !Equals(entry.CurrentValues[name], beforeValues[name]))
                    {
                        return false;
                    }
                }

                if (!Equals(entry.CurrentValues[nameof(StudentProfileData.DataJson)], request.ProposedDataJson)
                    || !Equals(entry.CurrentValues[nameof(StudentProfileData.UpdatedBy)], expectedUpdatedBy)
                    || profileData.DeletedAt is not null)
                {
                    return false;
                }

                rowValidated = true;
                return true;
            }
            return false;
        }

        if (phase == ProfileCorrectionPhase.InsertingAudit)
        {
            if (_audit is not null && ReferenceEquals(entry.Entity, _audit))
            {
                if (entry.State == EntityState.Added
                    && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
                    && _audit.Id == 0
                    && MatchesAudit(_audit))
                {
                    auditValidated = true;
                    return true;
                }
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

        const int expectedCount = 1;
        if (pending.Count != expectedCount || pending.Any(entry => !Allows(entry)))
        {
            throw new InvalidOperationException("The profile correction did not prepare every planned effect.");
        }
    }

    internal async Task RequireCompletedAsync(CancellationToken ct)
    {
        confirmation.RequireValid();
        if (!rowValidated || !auditValidated || _audit is null)
        {
            throw new InvalidOperationException("The profile correction requires exactly one profile tab and audit effect.");
        }

        PropertyValues? storedProfile = await context.Entry(profileData).GetDatabaseValuesAsync(ct).ConfigureAwait(false);
        PropertyValues? storedAudit = await context.Entry(_audit).GetDatabaseValuesAsync(ct).ConfigureAwait(false);

        if (storedProfile is null || storedAudit?.ToObject() is not AuditLogEntry audit
            || audit.Id != _audit.Id || !MatchesAudit(audit))
        {
            throw new InvalidOperationException("The profile correction evidence was not persisted exactly.");
        }

        int storedId = (int)storedProfile[nameof(StudentProfileData.Id)]!;
        int storedStudentId = (int)storedProfile[nameof(StudentProfileData.StudentId)]!;
        string storedStudentCode = (string)storedProfile[nameof(StudentProfileData.StudentCode)]!;
        string storedSchoolYear = (string)storedProfile[nameof(StudentProfileData.SchoolYear)]!;
        string storedCycleCode = (string)storedProfile[nameof(StudentProfileData.CycleCode)]!;
        string storedTabKey = (string)storedProfile[nameof(StudentProfileData.TabKey)]!;
        string storedDataJson = (string)storedProfile[nameof(StudentProfileData.DataJson)]!;
        string? storedUpdatedBy = (string?)storedProfile[nameof(StudentProfileData.UpdatedBy)];
        DateTime storedCreatedAt = (DateTime)storedProfile[nameof(StudentProfileData.CreatedAt)]!;
        DateTime storedUpdatedAt = (DateTime)storedProfile[nameof(StudentProfileData.UpdatedAt)]!;
        DateTime? storedDeletedAt = (DateTime?)storedProfile[nameof(StudentProfileData.DeletedAt)];

        if (storedId <= 0
            || storedId != permittedGeneratedId
            || storedStudentId != request.StudentId
            || storedStudentCode != request.StudentCode
            || storedSchoolYear != request.SchoolYear
            || storedCycleCode != request.CycleCode
            || storedTabKey != request.TabKey
            || storedDataJson != request.ProposedDataJson
            || storedUpdatedBy != expectedUpdatedBy
            || storedCreatedAt != permittedGeneratedCreatedAt
            || storedUpdatedAt != permittedGeneratedUpdatedAt
            || storedDeletedAt is not null)
        {
            throw new InvalidOperationException("The persisted profile tab differs from the confirmed correction.");
        }

        if (!isNew && beforeValues is not null)
        {
            foreach (var property in beforeValues.Properties)
            {
                string name = property.Name;
                if (name is nameof(StudentProfileData.DataJson)
                    or nameof(StudentProfileData.UpdatedBy)
                    or nameof(StudentProfileData.UpdatedAt))
                {
                    continue;
                }

                if (!Equals(storedProfile[name], beforeValues[name]))
                {
                    throw new InvalidOperationException("An unpermitted profile property was modified.");
                }
            }
        }

        // Verify scope: other tabs, audit baseline, risk metadata
        await VerifyScopeAsync(storedId, ct).ConfigureAwait(false);

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The profile correction left unsaved changes.");
        }

        savedRow = new SavedRowState(
            storedId,
            request.StudentId,
            request.StudentCode,
            request.SchoolYear,
            request.CycleCode,
            request.TabKey,
            request.ProposedDataJson,
            expectedUpdatedBy,
            permittedGeneratedCreatedAt,
            permittedGeneratedUpdatedAt,
            null);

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

    private async Task VerifyScopeAsync(int targetRowId, CancellationToken ct)
    {
        // 1. Total tabs count with IgnoreQueryFilters so pre-existing deleted tabs are preserved
        List<StudentProfileData> currentTabs = await context.StudentProfileData
            .IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StudentCode == request.StudentCode && x.SchoolYear == request.SchoolYear && x.CycleCode == request.CycleCode)
            .ToListAsync(ct).ConfigureAwait(false);

        int expectedTabsCount = isNew ? initialTabsCount + 1 : initialTabsCount;
        if (currentTabs.Count != expectedTabsCount)
        {
            throw new InvalidOperationException("An unpermitted profile tab was added or deleted.");
        }

        // 2. Other tabs unchanged - compare ALL mapped fields by immutable ID
        foreach (OtherTabState baseline in otherTabsBaseline)
        {
            StudentProfileData? current = currentTabs.SingleOrDefault(t => t.Id == baseline.Id);
            if (current is null
                || current.Id != baseline.Id
                || current.StudentId != baseline.StudentId
                || current.StudentCode != baseline.StudentCode
                || current.SchoolYear != baseline.SchoolYear
                || current.CycleCode != baseline.CycleCode
                || current.TabKey != baseline.TabKey
                || current.DataJson != baseline.DataJson
                || current.UpdatedBy != baseline.UpdatedBy
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt
                || current.DeletedAt != baseline.DeletedAt)
            {
                throw new InvalidOperationException("An unpermitted other profile tab was modified.");
            }
        }

        if (currentTabs.Any(t => t.Id != targetRowId && otherTabsBaseline.All(b => b.Id != t.Id)))
        {
            throw new InvalidOperationException("An unpermitted extra profile tab was detected.");
        }

        // 3. Exactly one audit entry added for this target entity, with exact preservation of all prior audits
        string targetEntityId = $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}";
        List<AuditLogEntry> currentAudits = await context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "StudentProfileData" && a.EntityId == targetEntityId)
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        if (currentAudits.Count != initialAuditsBaseline.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected.");
        }

        foreach (AuditBaselineEntry baseline in initialAuditsBaseline)
        {
            AuditLogEntry? existing = currentAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null
                || existing.UtcAt != baseline.UtcAt
                || existing.ActorUserId != baseline.ActorUserId
                || existing.Action != baseline.Action
                || existing.EntityType != baseline.EntityType
                || existing.EntityId != baseline.EntityId
                || existing.CycleCode != baseline.CycleCode
                || existing.Reason != baseline.Reason
                || existing.BeforeJson != baseline.BeforeJson
                || existing.AfterJson != baseline.AfterJson)
            {
                throw new InvalidOperationException("A prior audit log entry was modified or replaced.");
            }
        }

        AuditLogEntry? newAudit = currentAudits.SingleOrDefault(a => a.Id == _audit!.Id);
        if (newAudit is null || !MatchesAudit(newAudit))
        {
            throw new InvalidOperationException("The profile correction audit was not persisted exactly.");
        }

        // 4. Risk snapshots untouched - compare ALL mapped fields across full identity set with IgnoreQueryFilters
        List<StudentRiskSnapshot> currentRisks = await context.StudentRiskSnapshots
            .IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.StudentCode == request.StudentCode && r.SchoolYear == request.SchoolYear)
            .OrderBy(r => r.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (currentRisks.Count != initialRisksBaseline.Count)
        {
            throw new InvalidOperationException("An unpermitted risk snapshot was created or deleted.");
        }

        foreach (RiskState baseline in initialRisksBaseline)
        {
            StudentRiskSnapshot? current = currentRisks.SingleOrDefault(r => r.Id == baseline.Id);
            if (current is null
                || current.Id != baseline.Id
                || current.StudentId != baseline.StudentId
                || current.StudentCode != baseline.StudentCode
                || current.SchoolYear != baseline.SchoolYear
                || current.RiskScore != baseline.RiskScore
                || current.RiskLevel != baseline.RiskLevel
                || current.UpdatedBy != baseline.UpdatedBy
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt
                || current.DeletedAt != baseline.DeletedAt)
            {
                throw new InvalidOperationException("An unpermitted risk snapshot change was detected.");
            }
        }

        if (currentRisks.Any(r => initialRisksBaseline.All(b => b.Id != r.Id)))
        {
            throw new InvalidOperationException("An unpermitted extra risk snapshot was detected.");
        }

        // 5. Linked annual Student immutability - independent persisted re-read.
        Student? currentStudent = await context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefaultAsync(s => s.Id == annualStudentBaseline.Id, ct)
            .ConfigureAwait(false);

        if (currentStudent is null || !MatchesAnnualStudent(currentStudent, annualStudentBaseline))
        {
            throw new InvalidOperationException("The linked annual student record changed during correction.");
        }
    }

    public void RequireFinalCommit()
    {
        confirmation.RequireValid();
        if (!completed || savedRow is null || savedAudit is null)
        {
            throw new InvalidOperationException("The profile correction was not complete at final commit.");
        }

        if (context.ChangeTracker.Entries().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Unsaved changes present at final commit.");
        }

        StudentProfileData? actualRow = context.StudentProfileData.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(r => r.Id == savedRow.Id);
        if (actualRow is null || !MatchesSavedRow(actualRow, savedRow))
        {
            throw new InvalidOperationException("The persisted profile tab changed before final commit.");
        }

        AuditLogEntry? actualAudit = context.AuditLog.AsNoTracking()
            .SingleOrDefault(a => a.Id == savedAudit.Id);
        if (actualAudit is null || !MatchesSavedAudit(actualAudit, savedAudit))
        {
            throw new InvalidOperationException("The persisted profile audit changed before final commit.");
        }

        // Re-verify scope at final commit
        List<StudentProfileData> finalTabs = context.StudentProfileData.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.StudentCode == request.StudentCode && x.SchoolYear == request.SchoolYear && x.CycleCode == request.CycleCode)
            .ToList();

        int expectedTabsCount = isNew ? initialTabsCount + 1 : initialTabsCount;
        if (finalTabs.Count != expectedTabsCount)
        {
            throw new InvalidOperationException("The persisted profile tab count changed before final commit.");
        }

        if (!finalTabs.Any(t => t.Id == savedRow.Id))
        {
            throw new InvalidOperationException("The target profile tab was missing before final commit.");
        }

        foreach (OtherTabState baseline in otherTabsBaseline)
        {
            StudentProfileData? current = finalTabs.SingleOrDefault(t => t.Id == baseline.Id);
            if (current is null
                || current.Id != baseline.Id
                || current.StudentId != baseline.StudentId
                || current.StudentCode != baseline.StudentCode
                || current.SchoolYear != baseline.SchoolYear
                || current.CycleCode != baseline.CycleCode
                || current.TabKey != baseline.TabKey
                || current.DataJson != baseline.DataJson
                || current.UpdatedBy != baseline.UpdatedBy
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt
                || current.DeletedAt != baseline.DeletedAt)
            {
                throw new InvalidOperationException("An unpermitted profile tab changed before final commit.");
            }
        }

        if (finalTabs.Any(t => t.Id != savedRow.Id && otherTabsBaseline.All(b => b.Id != t.Id)))
        {
            throw new InvalidOperationException("An unpermitted extra profile tab was detected before final commit.");
        }

        string targetEntityId = $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}";
        List<AuditLogEntry> finalAudits = context.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == "StudentProfileData" && a.EntityId == targetEntityId)
            .OrderBy(a => a.Id)
            .ToList();

        if (finalAudits.Count != initialAuditsBaseline.Count + 1)
        {
            throw new InvalidOperationException("Unpermitted extra audit log entries detected before final commit.");
        }

        foreach (AuditBaselineEntry baseline in initialAuditsBaseline)
        {
            AuditLogEntry? existing = finalAudits.SingleOrDefault(a => a.Id == baseline.Id);
            if (existing is null
                || existing.UtcAt != baseline.UtcAt
                || existing.ActorUserId != baseline.ActorUserId
                || existing.Action != baseline.Action
                || existing.EntityType != baseline.EntityType
                || existing.EntityId != baseline.EntityId
                || existing.CycleCode != baseline.CycleCode
                || existing.Reason != baseline.Reason
                || existing.BeforeJson != baseline.BeforeJson
                || existing.AfterJson != baseline.AfterJson)
            {
                throw new InvalidOperationException("A prior audit log entry changed before final commit.");
            }
        }

        AuditLogEntry? finalNewAudit = finalAudits.SingleOrDefault(a => a.Id == savedAudit.Id);
        if (finalNewAudit is null || !MatchesSavedAudit(finalNewAudit, savedAudit))
        {
            throw new InvalidOperationException("The profile correction audit changed before final commit.");
        }

        List<StudentRiskSnapshot> finalRisks = context.StudentRiskSnapshots.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.StudentCode == request.StudentCode && r.SchoolYear == request.SchoolYear)
            .OrderBy(r => r.Id)
            .ToList();

        if (finalRisks.Count != initialRisksBaseline.Count)
        {
            throw new InvalidOperationException("An unpermitted risk snapshot was created or deleted before final commit.");
        }

        foreach (RiskState baseline in initialRisksBaseline)
        {
            StudentRiskSnapshot? current = finalRisks.SingleOrDefault(r => r.Id == baseline.Id);
            if (current is null
                || current.Id != baseline.Id
                || current.StudentId != baseline.StudentId
                || current.StudentCode != baseline.StudentCode
                || current.SchoolYear != baseline.SchoolYear
                || current.RiskScore != baseline.RiskScore
                || current.RiskLevel != baseline.RiskLevel
                || current.UpdatedBy != baseline.UpdatedBy
                || current.CreatedAt != baseline.CreatedAt
                || current.UpdatedAt != baseline.UpdatedAt
                || current.DeletedAt != baseline.DeletedAt)
            {
                throw new InvalidOperationException("An unpermitted risk snapshot changed before final commit.");
            }
        }

        if (finalRisks.Any(r => initialRisksBaseline.All(b => b.Id != r.Id)))
        {
            throw new InvalidOperationException("An unpermitted extra risk snapshot was detected before final commit.");
        }

        Student? finalStudent = context.Students.AsNoTracking().IgnoreQueryFilters()
            .SingleOrDefault(s => s.Id == annualStudentBaseline.Id);
        if (finalStudent is null || !MatchesAnnualStudent(finalStudent, annualStudentBaseline))
        {
            throw new InvalidOperationException("The linked annual student record changed before final commit.");
        }

        confirmation.RequireValid();
    }

    private static bool MatchesSavedRow(StudentProfileData actual, SavedRowState saved) =>
        actual.Id == saved.Id
        && actual.StudentId == saved.StudentId
        && actual.StudentCode == saved.StudentCode
        && actual.SchoolYear == saved.SchoolYear
        && actual.CycleCode == saved.CycleCode
        && actual.TabKey == saved.TabKey
        && actual.DataJson == saved.DataJson
        && actual.UpdatedBy == saved.UpdatedBy
        && actual.CreatedAt == saved.CreatedAt
        && actual.UpdatedAt == saved.UpdatedAt
        && actual.DeletedAt == saved.DeletedAt;

    private static bool MatchesAnnualStudent(Student actual, AnnualStudentState baseline) =>
        actual.Id == baseline.Id
        && actual.Code == baseline.Code
        && actual.FullName == baseline.FullName
        && actual.FamilyName == baseline.FamilyName
        && actual.NormalizedFullName == baseline.NormalizedFullName
        && actual.NormalizerVersion == baseline.NormalizerVersion
        && actual.BirthDate == baseline.BirthDate
        && actual.BirthPlace == baseline.BirthPlace
        && actual.Gender == baseline.Gender
        && actual.Section == baseline.Section
        && actual.Level == baseline.Level
        && actual.SchoolName == baseline.SchoolName
        && actual.SchoolYear == baseline.SchoolYear
        && actual.Status == baseline.Status
        && actual.RegistrationType == baseline.RegistrationType
        && actual.CycleCode == baseline.CycleCode
        && actual.CreatedAt == baseline.CreatedAt
        && actual.UpdatedAt == baseline.UpdatedAt
        && actual.DeletedAt == baseline.DeletedAt;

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
        audit.UtcAt == permittedGeneratedUpdatedAt
        && audit.ActorUserId == confirmation.ActorId
        && audit.Action == (isNew ? AuditAction.Created : AuditAction.Updated)
        && audit.EntityType == "StudentProfileData"
        && audit.EntityId == $"{request.StudentId.ToString(CultureInfo.InvariantCulture)}:{request.TabKey}"
        && audit.CycleCode == request.CycleCode
        && audit.Reason == confirmation.Reason
        && audit.BeforeJson == expectedBeforeJson
        && audit.AfterJson == expectedAfterJson;

    private string AuditJson(DateTime? updatedAt, string stateHash, string? sanitizedJsonHash) =>
        JsonSerializer.Serialize(new
        {
            operation = ProfileCorrection.Operation,
            schoolYear = request.SchoolYear,
            cycleCode = request.CycleCode,
            studentCode = request.StudentCode,
            tabKey = request.TabKey,
            updatedAt,
            stateHash,
            sanitizedJsonHash,
        });

    public void Dispose()
    {
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }

        if (!completed)
        {
            context.CorrectionPlans.Remove(this);
        }
    }

    private sealed record OtherTabState(
        int Id,
        int StudentId,
        string StudentCode,
        string SchoolYear,
        string CycleCode,
        string TabKey,
        string DataJson,
        string? UpdatedBy,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);

    private sealed record AuditBaselineEntry(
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

    private sealed record RiskState(
        int Id,
        int StudentId,
        string StudentCode,
        string SchoolYear,
        long? RiskScore,
        string? RiskLevel,
        string? UpdatedBy,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);

    private sealed record SavedRowState(
        int Id,
        int StudentId,
        string StudentCode,
        string SchoolYear,
        string CycleCode,
        string TabKey,
        string DataJson,
        string? UpdatedBy,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);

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

    private sealed record AnnualStudentState(
        int Id,
        string Code,
        string FullName,
        string? FamilyName,
        string? NormalizedFullName,
        int? NormalizerVersion,
        DateOnly? BirthDate,
        string BirthPlace,
        string? Gender,
        string? Section,
        string Level,
        string SchoolName,
        string SchoolYear,
        StudentStatus Status,
        string RegistrationType,
        string CycleCode,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        DateTime? DeletedAt);
}
