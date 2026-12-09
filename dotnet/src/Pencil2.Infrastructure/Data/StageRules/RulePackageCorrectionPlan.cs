using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using CycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;

namespace Pencil2.Infrastructure.Data.StageRules;

/// <summary>
/// Exact-effect plan for one historical rule-package publication ( ticket 23 ).
/// Captures the exact confirmed instance at creation, freezes independently re-read source
/// and package expectations, revalidates every effect on every call and re-derives the persisted
/// successor state before the final commit. Failing any check throws; the shared publisher
/// transaction/savepoint machinery then rolls the whole publication back.
/// </summary>
internal sealed class RulePackageCorrectionPlan
{
    private const string CoefficientType = "CoefficientRule";
    private const string ExamCountType = "ExamCountRule";
    private const string WeightType = "SubjectWeightRule";
    private const string PolicyType = "RuleCyclePolicy";

    private static readonly AsyncLocal<RulePackageCorrectionPlan?> Ambient = new();
    private static readonly string[] CloneIgnoredId = [nameof(AuditableEntity.Id), "RuleSetId"];
    private static readonly string[] TombstoneIgnored =
        [nameof(AuditableEntity.Id), "RuleSetId", nameof(AuditableEntity.DeletedAt), nameof(AuditableEntity.UpdatedAt)];

    private readonly Pencil2DbContext _db;
    private readonly RulePackageCorrectionRequest _request;
    private readonly ConfirmedCorrection _confirmation;
    private readonly long _actorId;
    private readonly string _actor;
    private readonly int _nextRevision;
    private readonly Dictionary<string, object?> _sourceHeader;
    private readonly List<Dictionary<string, object?>> _coefficients;
    private readonly List<Dictionary<string, object?>> _examCounts;
    private readonly List<Dictionary<string, object?>> _weights;
    private readonly List<Dictionary<string, object?>> _policies;
    private readonly Dictionary<int, Dictionary<string, object?>> _assignments;
    private readonly string _algorithm;
    private readonly string _effectiveFrom;
    private readonly string _effectiveTo;
    private readonly string _sourceKind;
    private readonly string _memoRef;
    private readonly string? _sourceNote;
    private readonly string _gradingJson;
    private readonly string _policyKey;
    private readonly Dictionary<string, int> _expectedCoefficients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _expectedExamCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _expectedWeights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _expectedPolicies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pendingCoefficients = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pendingExamCounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pendingWeights = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _pendingPolicies = new(StringComparer.Ordinal);
    private readonly Dictionary<object, string> _newRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, CloneExpectation> _clones = new(ReferenceEqualityComparer.Instance);
    private RuleSet? _draft;
    private DateTime? _draftInsertedStamp;
    private DateTime? _tombstoneTime;
    private AuditLogEntry? _audit;
    private bool _entered;
    private bool _sourceClosed;
    private bool _draftActivated;

    private RulePackageCorrectionPlan(Pencil2DbContext db, RulePackageCorrectionRequest request,
        ConfirmedCorrection confirmation, Dictionary<string, object?> sourceHeader, string actor, long actorId,
        int nextRevision, List<Dictionary<string, object?>> coefficients, List<Dictionary<string, object?>> examCounts,
        List<Dictionary<string, object?>> weights, List<Dictionary<string, object?>> policies,
        Dictionary<int, Dictionary<string, object?>> assignments, RulePackage package, string gradingJson)
    {
        _db = db;
        _request = request;
        _confirmation = confirmation;
        _actor = actor;
        _actorId = actorId;
        _nextRevision = nextRevision;
        _sourceHeader = sourceHeader;
        _coefficients = coefficients;
        _examCounts = examCounts;
        _weights = weights;
        _policies = policies;
        _assignments = assignments;
        _algorithm = package.Algorithm;
        _effectiveFrom = package.Applicability.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _effectiveTo = package.Applicability.EffectiveTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _sourceKind = package.Source.Kind;
        _memoRef = package.Source.MemoRef;
        _sourceNote = package.Source.Note;
        _gradingJson = gradingJson;
        _policyKey = PolicyKey(_algorithm, _effectiveFrom, _effectiveTo, _sourceKind, _memoRef, _sourceNote, gradingJson);

        foreach (RulePackageCoefficient expected in package.Coefficients)
        {
            string key = CoefficientKey(expected);
            _expectedCoefficients[key] = _expectedCoefficients.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        foreach (RulePackageExamCount expected in package.ExamCounts)
        {
            string key = ExamCountKey(expected);
            _expectedExamCounts[key] = _expectedExamCounts.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        foreach (RulePackageSubjectWeight expected in package.Weights)
        {
            string key = WeightKey(expected);
            _expectedWeights[key] = _expectedWeights.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        _expectedPolicies[_policyKey] = 1;

        foreach (KeyValuePair<string, int> pair in _expectedCoefficients)
        {
            _pendingCoefficients[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<string, int> pair in _expectedExamCounts)
        {
            _pendingExamCounts[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<string, int> pair in _expectedWeights)
        {
            _pendingWeights[pair.Key] = pair.Value;
        }

        foreach (KeyValuePair<string, int> pair in _expectedPolicies)
        {
            _pendingPolicies[pair.Key] = pair.Value;
        }
    }

    internal static RulePackageCorrectionPlan? Current => Ambient.Value;

    internal CorrectionOperation Operation => RulePackageCorrection.For(_request);

    internal static string AuditBeforeJson(RulePackageCorrectionRequest request) =>
        JsonSerializer.Serialize(new
        {
            Year = request.SchoolYear,
            RuleSetId = request.ExpectedRuleSetId,
            Revision = request.ExpectedRevision,
        });

    internal static string AuditAfterJson(string contentHash, string? memoRef) =>
        JsonSerializer.Serialize(new { ContentHash = contentHash, MemoRef = memoRef });

    internal static async Task<RulePackageCorrectionPlan> CreateAsync(
        Pencil2DbContext db, RulePackageCorrectionRequest request, RuleSet source, string actor, long actorId,
        RulePackage package, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(package);
        ConfirmedCorrection confirmation = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The package correction requires the confirmed operation.");
        confirmation.RequireValid();
        if (!confirmation.Matches(RulePackageCorrection.For(request))
            || !string.Equals(confirmation.Reason, request.Reason.Trim(), StringComparison.Ordinal)
            || confirmation.ActorId != actorId)
        {
            throw new InvalidOperationException("The confirmed package correction does not match the request.");
        }

        int next = checked((await db.RuleSets.IgnoreQueryFilters()
            .Where(set => set.SchoolYear == source.SchoolYear)
            .MaxAsync(set => (int?)set.Revision, ct) ?? 0) + 1);

        // Independent fresh read of the published revision: the caller's tracked instance is
        // never trusted for values, and a missing or non-published source can never be accepted.
        RuleSet sourceFresh = await db.RuleSets.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == request.ExpectedRuleSetId, ct)
            ?? throw new InvalidOperationException("The package correction source is missing.");
        if (sourceFresh.SchoolYear != request.SchoolYear
            || sourceFresh.Revision != request.ExpectedRevision
            || sourceFresh.Status != request.ExpectedStatus
            || sourceFresh.DeletedAt is not null
            || (sourceFresh.Status != RuleSetStatuses.Active && sourceFresh.Status != RuleSetStatuses.Closed))
        {
            throw new InvalidOperationException("The package correction source changed after review.");
        }

        if (!Matches(Snapshot(source), Snapshot(sourceFresh)))
        {
            throw new InvalidOperationException("The tracked source does not match the persisted revision.");
        }

        Dictionary<string, object?> sourceHeader = Snapshot(sourceFresh);
        List<Dictionary<string, object?>> coefficients = (await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == sourceFresh.Id).ToListAsync(ct))
            .Select(Snapshot).ToList();
        List<Dictionary<string, object?>> examCounts = (await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == sourceFresh.Id).ToListAsync(ct))
            .Select(Snapshot).ToList();
        List<Dictionary<string, object?>> weights = (await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == sourceFresh.Id).ToListAsync(ct))
            .Select(Snapshot).ToList();
        List<Dictionary<string, object?>> policies = (await db.Set<RuleCyclePolicy>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == sourceFresh.Id).ToListAsync(ct))
            .Select(Snapshot).ToList();
        Dictionary<int, Dictionary<string, object?>> assignments = (await db.CycleProfileAssignments
            .AsNoTracking()
            .Where(row => row.SchoolYear == sourceFresh.SchoolYear && row.RuleSetId == sourceFresh.Id)
            .ToListAsync(ct))
            .ToDictionary(row => row.Id, Snapshot);
        string grading = JsonSerializer.Serialize(package.Grading);
        return new RulePackageCorrectionPlan(db, request, confirmation, sourceHeader, actor, actorId, next,
            coefficients, examCounts, weights, policies, assignments, package, grading);
    }

    internal IDisposable Enter()
    {
        if (_entered || Ambient.Value is not null || RuleCorrectionPlan.Current is not null)
        {
            throw new InvalidOperationException("The package correction scope was already used or another is active.");
        }

        _confirmation.RequireValid();
        if (!ReferenceEquals(_confirmation, ConfirmedCorrection.Current))
        {
            throw new InvalidOperationException("The package correction confirmation changed.");
        }

        _entered = true;
        Ambient.Value = this;
        return new Scope(this);
    }

    internal void BindDraft(Pencil2DbContext db, RuleSet draft)
    {
        _confirmation.RequireValid();
        if (!ReferenceEquals(db, _db) || _draft is not null || draft.SchoolYear != _request.SchoolYear
            || draft.Revision != _nextRevision || draft.CreatedBy != _actor
            || draft.Reason != _request.Reason.Trim() || draft.SeedVersion != (int?)_sourceHeader[nameof(RuleSet.SeedVersion)]
            || draft.Status != "draft" || draft.Id != 0 || draft.DeletedAt is not null
            || draft.CreatedAt != default || draft.UpdatedAt != default)
        {
            throw new InvalidOperationException("The draft does not match the confirmed package correction.");
        }

        _draft = draft;
    }

    internal void BindTombstoneTime(Pencil2DbContext db, DateTime now)
    {
        if (!ReferenceEquals(db, _db) || _tombstoneTime is not null)
        {
            throw new InvalidOperationException("The package tombstone was already bound.");
        }

        if (!IsProviderStamp(now))
        {
            throw new InvalidOperationException("The package tombstone time does not use provider precision.");
        }

        _tombstoneTime = now;
    }

    internal void BindAudit(AuditLogEntry audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        if (_audit is not null)
        {
            throw new InvalidOperationException("The package audit was already bound.");
        }

        _confirmation.RequireValid();
        if (!ReferenceEquals(_confirmation, ConfirmedCorrection.Current))
        {
            throw new InvalidOperationException("The package correction confirmation changed.");
        }

        if (_draft is null || _draft.Id == 0)
        {
            throw new InvalidOperationException("The package audit must follow the confirmed draft.");
        }

        // Derive the trusted audit expectations from the confirmed operation, never from the supplied row.
        string expectedEntityId = _draft.Id.ToString(CultureInfo.InvariantCulture);
        if (audit.Action != AuditAction.Imported
            || !string.Equals(audit.EntityType, "RulePackage", StringComparison.Ordinal)
            || !string.Equals(audit.EntityId, expectedEntityId, StringComparison.Ordinal)
            || !string.Equals(audit.CycleCode, _request.CycleCode, StringComparison.Ordinal)
            || audit.ActorUserId != _actorId
            || !string.Equals(audit.Reason, _request.Reason.Trim(), StringComparison.Ordinal)
            || !string.Equals(audit.BeforeJson, AuditBeforeJson(_request), StringComparison.Ordinal)
            || !string.Equals(audit.AfterJson, AuditAfterJson(_request.ContentHash, _memoRef), StringComparison.Ordinal)
            || !IsProviderStamp(audit.UtcAt)
            || (_tombstoneTime is not null && audit.UtcAt < _tombstoneTime.Value)
            || audit.UtcAt > _db.UtcNow)
        {
            throw new InvalidOperationException("The package audit does not match the confirmed package publication.");
        }

        _audit = audit;
    }

    internal static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        RulePackageCorrectionPlan? plan = Current;
        return plan is not null && ReferenceEquals(db, plan._db)
            && ReferenceEquals(correction, plan._confirmation)
            && correction.Matches(plan.Operation)
            && string.Equals(correction.Reason, plan._request.Reason.Trim(), StringComparison.Ordinal)
            && correction.ActorId == plan._actorId
            && plan.Allows(entry);
    }

    private bool Allows(EntityEntry entry) => entry.Entity switch
    {
        RuleSet => AllowsHeader(entry),
        CoefficientRule or ExamCountRule or SubjectWeightRule or RuleCyclePolicy => AllowsRow(entry),
        CycleProfileAssignment => AllowsAssignment(entry),
        RuleChangeLog => false,
        AuditLogEntry => AllowsAudit(entry),
        _ => false,
    };

    private bool AllowsHeader(EntityEntry entry)
    {
        if (_draft is not null && ReferenceEquals(entry.Entity, _draft))
        {
            if (entry.State == EntityState.Added)
            {
                RuleSet candidate = (RuleSet)entry.Entity;
                return DraftFieldsMatch(candidate) && candidate.Status == "draft" && candidate.Id == 0
                    && candidate.CreatedAt == default && candidate.UpdatedAt == default;
            }

            if (entry.State == EntityState.Modified && DraftFieldsMatch((RuleSet)entry.Entity)
                && Equals(entry.Property(nameof(RuleSet.Status)).OriginalValue, "draft")
                && ((RuleSet)entry.Entity).Status == RuleSetStatuses.Active
                && OnlyChanged(entry, nameof(RuleSet.Status), nameof(AuditableEntity.UpdatedAt)))
            {
                DateTime stamped = (DateTime)entry.Property(nameof(AuditableEntity.UpdatedAt)).OriginalValue!;
                if (!IsProviderStamp(stamped))
                {
                    return false;
                }

                _draftInsertedStamp ??= stamped;
                if (_draftInsertedStamp != stamped)
                {
                    return false;
                }

                _draftActivated = true;
                return true;
            }
        }

        if (entry.Entity is RuleSet source)
        {
            // An already-Closed published source is immutable for this operation: any header change is refused.
            if (_request.ExpectedStatus != RuleSetStatuses.Active)
            {
                return false;
            }

            if (source.Id == _request.ExpectedRuleSetId
                && entry.State == EntityState.Modified
                && string.Equals(source.Status, RuleSetStatuses.Closed, StringComparison.Ordinal)
                && Equals(entry.Property(nameof(RuleSet.Status)).OriginalValue, _request.ExpectedStatus)
                && Matches(FromPropertyValues(entry.OriginalValues), _sourceHeader,
                    nameof(RuleSet.Status), nameof(AuditableEntity.UpdatedAt))
                && OnlyChanged(entry, nameof(RuleSet.Status), nameof(AuditableEntity.UpdatedAt)))
            {
                _sourceClosed = true;
                return true;
            }
        }

        return false;
    }

    private bool DraftFieldsMatch(RuleSet draft) =>
        draft.SchoolYear == _request.SchoolYear && draft.Revision == _nextRevision
        && draft.CreatedBy == _actor && draft.Reason == _request.Reason.Trim()
        && draft.SeedVersion == (int?)_sourceHeader[nameof(RuleSet.SeedVersion)] && draft.DeletedAt is null;

    private bool AllowsRow(EntityEntry entry)
    {
        if (_draft is null || !Equals(entry.Property("RuleSetId").CurrentValue, _draft.Id))
        {
            return false;
        }

        if (entry.State == EntityState.Added && _db.RuleCloneRows.Contains((AuditableEntity)entry.Entity))
        {
            return AllowsClone(entry);
        }

        return entry.State switch
        {
            EntityState.Modified => AllowsTombstone(entry),
            EntityState.Added => AllowsNewRow(entry),
            _ => false,
        };
    }

    private bool AllowsClone(EntityEntry entry)
    {
        if (((AuditableEntity)entry.Entity).Id != 0)
        {
            return false;
        }

        Type type = entry.Entity.GetType();
        List<Dictionary<string, object?>> pool = FrozenFor(type);
        Dictionary<string, object?> current = FromPropertyValues(entry.CurrentValues);
        if (_clones.TryGetValue(entry.Entity, out CloneExpectation? bound))
        {
            // Revalidate a previously validated clone against the same frozen expectation.
            return Equals(bound.Frozen[nameof(AuditableEntity.Id)], bound.FrozenSourceId)
                && Matches(current, bound.Frozen, CloneIgnoredId);
        }

        foreach (Dictionary<string, object?> frozen in pool)
        {
            int frozenId = (int)frozen[nameof(AuditableEntity.Id)]!;
            if (_clones.Values.Any(clone => clone.Type == type && clone.FrozenSourceId == frozenId))
            {
                continue;
            }

            if (Matches(current, frozen, CloneIgnoredId))
            {
                _clones.Add(entry.Entity, new CloneExpectation(type, frozenId,
                    new Dictionary<string, object?>(frozen, StringComparer.Ordinal)));
                return true;
            }
        }

        return false;
    }

    private bool AllowsTombstone(EntityEntry entry)
    {
        if (_tombstoneTime is null)
        {
            return false;
        }

        if (!_clones.TryGetValue(entry.Entity, out CloneExpectation? bound))
        {
            return false;
        }

        if (!Equals(entry.Property("RuleSetId").OriginalValue, _draft!.Id)
            || !Equals(entry.Property("CycleCode").CurrentValue, _request.CycleCode)
            || !Equals(entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue, _tombstoneTime)
            || !OnlyChanged(entry, nameof(AuditableEntity.DeletedAt), nameof(AuditableEntity.UpdatedAt)))
        {
            return false;
        }

        // Only selected-cycle live source rows may be tombstoned; provenance is frozen.
        if (!Equals(bound.Frozen["CycleCode"], _request.CycleCode)
            || bound.Frozen[nameof(AuditableEntity.DeletedAt)] is not null)
        {
            return false;
        }

        if (!Matches(FromPropertyValues(entry.OriginalValues), bound.Frozen, CloneIgnoredId))
        {
            return false;
        }

        return Matches(FromPropertyValues(entry.CurrentValues), bound.Frozen, TombstoneIgnored)
            && Equals(FromPropertyValues(entry.CurrentValues)[nameof(AuditableEntity.CreatedAt)],
                bound.Frozen[nameof(AuditableEntity.CreatedAt)]);
    }

    private bool AllowsNewRow(EntityEntry entry)
    {
        if (entry.State != EntityState.Added)
        {
            return false;
        }

        _newRows.TryGetValue(entry.Entity, out string? boundKey);

        // Type, ownership, destination, deletion, timestamps and key multiplicity are revalidated
        // on every call, including legitimate managed identity/timestamp transitions of a row
        // validated earlier. Values are never accepted from cache alone.
        Type type = entry.Entity.GetType();
        string? key = NewRowKey(entry, type);
        if (key is null)
        {
            return false;
        }

        if (entry.Entity is CoefficientRule or ExamCountRule or SubjectWeightRule)
        {
            if (!Equals(entry.Property("UpdatedBy").CurrentValue, _actor)
                || !Equals(entry.Property("Reason").CurrentValue, _request.Reason.Trim()))
            {
                return false;
            }
        }

        if (!Equals(entry.Property("CycleCode").CurrentValue, _request.CycleCode))
        {
            return false;
        }

        if (entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue is not null)
        {
            return false;
        }

        int id = ((AuditableEntity)entry.Entity).Id;
        if (boundKey is null && id != 0)
        {
            return false;
        }

        if (!NewTimestampsMatch(entry))
        {
            return false;
        }

        if (boundKey is not null)
        {
            // A validated row must keep matching the exact expectation it consumed; it can never
            // silently drift to another reviewed row, and never consumes multiplicity twice.
            return string.Equals(boundKey, key, StringComparison.Ordinal);
        }

        Dictionary<string, int> pool = PendingPoolFor(type);
        if (!pool.TryGetValue(key, out int remaining) || remaining <= 0)
        {
            return false;
        }

        pool[key] = remaining - 1;
        _newRows[entry.Entity] = key;
        return true;
    }

    private string? NewRowKey(EntityEntry entry, Type type)
    {
        if (type == typeof(CoefficientRule))
        {
            CoefficientRule row = (CoefficientRule)entry.Entity;
            return CoefficientKey(row.LevelCode, row.StreamCode, row.SubjectCode, row.Coefficient, row.Source);
        }

        if (type == typeof(ExamCountRule))
        {
            ExamCountRule row = (ExamCountRule)entry.Entity;
            return ExamCountKey(row.LevelCode, row.SubjectCode, row.ExamCount, row.Source);
        }

        if (type == typeof(SubjectWeightRule))
        {
            SubjectWeightRule row = (SubjectWeightRule)entry.Entity;
            return WeightKey(row.LevelCode, row.SubjectCode, row.ExamWeightBps, row.ActivityWeightBps, row.Source);
        }

        if (type == typeof(RuleCyclePolicy))
        {
            RuleCyclePolicy row = (RuleCyclePolicy)entry.Entity;
            return PolicyKey(row.Algorithm, row.EffectiveFrom, row.EffectiveTo,
                row.SourceKind, row.MemoRef, row.SourceNote, row.GradingJson) == _policyKey
                ? _policyKey
                : null;
        }

        return null;
    }

    private Dictionary<string, int> PendingPoolFor(Type type) =>
        type == typeof(CoefficientRule) ? _pendingCoefficients
            : type == typeof(ExamCountRule) ? _pendingExamCounts
                : type == typeof(SubjectWeightRule) ? _pendingWeights
                    : _pendingPolicies;

    private Dictionary<string, int> CreateExpectedPool(string type) =>
        type == CoefficientType ? new Dictionary<string, int>(_expectedCoefficients, StringComparer.Ordinal)
        : type == ExamCountType ? new Dictionary<string, int>(_expectedExamCounts, StringComparer.Ordinal)
        : type == WeightType ? new Dictionary<string, int>(_expectedWeights, StringComparer.Ordinal)
        : new Dictionary<string, int>(_expectedPolicies, StringComparer.Ordinal);

    private static string CoefficientKey(string levelCode, string streamCode, string subjectCode, int coefficient, RuleSource source) =>
        JsonSerializer.Serialize(new object?[] { "coefficient", levelCode, streamCode, subjectCode, coefficient, source });

    private static string CoefficientKey(RulePackageCoefficient expected) =>
        CoefficientKey(expected.LevelCode, expected.StreamCode, expected.SubjectCode, expected.Coefficient,
            RuleSourceExtensions.Parse(expected.Source));

    private static string ExamCountKey(string levelCode, string subjectCode, int examCount, RuleSource source) =>
        JsonSerializer.Serialize(new object?[] { "examCount", levelCode, subjectCode, examCount, source });

    private static string ExamCountKey(RulePackageExamCount expected) =>
        ExamCountKey(expected.LevelCode, expected.SubjectCode, expected.ExamCount,
            RuleSourceExtensions.Parse(expected.Source));

    private static string WeightKey(
        string levelCode, string subjectCode, int examWeightBps, int activityWeightBps, RuleSource source) =>
        JsonSerializer.Serialize(new object?[]
        {
            "weight", levelCode, subjectCode, examWeightBps, activityWeightBps, source,
        });

    private static string WeightKey(RulePackageSubjectWeight expected) =>
        WeightKey(expected.LevelCode, expected.SubjectCode, expected.ExamWeightBps, expected.ActivityWeightBps,
            RuleSourceExtensions.Parse(expected.Source));

    private static string PolicyKey(string algorithm, string effectiveFrom, string effectiveTo,
        string sourceKind, string memoRef, string? sourceNote, string gradingJson) =>
        JsonSerializer.Serialize(new object?[] { "policy", algorithm, effectiveFrom, effectiveTo,
            sourceKind, memoRef, sourceNote, gradingJson });

    private bool NewTimestampsMatch(EntityEntry entry)
    {
        object? created = entry.Property(nameof(AuditableEntity.CreatedAt)).CurrentValue;
        object? updated = entry.Property(nameof(AuditableEntity.UpdatedAt)).CurrentValue;
        if (Equals(created, default(DateTime)) && Equals(updated, default(DateTime)))
        {
            return true;
        }

        if (_audit?.UtcAt is not { } stamp)
        {
            return false;
        }

        return Equals(created, stamp) && Equals(updated, stamp);
    }

    private bool AllowsAssignment(EntityEntry entry)
    {
        if (_draft is null || entry.Entity is not CycleProfileAssignment assignment
            || entry.State != EntityState.Modified
            || !_assignments.TryGetValue(assignment.Id, out Dictionary<string, object?>? original)
            || !Matches(original, FromPropertyValues(entry.OriginalValues))
            || !Equals(original[nameof(CycleProfileAssignment.RuleSetId)], _request.ExpectedRuleSetId)
            || !Equals(original[nameof(CycleProfileAssignment.SchoolYear)], _request.SchoolYear)
            || assignment.RuleSetId != _draft.Id
            || !OnlyChanged(entry, nameof(CycleProfileAssignment.RuleSetId), nameof(AuditableEntity.UpdatedAt)))
        {
            return false;
        }

        return true;
    }

    private bool AllowsAudit(EntityEntry entry)
    {
        if (_audit is null || _draft is null)
        {
            return false;
        }

        return ReferenceEquals(entry.Entity, _audit) && entry.State == EntityState.Added
            && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
            && _audit.Id == 0
            && string.Equals(_audit.EntityId, _draft.Id.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            && _audit.Action == AuditAction.Imported
            && string.Equals(_audit.EntityType, "RulePackage", StringComparison.Ordinal)
            && string.Equals(_audit.CycleCode, _request.CycleCode, StringComparison.Ordinal)
            && _audit.ActorUserId == _actorId
            && string.Equals(_audit.Reason, _request.Reason.Trim(), StringComparison.Ordinal)
            && string.Equals(_audit.BeforeJson, AuditBeforeJson(_request), StringComparison.Ordinal)
            && string.Equals(_audit.AfterJson, AuditAfterJson(_request.ContentHash, _memoRef), StringComparison.Ordinal)
            && IsProviderStamp(_audit.UtcAt);
    }

    internal async Task RequireCompletedAsync(bool success, CancellationToken ct)
    {
        if (!success)
        {
            throw new InvalidOperationException("The confirmed package publication did not complete.");
        }

        ConfirmedCorrection? confirmation = ConfirmedCorrection.Current;
        if (confirmation is null || !ReferenceEquals(confirmation, _confirmation))
        {
            throw new InvalidOperationException("The package correction confirmation changed.");
        }

        _confirmation.RequireValid();
        if (!confirmation.Matches(Operation)
            || !string.Equals(confirmation.Reason, _request.Reason.Trim(), StringComparison.Ordinal)
            || confirmation.ActorId != _actorId)
        {
            throw new InvalidOperationException("The package correction confirmation changed.");
        }

        RuleSet draft = _draft
            ?? throw new InvalidOperationException("The confirmed package publication never established a draft.");
        int draftId = draft.Id;
        if (draftId == 0 || !_draftActivated)
        {
            throw new InvalidOperationException("The confirmed package publication never established the draft.");
        }

        if (string.Equals(_request.ExpectedStatus, RuleSetStatuses.Active, StringComparison.Ordinal) ? !_sourceClosed : _sourceClosed)
        {
            throw new InvalidOperationException("The confirmed package publication source transition is inconsistent.");
        }

        // Persisted successor state is re-read independently of the tracker; validated in-memory
        // sets cannot prove stored truth. Missing, duplicated or altered effects fail here and the
        // caller's savepoint machinery rolls the whole publication back.
        RuleSet? draftPersisted = await _db.RuleSets.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == draftId, ct);
        RuleSet? sourcePersisted = await _db.RuleSets.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(row => row.Id == _request.ExpectedRuleSetId, ct);
        if (draftPersisted is null || sourcePersisted is null)
        {
            throw new InvalidOperationException("The confirmed package publication was not persisted.");
        }

        await VerifyFrozenSourcePreserved(sourcePersisted, ct);
        VerifyHeaders(draftPersisted);

        List<Dictionary<string, object?>> coefficientsPersisted = await ReadSnapshotsAsync(
            _db.CoefficientRules.IgnoreQueryFilters().AsNoTracking().Where(row => row.RuleSetId == draftId), ct);
        List<Dictionary<string, object?>> examCountsPersisted = await ReadSnapshotsAsync(
            _db.ExamCountRules.IgnoreQueryFilters().AsNoTracking().Where(row => row.RuleSetId == draftId), ct);
        List<Dictionary<string, object?>> weightsPersisted = await ReadSnapshotsAsync(
            _db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking().Where(row => row.RuleSetId == draftId), ct);
        List<Dictionary<string, object?>> policiesPersisted = await ReadSnapshotsAsync(
            _db.Set<RuleCyclePolicy>().IgnoreQueryFilters().AsNoTracking().Where(row => row.RuleSetId == draftId), ct);

        Dictionary<string, List<Dictionary<string, object?>>> frozenByType = new(StringComparer.Ordinal)
        {
            [CoefficientType] = CloneRows(_coefficients),
            [ExamCountType] = CloneRows(_examCounts),
            [WeightType] = CloneRows(_weights),
            [PolicyType] = CloneRows(_policies),
        };
        DateTime? tombstoneStamp = null;
        List<DateTime> newStamps = [];
        VerifySuccessorType(CoefficientType, frozenByType[CoefficientType], coefficientsPersisted,
            ref tombstoneStamp, newStamps);
        VerifySuccessorType(ExamCountType, frozenByType[ExamCountType], examCountsPersisted,
            ref tombstoneStamp, newStamps);
        VerifySuccessorType(WeightType, frozenByType[WeightType], weightsPersisted,
            ref tombstoneStamp, newStamps);
        VerifySuccessorType(PolicyType, frozenByType[PolicyType], policiesPersisted,
            ref tombstoneStamp, newStamps);

        if (_pendingCoefficients.Values.Any(count => count != 0)
            || _pendingExamCounts.Values.Any(count => count != 0)
            || _pendingWeights.Values.Any(count => count != 0)
            || _pendingPolicies.Values.Any(count => count != 0))
        {
            throw new InvalidOperationException("The confirmed package publication missed reviewed rows.");
        }

        if (newStamps.Count != 0)
        {
            DateTime sharedNew = newStamps[0];
            if (newStamps.Any(stamp => stamp != sharedNew))
            {
                throw new InvalidOperationException("The reviewed package rows share no provider stamp.");
            }

            if (sharedNew < _audit!.UtcAt)
            {
                throw new InvalidOperationException("The reviewed package rows predate the bound audit.");
            }

            if (tombstoneStamp is { } tombstoned && sharedNew < tombstoned)
            {
                throw new InvalidOperationException("The reviewed package rows predate the tombstones.");
            }
        }

        DateTime? assignmentStamp = await VerifyAssignmentsAsync(draftId, ct);
        Dictionary<string, object?> draftActual = Snapshot(draftPersisted);
        if (assignmentStamp is { } stamped)
        {
            if (!Equals(draftActual[nameof(AuditableEntity.UpdatedAt)], stamped))
            {
                throw new InvalidOperationException("The confirmed package activation stamps diverged.");
            }

            if (string.Equals(_request.ExpectedStatus, RuleSetStatuses.Active, StringComparison.Ordinal)
                && !Equals(Snapshot(sourcePersisted)[nameof(AuditableEntity.UpdatedAt)], stamped))
            {
                throw new InvalidOperationException("The confirmed package source stamp diverged.");
            }
        }

        await VerifyAuditPersistedAsync(draftId, ct);

        List<RuleChangeLog> logs = await _db.RuleChangeLogs.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == draftId).ToListAsync(ct);
        if (logs.Count != 0)
        {
            throw new InvalidOperationException("The confirmed package publication must not create change logs.");
        }

        _confirmation.RequireValid();
    }

    private async Task VerifyFrozenSourcePreserved(RuleSet sourcePersisted, CancellationToken ct)
    {
        Dictionary<string, object?> persistedHeader = Snapshot(sourcePersisted);
        if (string.Equals(_request.ExpectedStatus, RuleSetStatuses.Active, StringComparison.Ordinal))
        {
            if (!string.Equals(sourcePersisted.Status, RuleSetStatuses.Closed, StringComparison.Ordinal)
                || !IsProviderStamp(sourcePersisted.UpdatedAt)
                || !Matches(_sourceHeader, persistedHeader,
                    nameof(RuleSet.Status), nameof(AuditableEntity.UpdatedAt)))
            {
                throw new InvalidOperationException("The confirmed package source was not persisted closed.");
            }
        }
        else if (!Matches(_sourceHeader, persistedHeader))
        {
            throw new InvalidOperationException("The already-closed package source changed.");
        }

        // Frozen prior-revision rows are immutable: exact multiset equality, no exceptions.
        List<Dictionary<string, object?>> sourceCoefficients = await ReadSnapshotsAsync(
            _db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RuleSetId == _request.ExpectedRuleSetId), ct);
        List<Dictionary<string, object?>> sourceExamCounts = await ReadSnapshotsAsync(
            _db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RuleSetId == _request.ExpectedRuleSetId), ct);
        List<Dictionary<string, object?>> sourceWeights = await ReadSnapshotsAsync(
            _db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RuleSetId == _request.ExpectedRuleSetId), ct);
        List<Dictionary<string, object?>> sourcePolicies = await ReadSnapshotsAsync(
            _db.Set<RuleCyclePolicy>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RuleSetId == _request.ExpectedRuleSetId), ct);

        RequireMultisetMatch(sourceCoefficients, _coefficients);
        RequireMultisetMatch(sourceExamCounts, _examCounts);
        RequireMultisetMatch(sourceWeights, _weights);
        RequireMultisetMatch(sourcePolicies, _policies);
    }

    private void VerifyHeaders(RuleSet draftPersisted)
    {
        if (draftPersisted.SchoolYear != _request.SchoolYear
            || draftPersisted.Revision != _nextRevision
            || !string.Equals(draftPersisted.CreatedBy, _actor, StringComparison.Ordinal)
            || !string.Equals(draftPersisted.Reason, _request.Reason.Trim(), StringComparison.Ordinal)
            || draftPersisted.SeedVersion != (int?)_sourceHeader[nameof(RuleSet.SeedVersion)]
            || draftPersisted.DeletedAt is not null
            || !string.Equals(draftPersisted.Status, RuleSetStatuses.Active, StringComparison.Ordinal)
            || _draftInsertedStamp is null
            || !IsProviderStamp(draftPersisted.CreatedAt)
            || !IsProviderStamp(draftPersisted.UpdatedAt)
            || draftPersisted.CreatedAt != _draftInsertedStamp.Value
            || draftPersisted.UpdatedAt < draftPersisted.CreatedAt)
        {
            throw new InvalidOperationException("The confirmed package draft was not persisted correctly.");
        }
    }

    private void VerifySuccessorType(
        string type,
        List<Dictionary<string, object?>> frozen,
        List<Dictionary<string, object?>> persisted,
        ref DateTime? tombstoneStamp,
        List<DateTime> newStamps)
    {
        Dictionary<string, int> newPool = CreateExpectedPool(type);
        string cycle = _request.CycleCode;
        foreach (Dictionary<string, object?> row in persisted)
        {
            Dictionary<string, object?>? clone = TakeMatchingClone(frozen, row, cycle);
            if (clone is not null)
            {
                bool selectedLive = Equals(clone["CycleCode"], cycle)
                    && clone[nameof(AuditableEntity.DeletedAt)] is null;
                if (selectedLive)
                {
                    if (!Equals(row[nameof(AuditableEntity.CreatedAt)], clone[nameof(AuditableEntity.CreatedAt)]))
                    {
                        throw new InvalidOperationException("The tombstoned clone changed provenance.");
                    }

                    if (_tombstoneTime is null || !Equals(row[nameof(AuditableEntity.DeletedAt)], _tombstoneTime))
                    {
                        throw new InvalidOperationException("The cloned row was not tombstoned at the bound time.");
                    }

                    DateTime stamped = (DateTime)row[nameof(AuditableEntity.UpdatedAt)]!;
                    if (!IsProviderStamp(stamped) || stamped < _tombstoneTime)
                    {
                        throw new InvalidOperationException("The tombstoned clone lost provider precision.");
                    }

                    tombstoneStamp ??= stamped;
                    if (tombstoneStamp != stamped)
                    {
                        throw new InvalidOperationException("The tombstoned clones share no provider stamp.");
                    }
                }
                else if (!Matches(row, clone, CloneIgnoredId))
                {
                    throw new InvalidOperationException("The cloned row does not match the frozen source.");
                }

                continue;
            }

            // Reviewed package addition: exact values, ownership, destination and one shared provider stamp.
            if (!IsProviderStamp((DateTime)row[nameof(AuditableEntity.CreatedAt)]!)
                || !IsProviderStamp((DateTime)row[nameof(AuditableEntity.UpdatedAt)]!)
                || !Equals(row[nameof(AuditableEntity.CreatedAt)], row[nameof(AuditableEntity.UpdatedAt)]))
            {
                throw new InvalidOperationException("The reviewed package row lost provider precision.");
            }

            DateTime shared = (DateTime)row[nameof(AuditableEntity.CreatedAt)]!;
            newStamps.Add(shared);

            if (!Equals(row["CycleCode"], cycle)
                || row[nameof(AuditableEntity.DeletedAt)] is not null
                || (int)row[nameof(AuditableEntity.Id)]! <= 0)
            {
                throw new InvalidOperationException("The reviewed package row is not a valid successor.");
            }

            if (type == PolicyType)
            {
                if (!string.Equals((string?)row["Algorithm"], _algorithm, StringComparison.Ordinal)
                    || !string.Equals((string?)row["EffectiveFrom"], _effectiveFrom, StringComparison.Ordinal)
                    || !string.Equals((string?)row["EffectiveTo"], _effectiveTo, StringComparison.Ordinal)
                    || !string.Equals((string?)row["SourceKind"], _sourceKind, StringComparison.Ordinal)
                    || !string.Equals((string?)row["MemoRef"], _memoRef, StringComparison.Ordinal)
                    || !string.Equals((string?)row["SourceNote"], _sourceNote, StringComparison.Ordinal)
                    || !string.Equals((string?)row["GradingJson"], _gradingJson, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The reviewed package policy was not persisted exactly.");
                }

                if (!ConsumeNewRow(newPool, _policyKey))
                {
                    throw new InvalidOperationException("The confirmed package publication contains an unreviewed policy.");
                }
            }
            else
            {
                if (!string.Equals((string?)row["UpdatedBy"], _actor, StringComparison.Ordinal)
                    || !string.Equals((string?)row["Reason"], _request.Reason.Trim(), StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("The reviewed package row lost ownership provenance.");
                }

                string key = type == CoefficientType
                    ? CoefficientKey((string)row["LevelCode"]!, (string)row["StreamCode"]!,
                        (string)row["SubjectCode"]!, (int)row["Coefficient"]!, (RuleSource)row["Source"]!)
                    : type == ExamCountType
                        ? ExamCountKey((string)row["LevelCode"]!, (string)row["SubjectCode"]!,
                            (int)row["ExamCount"]!, (RuleSource)row["Source"]!)
                        : WeightKey((string)row["LevelCode"]!, (string)row["SubjectCode"]!,
                            (int)row["ExamWeightBps"]!, (int)row["ActivityWeightBps"]!, (RuleSource)row["Source"]!);
                if (!ConsumeNewRow(newPool, key))
                {
                    throw new InvalidOperationException("The confirmed package successor contains an unreviewed row.");
                }
            }
        }

        if (frozen.Count != 0)
        {
            throw new InvalidOperationException("The confirmed package successor is missing source clones.");
        }

        if (newPool.Values.Any(count => count != 0))
        {
            throw new InvalidOperationException("The confirmed package publication missed reviewed rows.");
        }
    }

    private async Task<DateTime?> VerifyAssignmentsAsync(int draftId, CancellationToken ct)
    {
        List<Dictionary<string, object?>> assignments = (await _db.CycleProfileAssignments
            .AsNoTracking()
            .Where(row => row.SchoolYear == _request.SchoolYear)
            .ToListAsync(ct))
            .Select(Snapshot).ToList();
        int staleOnSource = assignments.Count(row =>
            Equals(row[nameof(CycleProfileAssignment.RuleSetId)], _request.ExpectedRuleSetId));
        List<Dictionary<string, object?>> rebound = assignments.Where(row =>
            Equals(row[nameof(CycleProfileAssignment.RuleSetId)], draftId)).ToList();

        if (staleOnSource != 0 || rebound.Count != _assignments.Count)
        {
            throw new InvalidOperationException("The confirmed package assignments were not rebound.");
        }

        DateTime? stamp = null;
        foreach (Dictionary<string, object?> row in rebound)
        {
            int id = (int)row[nameof(AuditableEntity.Id)]!;
            if (!_assignments.TryGetValue(id, out Dictionary<string, object?>? frozen)
                || !Matches(frozen, row, nameof(CycleProfileAssignment.RuleSetId), nameof(AuditableEntity.UpdatedAt))
                || !Equals(frozen[nameof(CycleProfileAssignment.SchoolYear)], _request.SchoolYear)
                || !IsProviderStamp((DateTime)row[nameof(AuditableEntity.UpdatedAt)]!))
            {
                throw new InvalidOperationException("The confirmed package assignment was not rebound exactly.");
            }

            stamp ??= (DateTime)row[nameof(AuditableEntity.UpdatedAt)]!;
            if (stamp != (DateTime)row[nameof(AuditableEntity.UpdatedAt)]!)
            {
                throw new InvalidOperationException("The confirmed package assignments share no provider stamp.");
            }
        }

        return stamp;
    }

    private async Task VerifyAuditPersistedAsync(int draftId, CancellationToken ct)
    {
        string draftIdText = draftId.ToString(CultureInfo.InvariantCulture);
        AuditLogEntry? bound = _audit
            ?? throw new InvalidOperationException("The package audit was never bound.");

        // Verification is intentionally independent of the bound object reference comparison:
        // persisted rows must equal the derived expectations byte for byte.
        List<AuditLogEntry> audits = await _db.AuditLog.AsNoTracking()
            .Where(row => row.EntityType == "RulePackage" && row.EntityId == draftIdText)
            .ToListAsync(ct);
        if (audits.Count != 1)
        {
            throw new InvalidOperationException("The confirmed package audit was not persisted exactly.");
        }

        AuditLogEntry persisted = audits[0];
        if (persisted.Id != bound.Id
            || !IsProviderStamp(persisted.UtcAt)
            || persisted.UtcAt != bound.UtcAt
            || persisted.Action != AuditAction.Imported
            || persisted.ActorUserId != _actorId
            || !string.Equals(persisted.EntityType, "RulePackage", StringComparison.Ordinal)
            || !string.Equals(persisted.EntityId, draftIdText, StringComparison.Ordinal)
            || !string.Equals(persisted.CycleCode, _request.CycleCode, StringComparison.Ordinal)
            || !string.Equals(persisted.Reason, _request.Reason.Trim(), StringComparison.Ordinal)
            || !string.Equals(persisted.BeforeJson, AuditBeforeJson(_request), StringComparison.Ordinal)
            || !string.Equals(persisted.AfterJson, AuditAfterJson(_request.ContentHash, _memoRef), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The confirmed package audit was not persisted exactly.");
        }
    }

    private static bool ConsumeNewRow(Dictionary<string, int> pool, string key)
    {
        if (!pool.TryGetValue(key, out int remaining) || remaining <= 0)
        {
            return false;
        }

        pool[key] = remaining - 1;
        return true;
    }

    private static Dictionary<string, object?>? TakeMatchingClone(
        List<Dictionary<string, object?>> pool,
        Dictionary<string, object?> persisted,
        string cycle)
    {
        for (int index = 0; index < pool.Count; index++)
        {
            Dictionary<string, object?> frozen = pool[index];
            bool selectedLive = Equals(frozen["CycleCode"], cycle)
                && frozen[nameof(AuditableEntity.DeletedAt)] is null;
            string[] ignored = selectedLive ? TombstoneIgnored : CloneIgnoredId;
            if (!Matches(persisted, frozen, ignored))
            {
                continue;
            }

            if (selectedLive && persisted[nameof(AuditableEntity.DeletedAt)] is null)
            {
                continue;
            }

            if (!selectedLive
                && !Equals(persisted[nameof(AuditableEntity.DeletedAt)], frozen[nameof(AuditableEntity.DeletedAt)]))
            {
                continue;
            }

            pool.RemoveAt(index);
            return frozen;
        }

        return null;
    }

    private static async Task<List<Dictionary<string, object?>>> ReadSnapshotsAsync<TRow>(
        IQueryable<TRow> query, CancellationToken ct)
        where TRow : class
    {
        List<TRow> rows = await query.ToListAsync(ct);
        return rows.Select(Snapshot).ToList();
    }

    private static List<Dictionary<string, object?>> CloneRows(List<Dictionary<string, object?>> rows) =>
        rows.Select(row => new Dictionary<string, object?>(row, StringComparer.Ordinal)).ToList();

    private static Dictionary<string, object?> FromPropertyValues(PropertyValues values)
    {
        var cells = new Dictionary<string, object?>(values.Properties.Count, StringComparer.Ordinal);
        for (int index = 0; index < values.Properties.Count; index++)
        {
            cells[values.Properties[index].Name] = values[values.Properties[index].Name];
        }

        return cells;
    }

    private static Dictionary<string, object?> Snapshot(object entity)
    {
        var cells = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (PropertyInfo property in entity.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.SetMethod is null)
            {
                continue;
            }

            cells[property.Name] = property.GetValue(entity);
        }

        return cells;
    }

    private static bool Matches(Dictionary<string, object?>
        original, Dictionary<string, object?> incoming, params string[] ignored)
    {
        HashSet<string> skip = new(ignored, StringComparer.Ordinal);
        foreach (KeyValuePair<string, object?> pair in original)
        {
            if (skip.Contains(pair.Key))
            {
                continue;
            }

            if (!incoming.TryGetValue(pair.Key, out object? other))
            {
                return false;
            }

            if (!Equals(pair.Value, other))
            {
                return false;
            }
        }

        foreach (string key in incoming.Keys)
        {
            if (skip.Contains(key))
            {
                continue;
            }

            if (!original.ContainsKey(key))
            {
                return false;
            }
        }

        return true;
    }

    private static bool OnlyChanged(EntityEntry entry, params string[] allowed) =>
        entry.Properties.All(property => allowed.Contains(property.Metadata.Name, StringComparer.Ordinal)
            || Equals(property.OriginalValue, property.CurrentValue));

    private static bool IsProviderStamp(DateTime value) =>
        value.Kind == DateTimeKind.Utc && value != default && (value.Ticks % TimeSpan.TicksPerMillisecond) == 0;

    private List<Dictionary<string, object?>> FrozenFor(Type type) =>
        type == typeof(CoefficientRule) ? _coefficients
        : type == typeof(ExamCountRule) ? _examCounts
            : type == typeof(SubjectWeightRule) ? _weights
                : _policies;

    private static void RequireMultisetMatch(
        List<Dictionary<string, object?>> persisted, List<Dictionary<string, object?>> frozen)
    {
        List<Dictionary<string, object?>> remaining = CloneRows(frozen);
        foreach (Dictionary<string, object?> candidate in persisted)
        {
            int found = remaining.FindIndex(expected => Matches(candidate, expected));
            if (found < 0)
            {
                throw new InvalidOperationException("A persisted row does not match the frozen source.");
            }

            remaining.RemoveAt(found);
        }

        if (remaining.Count != 0)
        {
            throw new InvalidOperationException("A source row was not preserved exactly.");
        }
    }

    private sealed record CloneExpectation(Type Type, int FrozenSourceId, Dictionary<string, object?> Frozen);

    private sealed class Scope(RulePackageCorrectionPlan plan) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(Ambient.Value, plan))
            {
                Ambient.Value = null;
            }
        }
    }
}
