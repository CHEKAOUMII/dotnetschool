using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Identity;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Step 5 core — reference initialization on an already-migrated school
/// database (spec §3.2 row 5): official lookup catalogs and stage rules via
/// the existing seeders, the calendar row for the planned school year, and
/// the document-identity values (school name, official code, year).
///
/// Fail-closed ordering: every conflict guard runs before the first write,
/// so a refusal leaves the database byte-identical:
/// <list type="number">
/// <item>a plan that does not validate never writes;</item>
/// <item>any school-owned academic row (see
/// <see cref="SchoolReferenceRules.ForeignDataTables"/>) refuses seeding —
/// the target is a new, empty school database, never an adopted one;</item>
/// <item>a document-identity key already holding a different name/code/year
/// refuses seeding (code/name corrections belong to the reviewed registry
/// flow, not to a silent overwrite);</item>
/// <item>a calendar row for a different year, a soft-deleted year row, or
/// diverging year dates refuses seeding.</item>
/// </list>
/// A resumed call finds its own partial output (references, the year row,
/// the same identity values, the active rule set) and completes without
/// duplicating anything: the lookup seeder and the rule provisioner are
/// insert-or-version-sync operations keyed by natural keys.
/// </summary>
public static class SchoolReferenceSeeder
{
    /// <summary>
    /// Seeds references for <paramref name="plan"/> on <paramref name="db"/>.
    /// The context must point at the planned school database with the schema
    /// applied (step 3) and the tenant identity fixed (step 4); the caller
    /// owns context creation and disposal. This method does not touch the
    /// registry, grants, users or files.
    /// </summary>
    public static async Task<SchoolReferenceStepResult> SeedAsync(
        Pencil2DbContext db,
        SchoolSetupPlan plan,
        TimeProvider? clock = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(plan);
        clock ??= TimeProvider.System;

        string year;
        try
        {
            List<string> planErrors = [.. plan.ValidateForSeeding(clock)];
            if (planErrors.Count > 0)
            {
                return SchoolReferenceStepResult.Failed(
                    schoolYear: string.Empty,
                    errors: planErrors.Select(static error => $"{SchoolSetupErrorCodes.PlanInvalid}: {error}").ToList());
            }

            year = plan.ResolveSchoolYear(clock);
        }
        catch (ArgumentException ex)
        {
            return SchoolReferenceStepResult.Failed(
                schoolYear: string.Empty,
                errors: [$"{SchoolSetupErrorCodes.PlanInvalid}: {ex.Message}"]);
        }

        SchoolYearCalendar calendar = SchoolYearCalendar.CreateDefault(year);
        Dictionary<string, string> plannedIdentity = new(StringComparer.Ordinal)
        {
            [SchoolIdentityKeys.SchoolCode] = (plan.SchoolOfficialCode ?? string.Empty).Trim(),
            [SchoolIdentityKeys.SchoolYear] = year,
        };
        if (!plan.DeferDocumentName)
        {
            plannedIdentity[SchoolIdentityKeys.SchoolName] = plan.SchoolName.Trim();
        }

        try
        {
            List<string> problems = [];

            // Guard 1: no school data may exist yet (foreign/adopted/late DB).
            Dictionary<string, long> foreignCounts = await ReadForeignDataCountsAsync(db, ct).ConfigureAwait(false);
            problems.AddRange(SchoolReferenceRules.ForeignDataProblems(foreignCounts));

            // Guard 2: document-identity values must not contradict the plan.
            string[] identityKeys = plannedIdentity.Keys.ToArray();
            List<SchoolIdentityRow> existingIdentity = await db.SchoolIdentity
                .AsNoTracking()
                .Where(row => identityKeys.Contains(row.Key))
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (SchoolIdentityRow row in existingIdentity)
            {
                if (plannedIdentity.TryGetValue(row.Key, out string? planned)
                    && !string.Equals(row.Value, planned, StringComparison.Ordinal))
                {
                    problems.Add($"{SchoolSetupErrorCodes.IdentityValueConflict}: school_identity '{row.Key}' already holds a different value; refusing to overwrite it during provisioning.");
                }
            }

            // Guard 3: the calendar must be empty, or hold exactly this year
            // with the standard dates (resume).
            List<SchoolYearRow> existingYears = await db.SchoolYears
                .IgnoreQueryFilters()
                .AsNoTracking()
                .ToListAsync(ct)
                .ConfigureAwait(false);
            SchoolYearRow? yearRow = null;
            foreach (SchoolYearRow row in existingYears)
            {
                if (!string.Equals(row.SchoolYear, year, StringComparison.Ordinal))
                {
                    problems.Add($"{SchoolSetupErrorCodes.IdentityValueConflict}: school_years already holds a different school year; refusing to seed a second calendar during provisioning.");
                }
                else if (row.DeletedAt.HasValue)
                {
                    problems.Add($"{SchoolSetupErrorCodes.IdentityValueConflict}: The planned school year row exists but is deleted; refusing to resurrect it automatically.");
                }
                else if (row.StartDate != calendar.StartDate || row.EndDate != calendar.EndDate)
                {
                    problems.Add($"{SchoolSetupErrorCodes.IdentityValueConflict}: The planned school year exists with different start/end dates; refusing to overwrite the calendar.");
                }
                else
                {
                    yearRow = row;
                }
            }

            if (problems.Count > 0)
            {
                return SchoolReferenceStepResult.Failed(year, problems);
            }

            // Official lookup catalogs (cycles, levels, subjects, streams).
            LookupSeedResult lookup = await LookupSeeder.SeedAsync(db, ct).ConfigureAwait(false);

            // Calendar row + document-identity values in one save. The year
            // row is inserted in the state it evaluates to at provisioning
            // time (active inside its dates, preparing before them).
            bool yearCreated = false;
            if (yearRow is null)
            {
                db.SchoolYears.Add(new SchoolYearRow
                {
                    SchoolYear = year,
                    StartDate = calendar.StartDate,
                    EndDate = calendar.EndDate,
                    State = SchoolYearStateEvaluator.EvaluateState(calendar, clock),
                });
                yearCreated = true;
            }

            Dictionary<string, SchoolIdentityRow> trackedIdentity = await db.SchoolIdentity
                .Where(row => identityKeys.Contains(row.Key))
                .ToDictionaryAsync(row => row.Key, ct)
                .ConfigureAwait(false);
            int identityWritten = 0;
            foreach ((string key, string value) in plannedIdentity)
            {
                if (trackedIdentity.ContainsKey(key))
                {
                    continue;
                }

                db.SchoolIdentity.Add(new SchoolIdentityRow { Key = key, Value = value });
                identityWritten++;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            // Official stage-rule set for the year (provisioner owns its
            // transaction and seed-version sync; resume is a no-op).
            RuleProvisionResult rules = await RuleProvisioner
                .EnsureYearAsync(db, year, RuleProvisionMode.CreateOrSync, ct)
                .ConfigureAwait(false);

            List<string> warnings = [];
            if (rules.SkipReason is not null)
            {
                warnings.Add($"Rule provisioner skipped sync ({rules.SkipReason}); the existing rule set for '{year}' was left untouched.");
            }

            return new SchoolReferenceStepResult(
                Succeeded: true,
                SchoolYear: year,
                YearCreated: yearCreated,
                IdentityValuesWritten: identityWritten,
                LookupInserted: lookup.Inserted,
                LookupUpdated: lookup.Updated,
                LookupSkipped: lookup.Skipped,
                RuleSetId: rules.RuleSetId,
                RuleSetCreated: rules.CreatedSet,
                RulesInserted: rules.Inserted,
                RulesUpdated: rules.Updated,
                RulesDeleted: rules.Deleted,
                RuleSeedVersion: rules.SeedVersion,
                ConfigStateInserted: null,
                ConfigStateVersion: null,
                Errors: [],
                Warnings: warnings);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (DbUpdateException ex)
        {
            return SchoolReferenceStepResult.Failed(
                year,
                [$"{SchoolSetupErrorCodes.DatabaseFailed}: Reference seeding failed ({Sanitize(ex)}); no partial result is claimed, safe to resume step 5."]);
        }
        catch (InvalidDataException ex)
        {
            // The embedded national reference snapshot failed its own
            // validation; surfacing the type (not row values) is enough.
            return SchoolReferenceStepResult.Failed(
                year,
                [$"{SchoolSetupErrorCodes.DatabaseFailed}: Official reference data is invalid ({ex.GetType().Name}); refusing to seed."]);
        }
    }

    private static async Task<Dictionary<string, long>> ReadForeignDataCountsAsync(
        Pencil2DbContext db,
        CancellationToken ct)
    {
        Dictionary<string, long> counts = new(StringComparer.Ordinal)
        {
            ["students"] = await CountAsync(db.Students.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["student_files"] = await CountAsync(db.StudentFiles.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["teachers"] = await CountAsync(db.Teachers.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["sections"] = await CountAsync(db.Sections.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["grades"] = await CountAsync(db.Grades.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["absences"] = await CountAsync(db.Absences.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["absence_days"] = await CountAsync(db.AbsenceDays.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["class_session_statuses"] = await CountAsync(db.ClassSessionStatuses.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["grade_import_batches"] = await CountAsync(db.GradeImportBatches.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["import_batches"] = await CountAsync(db.ImportBatches.IgnoreQueryFilters(), ct).ConfigureAwait(false),
            ["timetable_data"] = await CountAsync(db.TimetableData.IgnoreQueryFilters(), ct).ConfigureAwait(false),
        };
        return counts;
    }

    private static async Task<long> CountAsync<TEntity>(
        IQueryable<TEntity> query,
        CancellationToken ct)
        where TEntity : class =>
        await query.LongCountAsync(ct).ConfigureAwait(false);

    private static string Sanitize(DbUpdateException ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            if (current is Npgsql.PostgresException pg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL error {pg.SqlState} while seeding school references");
            }

            if (current is Npgsql.NpgsqlException npg)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"PostgreSQL connection or execution failure ({npg.SqlState ?? "unknown"}) while seeding school references");
            }
        }

        return $"{ex.GetType().Name} while seeding school references";
    }
}
