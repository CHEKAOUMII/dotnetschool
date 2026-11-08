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
    private readonly Pencil2DbContext _context;
    private readonly ConfirmedCorrection _confirmation;
    private readonly CorrectionOperation _operation;
    private readonly string _reason;
    private readonly string _schoolYear;
    private readonly string _cycleCode;
    private readonly long _actorUserId;
    private readonly bool _isTeacher;
    private readonly Dictionary<string, ExpectedTeacherAlias> _expectedAliases;
    private readonly Dictionary<string, ExpectedSectionMapping> _expectedMappings;
    private readonly Dictionary<int, AliasState> _beforeAliases;
    private readonly Dictionary<int, MappingState> _beforeMappings;
    private readonly HashSet<int> _beforeAuditIds;
    private readonly int _timetableId;
    private readonly int _revision;
    private readonly int _nextRevision;
    private readonly string _generationId;
    private readonly string? _policyJson;
    private readonly string _beforeDataJson;
    private readonly string _afterDataJson;
    private readonly DateTime _beforeTimetableUpdatedAt;
    private readonly string _entityType;
    private readonly string _beforeAuditJson;
    private readonly string _afterAuditJson;
    private readonly HashSet<object> _validatedAliases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _validatedMappings = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _validatedTimetables = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<AuditLogEntry> _validatedAudits = new(ReferenceEqualityComparer.Instance);
    private AliasState[]? _savedAliases;
    private MappingState[]? _savedMappings;
    private TimetableState? _savedTimetable;
    private AuditState? _savedAudit;
    private bool _completed;
    private int _closed;

    private sealed record ExpectedTeacherAlias(
        int TeacherId, string Name, string Normalized, int? OldTeacherId, int? ExistingId,
        AliasState? Existing);

    private sealed record ExpectedSectionMapping(
        string Source, string Code, string? PreviousCode, int? ExistingId, MappingState? Existing);

    private sealed record AliasState(
        int Id, int TeacherId, string AliasName, string AliasNormalized, string? Source,
        string SchoolYear, int NormalizerVersion, DateTime CreatedAt, DateTime UpdatedAt, DateTime? DeletedAt)
    {
        internal static AliasState From(TeacherAlias row) => new(row.Id, row.TeacherId, row.AliasName,
            row.AliasNormalized, row.Source, row.SchoolYear, row.NormalizerVersion,
            row.CreatedAt, row.UpdatedAt, row.DeletedAt);
    }

    private sealed record MappingState(
        int Id, string SchoolYear, string CycleCode, string SourceName, string SectionCode,
        DateTime CreatedAt, DateTime UpdatedAt, DateTime? DeletedAt)
    {
        internal static MappingState From(FetSectionMapping row) => new(row.Id, row.SchoolYear,
            row.CycleCode, row.SourceName, row.SectionCode, row.CreatedAt, row.UpdatedAt, row.DeletedAt);
    }

    private sealed record TimetableState(
        int Id, string SchoolYear, string CycleCode, string DataJson, DateTime UpdatedAt,
        int Revision, string GenerationId, string? PolicyJson)
    {
        internal static TimetableState From(TimetableDataRow row) => new(row.Id, row.SchoolYear,
            row.CycleCode, row.DataJson, row.UpdatedAt, row.Revision, row.GenerationId, row.PolicyJson);
    }

    private sealed record AuditState(
        int Id, DateTime UtcAt, long? ActorUserId, AuditAction Action, string EntityType,
        string EntityId, string? CycleCode, string? BeforeJson, string? AfterJson, string? Reason)
    {
        internal static AuditState From(AuditLogEntry row) => new(row.Id, row.UtcAt, row.ActorUserId,
            row.Action, row.EntityType, row.EntityId, row.CycleCode, row.BeforeJson, row.AfterJson, row.Reason);
    }

    private FetMappingCorrectionPlan(
        Pencil2DbContext context, CorrectionOperation operation, string reason,
        string schoolYear, string cycleCode, long actorUserId, bool isTeacher,
        Dictionary<string, ExpectedTeacherAlias> expectedAliases,
        Dictionary<string, ExpectedSectionMapping> expectedMappings,
        Dictionary<int, AliasState> beforeAliases, Dictionary<int, MappingState> beforeMappings,
        HashSet<int> beforeAuditIds, int timetableId, int revision, int nextRevision,
        string generationId, string? policyJson, string beforeDataJson, string afterDataJson,
        DateTime beforeTimetableUpdatedAt, string entityType, string beforeAuditJson, string afterAuditJson,
        ConfirmedCorrection confirmation)
    {
        _context = context;
        _operation = operation;
        _reason = reason.Trim();
        _schoolYear = schoolYear;
        _cycleCode = cycleCode;
        _actorUserId = actorUserId;
        _isTeacher = isTeacher;
        _expectedAliases = expectedAliases;
        _expectedMappings = expectedMappings;
        _beforeAliases = beforeAliases;
        _beforeMappings = beforeMappings;
        _beforeAuditIds = beforeAuditIds;
        _timetableId = timetableId;
        _revision = revision;
        _nextRevision = nextRevision;
        _generationId = generationId;
        _policyJson = policyJson;
        _beforeDataJson = beforeDataJson;
        _afterDataJson = afterDataJson;
        _beforeTimetableUpdatedAt = beforeTimetableUpdatedAt;
        _entityType = entityType;
        _beforeAuditJson = beforeAuditJson;
        _afterAuditJson = afterAuditJson;
        _confirmation = confirmation;
    }

    public static IDisposable EnterTeacherPlan(
        DbContext context, CorrectionOperation operation, string reason, string schoolYear,
        string cycleCode, long actorUserId, int timetableId, int expectedRevision, int nextRevision,
        string generationId, string? policyJson, string expectedOriginalDataJson, string dataJson,
        IEnumerable<FetTeacherMappingPlanItem> expectedAliases, DateTime expectedTimetableUpdatedAt,
        string beforeJson, string afterJson)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not Pencil2DbContext db)
        {
            throw new InvalidOperationException("The mapping plan requires the production context.");
        }
        ConfirmedCorrection confirmation = RequireCurrentConfirmation(operation, reason);
        var items = expectedAliases.ToArray();
        Dictionary<int, AliasState> before = db.TeacherAliases.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.SchoolYear == schoolYear).ToList().ToDictionary(row => row.Id, AliasState.From);
        var expected = new Dictionary<string, ExpectedTeacherAlias>(StringComparer.Ordinal);
        foreach (FetTeacherMappingPlanItem item in items)
        {
            string normalized = TeacherNameKey.NormalizeIdentityKey(item.AliasName);
            AliasState? old = item.ExistingAliasId is int id ? before.GetValueOrDefault(id) : null;
            ValidateFrozenAlias(item, old, schoolYear);
            if (!expected.TryAdd(normalized, new ExpectedTeacherAlias(item.TeacherId, item.AliasName.Trim(),
                    normalized, item.OldTeacherId, item.ExistingAliasId, old)))
            {
                throw new InvalidOperationException("Duplicate teacher alias in correction plan.");
            }
        }

        TimetableDataRow? timetable = db.TimetableData.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(row => row.Id == timetableId);
        if (timetable is null || timetable.Revision != expectedRevision || timetable.UpdatedAt != expectedTimetableUpdatedAt
            || timetable.SchoolYear != schoolYear || timetable.CycleCode != cycleCode
            || timetable.GenerationId != generationId || timetable.PolicyJson != policyJson
            || timetable.DataJson != expectedOriginalDataJson)
        {
            throw new InvalidOperationException("The persisted timetable no longer matches the confirmed correction.");
        }

        return Register(db, operation, reason, schoolYear, cycleCode, actorUserId, true, expected,
            new Dictionary<string, ExpectedSectionMapping>(StringComparer.Ordinal), before,
            new Dictionary<int, MappingState>(), timetableId, expectedRevision, nextRevision,
            generationId, policyJson, expectedOriginalDataJson, dataJson, expectedTimetableUpdatedAt,
            "FetTeacherMapping", beforeJson, afterJson, confirmation);
    }

    public static IDisposable EnterSectionPlan(
        DbContext context, CorrectionOperation operation, string reason, string schoolYear,
        string cycleCode, long actorUserId, int timetableId, int expectedRevision, int nextRevision,
        string generationId, string? policyJson, string expectedOriginalDataJson, string dataJson,
        IEnumerable<FetSectionMappingPlanItem> expectedMappings, DateTime expectedTimetableUpdatedAt,
        string beforeJson, string afterJson)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context is not Pencil2DbContext db)
        {
            throw new InvalidOperationException("The mapping plan requires the production context.");
        }
        ConfirmedCorrection confirmation = RequireCurrentConfirmation(operation, reason);
        var items = expectedMappings.ToArray();
        Dictionary<int, MappingState> before = db.FetSectionMappings.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.SchoolYear == schoolYear && row.CycleCode == cycleCode)
            .ToList().ToDictionary(row => row.Id, MappingState.From);
        var expected = new Dictionary<string, ExpectedSectionMapping>(StringComparer.Ordinal);
        foreach (FetSectionMappingPlanItem item in items)
        {
            string source = item.SourceName.Trim();
            MappingState? old = item.ExistingMappingId is int id ? before.GetValueOrDefault(id) : null;
            ValidateFrozenMapping(item, old, schoolYear, cycleCode);
            if (!expected.TryAdd(source, new ExpectedSectionMapping(source, item.SectionCode.Trim().ToUpperInvariant(),
                    item.OldSectionCode?.Trim().ToUpperInvariant(), item.ExistingMappingId, old)))
            {
                throw new InvalidOperationException("Duplicate section mapping in correction plan.");
            }
        }

        TimetableDataRow? timetable = db.TimetableData.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(row => row.Id == timetableId);
        if (timetable is null || timetable.Revision != expectedRevision || timetable.UpdatedAt != expectedTimetableUpdatedAt
            || timetable.SchoolYear != schoolYear || timetable.CycleCode != cycleCode
            || timetable.GenerationId != generationId || timetable.PolicyJson != policyJson
            || timetable.DataJson != expectedOriginalDataJson)
        {
            throw new InvalidOperationException("The persisted timetable no longer matches the confirmed correction.");
        }

        return Register(db, operation, reason, schoolYear, cycleCode, actorUserId, false,
            new Dictionary<string, ExpectedTeacherAlias>(StringComparer.Ordinal), expected,
            new Dictionary<int, AliasState>(), before, timetableId, expectedRevision, nextRevision,
            generationId, policyJson, expectedOriginalDataJson, dataJson, expectedTimetableUpdatedAt,
            "FetSectionMapping", beforeJson, afterJson, confirmation);
    }

    private static FetMappingCorrectionPlan Register(
        Pencil2DbContext context, CorrectionOperation operation, string reason, string schoolYear,
        string cycleCode, long actorUserId, bool isTeacher,
        Dictionary<string, ExpectedTeacherAlias> aliases,
        Dictionary<string, ExpectedSectionMapping> mappings,
        Dictionary<int, AliasState> beforeAliases, Dictionary<int, MappingState> beforeMappings,
        int timetableId, int revision, int nextRevision, string generationId, string? policyJson,
        string beforeDataJson, string afterDataJson, DateTime timetableUpdatedAt, string entityType,
        string beforeJson, string afterJson, ConfirmedCorrection confirmation)
    {
        if (Ambient.Value is not null)
        {
            throw new InvalidOperationException("Another mapping correction plan is already active.");
        }
        var beforeAuditIds = context.AuditLog.AsNoTracking()
            .Where(row => row.EntityType == entityType && row.CycleCode == cycleCode)
            .Select(row => row.Id).ToHashSet();
        var plan = new FetMappingCorrectionPlan(context, operation, reason, schoolYear, cycleCode,
            actorUserId, isTeacher, aliases, mappings, beforeAliases, beforeMappings, beforeAuditIds,
            timetableId, revision, nextRevision, generationId, policyJson, beforeDataJson,
            afterDataJson, timetableUpdatedAt, entityType, beforeJson, afterJson, confirmation);
        Ambient.Value = plan;
        context.FetMappingCorrectionPlans.Add(plan);
        return plan;
    }

    private static ConfirmedCorrection RequireCurrentConfirmation(CorrectionOperation operation, string reason)
    {
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("A confirmed FET mapping correction is required.");
        confirmation.RequireValid();
        if (!confirmation.Matches(operation) || confirmation.Reason != reason.Trim())
        {
            throw new InvalidOperationException("The confirmed correction does not match the mapping plan.");
        }
        return confirmation;
    }

    private static void ValidateFrozenAlias(FetTeacherMappingPlanItem item, AliasState? old, string year)
    {
        if (item.ExistingAliasId is null)
        {
            if (item.ExistingAliasName is not null || item.ExistingAliasNormalized is not null
                || item.ExistingAliasSource is not null || item.ExistingAliasNormalizerVersion.HasValue
                || item.ExistingAliasDeleted || item.ExistingAliasTeacherId.HasValue
                || item.ExistingAliasCreatedAt.HasValue || item.ExistingAliasUpdatedAt.HasValue
                || item.ExistingAliasDeletedAt.HasValue || old is not null)
            {
                throw new InvalidOperationException("The frozen teacher alias create state is invalid.");
            }
            return;
        }

        if (old is null || old.Id != item.ExistingAliasId || old.TeacherId != item.ExistingAliasTeacherId
            || old.TeacherId != item.OldTeacherId || old.AliasName != item.ExistingAliasName
            || old.AliasNormalized != item.ExistingAliasNormalized || old.Source != item.ExistingAliasSource
            || old.NormalizerVersion != item.ExistingAliasNormalizerVersion || old.SchoolYear != year
            || old.CreatedAt != item.ExistingAliasCreatedAt || old.UpdatedAt != item.ExistingAliasUpdatedAt
            || old.DeletedAt != item.ExistingAliasDeletedAt || item.ExistingAliasDeleted != (old.DeletedAt is not null))
        {
            throw new InvalidOperationException("The frozen teacher alias does not match persisted state.");
        }
    }

    private static void ValidateFrozenMapping(FetSectionMappingPlanItem item, MappingState? old, string year, string cycle)
    {
        if (item.ExistingMappingId is null)
        {
            if (item.ExistingSectionCode is not null || item.ExistingSchoolYear is not null
                || item.ExistingCycleCode is not null || item.ExistingMappingCreatedAt.HasValue
                || item.ExistingMappingUpdatedAt.HasValue || item.ExistingMappingDeletedAt.HasValue || old is not null)
            {
                throw new InvalidOperationException("The frozen section mapping create state is invalid.");
            }
            return;
        }

        if (old is null || old.Id != item.ExistingMappingId || old.SourceName != item.SourceName.Trim()
            || old.SchoolYear != item.ExistingSchoolYear
            || old.CycleCode != item.ExistingCycleCode || old.SectionCode != item.ExistingSectionCode
            || old.CreatedAt != item.ExistingMappingCreatedAt || old.UpdatedAt != item.ExistingMappingUpdatedAt
            || old.DeletedAt != item.ExistingMappingDeletedAt || old.SchoolYear != year || old.CycleCode != cycle)
        {
            throw new InvalidOperationException("The frozen section mapping does not match persisted state.");
        }
    }

    public static bool IsConfirmed(DbContext context, EntityEntry entry, ConfirmedCorrection correction)
    {
        FetMappingCorrectionPlan? plan = Ambient.Value;
        if (plan is null || !ReferenceEquals(context, plan._context)
            || !ReferenceEquals(correction, plan._confirmation)
            || !ReferenceEquals(ConfirmedCorrection.Current, plan._confirmation)
            || plan._completed)
        {
            return false;
        }
        correction.RequireValid();
        if (!correction.Matches(plan._operation) || correction.Reason != plan._reason)
        {
            return false;
        }
        return plan.Allows(entry);
    }

    private bool Allows(EntityEntry entry) => entry.Entity switch
    {
        TeacherAlias alias => AllowsAlias(entry, alias),
        FetSectionMapping mapping => AllowsMapping(entry, mapping),
        TimetableDataRow timetable => AllowsTimetable(entry, timetable),
        AuditLogEntry audit => AllowsAudit(entry, audit),
        _ => false,
    };

    private bool AllowsAlias(EntityEntry entry, TeacherAlias alias)
    {
        if (!_isTeacher || alias.SchoolYear != _schoolYear || entry.State is not (EntityState.Added or EntityState.Modified))
        {
            return false;
        }
        string normalized = TeacherNameKey.NormalizeIdentityKey(alias.AliasName);
        if (!_expectedAliases.TryGetValue(normalized, out ExpectedTeacherAlias? expected)
            || alias.TeacherId != expected.TeacherId || alias.AliasName != expected.Name
            || alias.AliasNormalized != expected.Normalized || alias.Source != "manual:fet"
            || alias.NormalizerVersion != 1 || alias.DeletedAt is not null)
        {
            return false;
        }

        if (entry.State == EntityState.Added)
        {
            if (expected.Existing is not null || expected.ExistingId.HasValue || expected.OldTeacherId.HasValue
                || !IsGeneratedKey(entry, nameof(TeacherAlias.Id))
                || alias.CreatedAt != default || alias.UpdatedAt != default)
            {
                return false;
            }
        }
        else
        {
            if (expected.Existing is null || expected.ExistingId != alias.Id
                || !OriginalMatches(entry, expected.Existing)
                || alias.CreatedAt != expected.Existing.CreatedAt
                || !OnlyModified(entry, nameof(TeacherAlias.TeacherId), nameof(TeacherAlias.AliasName),
                    nameof(TeacherAlias.Source), nameof(TeacherAlias.UpdatedAt)))
            {
                return false;
            }
        }

        _validatedAliases.Add(alias);
        return true;
    }

    private bool AllowsMapping(EntityEntry entry, FetSectionMapping mapping)
    {
        if (_isTeacher || mapping.SchoolYear != _schoolYear || mapping.CycleCode != _cycleCode
            || entry.State is not (EntityState.Added or EntityState.Modified)
            || !_expectedMappings.TryGetValue(mapping.SourceName, out ExpectedSectionMapping? expected)
            || mapping.SourceName != expected.Source || mapping.SectionCode != expected.Code || mapping.DeletedAt is not null)
        {
            return false;
        }

        if (entry.State == EntityState.Added)
        {
            if (expected.Existing is not null || expected.ExistingId.HasValue
                || !IsGeneratedKey(entry, nameof(FetSectionMapping.Id))
                || mapping.CreatedAt != default || mapping.UpdatedAt != default)
            {
                return false;
            }
        }
        else if (expected.Existing is null || expected.ExistingId != mapping.Id
            || !OriginalMatches(entry, expected.Existing)
            || mapping.CreatedAt != expected.Existing.CreatedAt
            || !OnlyModified(entry, nameof(FetSectionMapping.SectionCode), nameof(FetSectionMapping.UpdatedAt)))
             {
                 return false;
             }

        _validatedMappings.Add(mapping);
        return true;
    }

    private bool AllowsTimetable(EntityEntry entry, TimetableDataRow row)
    {
        if (entry.State != EntityState.Modified || row.Id != _timetableId || row.SchoolYear != _schoolYear
            || row.CycleCode != _cycleCode || row.Revision != _nextRevision || row.GenerationId != _generationId
            || row.PolicyJson != _policyJson || row.DataJson != _afterDataJson
            || !Equals(entry.Property(nameof(TimetableDataRow.Id)).OriginalValue, _timetableId)
            || !Equals(entry.Property(nameof(TimetableDataRow.SchoolYear)).OriginalValue, _schoolYear)
            || !Equals(entry.Property(nameof(TimetableDataRow.CycleCode)).OriginalValue, _cycleCode)
            || !Equals(entry.Property(nameof(TimetableDataRow.Revision)).OriginalValue, _revision)
            || !Equals(entry.Property(nameof(TimetableDataRow.GenerationId)).OriginalValue, _generationId)
            || !Equals(entry.Property(nameof(TimetableDataRow.PolicyJson)).OriginalValue, _policyJson)
            || !Equals(entry.Property(nameof(TimetableDataRow.DataJson)).OriginalValue, _beforeDataJson)
            || !Equals(entry.Property(nameof(TimetableDataRow.UpdatedAt)).OriginalValue, _beforeTimetableUpdatedAt)
            || !OnlyModified(entry, nameof(TimetableDataRow.Revision), nameof(TimetableDataRow.DataJson), nameof(TimetableDataRow.UpdatedAt)))
        {
            return false;
        }

        _validatedTimetables.Add(row);
        return true;
    }

    private bool AllowsAudit(EntityEntry entry, AuditLogEntry audit)
    {
        string expectedReason = $"{_schoolYear} {_cycleCode}: {_reason}";
        DateTime timestamp = audit.UtcAt;
        if (entry.State != EntityState.Added || _validatedAudits.Count != 0 || audit.ActorUserId != _actorUserId
            || audit.CycleCode != _cycleCode || audit.EntityType != _entityType || audit.EntityId != _schoolYear
            || audit.Action != AuditAction.Updated || audit.Reason != expectedReason
            || audit.BeforeJson != _beforeAuditJson || audit.AfterJson != _afterAuditJson
            || timestamp.Kind != DateTimeKind.Utc || timestamp.Ticks % TimeSpan.TicksPerMillisecond != 0
            || !IsGeneratedKey(entry, nameof(AuditLogEntry.Id)))
        {
            return false;
        }

        _validatedAudits.Add(audit);
        return true;
    }

    private static bool IsGeneratedKey(EntityEntry entry, string name) =>
        entry.Property(name).IsTemporary || Equals(entry.Property(name).CurrentValue, 0);

    private static bool OnlyModified(EntityEntry entry, params string[] allowed)
    {
        HashSet<string> names = allowed.ToHashSet(StringComparer.Ordinal);
        return entry.Properties.Where(property => property.IsModified)
            .All(property => names.Contains(property.Metadata.Name));
    }

    private static bool OriginalMatches(EntityEntry entry, AliasState state) =>
        Equals(entry.Property(nameof(TeacherAlias.Id)).OriginalValue, state.Id)
        && Equals(entry.Property(nameof(TeacherAlias.TeacherId)).OriginalValue, state.TeacherId)
        && Equals(entry.Property(nameof(TeacherAlias.AliasName)).OriginalValue, state.AliasName)
        && Equals(entry.Property(nameof(TeacherAlias.AliasNormalized)).OriginalValue, state.AliasNormalized)
        && Equals(entry.Property(nameof(TeacherAlias.Source)).OriginalValue, state.Source)
        && Equals(entry.Property(nameof(TeacherAlias.SchoolYear)).OriginalValue, state.SchoolYear)
        && Equals(entry.Property(nameof(TeacherAlias.NormalizerVersion)).OriginalValue, state.NormalizerVersion)
        && Equals(entry.Property(nameof(TeacherAlias.CreatedAt)).OriginalValue, state.CreatedAt)
        && Equals(entry.Property(nameof(TeacherAlias.UpdatedAt)).OriginalValue, state.UpdatedAt)
        && Equals(entry.Property(nameof(TeacherAlias.DeletedAt)).OriginalValue, state.DeletedAt);

    private static bool OriginalMatches(EntityEntry entry, MappingState state) =>
        Equals(entry.Property(nameof(FetSectionMapping.Id)).OriginalValue, state.Id)
        && Equals(entry.Property(nameof(FetSectionMapping.SchoolYear)).OriginalValue, state.SchoolYear)
        && Equals(entry.Property(nameof(FetSectionMapping.CycleCode)).OriginalValue, state.CycleCode)
        && Equals(entry.Property(nameof(FetSectionMapping.SourceName)).OriginalValue, state.SourceName)
        && Equals(entry.Property(nameof(FetSectionMapping.SectionCode)).OriginalValue, state.SectionCode)
        && Equals(entry.Property(nameof(FetSectionMapping.CreatedAt)).OriginalValue, state.CreatedAt)
        && Equals(entry.Property(nameof(FetSectionMapping.UpdatedAt)).OriginalValue, state.UpdatedAt)
        && Equals(entry.Property(nameof(FetSectionMapping.DeletedAt)).OriginalValue, state.DeletedAt);

    internal static Task RequireCompletedAsync(CancellationToken ct)
    {
        FetMappingCorrectionPlan plan = Ambient.Value
            ?? throw new InvalidOperationException("The FET mapping correction plan is no longer active.");
        return plan.RequireCompletedCoreAsync(ct);
    }

    private async Task RequireCompletedCoreAsync(CancellationToken ct)
    {
        RequireConfirmation();
        int expectedEffects = _isTeacher ? _expectedAliases.Count : _expectedMappings.Count;
        int validatedEffects = _isTeacher ? _validatedAliases.Count : _validatedMappings.Count;
        if (validatedEffects != expectedEffects || _validatedTimetables.Count != 1 || _validatedAudits.Count != 1)
        {
            throw new InvalidOperationException("The confirmed mapping correction did not validate every expected effect.");
        }
        if (_context.ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The confirmed mapping correction has unsaved changes.");
        }

        CaptureExpectedSavedRows();
        await VerifyPersistedAsync(ct).ConfigureAwait(false);
        _completed = true;
    }

    private void CaptureExpectedSavedRows()
    {
        // Expected saved rows are derived from the frozen confirmed plan and the
        // independently read before-state. The mutable validated objects are
        // revalidated against that frozen plan, but their business values are
        // never adopted as expectations. Only generated identities and stamped
        // persistence timestamps may be learned, and only when they follow the
        // checked persistence conventions. A tracked-plus-persisted tamper
        // (ExecuteUpdate + Reload) therefore cannot redefine the expectation;
        // the independent persisted comparison below will reject it.
        if (_isTeacher)
        {
            _savedAliases = BuildExpectedAliases();
            _savedMappings = [];
        }
        else
        {
            _savedMappings = BuildExpectedMappings();
            _savedAliases = [];
        }
        _savedTimetable = BuildExpectedTimetable();
        _savedAudit = BuildExpectedAudit();
    }

    private AliasState[] BuildExpectedAliases()
    {
        TeacherAlias[] validated = _validatedAliases.Cast<TeacherAlias>().ToArray();
        if (validated.Length != _expectedAliases.Count)
        {
            throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
        }

        var expectedStates = new List<AliasState>(validated.Length);
        var usedValidated = new HashSet<TeacherAlias>(ReferenceEqualityComparer.Instance);
        var usedIds = new HashSet<int>();

        foreach (ExpectedTeacherAlias expected in _expectedAliases.Values.Where(item => item.ExistingId.HasValue))
        {
            int existingId = expected.ExistingId!.Value;
            TeacherAlias[] candidates = validated.Where(row => row.Id == existingId).ToArray();
            if (candidates.Length != 1)
            {
                throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
            }

            TeacherAlias row = candidates[0];
            if (!usedValidated.Add(row) || !usedIds.Add(existingId))
            {
                throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
            }

            AliasState frozen = expected.Existing!;
            if (row.TeacherId != expected.TeacherId
                || row.AliasName != expected.Name
                || row.AliasNormalized != expected.Normalized
                || row.Source != "manual:fet"
                || row.SchoolYear != _schoolYear
                || row.NormalizerVersion != 1
                || row.DeletedAt is not null
                || row.CreatedAt != frozen.CreatedAt)
            {
                throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
            }

            if (!IsUtcMillisecond(row.CreatedAt) || !IsUtcMillisecond(row.UpdatedAt))
            {
                throw new InvalidOperationException("The saved teacher alias timestamps do not follow persistence conventions.");
            }

            expectedStates.Add(new AliasState(existingId, expected.TeacherId, expected.Name,
                expected.Normalized, "manual:fet", _schoolYear, 1,
                frozen.CreatedAt, row.UpdatedAt, null));
        }

        ExpectedTeacherAlias[] creates = _expectedAliases.Values.Where(item => !item.ExistingId.HasValue).ToArray();
        TeacherAlias[] remaining = validated.Where(row => !usedValidated.Contains(row)).ToArray();
        if (remaining.Length != creates.Length)
        {
            throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
        }

        foreach (ExpectedTeacherAlias expected in creates)
        {
            TeacherAlias[] matches = remaining
                .Where(row => string.Equals(row.AliasNormalized, expected.Normalized, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
            }

            TeacherAlias row = matches[0];
            if (row.TeacherId != expected.TeacherId
                || row.AliasName != expected.Name
                || row.AliasNormalized != expected.Normalized
                || row.Source != "manual:fet"
                || row.SchoolYear != _schoolYear
                || row.NormalizerVersion != 1
                || row.DeletedAt is not null)
            {
                throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
            }

            if (row.Id <= 0 || _beforeAliases.ContainsKey(row.Id) || !usedIds.Add(row.Id))
            {
                throw new InvalidOperationException("Persisted teacher aliases do not match the confirmed correction.");
            }

            if (!IsUtcMillisecond(row.CreatedAt) || !IsUtcMillisecond(row.UpdatedAt)
                || row.CreatedAt != row.UpdatedAt)
            {
                throw new InvalidOperationException("The saved teacher alias timestamps do not follow persistence conventions.");
            }

            expectedStates.Add(new AliasState(row.Id, expected.TeacherId, expected.Name,
                expected.Normalized, "manual:fet", _schoolYear, 1,
                row.CreatedAt, row.UpdatedAt, null));
        }

        return expectedStates.ToArray();
    }

    private MappingState[] BuildExpectedMappings()
    {
        FetSectionMapping[] validated = _validatedMappings.Cast<FetSectionMapping>().ToArray();
        if (validated.Length != _expectedMappings.Count)
        {
            throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
        }

        var expectedStates = new List<MappingState>(validated.Length);
        var usedValidated = new HashSet<FetSectionMapping>(ReferenceEqualityComparer.Instance);
        var usedIds = new HashSet<int>();

        foreach (ExpectedSectionMapping expected in _expectedMappings.Values.Where(item => item.ExistingId.HasValue))
        {
            int existingId = expected.ExistingId!.Value;
            FetSectionMapping[] candidates = validated.Where(row => row.Id == existingId).ToArray();
            if (candidates.Length != 1)
            {
                throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
            }

            FetSectionMapping row = candidates[0];
            if (!usedValidated.Add(row) || !usedIds.Add(existingId))
            {
                throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
            }

            MappingState frozen = expected.Existing!;
            if (row.SchoolYear != _schoolYear
                || row.CycleCode != _cycleCode
                || row.SourceName != expected.Source
                || row.SectionCode != expected.Code
                || row.DeletedAt is not null
                || row.CreatedAt != frozen.CreatedAt)
            {
                throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
            }

            if (!IsUtcMillisecond(row.CreatedAt) || !IsUtcMillisecond(row.UpdatedAt))
            {
                throw new InvalidOperationException("The saved section mapping timestamps do not follow persistence conventions.");
            }

            expectedStates.Add(new MappingState(existingId, _schoolYear, _cycleCode, expected.Source,
                expected.Code, frozen.CreatedAt, row.UpdatedAt, null));
        }

        ExpectedSectionMapping[] creates = _expectedMappings.Values.Where(item => !item.ExistingId.HasValue).ToArray();
        FetSectionMapping[] remaining = validated.Where(row => !usedValidated.Contains(row)).ToArray();
        if (remaining.Length != creates.Length)
        {
            throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
        }

        foreach (ExpectedSectionMapping expected in creates)
        {
            FetSectionMapping[] matches = remaining
                .Where(row => string.Equals(row.SourceName, expected.Source, StringComparison.Ordinal))
                .ToArray();
            if (matches.Length != 1)
            {
                throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
            }

            FetSectionMapping row = matches[0];
            if (row.SchoolYear != _schoolYear
                || row.CycleCode != _cycleCode
                || row.SourceName != expected.Source
                || row.SectionCode != expected.Code
                || row.DeletedAt is not null)
            {
                throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
            }

            if (row.Id <= 0 || _beforeMappings.ContainsKey(row.Id) || !usedIds.Add(row.Id))
            {
                throw new InvalidOperationException("Persisted section mappings do not match the confirmed correction.");
            }

            if (!IsUtcMillisecond(row.CreatedAt) || !IsUtcMillisecond(row.UpdatedAt)
                || row.CreatedAt != row.UpdatedAt)
            {
                throw new InvalidOperationException("The saved section mapping timestamps do not follow persistence conventions.");
            }

            expectedStates.Add(new MappingState(row.Id, _schoolYear, _cycleCode, expected.Source,
                expected.Code, row.CreatedAt, row.UpdatedAt, null));
        }

        return expectedStates.ToArray();
    }

    private TimetableState BuildExpectedTimetable()
    {
        TimetableDataRow row = _validatedTimetables.Cast<TimetableDataRow>().Single();
        if (row.Id != _timetableId
            || row.SchoolYear != _schoolYear
            || row.CycleCode != _cycleCode
            || row.Revision != _nextRevision
            || row.GenerationId != _generationId
            || row.PolicyJson != _policyJson
            || row.DataJson != _afterDataJson)
        {
            throw new InvalidOperationException("The persisted timetable does not match the confirmed mapping effect.");
        }

        if (!IsUtcMillisecond(row.UpdatedAt))
        {
            throw new InvalidOperationException("The saved timetable or audit identity/timestamp is invalid.");
        }

        return new TimetableState(_timetableId, _schoolYear, _cycleCode, _afterDataJson,
            row.UpdatedAt, _nextRevision, _generationId, _policyJson);
    }

    private AuditState BuildExpectedAudit()
    {
        AuditLogEntry audit = _validatedAudits.Single();
        string expectedReason = $"{_schoolYear} {_cycleCode}: {_reason}";
        if (audit.ActorUserId != _actorUserId
            || audit.CycleCode != _cycleCode
            || audit.EntityType != _entityType
            || audit.EntityId != _schoolYear
            || audit.Action != AuditAction.Updated
            || audit.Reason != expectedReason
            || audit.BeforeJson != _beforeAuditJson
            || audit.AfterJson != _afterAuditJson)
        {
            throw new InvalidOperationException("The persisted correction audit does not match exactly one confirmed event.");
        }

        if (audit.Id <= 0 || _beforeAuditIds.Contains(audit.Id) || !IsUtcMillisecond(audit.UtcAt))
        {
            throw new InvalidOperationException("The saved timetable or audit identity/timestamp is invalid.");
        }

        return new AuditState(audit.Id, audit.UtcAt, _actorUserId, AuditAction.Updated,
            _entityType, _schoolYear, _cycleCode, _beforeAuditJson, _afterAuditJson, expectedReason);
    }

    private async Task VerifyPersistedAsync(CancellationToken ct)
    {
        if (_isTeacher)
        {
            List<TeacherAlias> actual = await _context.TeacherAliases.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.SchoolYear == _schoolYear).ToListAsync(ct).ConfigureAwait(false);
            VerifyRowSet(_beforeAliases, _savedAliases!, actual.Select(AliasState.From).ToList(), "teacher aliases");
        }
        else
        {
            List<FetSectionMapping> actual = await _context.FetSectionMappings.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.SchoolYear == _schoolYear && row.CycleCode == _cycleCode)
                .ToListAsync(ct).ConfigureAwait(false);
            VerifyRowSet(_beforeMappings, _savedMappings!, actual.Select(MappingState.From).ToList(), "section mappings");
        }

        TimetableDataRow? timetable = await _context.TimetableData.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == _timetableId, ct).ConfigureAwait(false);
        if (timetable is null || TimetableState.From(timetable) != _savedTimetable)
        {
            throw new InvalidOperationException("The persisted timetable does not match the confirmed mapping effect.");
        }

        List<AuditLogEntry> audits = await _context.AuditLog.AsNoTracking()
            .Where(row => row.EntityType == _entityType && row.CycleCode == _cycleCode)
            .ToListAsync(ct).ConfigureAwait(false);
        VerifyAudits(audits.Select(AuditState.From).ToList());
    }

    private static void VerifyRowSet<TState>(Dictionary<int, TState> before, TState[] expectedChanges,
        List<TState> actual, string description) where TState : notnull
    {
        PropertyInfoAccessor<TState> accessor = new();
        Dictionary<int, TState> actualById = actual.ToDictionary(accessor.Id);
        Dictionary<int, TState> expectedById = before.ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (TState changed in expectedChanges)
        {
            expectedById[accessor.Id(changed)] = changed;
        }
        if (actualById.Count != expectedById.Count || expectedById.Any(pair =>
                !actualById.TryGetValue(pair.Key, out TState? row) || !Equals(pair.Value, row)))
        {
            throw new InvalidOperationException($"Persisted {description} do not match the confirmed correction.");
        }
    }

    private sealed class PropertyInfoAccessor<TState>
    {
        private readonly System.Reflection.PropertyInfo _id = typeof(TState).GetProperty("Id")!;
        internal int Id(TState state) => (int)_id.GetValue(state)!;
    }

    private void VerifyAudits(List<AuditState> audits)
    {
        AuditState[] added = audits.Where(row => !_beforeAuditIds.Contains(row.Id)).ToArray();
        if (added.Length != 1 || added[0] != _savedAudit)
        {
            throw new InvalidOperationException("The persisted correction audit does not match exactly one confirmed event.");
        }
    }

    private static bool IsUtcMillisecond(DateTime value) =>
        value.Kind == DateTimeKind.Utc && value.Ticks % TimeSpan.TicksPerMillisecond == 0;

    private void RequireConfirmation()
    {
        if (!ReferenceEquals(ConfirmedCorrection.Current, _confirmation))
        {
            throw new InvalidOperationException("The original confirmed correction is no longer active.");
        }
        _confirmation.RequireValid();
        if (!_confirmation.Matches(_operation) || _confirmation.Reason != _reason)
        {
            throw new InvalidOperationException("The confirmed correction no longer matches the mapping plan.");
        }
    }

    internal void RequireFinalCommit()
    {
        // _saved* were fixed at completion from the frozen plan plus learned
        // identities/timestamps. Re-reading the database here therefore
        // rejects any post-completion tamper in aliases, mappings, timetable
        // or audit, including a persisted timestamp-only change.
        RequireConfirmation();
        if (!_completed || _savedTimetable is null || _savedAudit is null
            || _context.ChangeTracker.Entries().Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("The FET correction was not complete at final commit.");
        }
        VerifyPersistedSync();
    }

    private void VerifyPersistedSync()
    {
        if (_isTeacher)
        {
            List<AliasState> actual = _context.TeacherAliases.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.SchoolYear == _schoolYear).ToList().Select(AliasState.From).ToList();
            VerifyRowSet(_beforeAliases, _savedAliases!, actual, "teacher aliases");
        }
        else
        {
            List<MappingState> actual = _context.FetSectionMappings.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.SchoolYear == _schoolYear && row.CycleCode == _cycleCode)
                .ToList().Select(MappingState.From).ToList();
            VerifyRowSet(_beforeMappings, _savedMappings!, actual, "section mappings");
        }

        TimetableDataRow? timetable = _context.TimetableData.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefault(row => row.Id == _timetableId);
        if (timetable is null || TimetableState.From(timetable) != _savedTimetable)
        {
            throw new InvalidOperationException("The persisted timetable changed before final commit.");
        }
        List<AuditState> audits = _context.AuditLog.AsNoTracking()
            .Where(row => row.EntityType == _entityType && row.CycleCode == _cycleCode)
            .ToList().Select(AuditState.From).ToList();
        VerifyAudits(audits);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }
        if (ReferenceEquals(Ambient.Value, this))
        {
            Ambient.Value = null;
        }
        if (!_completed)
        {
            _context.FetMappingCorrectionPlans.Remove(this);
        }
    }
}
