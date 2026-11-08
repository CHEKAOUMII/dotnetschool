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
        int? ExistingAliasId);

    internal sealed record ExpectedSectionMapping(
        string SourceName,
        string SectionCode,
        string? OldSectionCode,
        int? ExistingMappingId);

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
            aliasesDict[norm] = new ExpectedTeacherAlias(
                item.TeacherId,
                item.AliasName.Trim(),
                norm,
                item.OldTeacherId,
                item.ExistingAliasId);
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
            mappingsDict[source] = new ExpectedSectionMapping(
                source,
                item.SectionCode.Trim().ToUpperInvariant(),
                item.OldSectionCode?.Trim().ToUpperInvariant(),
                item.ExistingMappingId);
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
        FetMappingCorrectionPlan? plan = Ambient.Value;
        if (plan is not null)
        {
            if (!ReferenceEquals(context, plan._context)
                || !correction.Matches(plan._operation)
                || correction.Reason != plan._reason)
            {
                return false;
            }

            return plan.Allows(entry);
        }

        return false;
    }

    public static void RequireCompleted()
    {
        FetMappingCorrectionPlan? plan = Ambient.Value;
        if (plan is null)
        {
            throw new InvalidOperationException("No mapping correction plan is active.");
        }

        ConfirmedCorrection? correction = ConfirmedCorrection.Current;
        if (correction is null || !correction.Matches(plan._operation) || correction.Reason != plan._reason)
        {
            throw new InvalidOperationException("The confirmed correction does not match the active mapping plan.");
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

        plan._completed = true;
    }

    private bool Allows(EntityEntry entry) => entry.Entity switch
    {
        TeacherAlias => AllowsTeacherAlias(entry),
        FetSectionMapping => AllowsSectionMapping(entry),
        TimetableDataRow => AllowsTimetable(entry),
        AuditLogEntry => AllowsAudit(entry),
        _ => false,
    };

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

            if (alias.TeacherId != expected.TeacherId || alias.AliasName != expected.AliasName)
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
        }
        else // Modified
        {
            // Must be an expected retarget
            if (!expected.OldTeacherId.HasValue || expected.OldTeacherId.Value <= 0)
            {
                return false;
            }

            if (expected.ExistingAliasId.HasValue && expected.ExistingAliasId.Value > 0 && alias.Id != expected.ExistingAliasId.Value)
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
            if (mapping.SectionCode != expected.SectionCode)
            {
                return false;
            }

            if (entry.Property(nameof(FetSectionMapping.DeletedAt)).CurrentValue is not null)
            {
                return false;
            }
        }
        else // Modified
        {
            if (expected.ExistingMappingId.HasValue && expected.ExistingMappingId.Value > 0 && mapping.Id != expected.ExistingMappingId.Value)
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

        if (entry.State != EntityState.Added)
        {
            return false;
        }

        string expectedReason = $"{_schoolYear} {_cycleCode}: {_reason}";
        if (audit.ActorUserId != _actorUserId
            || audit.CycleCode != _cycleCode
            || audit.EntityType != _expectedEntityType
            || audit.EntityId != _schoolYear
            || audit.Action != AuditAction.Updated
            || audit.Reason != expectedReason
            || audit.BeforeJson != _expectedBeforeJson
            || audit.AfterJson != _expectedAfterJson)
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
