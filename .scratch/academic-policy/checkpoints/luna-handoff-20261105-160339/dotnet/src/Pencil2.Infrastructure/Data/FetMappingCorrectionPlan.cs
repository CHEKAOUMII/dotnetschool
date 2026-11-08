using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;

namespace Pencil2.Infrastructure.Data;

internal sealed class FetMappingCorrectionPlan : IDisposable
{
    private static readonly AsyncLocal<FetMappingCorrectionPlan?> Ambient = new();

    private readonly DbContext _context;
    private readonly CorrectionOperation _operation;
    private readonly string _reason;
    private readonly string _schoolYear;
    private readonly string _cycleCode;
    private readonly long _actorUserId;
    private readonly bool _isTeacher;

    internal sealed record ExpectedTeacherAlias(
        int TeacherId,
        string AliasName,
        string AliasNormalized,
        int? OldTeacherId,
        int? ExistingAliasId,
        string? ExistingAliasName,
        string? ExistingAliasNormalized,
        string? ExistingAliasSource,
        int? ExistingAliasNormalizerVersion,
        bool ExistingAliasDeleted);

    internal sealed record ExpectedSectionMapping(
        string SourceName,
        string SectionCode,
        string? OldSectionCode,
        int? ExistingMappingId,
        string? ExistingSectionCode,
        string? ExistingSchoolYear,
        string? ExistingCycleCode);

    private readonly Dictionary<string, ExpectedTeacherAlias> _expectedTeacherAliases;
    private readonly Dictionary<string, ExpectedSectionMapping> _expectedSectionMappings;

    private readonly int _expectedTimetableId;
    private readonly int _expectedRevision;
    private readonly int _nextRevision;
    private readonly string _expectedGenerationId;
    private readonly string? _expectedPolicyJson;
    private readonly string _expectedOriginalDataJson;
    private readonly string _expectedDataJson;

    private readonly string _expectedEntityType;
    private readonly string _expectedBeforeJson;
    private readonly string _expectedAfterJson;

    private readonly HashSet<object> _validatedAliases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _validatedSectionMappings = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _validatedTimetables = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _validatedAudits = new(ReferenceEqualityComparer.Instance);

    private bool _completed;
    internal bool IsCompleted => _completed;
    private int _closed;

    private FetMappingCorrectionPlan(
        DbContext context,
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        bool isTeacher,
        Dictionary<string, ExpectedTeacherAlias> expectedTeacherAliases,
        Dictionary<string, ExpectedSectionMapping> expectedSectionMappings,
        int expectedTimetableId,
        int expectedRevision,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string expectedDataJson,
        string expectedEntityType,
        string expectedBeforeJson,
        string expectedAfterJson)
    {
        _context = context;
        _operation = operation;
        _reason = reason;
        _schoolYear = schoolYear;
        _cycleCode = cycleCode;
        _actorUserId = actorUserId;
        _isTeacher = isTeacher;
        _expectedTeacherAliases = expectedTeacherAliases;
        _expectedSectionMappings = expectedSectionMappings;
        _expectedTimetableId = expectedTimetableId;
        _expectedRevision = expectedRevision;
        _nextRevision = nextRevision;
        _expectedGenerationId = generationId;
        _expectedPolicyJson = policyJson;
        _expectedOriginalDataJson = expectedOriginalDataJson;
        _expectedDataJson = expectedDataJson;
        _expectedEntityType = expectedEntityType;
        _expectedBeforeJson = expectedBeforeJson;
        _expectedAfterJson = expectedAfterJson;
    }

    public static IDisposable EnterTeacherPlan(
        DbContext context,
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        int timetableId,
        int expectedRevision,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string dataJson,
        IEnumerable<FetTeacherMappingPlanItem> expectedAliases,
        string beforeJson,
        string afterJson)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(reason);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another mapping correction plan is already active.");
        }

        var aliasesDict = new Dictionary<string, ExpectedTeacherAlias>(StringComparer.Ordinal);
        foreach (FetTeacherMappingPlanItem item in expectedAliases)
        {
            string norm = TeacherNameKey.NormalizeIdentityKey(item.AliasName);
            if (!aliasesDict.TryAdd(norm, new ExpectedTeacherAlias(
                item.TeacherId,
                item.AliasName.Trim(),
                norm,
                item.OldTeacherId,
                item.ExistingAliasId,
                item.ExistingAliasName,
                item.ExistingAliasNormalized,
                item.ExistingAliasSource,
                item.ExistingAliasNormalizerVersion,
                item.ExistingAliasDeleted)))
            {
                throw new InvalidOperationException("Duplicate teacher alias in correction plan.");
            }
        }

        var plan = new FetMappingCorrectionPlan(
            context,
            operation,
            reason,
            schoolYear,
            cycleCode,
            actorUserId,
            isTeacher: true,
            expectedTeacherAliases: aliasesDict,
            expectedSectionMappings: new Dictionary<string, ExpectedSectionMapping>(StringComparer.Ordinal),
            expectedTimetableId: timetableId,
            expectedRevision: expectedRevision,
            nextRevision: nextRevision,
            generationId: generationId,
            policyJson: policyJson,
            expectedOriginalDataJson: expectedOriginalDataJson,
            expectedDataJson: dataJson,
            expectedEntityType: "FetTeacherMapping",
            expectedBeforeJson: beforeJson,
            expectedAfterJson: afterJson);

        Ambient.Value = plan;
        return plan;
    }

    public static IDisposable EnterSectionPlan(
        DbContext context,
        CorrectionOperation operation,
        string reason,
        string schoolYear,
        string cycleCode,
        long actorUserId,
        int timetableId,
        int expectedRevision,
        int nextRevision,
        string generationId,
        string? policyJson,
        string expectedOriginalDataJson,
        string dataJson,
        IEnumerable<FetSectionMappingPlanItem> expectedMappings,
        string beforeJson,
        string afterJson)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(reason);

        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another mapping correction plan is already active.");
        }

        var mappingsDict = new Dictionary<string, ExpectedSectionMapping>(StringComparer.Ordinal);
        foreach (FetSectionMappingPlanItem item in expectedMappings)
        {
            string source = item.SourceName.Trim();
            if (!mappingsDict.TryAdd(source, new ExpectedSectionMapping(
                source,
                item.SectionCode.Trim().ToUpperInvariant(),
                item.OldSectionCode?.Trim().ToUpperInvariant(),
                item.ExistingMappingId,
                item.ExistingSectionCode?.Trim().ToUpperInvariant(),
                item.ExistingSchoolYear,
                item.ExistingCycleCode)))
            {
                throw new InvalidOperationException("Duplicate section mapping in correction plan.");
            }
        }

        var plan = new FetMappingCorrectionPlan(
            context,
            operation,
            reason,
            schoolYear,
            cycleCode,
            actorUserId,
            isTeacher: false,
            expectedTeacherAliases: new Dictionary<string, ExpectedTeacherAlias>(StringComparer.Ordinal),
            expectedSectionMappings: mappingsDict,
            expectedTimetableId: timetableId,
            expectedRevision: expectedRevision,
            nextRevision: nextRevision,
            generationId: generationId,
            policyJson: policyJson,
            expectedOriginalDataJson: expectedOriginalDataJson,
            expectedDataJson: dataJson,
            expectedEntityType: "FetSectionMapping",
            expectedBeforeJson: beforeJson,
            expectedAfterJson: afterJson);

        Ambient.Value = plan;
        return plan;
    }

    public static bool IsConfirmed(DbContext context, EntityEntry entry, ConfirmedCorrection correction)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(correction);

        FetMappingCorrectionPlan? plan = Ambient.Value;
        if (plan is null)
        {
            return false;
        }

        if (!ReferenceEquals(context, plan._context))
        {
            return false;
        }

        ConfirmedCorrection? current = ConfirmedCorrection.Current;
        if (current is null || !ReferenceEquals(current, correction))
        {
            return false;
        }

        correction.RequireValid();
        if (!correction.Matches(plan._operation) || correction.Reason != plan._reason)
        {
            return false;
        }

        if (plan._completed)
        {
            return false;
        }

        return plan.Allows(entry);
    }

    public static void RequireCompleted()
    {
        FetMappingCorrectionPlan? plan = Ambient.Value;
        if (plan is null)
        {
            throw new InvalidOperationException("No mapping correction plan is active.");
        }

        ConfirmedCorrection? correction = ConfirmedCorrection.Current;
        if (correction is null)
        {
            throw new InvalidOperationException("The confirmed correction does not match the active mapping plan.");
        }

        correction.RequireValid();
        if (!correction.Matches(plan._operation) || correction.Reason != plan._reason)
        {
            throw new InvalidOperationException("The confirmed correction does not match the active mapping plan.");
        }

        if (plan._completed)
        {
            throw new InvalidOperationException("The mapping correction plan was already completed.");
        }

        if (plan._isTeacher)
        {
            if (plan._validatedAliases.Count != plan._expectedTeacherAliases.Count)
            {
                throw new InvalidOperationException(
                    $"The confirmed teacher mapping correction was incomplete (expected {plan._expectedTeacherAliases.Count} aliases, but validated {plan._validatedAliases.Count}).");
            }
        }
        else
        {
            if (plan._validatedSectionMappings.Count != plan._expectedSectionMappings.Count)
            {
                throw new InvalidOperationException(
                    $"The confirmed section mapping correction was incomplete (expected {plan._expectedSectionMappings.Count} mappings, but validated {plan._validatedSectionMappings.Count}).");
            }
        }

        if (plan._validatedTimetables.Count != 1)
        {
            throw new InvalidOperationException("The confirmed mapping correction was incomplete (timetable not updated).");
        }

        if (plan._validatedAudits.Count != 1)
        {
            throw new InvalidOperationException("The confirmed mapping correction was incomplete (audit not recorded).");
        }

        if (plan._context is not Pencil2DbContext)
        {
            throw new InvalidOperationException("The mapping correction plan is not bound to the production context.");
        }

        if (plan._context.ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The mapping correction plan was incomplete (pending changes were not saved).");
        }

        plan._completed = true;
    }

    private bool Allows(EntityEntry entry)
    {
        if (entry.Entity is TeacherAlias)
        {
            return AllowsTeacherAlias(entry);
        }

        if (entry.Entity is FetSectionMapping)
        {
            return AllowsSectionMapping(entry);
        }

        if (entry.Entity is TimetableDataRow)
        {
            return AllowsTimetable(entry);
        }

        if (entry.Entity is AuditLogEntry)
        {
            return AllowsAudit(entry);
        }

        return false;
    }

    private bool AllowsTeacherAlias(EntityEntry entry)
    {
        if (!_isTeacher || entry.Entity is not TeacherAlias alias)
        {
            return false;
        }

        if (entry.State is not (EntityState.Added or EntityState.Modified))
        {
            return false;
        }

        if (alias.SchoolYear != _schoolYear || alias.Source != "manual:fet")
        {
            return false;
        }

        if (alias.NormalizerVersion != 1 || alias.DeletedAt is not null)
        {
            return false;
        }

        if (!_expectedTeacherAliases.TryGetValue(alias.AliasNormalized, out ExpectedTeacherAlias? expected))
        {
            return false;
        }

        if (entry.State == EntityState.Added)
        {
            // If this alias was expected to be an in-place retarget of an existing row, it must not be added anew
            if (expected.OldTeacherId.HasValue && expected.OldTeacherId.Value > 0)
            {
                return false;
            }

            if (expected.ExistingAliasId.HasValue)
            {
                return false;
            }

            if (expected.ExistingAliasName is not null || expected.ExistingAliasNormalized is not null
                || expected.ExistingAliasSource is not null || expected.ExistingAliasNormalizerVersion.HasValue
                || expected.ExistingAliasDeleted)
            {
                return false;
            }

            if (alias.TeacherId != expected.TeacherId || alias.AliasName != expected.AliasName
                || alias.AliasNormalized != expected.AliasNormalized || alias.SchoolYear != _schoolYear)
            {
                return false;
            }

            if (entry.Property(nameof(TeacherAlias.DeletedAt)).CurrentValue is not null)
            {
                return false;
            }

            if ((int)entry.Property(nameof(TeacherAlias.NormalizerVersion)).CurrentValue! != 1)
            {
                return false;
            }

            PropertyEntry idProperty = entry.Property(nameof(TeacherAlias.Id));
            if (idProperty.IsModified)
            {
                return false;
            }

            if (!Equals(idProperty.OriginalValue, idProperty.CurrentValue))
            {
                return false;
            }
        }
        else // Modified
        {
            // Must be an expected retarget
            if (!expected.OldTeacherId.HasValue || expected.OldTeacherId.Value <= 0)
            {
                return false;
            }

            if (!expected.ExistingAliasId.HasValue || expected.ExistingAliasId.Value <= 0 || alias.Id != expected.ExistingAliasId.Value)
            {
                return false;
            }

            // Original values check
            if (!Equals(entry.Property(nameof(TeacherAlias.SchoolYear)).OriginalValue, _schoolYear)
                || !Equals(entry.Property(nameof(TeacherAlias.TeacherId)).OriginalValue, expected.OldTeacherId.Value)
                || !Equals(entry.Property(nameof(TeacherAlias.AliasNormalized)).OriginalValue, expected.AliasNormalized)
                || !Equals(entry.Property(nameof(TeacherAlias.NormalizerVersion)).OriginalValue, 1)
                || entry.Property(nameof(TeacherAlias.DeletedAt)).OriginalValue is not null)
            {
                return false;
            }

            if (expected.ExistingAliasName is not null
                && !Equals(entry.Property(nameof(TeacherAlias.AliasName)).OriginalValue, expected.ExistingAliasName))
            {
                return false;
            }

            if (!Equals(entry.Property(nameof(TeacherAlias.Source)).OriginalValue, expected.ExistingAliasSource))
            {
                return false;
            }

            // Current values check
            if (alias.TeacherId != expected.TeacherId
                || alias.SchoolYear != _schoolYear
                || alias.AliasNormalized != expected.AliasNormalized
                || alias.NormalizerVersion != 1
                || alias.DeletedAt is not null)
            {
                return false;
            }

            // Only TeacherId, UpdatedAt, AliasName, Source may be modified
            foreach (PropertyEntry prop in entry.Properties)
            {
                if (prop.IsModified
                    && prop.Metadata.Name != nameof(TeacherAlias.TeacherId)
                    && prop.Metadata.Name != nameof(TeacherAlias.UpdatedAt)
                    && prop.Metadata.Name != nameof(TeacherAlias.AliasName)
                    && prop.Metadata.Name != nameof(TeacherAlias.Source))
                {
                    return false;
                }
            }
        }

        _validatedAliases.Add(alias);
        return true;
    }

    private bool AllowsSectionMapping(EntityEntry entry)
    {
        if (_isTeacher || entry.Entity is not FetSectionMapping mapping)
        {
            return false;
        }

        if (entry.State is not (EntityState.Added or EntityState.Modified))
        {
            return false;
        }

        if (mapping.SchoolYear != _schoolYear || mapping.CycleCode != _cycleCode)
        {
            return false;
        }

        if (mapping.DeletedAt is not null)
        {
            return false;
        }

        if (!_expectedSectionMappings.TryGetValue(mapping.SourceName, out ExpectedSectionMapping? expected))
        {
            return false;
        }

        if (entry.State == EntityState.Added)
        {
            if (expected.ExistingMappingId.HasValue)
            {
                return false;
            }

            if (expected.ExistingSectionCode is not null || expected.ExistingSchoolYear is not null || expected.ExistingCycleCode is not null)
            {
                return false;
            }

            if (mapping.SectionCode != expected.SectionCode || mapping.SourceName != expected.SourceName)
            {
                return false;
            }

            if (entry.Property(nameof(FetSectionMapping.DeletedAt)).CurrentValue is not null)
            {
                return false;
            }

            if (entry.Property(nameof(FetSectionMapping.Id)).IsModified)
            {
                return false;
            }

            if (!Equals(entry.Property(nameof(FetSectionMapping.Id)).OriginalValue, entry.Property(nameof(FetSectionMapping.Id)).CurrentValue))
            {
                return false;
            }

            if (entry.Property(nameof(FetSectionMapping.SourceName)).IsModified)
            {
                return false;
            }

            if (entry.Property(nameof(FetSectionMapping.SchoolYear)).IsModified)
            {
                return false;
            }

            if (entry.Property(nameof(FetSectionMapping.CycleCode)).IsModified)
            {
                return false;
            }
        }
        else // Modified
        {
            if (!expected.ExistingMappingId.HasValue || expected.ExistingMappingId.Value <= 0 || mapping.Id != expected.ExistingMappingId.Value)
            {
                return false;
            }

            if (!Equals(entry.Property(nameof(FetSectionMapping.SchoolYear)).OriginalValue, _schoolYear)
                || !Equals(entry.Property(nameof(FetSectionMapping.CycleCode)).OriginalValue, _cycleCode)
                || !Equals(entry.Property(nameof(FetSectionMapping.SourceName)).OriginalValue, mapping.SourceName)
                || entry.Property(nameof(FetSectionMapping.DeletedAt)).OriginalValue is not null)
            {
                return false;
            }

            if (expected.ExistingSchoolYear is not null && expected.ExistingSchoolYear != _schoolYear)
            {
                return false;
            }

            if (expected.ExistingCycleCode is not null && expected.ExistingCycleCode != _cycleCode)
            {
                return false;
            }

            if (expected.ExistingSectionCode is not null
                && !Equals(entry.Property(nameof(FetSectionMapping.SectionCode)).OriginalValue, expected.ExistingSectionCode))
            {
                return false;
            }

            if (mapping.SectionCode != expected.SectionCode || mapping.DeletedAt is not null)
            {
                return false;
            }

            foreach (PropertyEntry prop in entry.Properties)
            {
                if (prop.IsModified
                    && prop.Metadata.Name != nameof(FetSectionMapping.SectionCode)
                    && prop.Metadata.Name != nameof(FetSectionMapping.UpdatedAt))
                {
                    return false;
                }
            }
        }

        _validatedSectionMappings.Add(mapping);
        return true;
    }

    private bool AllowsTimetable(EntityEntry entry)
    {
        if (entry.Entity is not TimetableDataRow timetable)
        {
            return false;
        }

        if (entry.State != EntityState.Modified)
        {
            return false;
        }

        if (timetable.Id != _expectedTimetableId
            || timetable.SchoolYear != _schoolYear
            || timetable.CycleCode != _cycleCode
            || timetable.Revision != _nextRevision
            || timetable.GenerationId != _expectedGenerationId
            || timetable.PolicyJson != _expectedPolicyJson
            || timetable.DataJson != _expectedDataJson)
        {
            return false;
        }

        if (!Equals(entry.Property(nameof(TimetableDataRow.Id)).OriginalValue, _expectedTimetableId)
            || !Equals(entry.Property(nameof(TimetableDataRow.SchoolYear)).OriginalValue, _schoolYear)
            || !Equals(entry.Property(nameof(TimetableDataRow.CycleCode)).OriginalValue, _cycleCode)
            || !Equals(entry.Property(nameof(TimetableDataRow.Revision)).OriginalValue, _expectedRevision)
            || !Equals(entry.Property(nameof(TimetableDataRow.GenerationId)).OriginalValue, _expectedGenerationId)
            || !Equals(entry.Property(nameof(TimetableDataRow.PolicyJson)).OriginalValue, _expectedPolicyJson)
            || !Equals(entry.Property(nameof(TimetableDataRow.DataJson)).OriginalValue, _expectedOriginalDataJson))
        {
            return false;
        }

        foreach (PropertyEntry prop in entry.Properties)
        {
            if (prop.IsModified
                && prop.Metadata.Name != nameof(TimetableDataRow.Revision)
                && prop.Metadata.Name != nameof(TimetableDataRow.DataJson)
                && prop.Metadata.Name != nameof(TimetableDataRow.UpdatedAt))
            {
                return false;
            }
        }

        _validatedTimetables.Add(timetable);
        return true;
    }

    private bool AllowsAudit(EntityEntry entry)
    {
        if (entry.Entity is not AuditLogEntry audit)
        {
            return false;
        }

        if (_validatedAudits.Count >= 1)
        {
            return false;
        }

        if (entry.State != EntityState.Added)
        {
            return false;
        }

        string expectedReason = $"{_schoolYear} {_cycleCode}: {_reason.Trim()}";
        if (audit.ActorUserId != _actorUserId
            || audit.CycleCode != _cycleCode
            || audit.EntityType != _expectedEntityType
            || audit.EntityId != _schoolYear
            || audit.Action != AuditAction.Updated
            || audit.Reason != expectedReason
            || audit.BeforeJson != _expectedBeforeJson
            || audit.AfterJson != _expectedAfterJson
            || string.IsNullOrWhiteSpace(audit.BeforeJson)
            || string.IsNullOrWhiteSpace(audit.AfterJson))
        {
            return false;
        }

        _validatedAudits.Add(audit);
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            if (ReferenceEquals(Ambient.Value, this))
            {
                Ambient.Value = null;
            }
        }
    }
}
