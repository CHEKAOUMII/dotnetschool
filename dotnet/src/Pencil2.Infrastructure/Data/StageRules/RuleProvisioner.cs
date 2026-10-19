// Task 4: provision the official stage-rule rows for the active school year.
// One active set per school year (revision 1), created by this class from the
// ReferenceDataLoader snapshot; every rule row carries Source = official.
// A newer seed version syncs ONLY the official rows of that set: insert missing
// keys, update changed scalar values, hard-delete retired keys, and record one
// seed_update log row per touched key. Custom rows, soft-deleted rows and other
// school years are never touched. All writes share one explicit transaction.
//
// Guards:
// - CreateOnly mode (any year that is not the school's persisted year) creates a
//   missing set but never syncs an existing one, so browsing a past year can not
//   rewrite its rules with a newer national seed;
// - a set with seed_version NULL was not created by this provisioner (legacy
//   import): it is never synced, so its official rows are never deleted;
// - a new set takes the next free revision of the year (draft/closed/soft-deleted
//   sets still occupy the UNIQUE (school_year, revision) key).

using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data.Lookups;

namespace Pencil2.Infrastructure.Data.StageRules;

/// <summary>Counts produced by one <see cref="RuleProvisioner.EnsureYearAsync(Pencil2DbContext, string, CancellationToken)"/> call.</summary>
public sealed record RuleProvisionResult(
    int RuleSetId,
    int Inserted,
    int Updated,
    int Deleted,
    bool CreatedSet,
    int SeedVersion)
{
    /// <summary>Why an existing set was left untouched (a <see cref="RuleProvisionSkips"/> value); null otherwise.</summary>
    public string? SkipReason { get; init; }
}

/// <summary>What <see cref="RuleProvisioner"/> may do to an existing active set.</summary>
public enum RuleProvisionMode
{
    /// <summary>Create a missing set, or sync an older provisioned set to the current seed.</summary>
    CreateOrSync,

    /// <summary>Create a missing set only; an existing set is never modified.</summary>
    CreateOnly,
}

/// <summary>Reasons an existing active set was not synced.</summary>
public static class RuleProvisionSkips
{
    /// <summary>The set has no seed_version: it was imported, not provisioned, so it is never synced.</summary>
    public const string Unmanaged = "unmanaged";

    /// <summary>The set is older than the seed but the caller asked for <see cref="RuleProvisionMode.CreateOnly"/>.</summary>
    public const string CreateOnly = "create_only";
}

/// <summary>Creates and version-syncs the active official rule set of one school year.</summary>
public static class RuleProvisioner
{
    private const string SystemActor = "system";
    private const string SeedReason = "بذور رسمية";
    private const string RuleSetTable = "stage_rule_sets";
    private const string CoefficientTable = "subject_coefficients";
    private const string ExamCountTable = "exam_count_rules";
    private const string WeightTable = "subject_weight_rules";

    /// <summary>
    /// Ensures the active rule set of <paramref name="schoolYear"/> holds every
    /// official row of the embedded reference-data snapshot. A blank year is a
    /// no-op, never an error.
    /// </summary>
    public static Task<RuleProvisionResult> EnsureYearAsync(
        Pencil2DbContext db,
        string schoolYear,
        CancellationToken ct = default) =>
        EnsureYearAsync(db, schoolYear, RuleProvisionMode.CreateOrSync, ct);

    /// <summary>
    /// Same as <see cref="EnsureYearAsync(Pencil2DbContext, string, CancellationToken)"/>, with an
    /// explicit <paramref name="mode"/>: use <see cref="RuleProvisionMode.CreateOnly"/> for any year
    /// other than the school's current (persisted) year.
    /// </summary>
    public static Task<RuleProvisionResult> EnsureYearAsync(
        Pencil2DbContext db,
        string schoolYear,
        RuleProvisionMode mode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        return string.IsNullOrWhiteSpace(schoolYear)
            ? Task.FromResult(new RuleProvisionResult(0, 0, 0, 0, false, 0))
            : EnsureYearAsync(db, schoolYear, ReferenceDataLoader.Load(), mode, ct);
    }

    /// <summary>Testable overload: provisions against an explicit snapshot version.</summary>
    internal static Task<RuleProvisionResult> EnsureYearAsync(
        Pencil2DbContext db,
        string schoolYear,
        ReferenceDataSnapshot snapshot,
        CancellationToken ct = default) =>
        EnsureYearAsync(db, schoolYear, snapshot, RuleProvisionMode.CreateOrSync, ct);

    /// <summary>Testable overload: explicit snapshot and mode.</summary>
    internal static async Task<RuleProvisionResult> EnsureYearAsync(
        Pencil2DbContext db,
        string schoolYear,
        ReferenceDataSnapshot snapshot,
        RuleProvisionMode mode,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (string.IsNullOrWhiteSpace(schoolYear))
        {
            return new RuleProvisionResult(0, 0, 0, 0, false, 0);
        }

        string year = schoolYear.Trim();
        IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            RuleProvisionResult result = await ProvisionAsync(db, year, snapshot, mode, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await RollbackAsync(transaction).ConfigureAwait(false);
            throw;
        }
        finally
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<RuleProvisionResult> ProvisionAsync(
        Pencil2DbContext db,
        string schoolYear,
        ReferenceDataSnapshot snapshot,
        RuleProvisionMode mode,
        CancellationToken ct)
    {
        // Soft-deleted sets are excluded by the model-wide global filter; the
        // highest revision wins when more than one active set somehow exists.
        RuleSet? set = await db.RuleSets
            .Where(row => row.SchoolYear == schoolYear && row.Status == RuleSetStatuses.Active)
            .OrderByDescending(row => row.Revision)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (set is null)
        {
            return await CreateAsync(db, schoolYear, snapshot, ct).ConfigureAwait(false);
        }

        if (set.SeedVersion is null)
        {
            // Not provisioned by this class (legacy import): syncing would treat
            // every imported official row as "retired" and hard-delete it.
            return new RuleProvisionResult(set.Id, 0, 0, 0, false, 0) { SkipReason = RuleProvisionSkips.Unmanaged };
        }

        if (set.SeedVersion.Value >= snapshot.SeedVersion)
        {
            return new RuleProvisionResult(set.Id, 0, 0, 0, false, set.SeedVersion.Value);
        }

        if (mode == RuleProvisionMode.CreateOnly)
        {
            return new RuleProvisionResult(set.Id, 0, 0, 0, false, set.SeedVersion.Value)
            {
                SkipReason = RuleProvisionSkips.CreateOnly,
            };
        }

        return await SyncAsync(db, set, snapshot, ct).ConfigureAwait(false);
    }

    private static async Task<RuleProvisionResult> CreateAsync(
        Pencil2DbContext db,
        string schoolYear,
        ReferenceDataSnapshot snapshot,
        CancellationToken ct)
    {
        // UNIQUE (school_year, revision) is not partial: draft, closed and
        // soft-deleted sets of the year still own their revision numbers.
        int? lastRevision = await db.RuleSets
            .IgnoreQueryFilters()
            .Where(row => row.SchoolYear == schoolYear)
            .MaxAsync(row => (int?)row.Revision, ct)
            .ConfigureAwait(false);

        var set = new RuleSet
        {
            SchoolYear = schoolYear,
            Revision = (lastRevision ?? 0) + 1,
            Status = RuleSetStatuses.Active,
            CreatedBy = SystemActor,
            Reason = string.Format(CultureInfo.InvariantCulture, "بذور رسمية v{0}", snapshot.SeedVersion),
            SeedVersion = snapshot.SeedVersion,
        };
        db.RuleSets.Add(set);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        int inserted = 0;
        foreach (CoefficientSeed seed in snapshot.Coefficients)
        {
            db.CoefficientRules.Add(NewCoefficient(set.Id, seed));
            inserted++;
        }

        foreach (ExamCountSeed seed in snapshot.ExamCounts)
        {
            db.ExamCountRules.Add(NewExamCount(set.Id, seed));
            inserted++;
        }

        foreach (SubjectWeightSeed seed in snapshot.Weights)
        {
            db.SubjectWeightRules.Add(NewWeight(set.Id, seed));
            inserted++;
        }

        // One aggregate seed_update row for the initial creation.
        db.RuleChangeLogs.Add(NewLog(
            db,
            RuleSetTable,
            set.Id,
            RuleSetKeyJson(schoolYear, set.Revision),
            null,
            SeedCountsJson(snapshot),
            set.Reason));

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return new RuleProvisionResult(set.Id, inserted, 0, 0, true, snapshot.SeedVersion);
    }

    private static async Task<RuleProvisionResult> SyncAsync(
        Pencil2DbContext db,
        RuleSet set,
        ReferenceDataSnapshot snapshot,
        CancellationToken ct)
    {
        string reason = string.Format(
            CultureInfo.InvariantCulture,
            "تحديث البذور v{0}→v{1}",
            set.SeedVersion ?? 0,
            snapshot.SeedVersion);

        (int Inserted, int Updated, int Deleted) coefficients = await SyncCoefficientsAsync(
            db, set.Id, snapshot.Coefficients, reason, ct).ConfigureAwait(false);
        (int Inserted, int Updated, int Deleted) examCounts = await SyncExamCountsAsync(
            db, set.Id, snapshot.ExamCounts, reason, ct).ConfigureAwait(false);
        (int Inserted, int Updated, int Deleted) weights = await SyncWeightsAsync(
            db, set.Id, snapshot.Weights, reason, ct).ConfigureAwait(false);

        set.SeedVersion = snapshot.SeedVersion;
        set.Reason = string.Format(CultureInfo.InvariantCulture, "بذور رسمية v{0}", snapshot.SeedVersion);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new RuleProvisionResult(
            set.Id,
            coefficients.Inserted + examCounts.Inserted + weights.Inserted,
            coefficients.Updated + examCounts.Updated + weights.Updated,
            coefficients.Deleted + examCounts.Deleted + weights.Deleted,
            false,
            snapshot.SeedVersion);
    }

    private static async Task<(int Inserted, int Updated, int Deleted)> SyncCoefficientsAsync(
        Pencil2DbContext db,
        int ruleSetId,
        IReadOnlyList<CoefficientSeed> seeds,
        string reason,
        CancellationToken ct)
    {
        // Soft-deleted official rows are loaded too: their keys are left alone
        // (never resurrected), and re-inserting them would hit the UNIQUE key.
        List<CoefficientRule> official = await db.CoefficientRules
            .IgnoreQueryFilters()
            .Where(row => row.RuleSetId == ruleSetId && row.Source == RuleSource.Official)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        HashSet<(string, string, string, string)> deletedKeys = official
            .Where(row => row.DeletedAt is not null)
            .Select(row => (row.CycleCode, row.LevelCode, row.StreamCode, row.SubjectCode))
            .ToHashSet();
        Dictionary<(string, string, string, string), CoefficientRule> byKey = official
            .Where(row => row.DeletedAt is null)
            .ToDictionary(row => (row.CycleCode, row.LevelCode, row.StreamCode, row.SubjectCode));

        int inserted = 0;
        int updated = 0;
        var seen = new HashSet<(string, string, string, string)>();
        foreach (CoefficientSeed seed in seeds)
        {
            (string, string, string, string) key =
                (seed.CycleCode, seed.LevelCode, seed.StreamCode, seed.SubjectCode);
            seen.Add(key);
            if (deletedKeys.Contains(key))
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out CoefficientRule? existing))
            {
                db.CoefficientRules.Add(NewCoefficient(ruleSetId, seed));
                db.RuleChangeLogs.Add(NewLog(
                    db,
                    CoefficientTable,
                    ruleSetId,
                    CoefficientKey(seed),
                    null,
                    CoefficientValue(seed.Coefficient),
                    reason));
                inserted++;
                continue;
            }

            if (existing.Coefficient == seed.Coefficient)
            {
                continue;
            }

            db.RuleChangeLogs.Add(NewLog(
                db,
                CoefficientTable,
                ruleSetId,
                CoefficientKey(existing),
                CoefficientValue(existing.Coefficient),
                CoefficientValue(seed.Coefficient),
                reason));
            existing.Coefficient = seed.Coefficient;
            existing.UpdatedBy = SystemActor;
            existing.Reason = SeedReason;
            updated++;
        }

        List<int> retired = [];
        foreach (KeyValuePair<(string, string, string, string), CoefficientRule> pair in byKey)
        {
            if (seen.Contains(pair.Key))
            {
                continue;
            }

            db.RuleChangeLogs.Add(NewLog(
                db,
                CoefficientTable,
                ruleSetId,
                CoefficientKey(pair.Value),
                CoefficientValue(pair.Value.Coefficient),
                null,
                reason));
            retired.Add(pair.Value.Id);
        }

        if (retired.Count > 0)
        {
            // Hard delete: Remove would be turned into a soft delete by the audit
            // interceptor, and the non-partial UNIQUE key would then reject a
            // later re-insert of the same natural key.
            await db.CoefficientRules
                .Where(row => retired.Contains(row.Id))
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
        }

        return (inserted, updated, retired.Count);
    }

    private static async Task<(int Inserted, int Updated, int Deleted)> SyncExamCountsAsync(
        Pencil2DbContext db,
        int ruleSetId,
        IReadOnlyList<ExamCountSeed> seeds,
        string reason,
        CancellationToken ct)
    {
        List<ExamCountRule> official = await db.ExamCountRules
            .IgnoreQueryFilters()
            .Where(row => row.RuleSetId == ruleSetId && row.Source == RuleSource.Official)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        HashSet<(string, string, string)> deletedKeys = official
            .Where(row => row.DeletedAt is not null)
            .Select(row => (row.CycleCode, row.LevelCode, row.SubjectCode))
            .ToHashSet();
        Dictionary<(string, string, string), ExamCountRule> byKey = official
            .Where(row => row.DeletedAt is null)
            .ToDictionary(row => (row.CycleCode, row.LevelCode, row.SubjectCode));

        int inserted = 0;
        int updated = 0;
        var seen = new HashSet<(string, string, string)>();
        foreach (ExamCountSeed seed in seeds)
        {
            (string, string, string) key = (seed.CycleCode, seed.LevelCode, seed.SubjectCode);
            seen.Add(key);
            if (deletedKeys.Contains(key))
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out ExamCountRule? existing))
            {
                db.ExamCountRules.Add(NewExamCount(ruleSetId, seed));
                db.RuleChangeLogs.Add(NewLog(
                    db,
                    ExamCountTable,
                    ruleSetId,
                    ExamCountKey(seed),
                    null,
                    ExamCountValue(seed.ExamCount),
                    reason));
                inserted++;
                continue;
            }

            if (existing.ExamCount == seed.ExamCount)
            {
                continue;
            }

            db.RuleChangeLogs.Add(NewLog(
                db,
                ExamCountTable,
                ruleSetId,
                ExamCountKey(existing),
                ExamCountValue(existing.ExamCount),
                ExamCountValue(seed.ExamCount),
                reason));
            existing.ExamCount = seed.ExamCount;
            existing.UpdatedBy = SystemActor;
            existing.Reason = SeedReason;
            updated++;
        }

        List<int> retired = [];
        foreach (KeyValuePair<(string, string, string), ExamCountRule> pair in byKey)
        {
            if (seen.Contains(pair.Key))
            {
                continue;
            }

            db.RuleChangeLogs.Add(NewLog(
                db,
                ExamCountTable,
                ruleSetId,
                ExamCountKey(pair.Value),
                ExamCountValue(pair.Value.ExamCount),
                null,
                reason));
            retired.Add(pair.Value.Id);
        }

        if (retired.Count > 0)
        {
            await db.ExamCountRules
                .Where(row => retired.Contains(row.Id))
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
        }

        return (inserted, updated, retired.Count);
    }

    private static async Task<(int Inserted, int Updated, int Deleted)> SyncWeightsAsync(
        Pencil2DbContext db,
        int ruleSetId,
        IReadOnlyList<SubjectWeightSeed> seeds,
        string reason,
        CancellationToken ct)
    {
        List<SubjectWeightRule> official = await db.SubjectWeightRules
            .IgnoreQueryFilters()
            .Where(row => row.RuleSetId == ruleSetId && row.Source == RuleSource.Official)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        HashSet<(string, string)> deletedKeys = official
            .Where(row => row.DeletedAt is not null)
            .Select(row => (row.CycleCode, row.SubjectCode))
            .ToHashSet();
        Dictionary<(string, string), SubjectWeightRule> byKey = official
            .Where(row => row.DeletedAt is null)
            .ToDictionary(row => (row.CycleCode, row.SubjectCode));

        int inserted = 0;
        int updated = 0;
        var seen = new HashSet<(string, string)>();
        foreach (SubjectWeightSeed seed in seeds)
        {
            (string, string) key = (seed.CycleCode, seed.SubjectCode);
            seen.Add(key);
            if (deletedKeys.Contains(key))
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out SubjectWeightRule? existing))
            {
                db.SubjectWeightRules.Add(NewWeight(ruleSetId, seed));
                db.RuleChangeLogs.Add(NewLog(
                    db,
                    WeightTable,
                    ruleSetId,
                    WeightKey(seed),
                    null,
                    WeightValue(seed.ExamWeightBps, seed.ActivityWeightBps),
                    reason));
                inserted++;
                continue;
            }

            if (existing.ExamWeightBps == seed.ExamWeightBps
                && existing.ActivityWeightBps == seed.ActivityWeightBps)
            {
                continue;
            }

            db.RuleChangeLogs.Add(NewLog(
                db,
                WeightTable,
                ruleSetId,
                WeightKey(existing),
                WeightValue(existing.ExamWeightBps, existing.ActivityWeightBps),
                WeightValue(seed.ExamWeightBps, seed.ActivityWeightBps),
                reason));
            existing.ExamWeightBps = seed.ExamWeightBps;
            existing.ActivityWeightBps = seed.ActivityWeightBps;
            existing.UpdatedBy = SystemActor;
            existing.Reason = SeedReason;
            updated++;
        }

        List<int> retired = [];
        foreach (KeyValuePair<(string, string), SubjectWeightRule> pair in byKey)
        {
            if (seen.Contains(pair.Key))
            {
                continue;
            }

            db.RuleChangeLogs.Add(NewLog(
                db,
                WeightTable,
                ruleSetId,
                WeightKey(pair.Value),
                WeightValue(pair.Value.ExamWeightBps, pair.Value.ActivityWeightBps),
                null,
                reason));
            retired.Add(pair.Value.Id);
        }

        if (retired.Count > 0)
        {
            await db.SubjectWeightRules
                .Where(row => retired.Contains(row.Id))
                .ExecuteDeleteAsync(ct)
                .ConfigureAwait(false);
        }

        return (inserted, updated, retired.Count);
    }

    private static async Task RollbackAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or DbException)
        {
            // The provider already ended the transaction (e.g. a failed commit);
            // the caller must still see the original failure.
        }
    }

    private static CoefficientRule NewCoefficient(int ruleSetId, CoefficientSeed seed) => new()
    {
        RuleSetId = ruleSetId,
        CycleCode = seed.CycleCode,
        LevelCode = seed.LevelCode,
        StreamCode = seed.StreamCode,
        SubjectCode = seed.SubjectCode,
        Coefficient = seed.Coefficient,
        Source = RuleSource.Official,
        UpdatedBy = SystemActor,
        Reason = SeedReason,
    };

    private static ExamCountRule NewExamCount(int ruleSetId, ExamCountSeed seed) => new()
    {
        RuleSetId = ruleSetId,
        CycleCode = seed.CycleCode,
        LevelCode = seed.LevelCode,
        SubjectCode = seed.SubjectCode,
        ExamCount = seed.ExamCount,
        Source = RuleSource.Official,
        UpdatedBy = SystemActor,
        Reason = SeedReason,
    };

    private static SubjectWeightRule NewWeight(int ruleSetId, SubjectWeightSeed seed) => new()
    {
        RuleSetId = ruleSetId,
        CycleCode = seed.CycleCode,
        SubjectCode = seed.SubjectCode,
        ExamWeightBps = seed.ExamWeightBps,
        ActivityWeightBps = seed.ActivityWeightBps,
        Source = RuleSource.Official,
        UpdatedBy = SystemActor,
        Reason = SeedReason,
    };

    private static RuleChangeLog NewLog(
        Pencil2DbContext db,
        string tableName,
        int? ruleSetId,
        string entityKey,
        string? oldValue,
        string? newValue,
        string? reason) => new()
    {
        // Same clock as the rule rows' updated_at (drift compares those stamps).
        ChangedAt = db.UtcNow,
        ChangedBy = SystemActor,
        TableName = tableName,
        RuleSetId = ruleSetId,
        EntityKey = entityKey,
        Action = RuleChangeActions.SeedUpdate,
        OldValue = oldValue,
        NewValue = newValue,
        Reason = reason,
    };

    private static string RuleSetKeyJson(string schoolYear, int revision) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["school_year"] = schoolYear,
            ["revision"] = revision,
        });

    private static string SeedCountsJson(ReferenceDataSnapshot snapshot) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["coefficients"] = snapshot.Coefficients.Count,
            ["exam_counts"] = snapshot.ExamCounts.Count,
            ["weights"] = snapshot.Weights.Count,
            ["seed_version"] = snapshot.SeedVersion,
        });

    private static string CoefficientKey(CoefficientSeed seed) =>
        CoefficientKey(seed.CycleCode, seed.LevelCode, seed.StreamCode, seed.SubjectCode);

    private static string CoefficientKey(CoefficientRule row) =>
        CoefficientKey(row.CycleCode, row.LevelCode, row.StreamCode, row.SubjectCode);

    private static string CoefficientKey(string cycleCode, string levelCode, string streamCode, string subjectCode) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycleCode,
            ["level_code"] = levelCode,
            ["stream_code"] = streamCode,
            ["subject_code"] = subjectCode,
        });

    private static string ExamCountKey(ExamCountSeed seed) =>
        ExamCountKey(seed.CycleCode, seed.LevelCode, seed.SubjectCode);

    private static string ExamCountKey(ExamCountRule row) =>
        ExamCountKey(row.CycleCode, row.LevelCode, row.SubjectCode);

    private static string ExamCountKey(string cycleCode, string levelCode, string subjectCode) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycleCode,
            ["level_code"] = levelCode,
            ["subject_code"] = subjectCode,
        });

    private static string WeightKey(SubjectWeightSeed seed) => WeightKey(seed.CycleCode, seed.SubjectCode);

    private static string WeightKey(SubjectWeightRule row) => WeightKey(row.CycleCode, row.SubjectCode);

    private static string WeightKey(string cycleCode, string subjectCode) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["cycle_code"] = cycleCode,
            ["subject_code"] = subjectCode,
        });

    private static string CoefficientValue(int coefficient) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["coefficient"] = coefficient,
        });

    private static string ExamCountValue(int examCount) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["exam_count"] = examCount,
        });

    private static string WeightValue(int examWeightBps, int activityWeightBps) =>
        Json(new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["exam_weight_bps"] = examWeightBps,
            ["activity_weight_bps"] = activityWeightBps,
        });

    private static string Json(SortedDictionary<string, object?> values) => JsonSerializer.Serialize(values);
}
