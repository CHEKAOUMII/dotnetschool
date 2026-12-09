using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Audit;
using CycleProfileAssignment = Pencil2.Domain.Lookups.CycleProfileAssignment;

namespace Pencil2.Infrastructure.Data.StageRules;

internal sealed class RuleCorrectionPlan
{
    private static readonly AsyncLocal<RuleCorrectionPlan?> Ambient = new();
    private readonly Pencil2DbContext _db;
    private readonly RuleCorrectionRequest _request;
    private readonly RuleSet _source;
    private readonly string _actor;
    private readonly int _nextRevision;
    private readonly List<PropertyValues> _rows;
    private readonly Dictionary<int, PropertyValues> _assignments;
    private readonly Dictionary<object, (Type Type, int Id)> _clones = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<int> _rebound = [];
    private readonly HashSet<object> _logs = new(ReferenceEqualityComparer.Instance);
    private RuleSet? _draft;
    private object? _target;
    private DateTime? _resetAt;
    private DateTime? _logAt;
    private DateTime? _auditStamp;
    private AuditLogEntry? _audit;
    private PropertyValues? _auditValues;
    private bool _auditValidated;
    private bool _entered;
    private bool _sourceClosed;
    private bool _draftActivated;

    private RuleCorrectionPlan(Pencil2DbContext db, RuleCorrectionRequest request, RuleSet source,
        string actor, int nextRevision, List<PropertyValues> rows, Dictionary<int, PropertyValues> assignments)
    {
        _db = db;
        _request = request;
        _source = source;
        _actor = actor;
        _nextRevision = nextRevision;
        _rows = rows;
        _assignments = assignments;
    }

    internal static RuleCorrectionPlan? Current => Ambient.Value;
    internal CorrectionOperation Operation => RuleCorrection.For(_request);

    internal static async Task<RuleCorrectionPlan> CreateAsync(
        Pencil2DbContext db, RuleCorrectionRequest request, RuleSet source, string actor, CancellationToken ct)
    {
        int next = checked((await db.RuleSets.IgnoreQueryFilters()
            .Where(set => set.SchoolYear == source.SchoolYear)
            .MaxAsync(set => (int?)set.Revision, ct) ?? 0) + 1);
        var rows = new List<PropertyValues>();
        rows.AddRange((await db.CoefficientRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == source.Id).ToListAsync(ct))
            .Select(row => db.Entry(row).CurrentValues.Clone()));
        rows.AddRange((await db.ExamCountRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == source.Id).ToListAsync(ct))
            .Select(row => db.Entry(row).CurrentValues.Clone()));
        rows.AddRange((await db.SubjectWeightRules.IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == source.Id).ToListAsync(ct))
            .Select(row => db.Entry(row).CurrentValues.Clone()));
        rows.AddRange((await db.Set<RuleCyclePolicy>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RuleSetId == source.Id).ToListAsync(ct))
            .Select(row => db.Entry(row).CurrentValues.Clone()));
        Dictionary<int, PropertyValues> assignments = (await db.CycleProfileAssignments.AsNoTracking()
            .Where(row => row.SchoolYear == source.SchoolYear && row.RuleSetId == source.Id)
            .ToListAsync(ct)).ToDictionary(row => row.Id, row => db.Entry(row).CurrentValues.Clone());
        return new RuleCorrectionPlan(db, request, source, actor, next, rows, assignments);
    }

    internal IDisposable Enter()
    {
        if (_entered || Ambient.Value is not null)
        {
            throw new InvalidOperationException("The rule correction scope was already used or another is active.");
        }

        _entered = true;
        Ambient.Value = this;
        return new Scope(this);
    }

    internal void BindDraft(Pencil2DbContext db, RuleSet draft)
    {
        if (!ReferenceEquals(db, _db) || _draft is not null || draft.SchoolYear != _source.SchoolYear
            || draft.Revision != _nextRevision || draft.CreatedBy != _actor
            || draft.Reason != _request.Change.Reason || draft.SeedVersion != _source.SeedVersion
            || draft.Status != "draft" || draft.Id != 0 || draft.DeletedAt is not null
            || draft.CreatedAt != default || draft.UpdatedAt != default)
        {
            throw new InvalidOperationException("The draft does not match the confirmed rule correction.");
        }

        _draft = draft;
    }

    internal DateTime ResetTime(Pencil2DbContext db)
    {
        if (!ReferenceEquals(db, _db) || _resetAt is not null)
        {
            throw new InvalidOperationException("The rule reset was already bound.");
        }

        _resetAt = db.UtcNow;
        return _resetAt.Value;
    }

    internal DateTime LogTime(Pencil2DbContext db)
    {
        if (!ReferenceEquals(db, _db) || _logAt is not null)
        {
            throw new InvalidOperationException("The rule change log was already bound.");
        }

        _logAt = db.UtcNow;
        return _logAt.Value;
    }

    internal void BindAuditStamp(DbContext db, DateTime timestamp)
    {
        if (!ReferenceEquals(db, _db))
        {
            throw new InvalidOperationException("The audit context does not match the rule correction.");
        }

        _auditStamp = timestamp;
    }

    internal void BindAuditRow(DbContext db, RuleChangeLog log, AuditLogEntry audit)
    {
        if (!ReferenceEquals(db, _db) || _audit is not null || !_logs.Contains(log))
        {
            throw new InvalidOperationException("The audit does not match the confirmed rule change.");
        }

        _audit = audit;
        _auditValues = _db.Entry(audit).CurrentValues.Clone();
    }

    internal static bool IsConfirmed(DbContext db, EntityEntry entry, ConfirmedCorrection correction)
    {
        RuleCorrectionPlan? plan = Current;
        return plan is not null && ReferenceEquals(db, plan._db)
            && correction.Matches(plan.Operation) && correction.Reason == plan._request.Change.Reason
            && plan.Allows(entry);
    }

    private bool Allows(EntityEntry entry) => entry.Entity switch
    {
        RuleSet => AllowsHeader(entry),
        CoefficientRule or ExamCountRule or SubjectWeightRule or RuleCyclePolicy => AllowsRow(entry),
        CycleProfileAssignment => AllowsAssignment(entry),
        RuleChangeLog log => AllowsLog(entry, log),
        AuditLogEntry => AllowsAudit(entry),
        _ => false,
    };

    private bool AllowsHeader(EntityEntry entry)
    {
        if (ReferenceEquals(entry.Entity, _draft))
        {
            if (entry.State == EntityState.Added)
            {
                var draft = (RuleSet)entry.Entity;
                return DraftFieldsMatch(draft) && draft.Status == "draft" && draft.Id == 0
                    && draft.CreatedAt == default && draft.UpdatedAt == default;
            }

            if (entry.State == EntityState.Modified && DraftFieldsMatch((RuleSet)entry.Entity)
                && Equals(entry.Property(nameof(RuleSet.Status)).OriginalValue, "draft")
                && ((RuleSet)entry.Entity).Status == RuleSetStatuses.Active
                && OnlyChanged(entry, nameof(RuleSet.Status), nameof(AuditableEntity.UpdatedAt)))
            {
                _draftActivated = true;
                return true;
            }
        }

        if (entry.Entity is RuleSet source && source.Id == _source.Id
            && entry.State == EntityState.Modified && source.Status == RuleSetStatuses.Closed
            && Equals(entry.Property(nameof(RuleSet.Status)).OriginalValue, RuleSetStatuses.Active)
            && Matches(entry.OriginalValues, _db.Entry(_source).CurrentValues)
            && OnlyChanged(entry, nameof(RuleSet.Status), nameof(AuditableEntity.UpdatedAt)))
        {
            _sourceClosed = true;
            return true;
        }

        return false;
    }

    private bool DraftFieldsMatch(RuleSet draft) =>
        draft.SchoolYear == _source.SchoolYear && draft.Revision == _nextRevision
        && draft.CreatedBy == _actor && draft.Reason == _request.Change.Reason
        && draft.SeedVersion == _source.SeedVersion && draft.DeletedAt is null;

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

        if (entry.Entity is RuleCyclePolicy)
        {
            return false;
        }

        if (entry.State == EntityState.Added)
        {
            return AllowsNewTarget(entry);
        }

        return entry.State == EntityState.Modified
            && Equals(entry.Property("RuleSetId").OriginalValue, _draft.Id)
            && AllowsChangedTarget(entry);
    }

    private bool AllowsClone(EntityEntry entry)
    {
        if (((AuditableEntity)entry.Entity).Id != 0)
        {
            return false;
        }

        if (_clones.TryGetValue(entry.Entity, out var source))
        {
            return _rows.Any(row => (int)row[nameof(AuditableEntity.Id)]! == source.Id
                && row.Properties[0].DeclaringType.ClrType == source.Type
                && Matches(row, entry.CurrentValues, nameof(AuditableEntity.Id), "RuleSetId"));
        }

        PropertyValues? original = _rows.FirstOrDefault(row =>
            row.Properties[0].DeclaringType.ClrType == entry.Entity.GetType()
            && !_clones.Values.Contains((entry.Entity.GetType(), (int)row[nameof(AuditableEntity.Id)]!))
            && Matches(row, entry.CurrentValues, nameof(AuditableEntity.Id), "RuleSetId"));
        if (original is null)
        {
            return false;
        }

        _clones.Add(entry.Entity, (entry.Entity.GetType(), (int)original[nameof(AuditableEntity.Id)]!));
        return true;
    }

    private bool AllowsChangedTarget(EntityEntry entry)
    {
        if (!IsTarget(entry.CurrentValues) || !Equals(entry.Property("Source").CurrentValue, RuleSource.Custom))
        {
            return false;
        }

        PropertyValues? original = _rows.FirstOrDefault(row => IsTarget(row)
            && Equals(row["Source"], RuleSource.Custom) && row[nameof(AuditableEntity.DeletedAt)] is null);
        if (original is null || !Matches(original, entry.OriginalValues, nameof(AuditableEntity.Id), "RuleSetId"))
        {
            return false;
        }

        if (_request.Change.Reset)
        {
            return _resetAt is not null
                && Equals(entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue, _resetAt)
                && OnlyChanged(entry, nameof(AuditableEntity.DeletedAt), nameof(AuditableEntity.UpdatedAt))
                && BindTarget(entry.Entity);
        }

        return TargetValuesMatch(entry.CurrentValues)
            && OnlyChanged(entry, ValueProperties(entry.Entity.GetType()))
            && BindTarget(entry.Entity);
    }

    private bool AllowsNewTarget(EntityEntry entry)
    {
        return !_request.Change.Reset && IsTarget(entry.CurrentValues)
            && Equals(entry.Property("Source").CurrentValue, RuleSource.Custom)
            && ((AuditableEntity)entry.Entity).Id == 0
            && !_rows.Any(row => IsTarget(row) && Equals(row["Source"], RuleSource.Custom)
                && row[nameof(AuditableEntity.DeletedAt)] is null)
            && entry.Property(nameof(AuditableEntity.DeletedAt)).CurrentValue is null
            && NewTargetTimestampsMatch(entry)
            && TargetValuesMatch(entry.CurrentValues) && BindTarget(entry.Entity);
    }

    private bool NewTargetTimestampsMatch(EntityEntry entry)
    {
        object? created = entry.Property(nameof(AuditableEntity.CreatedAt)).CurrentValue;
        object? updated = entry.Property(nameof(AuditableEntity.UpdatedAt)).CurrentValue;
        return Equals(created, default(DateTime)) && Equals(updated, default(DateTime))
            || ReferenceEquals(_target, entry.Entity) && _auditStamp is not null
                && Equals(created, _auditStamp) && Equals(updated, _auditStamp);
    }

    private bool BindTarget(object entity)
    {
        _target ??= entity;
        return ReferenceEquals(_target, entity);
    }

    private bool TargetValuesMatch(PropertyValues values)
    {
        RuleCorrectionChange change = _request.Change;
        bool numerical = change.Kind switch
        {
            RuleCorrectionKind.Coefficient => Equals(values["Coefficient"], change.Value),
            RuleCorrectionKind.ExamCount => Equals(values["ExamCount"], change.Value),
            RuleCorrectionKind.Weight => Equals(values["ExamWeightBps"], change.Value)
                && Equals(values["ActivityWeightBps"], change.ActivityValue),
            _ => false,
        };
        return numerical && Equals(values["UpdatedBy"], _actor) && Equals(values["Reason"], change.Reason);
    }

    private bool IsTarget(PropertyValues row)
    {
        RuleCorrectionChange change = _request.Change;
        Type type = row.Properties[0].DeclaringType.ClrType;
        bool matchesType = change.Kind switch
        {
            RuleCorrectionKind.Coefficient => type == typeof(CoefficientRule),
            RuleCorrectionKind.ExamCount => type == typeof(ExamCountRule),
            RuleCorrectionKind.Weight => type == typeof(SubjectWeightRule),
            _ => false,
        };
        if (!matchesType)
        {
            return false;
        }

        return Equals(row["CycleCode"], change.CycleCode.Trim())
            && Equals(row["SubjectCode"], change.SubjectCode.Trim().ToUpperInvariant())
            && Equals(row["LevelCode"], Normalize(change.LevelCode))
            && (change.Kind != RuleCorrectionKind.Coefficient || Equals(row["StreamCode"], Normalize(change.StreamCode)));
    }

    private static string Normalize(string code) => string.IsNullOrWhiteSpace(code) ? "*" : code.Trim();

    private static string[] ValueProperties(Type type) => type == typeof(CoefficientRule)
        ? ["Coefficient", "UpdatedBy", "Reason", nameof(AuditableEntity.UpdatedAt)]
        : type == typeof(ExamCountRule)
            ? ["ExamCount", "UpdatedBy", "Reason", nameof(AuditableEntity.UpdatedAt)]
            : ["ExamWeightBps", "ActivityWeightBps", "UpdatedBy", "Reason", nameof(AuditableEntity.UpdatedAt)];

    private bool AllowsAssignment(EntityEntry entry)
    {
        if (_draft is null || entry.Entity is not CycleProfileAssignment assignment
            || entry.State != EntityState.Modified || !_assignments.TryGetValue(assignment.Id, out PropertyValues? original)
            || !Matches(original, entry.OriginalValues)
            || assignment.RuleSetId != _draft.Id
            || !OnlyChanged(entry, nameof(CycleProfileAssignment.RuleSetId), nameof(AuditableEntity.UpdatedAt)))
        {
            return false;
        }

        _rebound.Add(assignment.Id);
        return true;
    }

    private bool AllowsLog(EntityEntry entry, RuleChangeLog log)
    {
        if (_draft is null || entry.State != EntityState.Added || log.RuleSetId != _draft.Id
            || log.ChangedBy != _actor || log.Reason != _request.Change.Reason
            || log.Id != 0 || _logAt is null || log.ChangedAt != _logAt
            || log.MemoRef != _request.Change.MemoRef || !LogMatches(log))
        {
            return false;
        }

        _logs.Add(entry.Entity);
        return _logs.Count == 1;
    }

    private bool AllowsAudit(EntityEntry entry)
    {
        bool matches = ReferenceEquals(entry.Entity, _audit) && _auditValues is not null
            && entry.State == EntityState.Added && _audit.Id == 0
            && entry.Property(nameof(AuditLogEntry.Id)).IsTemporary
            && Matches(_auditValues, entry.CurrentValues, nameof(AuditLogEntry.Id));
        _auditValidated |= matches;
        return matches;
    }

    private bool LogMatches(RuleChangeLog log)
    {
        RuleCorrectionChange change = _request.Change;
        PropertyValues? custom = _rows.FirstOrDefault(row => IsTarget(row)
            && Equals(row["Source"], RuleSource.Custom) && row[nameof(AuditableEntity.DeletedAt)] is null);
        PropertyValues? official = _rows.FirstOrDefault(row => IsTarget(row)
            && Equals(row["Source"], RuleSource.Official) && row[nameof(AuditableEntity.DeletedAt)] is null);
        object? old = (custom ?? official)?.ToObject();
        object? next = change.Reset ? official?.ToObject() : NewTarget();
        string cycle = change.CycleCode.Trim();
        string subject = change.SubjectCode.Trim().ToUpperInvariant();
        string level = Normalize(change.LevelCode);
        string stream = Normalize(change.StreamCode);
        (string table, string key) = change.Kind switch
        {
            RuleCorrectionKind.Coefficient => (ReferenceDataTables.Coefficients, EfReferenceDataService.CoefficientKey(cycle, level, stream, subject)),
            RuleCorrectionKind.ExamCount => (ReferenceDataTables.ExamCounts, EfReferenceDataService.ExamCountKey(cycle, level, subject)),
            RuleCorrectionKind.Weight => (ReferenceDataTables.Weights, EfReferenceDataService.WeightKey(cycle, level, subject)),
            _ => throw new InvalidOperationException("Unknown rule correction kind."),
        };
        return log.TableName == table && log.EntityKey == key
            && log.Action == (change.Reset ? RuleChangeActions.ResetOfficial : RuleChangeActions.UpsertCustom)
            && log.OldValue == RowJson(old) && log.NewValue == RowJson(next);
    }

    private object NewTarget()
    {
        RuleCorrectionChange change = _request.Change;
        string cycle = change.CycleCode.Trim();
        string subject = change.SubjectCode.Trim().ToUpperInvariant();
        return change.Kind switch
        {
            RuleCorrectionKind.Coefficient => new CoefficientRule { CycleCode = cycle, LevelCode = Normalize(change.LevelCode),
                StreamCode = Normalize(change.StreamCode), SubjectCode = subject, Coefficient = change.Value, Source = RuleSource.Custom },
            RuleCorrectionKind.ExamCount => new ExamCountRule { CycleCode = cycle, LevelCode = Normalize(change.LevelCode),
                SubjectCode = subject, ExamCount = change.Value, Source = RuleSource.Custom },
            RuleCorrectionKind.Weight => new SubjectWeightRule { CycleCode = cycle, LevelCode = Normalize(change.LevelCode),
                SubjectCode = subject, ExamWeightBps = change.Value, ActivityWeightBps = change.ActivityValue, Source = RuleSource.Custom },
            _ => throw new InvalidOperationException("Unknown rule correction kind."),
        };
    }

    private static string? RowJson(object? row) => row switch
    {
        CoefficientRule coefficient => EfReferenceDataService.CoefficientJson(coefficient),
        ExamCountRule count => EfReferenceDataService.ExamCountJson(count),
        SubjectWeightRule weight => EfReferenceDataService.WeightJson(weight),
        null => null,
        _ => throw new InvalidOperationException("Unknown rule row."),
    };

    private static bool Matches(PropertyValues left, PropertyValues right, params string[] ignored) =>
        left.Properties.All(property => ignored.Contains(property.Name, StringComparer.Ordinal)
            || Equals(left[property], right[property.Name]));

    private static bool OnlyChanged(EntityEntry entry, params string[] allowed) =>
        entry.Properties.All(property => allowed.Contains(property.Metadata.Name, StringComparer.Ordinal)
            || Equals(property.OriginalValue, property.CurrentValue));

    internal void RequireCompleted(bool success)
    {
        ConfirmedCorrection correction = ConfirmedCorrection.Current
            ?? throw new InvalidOperationException("The rule correction is no longer active.");
        if (!correction.Matches(Operation) || correction.Reason != _request.Change.Reason)
        {
            throw new InvalidOperationException("The rule correction confirmation changed.");
        }

        if (_draft is null)
        {
            return;
        }

        if (!success || !_sourceClosed || !_draftActivated || _target is null || _logs.Count != 1
            || _clones.Count != _rows.Count || _rebound.Count != _assignments.Count || !_auditValidated)
        {
            throw new InvalidOperationException("The confirmed rule publication was incomplete.");
        }
    }

    private sealed class Scope(RuleCorrectionPlan plan) : IDisposable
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
