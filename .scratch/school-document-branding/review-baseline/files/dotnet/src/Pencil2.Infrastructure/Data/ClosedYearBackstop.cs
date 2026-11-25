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
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;

namespace Pencil2.Infrastructure.Data;

/// <summary>
/// SaveChanges backstop refusing ordinary writes outside the current school year
/// and writes to closed current years.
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
/// <item><c>AuditLogEntry</c> (the <c>audit_log</c> table and the retention purge): audit
/// rows carry no <c>SchoolYear</c> property, so the backstop never inspects them; the
/// retention purge only deletes those rows.</item>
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

        List<EntityEntry> scoped = new();
        foreach (EntityEntry entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (ConfirmedCorrection.Current is { } correction
                && (entry.Entity is not AuditLogEntry
                    || correction.Operation.Name == RuleCorrection.Operation
                    || correction.Operation.Name == RulePackageCorrection.Operation
                    || FetMappingCorrection.IsMappingOperation(correction.Operation.Name)
                    || correction.Operation.Name == GradeCorrection.Operation
                    || correction.Operation.Name == GradeTeacherCorrection.Operation
                    || correction.Operation.Name == StudentMovementCorrection.Operation
                    || correction.Operation.Name == AbsenceCorrection.Operation
                    || correction.Operation.Name == StudentFileCorrection.Operation
                    || correction.Operation.Name == ProfileCorrection.Operation
                    || correction.Operation.Name == AffiliationCorrection.Operation
                    || correction.Operation.Name == AssignmentCorrection.Operation)
                && !IsConfirmedEffect(context, entry, correction))
            {
                throw new BusinessRuleException(
                    "يتجاوز التعديل نطاق التصحيح المؤكد.", AcademicWriteGuardErrorCodes.NonCurrentYear);
            }

            if (AllowlistedEntityTypes.Contains(entry.Entity.GetType()))
            {
                continue;
            }

            if (entry.Metadata.FindProperty("SchoolYear") is null && !IsRuleRow(entry))
            {
                continue;
            }

            scoped.Add(entry);
        }

        if (scoped.Count == 0)
        {
            return;
        }

        ISchoolYearCalendarSnapshot? snapshot = snapshotAccessor();
        if (snapshot is null)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason,
                AcademicWriteGuardErrorCodes.YearClosed);
        }

        foreach (EntityEntry entry in scoped)
        {
            foreach (string year in EntryYears(context, entry))
            {
                RequireCurrentYear(year, snapshot, clock ?? TimeProvider.System, entry);
            }
        }
    }

    private static bool IsRuleRow(EntityEntry entry) =>
        entry.Entity is CoefficientRule or ExamCountRule or SubjectWeightRule;

    private static IEnumerable<string> EntryYears(DbContext context, EntityEntry entry)
    {
        yield return IsRuleRow(entry) ? RuleYear(context, entry, current: true) : ReadYear(entry, current: true);
        if (entry.State == EntityState.Modified)
        {
            yield return IsRuleRow(entry) ? RuleYear(context, entry, current: false) : ReadYear(entry, current: false);
        }
    }

    private static string RuleYear(DbContext context, EntityEntry entry, bool current)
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
            ? context.Set<RuleSet>().IgnoreQueryFilters().AsNoTracking()
                .Where(set => set.Id == ruleSetId).Select(set => set.SchoolYear).SingleOrDefault() ?? string.Empty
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
        catch (ArgumentException)
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearRequiredReason, AcademicWriteGuardErrorCodes.InvalidSchoolYear);
        }

        string currentYear = SchoolYearCalendar.FromTimeProvider(clock);
        if (year != currentYear)
        {
            if (string.CompareOrdinal(year, currentYear) < 0
                && ConfirmedCorrection.Current is { } correction
                && IsConfirmedEffect(entry.Context, entry, correction))
            {
                return;
            }

            if (snapshot.IsClosed(year))
            {
                throw new BusinessRuleException(
                    AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);
            }

            throw new BusinessRuleException(
                "لا يسمح بتعديل سنة غير السنة الدراسية الحالية دون تصحيح مصرح به.",
                AcademicWriteGuardErrorCodes.NonCurrentYear);
        }

        if (snapshot.IsClosed(year))
        {
            throw new BusinessRuleException(
                AcademicWriteGuard.DefaultYearClosedReason, AcademicWriteGuardErrorCodes.YearClosed);
        }
    }

    private static string ReadYear(EntityEntry entry, bool current)
    {
        PropertyEntry property = entry.Property("SchoolYear");
        object? value = current ? property.CurrentValue : property.OriginalValue;
        return value as string ?? string.Empty;
    }
}
