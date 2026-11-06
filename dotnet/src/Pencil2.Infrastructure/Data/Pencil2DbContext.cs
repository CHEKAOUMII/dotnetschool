// F7: application DbContext (partial — each module package adds its DbSets +
// entity configurations in its own partial file and extends ConfigureModuleEntities).
// - All DateTime mapped to ISO-8601 UTC TEXT via ConfigureConventions.
// - Global soft-delete filters via ModelBuilderExtensions.
// - CreatedAt/UpdatedAt stamped here via TimeProvider; audit rows via AuditSaveChangesInterceptor.
// - Connection pragmas (WAL, FK, busy_timeout) applied by SqlitePragmaInterceptor on every open.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Infrastructure.Data;

public partial class Pencil2DbContext : DbContext
{
    private readonly TimeProvider _clock;
    private readonly Func<ISchoolYearCalendarSnapshot?>? _snapshotAccessor;
    internal HashSet<AuditableEntity> RuleCloneRows { get; } = new();
    internal HashSet<ConfirmedCorrection> ConfirmedWrites { get; } = new();
    internal List<FetMappingCorrectionPlan> FetMappingCorrectionPlans { get; } = new();
    internal List<ProfileCorrectionPlan> ProfileCorrectionPlans { get; } = new();
    internal List<AffiliationCorrectionPlan> AffiliationCorrectionPlans { get; } = new();
    internal List<AssignmentCorrectionPlan> AssignmentCorrectionPlans { get; } = new();
    internal List<StudentFileCorrectionPlan> StudentFileCorrectionPlans { get; } = new();
    internal List<GradeTeacherCorrectionPlan> GradeTeacherCorrectionPlans { get; } = new();
    internal List<StudentMovementCorrectionPlan> StudentMovementCorrectionPlans { get; } = new();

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
    }

    /// <summary>Module packages implement this in their own partial to register entities.</summary>
    static partial void ConfigureModuleEntities(ModelBuilder modelBuilder);

    public override int SaveChanges() => SaveChanges(acceptAllChangesOnSuccess: true);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ClosedYearBackstop.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        RulePolicyWriteGuard.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        PublishedRuleRowGuard.ThrowIfBlocked(this);
        Issuance.CalculationIssuanceGuard.ThrowIfBlocked(this);
        StampTimestamps();
        int written = base.SaveChanges(acceptAllChangesOnSuccess);
        CaptureConfirmedWrite();
        return written;
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
        SaveChangesAsync(acceptAllChangesOnSuccess: true, cancellationToken);

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ClosedYearBackstop.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        RulePolicyWriteGuard.ThrowIfBlocked(this, _snapshotAccessor, _clock);
        PublishedRuleRowGuard.ThrowIfBlocked(this);
        Issuance.CalculationIssuanceGuard.ThrowIfBlocked(this);
        StampTimestamps();
        int written = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        CaptureConfirmedWrite();
        return written;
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
        foreach (FetMappingCorrectionPlan plan in FetMappingCorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (ProfileCorrectionPlan plan in ProfileCorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (AffiliationCorrectionPlan plan in AffiliationCorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (AssignmentCorrectionPlan plan in AssignmentCorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (StudentFileCorrectionPlan plan in StudentFileCorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (GradeTeacherCorrectionPlan plan in GradeTeacherCorrectionPlans)
        {
            plan.RequireFinalCommit();
        }

        foreach (StudentMovementCorrectionPlan plan in StudentMovementCorrectionPlans)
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
                    SetTimestampIfPresent(entry, nameof(AuditableEntity.UpdatedAt), now);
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
}
