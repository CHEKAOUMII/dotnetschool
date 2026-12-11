using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Absences;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Profile;
using Pencil2.Application.Teachers;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// SaveChanges backstop for closed and non-current school years.
/// Runs inside the <see cref="Pencil2DbContext"/> save overrides, before timestamps are
/// stamped, so service-guard bypasses (direct repository writes, Visual Studio refactors
/// that drop a guard call) still fail closed. This is a
/// defense-in-depth backstop, not a security boundary: in-process callers can construct
/// a context without a snapshot accessor and skip the check.
/// </summary>
/// <remarks>
/// Explicit allowlist, each entry with its reason:
/// <list type="bullet">
/// <item><c>SchoolYearRow</c> (the <c>school_years</c> table itself): close, reopen,
/// date, and expiry writes must land even when the year they describe is closed.</item>
/// <item><c>AuditLogEntry</c> (the <c>audit_log</c> table and the retention purge):
/// ordinary, non-correction audit rows carry no <c>SchoolYear</c> property and are
/// not inspected by the year check. During a confirmed correction, every audit-row
/// write fails closed unless an explicit correction plan authorizes it or pass 2 of
/// <see cref="AuditSaveChangesInterceptor"/> owns it.</item>
/// <item>First-run setup: creates users, identity, and settings rows, none of which
/// carries a <c>SchoolYear</c> property.</item>
/// <item>Restore: swaps the database file on disk (<c>EncryptedBackupService</c>) and
/// never goes through <c>SaveChanges</c>.</item>
/// <item>The Electron database importer uses direct ADO.NET and does not pass
/// through this backstop; its authorization must be enforced at its own boundary.</item>
/// <item>Import-attempt metadata (<c>import_batches</c>): a batch records which
/// school year a request touched, including an attempt that the academic guard
/// refused. It carries no academic data, and the corresponding data writes are
/// still checked against the closed year in the same save.</item>
/// </list>
/// </remarks>
public static class ClosedYearBackstop
{
    /// <summary>
    /// Year-scoped entity types the backstop never inspects. Every other entity with a
    /// <c>SchoolYear</c> property, and indirect rule rows, are checked.
    /// </summary>
    public static IReadOnlySet<Type> AllowlistedEntityTypes { get; } = new HashSet<Type>
    {
        typeof(SchoolYearRow),
        typeof(ImportBatch),
    };

    /// <summary>
    /// Throws when the pending save writes an unauthorized school year.
    /// A missing accessor means the backstop is not installed (tests, design-time) and
    /// skips the check; an installed accessor returning no snapshot fails closed.
    /// </summary>
    public static void ThrowIfBlocked(
        DbContext context, Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (snapshotAccessor is null)
        {
            return;
        }

        List<EntityEntry> scoped = CollectScopedEntries(context);
        if (scoped.Count == 0)
        {
            return;
        }

        ISchoolYearCalendarSnapshot snapshot = RequireSnapshot(snapshotAccessor);
        EnforceScopedEntries(
            context,
            scoped,
            snapshot,
            clock ?? TimeProvider.System,
            ruleSetId => QueryRuleYear(context, ruleSetId));
    }

    /// <summary>
    /// Asynchronous counterpart to <see cref="ThrowIfBlocked"/> that resolves untracked
    /// <see cref="RuleSet"/> years without blocking synchronous database queries.
    /// </summary>
    public static async Task ThrowIfBlockedAsync(
        DbContext context,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (snapshotAccessor is null)
        {
            return;
        }

        List<EntityEntry> scoped = CollectScopedEntries(context);
        if (scoped.Count == 0)
        {
            return;
        }

        Dictionary<int, string> dbRuleYears = await LoadUntrackedRuleYearsAsync(context, scoped, ct).ConfigureAwait(false);
        ISchoolYearCalendarSnapshot snapshot = RequireSnapshot(snapshotAccessor);
        EnforceScopedEntries(
            context,
            scoped,
            snapshot,
            clock ?? TimeProvider.System,
            ruleSetId => dbRuleYears.GetValueOrDefault(ruleSetId, string.Empty));
    }

    /// <summary>
    /// PostgreSQL save-path entry point: collects the pending tracked school years, acquires
    /// shared transaction-scoped advisory locks + <c>FOR SHARE</c> row locks on <c>school_years</c>,
    /// and validates against the live post-lock database state.
    /// </summary>
    public static async Task ThrowIfBlockedWithAdvisoryLockAsync(
        Pencil2DbContext context,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (snapshotAccessor is null)
        {
            return;
        }

        List<EntityEntry> scoped = CollectScopedEntries(context);
        if (scoped.Count == 0)
        {
            return;
        }

        Dictionary<int, string> dbRuleYears = await LoadUntrackedRuleYearsAsync(context, scoped, ct).ConfigureAwait(false);
        HashSet<string> affectedYears = new(StringComparer.Ordinal);
        foreach (EntityEntry entry in scoped)
        {
            foreach (string year in EntryYears(context, entry, ruleSetId => dbRuleYears.GetValueOrDefault(ruleSetId, string.Empty)))
            {
                if (!string.IsNullOrWhiteSpace(year))
                {
                    affectedYears.Add(year.Trim());
                }
            }
        }

        if (affectedYears.Count == 0)
        {
            ISchoolYearCalendarSnapshot snapshot = RequireSnapshot(snapshotAccessor);
            EnforceScopedEntries(
                context,
                scoped,
                snapshot,
                clock ?? TimeProvider.System,
                ruleSetId => dbRuleYears.GetValueOrDefault(ruleSetId, string.Empty));
            return;
        }

        await EnforceWithAdvisoryLockAsync(
            context,
            affectedYears,
            snapshotAccessor,
            clock ?? TimeProvider.System,
            ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Acquires transaction-scoped shared advisory locks for <paramref name="affectedYears"/>
    /// in deterministic sorted order and re-reads <c>school_years</c> with <c>FOR SHARE</c>
    /// on PostgreSQL so both <c>READ COMMITTED</c> (via EvalPlanQual) and <c>SERIALIZABLE</c>
    /// (via <c>40001</c> conflict detection) never pass on a stale pre-lock snapshot.
    /// </summary>
    public static async Task EnforceWithAdvisoryLockAsync(
        Pencil2DbContext context,
        IEnumerable<string> affectedYears,
        Func<ISchoolYearCalendarSnapshot?>? snapshotAccessor,
        TimeProvider clock,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(affectedYears);
        ArgumentNullException.ThrowIfNull(clock);

        if (snapshotAccessor is null)
        {
            return;
        }

        List<string> normalizedYears = NormalizeAndSortYears(affectedYears);
        if (normalizedYears.Count == 0)
        {
            return;
        }

        ISchoolYearCalendarSnapshot cachedSnapshot = RequireSnapshot(snapshotAccessor);

        foreach (string year in normalizedYears)
        {
            await PostgresAdvisoryLocks.AcquireSharedYearLockAsync(context, year, ct).ConfigureAwait(false);
        }

        string[] yearFilter = [.. normalizedYears];
        List<SchoolYearRow> dbRows;
        if (context.Database.IsNpgsql())
        {
            // FOR SHARE forces PostgreSQL to either re-evaluate the latest committed row
            // (under READ COMMITTED) or abort with 40001 if a concurrent close modified the row
            // after a SERIALIZABLE/REPEATABLE READ snapshot was taken.
            dbRows = await context.SchoolYears
                .FromSqlInterpolated($"SELECT * FROM school_years WHERE school_year = ANY({yearFilter}) FOR SHARE")
                .AsNoTracking()
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }
        else
        {
            dbRows = await context.SchoolYears
                .AsNoTracking()
                .Where(row => yearFilter.Contains(row.SchoolYear))
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }

        ISchoolYearCalendarSnapshot authoritativeSnapshot =
            new PostLockCalendarSnapshot(dbRows, cachedSnapshot, clock, context.Database.IsNpgsql());

        List<EntityEntry> scoped = CollectScopedEntries(context);
        if (scoped.Count > 0)
        {
            Dictionary<int, string> dbRuleYears = await LoadUntrackedRuleYearsAsync(context, scoped, ct).ConfigureAwait(false);
            EnforceScopedEntries(
                context,
                scoped,
                authoritativeSnapshot,
                clock,
                ruleSetId => dbRuleYears.GetValueOrDefault(ruleSetId, string.Empty));
        }

        foreach (string year in normalizedYears)
        {
            RequireYearWritableOrAuthorized(year, authoritativeSnapshot, clock);
        }
    }

    private static List<EntityEntry> CollectScopedEntries(DbContext context)
    {
        List<EntityEntry> scoped = new();
        foreach (EntityEntry entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (ConfirmedCorrection.Current is { } correction
                && !IsConfirmedEffect(context, entry, correction))
            {
                throw new BusinessRuleException(
                    "يتجاوز التعديل نطاق التصحيح المؤكد.", AcademicWriteGuardErrorCodes.NonCurrentYear);
            }

            if (AllowlistedEntityTypes.Contains(entry.Entity.GetType()))
            {
                continue;
            }

            if (entry.Metadata.FindProperty("SchoolYear") is null && !IsRuleRow(entry) && !DependentAcademicScope.HasOwner(entry.Entity))
            {
                continue;
            }

            scoped.Add(entry);
        }

        return scoped;
    }

    private static ISchoolYearCalendarSnapshot RequireSnapshot(Func<ISchoolYearCalendarSnapshot?> snapshotAccessor) =>
        snapshotAccessor() ?? throw new BusinessRuleException(
            AcademicWriteGuard.DefaultYearClosedReason,
            AcademicWriteGuardErrorCodes.YearClosed);

    private static void EnforceScopedEntries(
        DbContext context,
        List<EntityEntry> scoped,
        ISchoolYearCalendarSnapshot snapshot,
        TimeProvider clock,
        Func<int, string> resolveDbRuleYear)
    {
        if (ConfirmedCorrection.Current is null
            && context is Pencil2DbContext pencilDb
            && !string.IsNullOrWhiteSpace(pencilDb.SeedProvisioningYear)
            && IsAllowedInitialSeedProvisioning(pencilDb, scoped, pencilDb.SeedProvisioningYear, resolveDbRuleYear))
        {
            return;
        }

        foreach (EntityEntry entry in scoped)
        {
            foreach (string year in EntryYears(context, entry, resolveDbRuleYear))
            {
                RequireCurrentYear(year, snapshot, clock, entry);
            }
        }
    }

    private static List<string> NormalizeAndSortYears(IEnumerable<string> affectedYears)
    {
        List<string> normalized = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string rawYear in affectedYears)
        {
            string validated;
            try
            {
                validated = SchoolYearCalendar.ValidateSchoolYear(rawYear);
            }
            catch (ArgumentException ex)
            {
                throw new BusinessRuleException(
                    AcademicWriteGuard.DefaultYearRequiredReason,
                    AcademicWriteGuardErrorCodes.InvalidSchoolYear,
                    ex);
            }

            if (seen.Add(validated))
            {
                normalized.Add(validated);
            }
        }

        normalized.Sort(StringComparer.Ordinal);
        return normalized;
    }

    private static async Task<Dictionary<int, string>> LoadUntrackedRuleYearsAsync(
        DbContext context, List<EntityEntry> scoped, CancellationToken ct)
    {
        HashSet<int> missingIds = new();
        foreach (EntityEntry entry in scoped)
        {
            if (!IsRuleRow(entry))
            {
                continue;
            }

            CollectMissingRuleSetId(context, entry, current: true, missingIds);
            if (entry.State == EntityState.Modified)
            {
                CollectMissingRuleSetId(context, entry, current: false, missingIds);
            }
        }

        if (missingIds.Count == 0)
        {
            return new Dictionary<int, string>();
        }

        int[] ids = [.. missingIds];
        return await context.Set<RuleSet>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(set => ids.Contains(set.Id))
            .ToDictionaryAsync(set => set.Id, set => set.SchoolYear, ct)
            .ConfigureAwait(false);
    }

    private static void CollectMissingRuleSetId(
        DbContext context, EntityEntry entry, bool current, HashSet<int> missingIds)
    {
        PropertyEntry property = entry.Property("RuleSetId");
        object? id = current ? property.CurrentValue : property.OriginalValue;
        if (id is not int ruleSetId)
        {
            return;
        }

        bool tracked = context.ChangeTracker.Entries<RuleSet>()
            .Any(candidate => Equals(candidate.Property(nameof(RuleSet.Id)).CurrentValue, id));
        if (!tracked)
        {
            missingIds.Add(ruleSetId);
        }
    }

    private static string QueryRuleYear(DbContext context, int ruleSetId) =>
        context.Set<RuleSet>().IgnoreQueryFilters().AsNoTracking()
            .Where(set => set.Id == ruleSetId).Select(set => set.SchoolYear).SingleOrDefault() ?? string.Empty;

    private static bool IsAllowedInitialSeedProvisioning(
        Pencil2DbContext db, List<EntityEntry> scoped, string seedYear, Func<int, string> resolveDbRuleYear)
    {
        foreach (EntityEntry entry in scoped)
        {
            switch (entry.Entity)
            {
                case RuleSet set:
                    if (!string.Equals(set.SchoolYear, seedYear, StringComparison.Ordinal)
                        || set.SeedVersion is null
                        || !string.Equals(set.CreatedBy, "system", StringComparison.Ordinal))
                    {
                        return false;
                    }

                    bool isInitialDraft = entry.State == EntityState.Added
                        && string.Equals(set.Status, "draft", StringComparison.Ordinal);
                    bool isInitialPublish = entry.State == EntityState.Modified
                        && string.Equals((string?)entry.Property(nameof(RuleSet.SchoolYear)).OriginalValue, seedYear, StringComparison.Ordinal)
                        && string.Equals((string?)entry.Property(nameof(RuleSet.Status)).OriginalValue, "draft", StringComparison.Ordinal)
                        && string.Equals(set.Status, RuleSetStatuses.Active, StringComparison.Ordinal);
                    if (!isInitialDraft && !isInitialPublish)
                    {
                        return false;
                    }
                    break;

                case CoefficientRule coeff:
                    if (entry.State != EntityState.Added
                        || coeff.Source != RuleSource.Official
                        || !string.Equals(RuleYear(db, entry, current: true, resolveDbRuleYear), seedYear, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    break;

                case ExamCountRule count:
                    if (entry.State != EntityState.Added
                        || count.Source != RuleSource.Official
                        || !string.Equals(RuleYear(db, entry, current: true, resolveDbRuleYear), seedYear, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    break;

                case SubjectWeightRule weight:
                    if (entry.State != EntityState.Added
                        || weight.Source != RuleSource.Official
                        || !string.Equals(RuleYear(db, entry, current: true, resolveDbRuleYear), seedYear, StringComparison.Ordinal))
                    {
                        return false;
                    }
                    break;

                default:
                    return false;
            }
        }

        return true;
    }

    private static bool IsRuleRow(EntityEntry entry) =>
        entry.Entity is CoefficientRule or ExamCountRule or SubjectWeightRule;

    private static IEnumerable<string> EntryYears(
        DbContext context, EntityEntry entry, Func<int, string> resolveDbRuleYear)
    {
        if (DependentAcademicScope.HasOwner(entry.Entity))
        {
            yield return DependentAcademicScope.OwnerYear(context, entry, entry.State != EntityState.Deleted) ?? string.Empty;
            if (entry.State == EntityState.Modified)
            {
                yield return DependentAcademicScope.OwnerYear(context, entry, current: false) ?? string.Empty;
            }

            yield break;
        }

        yield return IsRuleRow(entry)
            ? RuleYear(context, entry, current: true, resolveDbRuleYear)
            : ReadYear(entry, current: true);
        if (entry.State == EntityState.Modified)
        {
            yield return IsRuleRow(entry)
                ? RuleYear(context, entry, current: false, resolveDbRuleYear)
                : ReadYear(entry, current: false);
        }
    }

    private static string RuleYear(
        DbContext context, EntityEntry entry, bool current, Func<int, string> resolveDbRuleYear)
    {
        PropertyEntry property = entry.Property("RuleSetId");
        object? id = current ? property.CurrentValue : property.OriginalValue;
        EntityEntry<RuleSet>? tracked = context.ChangeTracker.Entries<RuleSet>()
            .FirstOrDefault(candidate => Equals(candidate.Property(nameof(RuleSet.Id)).CurrentValue, id));
        if (tracked is not null)
        {
            return current ? tracked.Entity.SchoolYear : (string?)tracked.Property(nameof(RuleSet.SchoolYear)).OriginalValue ?? string.Empty;
        }

        return id is int ruleSetId
            ? resolveDbRuleYear(ruleSetId)
            : string.Empty;
    }

    private static bool IsConfirmedEffect(DbContext context, EntityEntry entry, ConfirmedCorrection correction)
    {
        correction.RequireValid();
        CorrectionOperation operation = correction.Operation;
        if (operation.Name == RuleCorrection.Operation)
        {
            return RuleCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == RulePackageCorrection.Operation)
        {
            return RulePackageCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == Pencil2.Application.Teachers.TeacherCorrection.Operation)
        {
            return TeacherCorrectionEffects.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == GradeCorrection.Operation)
        {
            return GradeCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == GradeTeacherCorrection.Operation)
        {
            return GradeTeacherCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == StudentMovementCorrection.Operation)
        {
            return StudentMovementCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == AbsenceCorrection.Operation)
        {
            return AbsenceCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == StudentFileCorrection.Operation)
        {
            return StudentFileCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == ProfileCorrection.Operation)
        {
            return ProfileCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == AffiliationCorrection.Operation)
        {
            return AffiliationCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name == AssignmentCorrection.Operation)
        {
            return AssignmentCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (FetMappingCorrection.IsMappingOperation(operation.Name))
        {
            return FetMappingCorrectionPlan.IsConfirmed(context, entry, correction);
        }

        if (operation.Name != StudentCommandService.CorrectStudentOperation
            || operation.Capability != Capability.StudentsWrite
            || operation.Target.EntityType != nameof(Student))
        {
            return false;
        }

        if (entry.Entity is AuditLogEntry)
        {
            return AuditSaveChangesInterceptor.IsOwnedPassTwoAudit(context, entry, correction);
        }

        if (entry.Entity is Student student && entry.State == EntityState.Modified)
        {
            return student.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == operation.Target.EntityId
                && student.SchoolYear == operation.SchoolYear && student.CycleCode == operation.CycleCode
                && Equals(entry.Property(nameof(Student.SchoolYear)).OriginalValue, student.SchoolYear)
                && Equals(entry.Property(nameof(Student.CycleCode)).OriginalValue, student.CycleCode)
                && (operation.Target.SectionSpecified
                    ? (string.IsNullOrWhiteSpace(student.Section) ? null : student.Section.Trim()) == operation.Target.RelatedSection
                    : Equals(entry.Property(nameof(Student.Section)).OriginalValue, student.Section));
        }

        if (entry.Entity is Section section && operation.Target.RelatedSection is string sectionCode)
        {
            return section.SectionCode == sectionCode && section.SchoolYear == operation.SchoolYear
                && section.CycleCode == operation.CycleCode
                && (entry.State == EntityState.Added || IsRestore(entry, nameof(Section.IsActive)));
        }

        if (entry.Entity is EducationLevel level && operation.Target.RelatedSection is string requestedSection)
        {
            bool isRelated = context.ChangeTracker.Entries<Section>().Any(candidate =>
                candidate.State == EntityState.Added && candidate.Entity.SectionCode == requestedSection
                && candidate.Entity.SchoolYear == operation.SchoolYear
                && candidate.Entity.CycleCode == operation.CycleCode
                && candidate.Entity.LevelCode == level.LevelCode);
            return isRelated && level.CycleCode == operation.CycleCode
                && (entry.State == EntityState.Added || IsRestore(entry));
        }

        return false;
    }

    private static bool IsRestore(EntityEntry entry, string? additionalProperty = null) =>
        entry.State == EntityState.Modified
        && entry.Property("DeletedAt").OriginalValue is not null
        && entry.Property("DeletedAt").CurrentValue is null
        && (additionalProperty is null || Equals(entry.Property(additionalProperty).CurrentValue, true))
        && entry.Properties.Where(property => property.IsModified).All(property =>
            property.Metadata.Name == "DeletedAt" || property.Metadata.Name == "UpdatedAt"
            || property.Metadata.Name == additionalProperty);

    private static void RequireCurrentYear(
        string year, ISchoolYearCalendarSnapshot snapshot, TimeProvider clock, EntityEntry entry)
    {
        try
        {
            year = SchoolYearCalendar.ValidateSchoolYear(year);
        }
        catch (ArgumentException ex)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearRequiredReason, AcademicWriteGuardErrorCodes.InvalidSchoolYear, ex);
        }

        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        if (year != currentYear)
        {
            if (string.CompareOrdinal(year, currentYear) < 0
                && ((ConfirmedCorrection.Current is { } correction
                    && IsConfirmedEffect(entry.Context, entry, correction))
                    || (IsRosterOrGradeWrite(entry)
                        && snapshot.GetState(year, clock.GetLocalNow()) == SchoolYearState.Reopened)))
            {
                return;
            }

            ThrowClosedOrNonCurrent(year, snapshot);
        }

        if (snapshot.IsClosed(year))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);
        }
    }

    private static void RequireYearWritableOrAuthorized(
        string year, ISchoolYearCalendarSnapshot snapshot, TimeProvider clock)
    {
        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        if (year != currentYear)
        {
            if (string.CompareOrdinal(year, currentYear) < 0)
            {
                if (ConfirmedCorrection.Current is { } correction)
                {
                    correction.RequireValid();
                    if (string.Equals(correction.Operation.SchoolYear, year, StringComparison.Ordinal))
                    {
                        return;
                    }
                }

                if (snapshot.GetState(year, clock.GetLocalNow()) == SchoolYearState.Reopened)
                {
                    return;
                }
            }

            ThrowClosedOrNonCurrent(year, snapshot);
        }

        if (snapshot.IsClosed(year))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);
        }
    }

    private static void ThrowClosedOrNonCurrent(string year, ISchoolYearCalendarSnapshot snapshot)
    {
        if (snapshot.IsClosed(year))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);
        }

        throw new BusinessRuleException(
            "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.",
            AcademicWriteGuardErrorCodes.NonCurrentYear);
    }

    private static SchoolYearCalendar MapToCalendar(SchoolYearRow row) =>
        new(
            SchoolYear: row.SchoolYear,
            StartDate: row.StartDate,
            EndDate: row.EndDate,
            ClosedAt: row.ClosedAt,
            ReopenedByUserId: row.ReopenedByUserId,
            ReopenedAt: row.ReopenedAt,
            ReopenUntil: row.ReopenUntil,
            ReopenReason: row.ReopenReason,
            Id: row.Id,
            PersistedState: row.State);

    private static bool IsRosterOrGradeWrite(EntityEntry entry)
    {
        if (entry.State is not (EntityState.Added or EntityState.Modified))
        {
            return false;
        }

        return entry.Entity switch
        {
            Student student => student.DeletedAt is null,
            GradeRecord grade => grade.DeletedAt is null,
            Section section => section.DeletedAt is null,
            GradeImportBatch batch => batch.UndoneAt is null,
            _ => false,
        };
    }

    private static string ReadYear(EntityEntry entry, bool current)
    {
        PropertyEntry property = entry.Property("SchoolYear");
        object? value = current ? property.CurrentValue : property.OriginalValue;
        return value as string ?? string.Empty;
    }

    private sealed class PostLockCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        private readonly ISchoolYearCalendarSnapshot _fallbackSnapshot;
        private readonly SchoolYearCalendarSnapshot _dbSnapshot;
        private readonly HashSet<string> _dbYears;
        private readonly bool _dbAuthoritativeWhenMissing;
        private readonly IReadOnlyList<SchoolYearCalendar> _mergedYears;

        public PostLockCalendarSnapshot(
            IReadOnlyCollection<SchoolYearRow> dbRows,
            ISchoolYearCalendarSnapshot fallbackSnapshot,
            TimeProvider clock,
            bool dbAuthoritativeWhenMissing)
        {
            _fallbackSnapshot = fallbackSnapshot;
            _dbAuthoritativeWhenMissing = dbAuthoritativeWhenMissing;
            _dbYears = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            List<SchoolYearCalendar> dbCalendars = new(dbRows.Count);
            Dictionary<string, SchoolYearCalendar> byYear = new(StringComparer.OrdinalIgnoreCase);
            foreach (SchoolYearRow row in dbRows)
            {
                SchoolYearCalendar mapped = MapToCalendar(row);
                _dbYears.Add(row.SchoolYear);
                dbCalendars.Add(mapped);
                byYear[row.SchoolYear] = mapped;
            }

            _dbSnapshot = new SchoolYearCalendarSnapshot(dbCalendars, clock);

            List<SchoolYearCalendar> merged = new(dbCalendars);
            if (!dbAuthoritativeWhenMissing)
            {
                foreach (SchoolYearCalendar existing in fallbackSnapshot.Years)
                {
                    if (!byYear.ContainsKey(existing.SchoolYear))
                    {
                        merged.Add(existing);
                    }
                }
            }

            _mergedYears = merged;
        }

        public IReadOnlyList<SchoolYearCalendar> Years => _mergedYears;

        public SchoolYearCalendar? FindYear(string schoolYear) =>
            UseDb(schoolYear) ? _dbSnapshot.FindYear(schoolYear) : _fallbackSnapshot.FindYear(schoolYear);

        public SchoolYearState GetState(string schoolYear, DateTimeOffset? now = null) =>
            UseDb(schoolYear) ? _dbSnapshot.GetState(schoolYear, now) : _fallbackSnapshot.GetState(schoolYear, now);

        public bool IsWritable(string schoolYear, DateTimeOffset? now = null) =>
            UseDb(schoolYear) ? _dbSnapshot.IsWritable(schoolYear, now) : _fallbackSnapshot.IsWritable(schoolYear, now);

        public bool IsClosed(string schoolYear) =>
            UseDb(schoolYear) ? _dbSnapshot.IsClosed(schoolYear) : _fallbackSnapshot.IsClosed(schoolYear);

        public string ResolveDefaultYear(string? storedYear, DateTimeOffset? now = null, string? fallbackYear = null) =>
            _dbAuthoritativeWhenMissing
                ? _dbSnapshot.ResolveDefaultYear(storedYear, now, fallbackYear)
                : _fallbackSnapshot.ResolveDefaultYear(storedYear, now, fallbackYear);

        private bool UseDb(string schoolYear) =>
            (!string.IsNullOrWhiteSpace(schoolYear) && _dbYears.Contains(schoolYear.Trim()))
            || _dbAuthoritativeWhenMissing;
    }
}
