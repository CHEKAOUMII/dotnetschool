// F7: application DbContext (partial — each module package adds its DbSets +
// entity configurations in its own partial file and extends ConfigureModuleEntities).
// - All DateTime mapped to ISO-8601 UTC TEXT via ConfigureConventions.
// - Global soft-delete filters via ModelBuilderExtensions.
// - CreatedAt/UpdatedAt stamped here via TimeProvider; audit rows via AuditSaveChangesInterceptor.
// - Connection pragmas (WAL, FK, busy_timeout) applied by SqlitePragmaInterceptor on every open.

using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Data;

public partial class Pencil2DbContext : DbContext
{
    private readonly TimeProvider _clock;
    private readonly Func<ISchoolYearCalendarSnapshot?>? _snapshotAccessor;
    internal HashSet<AuditableEntity> RuleCloneRows { get; } = new();
    internal string? SeedProvisioningYear { get; set; }
    internal HashSet<ConfirmedCorrection> ConfirmedWrites { get; } = new();
    internal List<ICorrectionPlan> CorrectionPlans { get; } = new();
    internal PlanSublist<ProfileCorrectionPlan> ProfileCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<AffiliationCorrectionPlan> AffiliationCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<AssignmentCorrectionPlan> AssignmentCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<StudentFileCorrectionPlan> StudentFileCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<GradeTeacherCorrectionPlan> GradeTeacherCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<StudentMovementCorrectionPlan> StudentMovementCorrectionPlans => new(CorrectionPlans);
    internal PlanSublist<FetMappingCorrectionPlan> FetMappingCorrectionPlans => new(CorrectionPlans);

    internal sealed class PlanSublist<T> : IEnumerable<T> where T : class, ICorrectionPlan
    {
        private readonly List<ICorrectionPlan> _plans;
        public PlanSublist(List<ICorrectionPlan> plans)
        {
            _plans = plans;
        }

        public T[] ToArray()
        {
            return _plans.OfType<T>().ToArray();
        }

        public void Clear()
        {
            _plans.RemoveAll(p => p is T);
        }

        public void AddRange(IEnumerable<T> items)
        {
            foreach (T item in items)
            {
                _plans.Add(item);
            }
        }

        public IEnumerator<T> GetEnumerator()
        {
            return _plans.OfType<T>().GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }
    }






    public Pencil2DbContext(
        DbContextOptions<Pencil2DbContext> options,
        TimeProvider? clock = null,
        ICurrentUser? currentUser = null,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor = null)
        : base(options)
    {
        _clock = clock ?? TimeProvider.System;
        CurrentUser = currentUser ?? SystemCurrentUser.Instance;
        _snapshotAccessor = snapshotAccessor;
    }

    public ICurrentUser CurrentUser { get; }

    public DbSet<AuditLogEntry> AuditLog => Set<AuditLogEntry>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcTextValueConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcTextValueConverter>();
        configurationBuilder.Properties<DateTime>().HaveColumnType("TEXT");
        configurationBuilder.Properties<DateTime?>().HaveColumnType("TEXT");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfiguration(new AuditEntityConfiguration());
        modelBuilder.ApplyConfiguration(new RuleCyclePolicyConfiguration());
        ConfigureModuleEntities(modelBuilder);
        modelBuilder.ApplySoftDeleteFilters();
        modelBuilder.ApplyRestrictDeleteBehavior();
        if (Database.IsNpgsql())
        {
            modelBuilder.ApplyConfiguration(new PostgreSqlAssignmentScope());
            modelBuilder.ApplyConfiguration(new PostgreSqlGradeKey());
            modelBuilder.ApplyConfiguration(new PostgreSqlActiveRuleSet());
            modelBuilder.ApplyConfiguration(new PostgreSqlAbsenceDayValues());
            modelBuilder.ApplyConfiguration(new PostgreSqlAbsenceValues());
            modelBuilder.ApplyConfiguration(new PostgreSqlStudentOwner());
            NormalizeModelForPostgreSql(modelBuilder);
        }
    }

    /// <summary>Module packages implement this in their own partial to register entities.</summary>
    static partial void ConfigureModuleEntities(ModelBuilder modelBuilder);

    private const string PostgresCaseInsensitiveCollation = "pencil2_nocase";

    /// <summary>
    /// Translates SQLite-specific model metadata (NOCASE collation, typeof() check guards,
    /// and 0/1 boolean literals) into PostgreSQL-compatible DDL without altering SQLite behavior.
    /// </summary>
    private static void NormalizeModelForPostgreSql(ModelBuilder modelBuilder)
    {
        if (string.Equals(modelBuilder.Model.GetCollation(), "NOCASE", StringComparison.OrdinalIgnoreCase))
        {
            modelBuilder.Model.SetCollation(null);
        }

        bool usedCaseInsensitiveCollation = false;
        foreach (IMutableEntityType entityType in modelBuilder.Model.GetEntityTypes())
        {
            HashSet<string> boolColumns = CollectBooleanColumnsAndNormalizeNoCaseCollation(
                entityType, ref usedCaseInsensitiveCollation);
            NormalizeFilteredIndexesForPostgreSql(entityType, boolColumns);
            NormalizeCheckConstraintsForPostgreSql(entityType, boolColumns);
        }

        if (usedCaseInsensitiveCollation)
        {
            modelBuilder.HasCollation(
                PostgresCaseInsensitiveCollation,
                locale: "und-u-ks-level2",
                provider: "icu",
                deterministic: false);
        }
    }

    private static HashSet<string> CollectBooleanColumnsAndNormalizeNoCaseCollation(
        IMutableEntityType entityType,
        ref bool usedCaseInsensitiveCollation)
    {
        HashSet<string> boolColumns = new(StringComparer.OrdinalIgnoreCase);

        foreach (IMutableProperty property in entityType.GetProperties())
        {
            if (string.Equals(property.GetCollation(), "NOCASE", StringComparison.OrdinalIgnoreCase))
            {
                property.SetCollation(PostgresCaseInsensitiveCollation);
                usedCaseInsensitiveCollation = true;
            }

            if (property.ClrType == typeof(bool) || property.ClrType == typeof(bool?))
            {
                string columnName = property.GetColumnName();
                if (!string.IsNullOrEmpty(columnName))
                {
                    boolColumns.Add(columnName);
                }
            }
        }

        return boolColumns;
    }

    private static void NormalizeFilteredIndexesForPostgreSql(
        IMutableEntityType entityType,
        HashSet<string> boolColumns)
    {
        if (boolColumns.Count == 0)
        {
            return;
        }

        foreach (IMutableIndex index in entityType.GetIndexes())
        {
            string? filter = index.GetFilter();
            if (string.IsNullOrWhiteSpace(filter))
            {
                continue;
            }

            string normalizedFilter = RewriteBooleanSqlComparisons(filter, boolColumns);
            if (!string.Equals(normalizedFilter, filter, StringComparison.Ordinal))
            {
                index.SetFilter(normalizedFilter);
            }
        }
    }

    private static void NormalizeCheckConstraintsForPostgreSql(
        IMutableEntityType entityType,
        HashSet<string> boolColumns)
    {
        foreach (IMutableCheckConstraint constraint in entityType.GetCheckConstraints().ToArray())
        {
            string sql = constraint.Sql;
            if (IsRedundantBooleanDomainConstraint(sql, boolColumns))
            {
                entityType.RemoveCheckConstraint(constraint.ModelName);
                continue;
            }

            string normalizedSql = SqliteTypeofGuardRegex().Replace(sql, string.Empty);
            normalizedSql = RewriteBooleanSqlComparisons(normalizedSql, boolColumns);

            if (!string.Equals(normalizedSql, sql, StringComparison.Ordinal))
            {
                string modelName = constraint.ModelName;
                string? storeName = constraint.Name;
                entityType.RemoveCheckConstraint(modelName);
                IMutableCheckConstraint updated = entityType.AddCheckConstraint(modelName, normalizedSql);
                if (!string.IsNullOrEmpty(storeName) && !string.Equals(storeName, modelName, StringComparison.Ordinal))
                {
                    updated.Name = storeName;
                }
            }
        }
    }

    private static bool IsRedundantBooleanDomainConstraint(string sql, HashSet<string> boolColumns)
    {
        if (boolColumns.Count == 0)
        {
            return false;
        }

        Match match = BooleanInZeroOneConstraintRegex().Match(sql);
        return match.Success && boolColumns.Contains(match.Groups[1].Value);
    }

    private static string RewriteBooleanSqlComparisons(string sql, HashSet<string> boolColumns)
    {
        if (boolColumns.Count == 0)
        {
            return sql;
        }

        return BooleanComparisonRegex().Replace(sql, match =>
        {
            string column = match.Groups["col"].Value;
            if (!boolColumns.Contains(column))
            {
                return match.Value;
            }

            string quote = match.Groups["quote"].Value;
            string op = match.Groups["op"].Value;
            string literal = match.Groups["val"].Value == "1" ? "TRUE" : "FALSE";
            return $"{quote}{column}{quote} {op} {literal}";
        });
    }

    [GeneratedRegex(@"^\s*""?([A-Za-z_][A-Za-z0-9_]*)""?\s+IN\s*\(\s*0\s*,\s*1\s*\)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BooleanInZeroOneConstraintRegex();

    [GeneratedRegex(@"\btypeof\s*\(\s*[A-Za-z_][A-Za-z0-9_]*\s*\)\s*(?:IN\s*\([^)]+\)|=\s*'[^']+')\s+AND\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SqliteTypeofGuardRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?<quote>""?)(?<col>[A-Za-z_][A-Za-z0-9_]*)\k<quote>\s*(?<op>=|<>|!=)\s*(?<val>[01])(?![A-Za-z0-9_])", RegexOptions.CultureInvariant)]
    private static partial Regex BooleanComparisonRegex();

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ClosedYearBackstop.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        RulePolicyWriteGuard.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        PublishedRuleRowGuard.ThrowIfBlocked(this);
        Issuance.CalculationIssuanceGuard.ThrowIfBlocked(this);
        Councils.ClassCouncilDecisionGuard.ThrowIfBlocked(this);
        ValidateRequiredCycleCodes();
        ApplyAccountRules();
        StampTimestamps();
        int written = base.SaveChanges(acceptAllChangesOnSuccess);
        CaptureConfirmedWrite();
        return written;
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (Database.IsNpgsql() && _snapshotAccessor is not null)
        {
            if (Database.CurrentTransaction is not null)
            {
                await ClosedYearBackstop.ThrowIfBlockedWithAdvisoryLockAsync(
                    this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
                return await CompleteSaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            }

            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx =
                await Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await ClosedYearBackstop.ThrowIfBlockedWithAdvisoryLockAsync(
                this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
            int written = await CompleteSaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return written;
        }

        await ClosedYearBackstop.ThrowIfBlockedAsync(this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
        return await CompleteSaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> CompleteSaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        await RulePolicyWriteGuard.ThrowIfBlockedAsync(this, _snapshotAccessor, _clock, cancellationToken).ConfigureAwait(false);
        PublishedRuleRowGuard.ThrowIfBlocked(this);
        Issuance.CalculationIssuanceGuard.ThrowIfBlocked(this);
        Councils.ClassCouncilDecisionGuard.ThrowIfBlocked(this);
        ValidateRequiredCycleCodes();
        ApplyAccountRules();
        StampTimestamps();
        int written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        CaptureConfirmedWrite();
        return written;
    }

    private void ValidateRequiredCycleCodes()
    {
        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (entry.Entity is Absence or AbsenceDay or ClassSessionStatus)
            {
                string? cycleCode = ((ICycleScoped)entry.Entity).CycleCode;
                if (string.IsNullOrWhiteSpace(cycleCode))
                {
                    throw new BusinessRuleException(
                        "السلك التعليمي مطلوب لهذا السجل.",
                        AuthorizationErrorCodes.CycleRequired);
                }
            }
        }
    }

    /// <summary>
    /// Account invariants that hold for every writer, not only the administration
    /// service: an account always carries one of the four stored roles, and an
    /// account saved without a display name shows its username. The database check
    /// constraint is the last line of defence for raw copies; this gives a clear error.
    /// </summary>
    private void ApplyAccountRules()
    {
        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.Entity is not UserAccount account
                || entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            if (Roles.Normalize(account.Role) is not { } canonical)
            {
                throw new BusinessRuleException("الدور غير صالح. اختر أحد الأدوار الأربعة.", "INVALID_ROLE");
            }

            account.Role = canonical;
            if (string.IsNullOrWhiteSpace(account.FullName))
            {
                account.FullName = account.Name.Trim();
            }
        }
    }

    private void CaptureConfirmedWrite()
    {
        if (ConfirmedCorrection.Current is { } confirmation)
        {
            ConfirmedWrites.Add(confirmation);
        }
    }

    internal void RequireValidCorrections()
    {
        foreach (ICorrectionPlan plan in CorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (ConfirmedCorrection confirmation in ConfirmedWrites)
        {
            confirmation.RequireValid();
        }

        ConfirmedCorrection.Current?.RequireValid();
    }

    /// <summary>
    /// UTC "now" from the same clock that stamps created_at/updated_at, so rows
    /// written alongside an auditable entity (e.g. rule_change_log) share its time source.
    /// </summary>
    public DateTime UtcNow
    {
        get
        {
            DateTime raw = _clock.GetUtcNow().UtcDateTime;
            return new DateTime(raw.Ticks - (raw.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
        }
    }

    private void StampTimestamps()
    {
        DateTime now = UtcNow;
        foreach (EntityEntry<AuditableEntity> entry in ChangeTracker.Entries<AuditableEntity>())
        {
            if (StudentFileCorrectionPlan.Current?.SuppressContextTimestampStamp(this, entry) == true)
            {
                continue;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    if (!RuleCloneRows.Contains(entry.Entity))
                    {
                        entry.Entity.CreatedAt = now;
                        entry.Entity.UpdatedAt = now;
                    }
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdatedAt = now;
                    break;
                case EntityState.Unchanged:
                case EntityState.Detached:
                case EntityState.Deleted:
                default:
                    break;
            }
        }

        StampPropertyNamedTimestamps(now);
    }

    /// <summary>
    /// Stamps CreatedAt/UpdatedAt on entities that carry those columns without
    /// inheriting <see cref="AuditableEntity"/> (Absence, CorrespondenceLetter,
    /// whose legacy long keys predate the int-key base). Runs even when the audit
    /// interceptor is absent (design-time, bare contexts). CreatedAt is only filled
    /// when still default so importer backfill of legacy timestamps survives.
    /// </summary>
    private void StampPropertyNamedTimestamps(DateTime now)
    {
        foreach (EntityEntry entry in ChangeTracker.Entries())
        {
            if (entry.Entity is AuditableEntity)
            {
                continue;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    SetTimestampIfDefault(entry, nameof(AuditableEntity.CreatedAt), now);
                    SetTimestampIfDefault(entry, nameof(AuditableEntity.UpdatedAt), now);
                    break;
                case EntityState.Modified:
                    SetTimestampIfPresent(entry, nameof(AuditableEntity.UpdatedAt), ResolveUpdateStamp(entry, now));
                    break;
                case EntityState.Unchanged:
                case EntityState.Detached:
                case EntityState.Deleted:
                default:
                    break;
            }
        }
    }

    private static void SetTimestampIfDefault(EntityEntry entry, string name, DateTime now)
    {
        if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTime)
            && entry.Property(name).CurrentValue is DateTime current
            && current == default)
        {
            entry.Property(name).CurrentValue = now;
        }
    }

    private static void SetTimestampIfPresent(EntityEntry entry, string name, DateTime now)
    {
        if (entry.Metadata.FindProperty(name)?.ClrType == typeof(DateTime))
        {
            entry.Property(name).CurrentValue = now;
        }
    }

    internal static DateTime ResolveUpdateStamp(EntityEntry entry, DateTime now)
    {
        // Grade revisions must advance even when two writes share a millisecond or
        // the clock moves backwards. Both the context and audit interceptor stamp updates.
        if (entry.Entity is GradeRecord
            && entry.Property(nameof(GradeRecord.UpdatedAt)).OriginalValue is DateTime previous
            && previous >= now)
        {
            return previous.AddMilliseconds(1);
        }

        return now;
    }
}
