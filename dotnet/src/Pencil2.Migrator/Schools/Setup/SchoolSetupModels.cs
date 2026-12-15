using System.Globalization;
using Pencil2.Domain.Calendar;

namespace Pencil2.Migrator.Schools.Setup;

/// <summary>
/// Stable error codes for school-setup step results. Returned in result
/// records (never as exception text from a database driver, which may echo
/// connection data), so CLI/report layers can key logs and resume hints on them.
/// </summary>
public static class SchoolSetupErrorCodes
{
    public const string PlanInvalid = "SCHOOL_SETUP_PLAN_INVALID";
    public const string DatabaseMismatch = "SCHOOL_SETUP_DATABASE_MISMATCH";
    public const string OwnershipConflict = "SCHOOL_SETUP_OWNERSHIP_CONFLICT";
    public const string ForeignDataPresent = "SCHOOL_SETUP_FOREIGN_DATA_PRESENT";
    public const string IdentityValueConflict = "SCHOOL_SETUP_IDENTITY_VALUE_CONFLICT";
    public const string SchemaGateRefused = "SCHOOL_SETUP_SCHEMA_GATE_REFUSED";
    public const string SchemaApplyFailed = "SCHOOL_SETUP_SCHEMA_APPLY_FAILED";
    public const string IdentityTableMissing = "SCHOOL_SETUP_IDENTITY_TABLE_MISSING";
    public const string ConnectionFailed = "SCHOOL_SETUP_CONNECTION_FAILED";
    public const string DatabaseFailed = "SCHOOL_SETUP_DATABASE_FAILED";
}

/// <summary>
/// Operator-supplied facts for one school provisioning run (multi-school
/// spec §3.2, steps 3, 4, 5 and 7). The registry component (step 1) owns the
/// tenant row and hands this plan the tenant id and expected destination;
/// the database/grants component (steps 1-2) owns database creation and
/// grants; the first-directeur component (step 6) owns the manager account.
/// This component never creates a database, never grants privileges itself
/// (it only invokes an injected <see cref="ISchoolGrantApplier"/>), never
/// creates user accounts, and never writes registry rows.
///
/// Connection strings arrive from the caller's secret store. They are never
/// copied into results, reports or error text by this component.
/// </summary>
/// <param name="TenantId">Fixed tenant UUID; must match the singleton row in the school database.</param>
/// <param name="ExpectedDatabaseName">
/// Physical database name from the registry destination. Verified against
/// <c>current_database()</c> before any write, so a misdirected connection
/// string can never provision the wrong database.
/// </param>
/// <param name="ProvisioningConnectionString">
/// Owner/provisioner connection for steps 3-5 (schema, identity, seeding).
/// </param>
/// <param name="SchoolName">Official school name written to the document identity (<c>school_identity.school_name</c>).</param>
/// <param name="StorageRoot">
/// Operator-controlled file root; tenant directories are derived as
/// <c>&lt;root&gt;/&lt;TenantId "N"&gt;/…</c> (see <see cref="SchoolFileLayout"/>).
/// </param>
/// <param name="RuntimeConnectionString">
/// Optional limited runtime-role connection used by the step-7 readiness
/// trial connection. When null, step 7 uses the provisioning connection and
/// reports that in the connection check detail.
/// </param>
/// <param name="SchoolOfficialCode">
/// Official school code (<c>school_identity.school_code</c>). Required for
/// <c>Production</c> tenants; optional for synthetic kinds.
/// </param>
/// <param name="SchoolYear">
/// Calendar year to provision (<c>YYYY/YYYY</c>). Null or blank resolves to
/// the current school year of <c>clock</c> (1 August - 31 July).
/// </param>
/// <param name="TenantKind"><c>Production</c>, <c>Trial</c>, <c>Training</c> or <c>Demo</c> (registry vocabulary).</param>
/// <param name="LoginCodeNormalized">
/// Optional already-normalized login code echoed for correlation only. It is
/// never used to derive a database name, a file path or a routing decision.
/// </param>
/// <param name="BackupEvidencePath">
/// Optional fully qualified path to the backup evidence for this tenant: a
/// directory of <c>backup.sh</c> archives with sidecars or one sidecar file.
/// A monitoring summary alone cannot identify and verify the database archive.
/// Step 7 fails closed when it is absent or matches another tenant,
/// destination or schema head, so activation can never complete without a
/// successful trial backup of this tenant. It is deliberately not part of
/// <see cref="Validate"/>: a missing backup must surface as its own failed
/// readiness check (the resume hint), not mask the other step-7 checks.
/// </param>
public sealed record SchoolSetupPlan(
    Guid TenantId,
    string ExpectedDatabaseName,
    string ProvisioningConnectionString,
    string SchoolName,
    string StorageRoot,
    string? RuntimeConnectionString = null,
    string? SchoolOfficialCode = null,
    string? SchoolYear = null,
    string TenantKind = "Production",
    string? LoginCodeNormalized = null,
    string? BackupEvidencePath = null)
{
    public override string ToString() => $"SchoolSetupPlan({TenantId:N})";

    /// <summary>New schools can defer the document name to the first director.</summary>
    public bool DeferDocumentName { get; init; }

    /// <summary>Tenant kinds accepted by the registry (spec §1.1).</summary>
    public static readonly IReadOnlySet<string> KnownTenantKinds =
        new HashSet<string>(StringComparer.Ordinal) { "Production", "Trial", "Training", "Demo" };

    /// <summary>The school year this plan provisions: the explicit year, or the current year of <paramref name="clock"/>.</summary>
    public string ResolveSchoolYear(TimeProvider? clock = null)
    {
        if (!string.IsNullOrWhiteSpace(SchoolYear))
        {
            return SchoolYearCalendar.ValidateSchoolYear(SchoolYear);
        }

        return SchoolYearCalendar.FromTimeProvider(clock ?? TimeProvider.System);
    }

    /// <summary>
    /// Validates every field the PostgreSQL steps (3, 4, 5-orchestrator, 7)
    /// rely on. Returns problem texts; an empty list means the plan may run.
    /// </summary>
    public IReadOnlyList<string> Validate(TimeProvider? clock = null) =>
        ValidateCore(clock, requireConnectionStrings: true, requireStorageRoot: true);

    /// <summary>
    /// Validates only the fields the EF reference seeder (step 5 core) reads:
    /// tenant id, school name/code, year and tenant kind. Connection strings
    /// and the storage root belong to the surrounding PostgreSQL steps.
    /// </summary>
    public IReadOnlyList<string> ValidateForSeeding(TimeProvider? clock = null) =>
        ValidateCore(clock, requireConnectionStrings: false, requireStorageRoot: false);

    private List<string> ValidateCore(
        TimeProvider? clock,
        bool requireConnectionStrings,
        bool requireStorageRoot)
    {
        List<string> problems = [];

        if (TenantId == Guid.Empty)
        {
            problems.Add("TenantId must not be empty.");
        }

        if (requireConnectionStrings)
        {
            if (string.IsNullOrWhiteSpace(ExpectedDatabaseName))
            {
                problems.Add("ExpectedDatabaseName is required so the target database can be verified before any write.");
            }

            if (string.IsNullOrWhiteSpace(ProvisioningConnectionString))
            {
                problems.Add("ProvisioningConnectionString is required.");
            }
        }

        if (requireStorageRoot)
        {
            if (string.IsNullOrWhiteSpace(StorageRoot) || !Path.IsPathFullyQualified(StorageRoot.Trim()))
            {
                problems.Add("StorageRoot must be a fully qualified operator-controlled directory.");
            }
        }

        if (string.IsNullOrWhiteSpace(SchoolName))
        {
            problems.Add("SchoolName is required for the document identity.");
        }

        string kind = (TenantKind ?? string.Empty).Trim();
        if (!KnownTenantKinds.Contains(kind))
        {
            problems.Add("TenantKind must be Production, Trial, Training or Demo.");
        }
        else if (kind == "Production" && string.IsNullOrWhiteSpace(SchoolOfficialCode))
        {
            problems.Add("A Production tenant requires the verified official school code.");
        }

        if (!string.IsNullOrWhiteSpace(SchoolYear))
        {
            try
            {
                SchoolYearCalendar.ValidateSchoolYear(SchoolYear);
            }
            catch (ArgumentException ex)
            {
                problems.Add(ex.Message);
            }
        }

        if (!string.IsNullOrWhiteSpace(LoginCodeNormalized))
        {
            string code = LoginCodeNormalized.Trim();
            if (!string.Equals(code, LoginCodeNormalized, StringComparison.Ordinal)
                || !IsNormalizedLoginCode(code))
            {
                problems.Add("LoginCodeNormalized must already be in normalized form (A-Z, 0-9, single '-' separators).");
            }
        }

        _ = clock;
        return problems;
    }

    private static bool IsNormalizedLoginCode(string code)
    {
        if (code.Length == 0)
        {
            return false;
        }

        foreach (string segment in code.Split('-'))
        {
            if (segment.Length == 0)
            {
                return false;
            }

            foreach (char ch in segment)
            {
                if (!char.IsAsciiLetterOrDigit(ch) || char.IsAsciiLetterLower(ch))
                {
                    return false;
                }
            }
        }

        return true;
    }
}

/// <summary>Provisioning steps owned by this component (spec §3.2 numbering).</summary>
public enum SchoolSetupStep
{
    /// <summary>Step 3: apply school + operational schema after history/compatibility gates.</summary>
    Schema = 3,

    /// <summary>Step 4: fix tenant ownership inside the database, grants hook, file roots.</summary>
    Ownership = 4,

    /// <summary>Step 5: reference seeding, official rules, calendar year, school identity values.</summary>
    References = 5,

    /// <summary>Step 7: post-directeur readiness verification (read-only).</summary>
    Readiness = 7,
}

/// <summary>Outcome of the step-3 schema gate and apply.</summary>
/// <param name="Succeeded">True only when the dry-run gate passed and the apply reached the compiled head.</param>
/// <param name="DryRunGatePassed">True when the read-only history/drift gate passed before any write.</param>
/// <param name="DatabaseVerified">True when <c>current_database()</c> matched the plan destination before applying.</param>
/// <param name="ExpectedHeadMigrationId">Compiled PostgreSQL migration head reported by the applicator.</param>
/// <param name="AppliedThisRunMigrationIds">Migrations applied by this call (empty on a resume at head).</param>
/// <param name="Errors">Sanitized problems; never contains connection data.</param>
public sealed record SchoolSchemaStepResult(
    bool Succeeded,
    bool DryRunGatePassed,
    bool DatabaseVerified,
    string? ExpectedHeadMigrationId,
    IReadOnlyList<string> AppliedThisRunMigrationIds,
    IReadOnlyList<string> Errors);

/// <summary>What the singleton tenant-identity row held before/after fixing ownership.</summary>
public enum SchoolTenantIdentityOutcome
{
    /// <summary>No row existed; this call inserted the planned tenant id.</summary>
    Inserted,

    /// <summary>The single row already held the planned tenant id (resume).</summary>
    AlreadyPresent,

    /// <summary>The row holds a different tenant id, or more than one row exists. Never overwritten.</summary>
    Conflict,

    /// <summary><c>current_database()</c> did not match the plan destination. Nothing was written.</summary>
    DatabaseMismatch,

    /// <summary><c>school_identity.identity</c> does not exist yet (schema step has not run).</summary>
    IdentityTableMissing,

    /// <summary>Any other failure; see <see cref="SchoolTenantIdentityResult.ErrorCode"/>.</summary>
    Failed,
}

/// <summary>Outcome of fixing the in-database tenant identity.</summary>
/// <param name="Succeeded">True for <see cref="SchoolTenantIdentityOutcome.Inserted"/> and <see cref="SchoolTenantIdentityOutcome.AlreadyPresent"/>.</param>
/// <param name="Outcome">Branch taken by the ownership decision.</param>
/// <param name="Detail">Static, value-free explanation (no tenant ids of other rows, no connection data).</param>
/// <param name="ErrorCode">One of <see cref="SchoolSetupErrorCodes"/> when <paramref name="Succeeded"/> is false.</param>
public sealed record SchoolTenantIdentityResult(
    bool Succeeded,
    SchoolTenantIdentityOutcome Outcome,
    string? Detail,
    string? ErrorCode);

/// <summary>Outcome of ensuring the operational config-version singleton row (<c>server_config_state</c> id 1).</summary>
/// <param name="Succeeded">True when the row exists after the call.</param>
/// <param name="Inserted">True when this call inserted the row at version 1.</param>
/// <param name="Version">Version read back (existing versions are preserved, never reset).</param>
/// <param name="Detail">Static, value-free explanation on failure.</param>
public sealed record SchoolConfigStateResult(
    bool Succeeded,
    bool Inserted,
    long Version,
    string? Detail);

/// <summary>Aggregate outcome of step 4 (identity + file roots + grants hook).</summary>
/// <param name="Succeeded">Identity fixed, directories ensured, and grants applied when an applier was supplied.</param>
/// <param name="Identity">In-database tenant identity outcome.</param>
/// <param name="DirectoriesEnsured">Tenant directories ensured (staged uploads, import previews, temporary outputs).</param>
/// <param name="GrantsSupplied">True when the caller injected an <see cref="ISchoolGrantApplier"/>.</param>
/// <param name="GrantsSucceeded">True when the grant applier reported success; false when not supplied.</param>
/// <param name="Errors">Sanitized failures with <see cref="SchoolSetupErrorCodes"/> prefixes where applicable.</param>
/// <param name="Warnings">Non-terminal notes (for example a missing grant applier).</param>
public sealed record SchoolOwnershipStepResult(
    bool Succeeded,
    SchoolTenantIdentityResult Identity,
    IReadOnlyList<string> DirectoriesEnsured,
    bool GrantsSupplied,
    bool GrantsSucceeded,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>Aggregate outcome of one step-5 seeding call (EF core plus, from the orchestrator, the config row).</summary>
/// <param name="Succeeded">All conflict guards passed and every write completed.</param>
/// <param name="SchoolYear">Effective year provisioned (explicit, or resolved from the clock).</param>
/// <param name="YearCreated">True when the <c>school_years</c> row was inserted by this call.</param>
/// <param name="IdentityValuesWritten">Document-identity keys (name/code/year) inserted by this call.</param>
/// <param name="LookupInserted">Lookup catalog rows inserted by the existing lookup seeder.</param>
/// <param name="LookupUpdated">Lookup catalog rows updated by the existing lookup seeder.</param>
/// <param name="LookupSkipped">Lookup catalog rows left untouched by the existing lookup seeder.</param>
/// <param name="RuleSetId">Active official rule set id for the year (0 when seeding did not run).</param>
/// <param name="RuleSetCreated">True when this call created the rule set.</param>
/// <param name="RulesInserted">Official rule rows inserted.</param>
/// <param name="RulesUpdated">Official rule rows updated by a seed sync.</param>
/// <param name="RulesDeleted">Official rule rows retired by a seed sync.</param>
/// <param name="RuleSeedVersion">National seed version of the provisioned rule set.</param>
/// <param name="ConfigStateInserted">Set by the orchestrator after ensuring <c>server_config_state</c>; null on the EF-only path.</param>
/// <param name="ConfigStateVersion">Config version read back by the orchestrator; null on the EF-only path.</param>
/// <param name="Errors">Guard refusals and sanitized write failures, with error-code prefixes.</param>
/// <param name="Warnings">Non-terminal notes (for example an unmanaged legacy rule set).</param>
public sealed record SchoolReferenceStepResult(
    bool Succeeded,
    string SchoolYear,
    bool YearCreated,
    int IdentityValuesWritten,
    int LookupInserted,
    int LookupUpdated,
    int LookupSkipped,
    int RuleSetId,
    bool RuleSetCreated,
    int RulesInserted,
    int RulesUpdated,
    int RulesDeleted,
    int RuleSeedVersion,
    bool? ConfigStateInserted,
    long? ConfigStateVersion,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings)
{
    internal static SchoolReferenceStepResult Failed(
        string schoolYear,
        IReadOnlyList<string> errors,
        IReadOnlyList<string>? warnings = null) =>
        new(
            Succeeded: false,
            SchoolYear: schoolYear,
            YearCreated: false,
            IdentityValuesWritten: 0,
            LookupInserted: 0,
            LookupUpdated: 0,
            LookupSkipped: 0,
            RuleSetId: 0,
            RuleSetCreated: false,
            RulesInserted: 0,
            RulesUpdated: 0,
            RulesDeleted: 0,
            RuleSeedVersion: 0,
            ConfigStateInserted: null,
            ConfigStateVersion: null,
            Errors: errors,
            Warnings: warnings ?? []);
}

/// <summary>One independent step-7 readiness check. A failed check never masks the others.</summary>
/// <param name="Name">Stable check name (see <see cref="SchoolReadinessCheckNames"/>).</param>
/// <param name="Passed">Whether the check passed.</param>
/// <param name="Detail">Static, value-free explanation or sanitized database error state.</param>
public sealed record SchoolReadinessCheck(string Name, bool Passed, string Detail);

/// <summary>Stable step-7 check names for reports, logs and resume hints.</summary>
public static class SchoolReadinessCheckNames
{
    public const string Plan = "plan";
    public const string RuntimeConnection = "runtime_connection";
    public const string SchemaAtHead = "schema_at_head";
    public const string TenantIdentity = "tenant_identity";
    public const string FirstDirecteur = "first_directeur";
    public const string SchoolYearCalendar = "school_year_calendar";
    public const string ReferenceCatalogs = "reference_catalogs";
    public const string OfficialRuleSet = "official_rule_set";
    public const string SchoolIdentityValues = "school_identity_values";
    public const string ConfigState = "config_state";
    public const string TenantDirectories = "tenant_directories";

    /// <summary>
    /// Independent backup result for this tenant and destination (spec §3.2
    /// row 7). Fails closed when no verified trial-backup evidence matches.
    /// </summary>
    public const string Backup = "backup";
}

/// <summary>Step-7 report: one verdict per check plus the aggregate.</summary>
/// <param name="Passed">True only when every check passed.</param>
/// <param name="Checks">Independent per-check outcomes in execution order.</param>
/// <param name="Errors">One sanitized line per failed check (also the resume hint source).</param>
public sealed record SchoolReadinessReport(
    bool Passed,
    IReadOnlyList<SchoolReadinessCheck> Checks,
    IReadOnlyList<string> Errors);

/// <summary>
/// Aggregate of a 3 → 4 → 5 run (steps 6 and 7 stay outside: the manager is
/// created by another component between 5 and 7). Execution stops at the
/// first failed step so a later step never runs against an unready database.
/// </summary>
/// <param name="Succeeded">True when steps 3, 4 and 5 all succeeded.</param>
/// <param name="Schema">Step-3 result, or null when it never ran.</param>
/// <param name="Ownership">Step-4 result, or null when it never ran.</param>
/// <param name="References">Step-5 result, or null when it never ran.</param>
/// <param name="FailedStep">First failed step; null on success.</param>
/// <param name="Errors">Sanitized failures of the failed step.</param>
public sealed record SchoolProvisioningReport(
    bool Succeeded,
    SchoolSchemaStepResult? Schema,
    SchoolOwnershipStepResult? Ownership,
    SchoolReferenceStepResult? References,
    SchoolSetupStep? FailedStep,
    IReadOnlyList<string> Errors);

/// <summary>
/// Applies the limited per-school grants (step 4's grant part, spec §3.2
/// row 4). Implemented by the grants component; this component only invokes
/// it after the tenant identity is fixed, and only on the provisioning
/// connection facts in the plan. Implementations must succeed or fail
/// without echoing connection strings or role secrets.
/// </summary>
public interface ISchoolGrantApplier
{
    /// <summary>Applies (idempotently) the runtime/provisioner grants for the planned tenant database.</summary>
    Task<SchoolGrantResult> ApplyAsync(SchoolSetupPlan plan, CancellationToken ct = default);
}

/// <summary>Outcome reported by an <see cref="ISchoolGrantApplier"/>.</summary>
/// <param name="Succeeded">True when the grants are in place.</param>
/// <param name="Errors">Sanitized failures (no credential material).</param>
public sealed record SchoolGrantResult(bool Succeeded, IReadOnlyList<string> Errors);

/// <summary>
/// Applies the PostgreSQL school + operational migrations (step 3 engine).
/// The default implementation wraps the existing
/// <c>PostgresSchemaApplicator</c>, which already gates on migration history
/// and catalog drift before writing; the step layer adds a read-only dry run
/// first so a refusal is provable before any change.
/// </summary>
public interface ISchoolSchemaApplicator
{
    /// <summary>Runs the applicator; <paramref name="dryRun"/> must write nothing.</summary>
    Task<SchemaApplyResult> ApplyAsync(
        string postgresConnectionString,
        bool dryRun,
        CancellationToken ct = default);
}

/// <summary>Pure ownership decision shared by the raw SQL steps and their tests.</summary>
public static class SchoolOwnershipRules
{
    /// <summary>Branch the identity step must take for the observed database state.</summary>
    public enum Decision
    {
        /// <summary>No identity row yet: insert the planned tenant id.</summary>
        InsertIdentity,

        /// <summary>Exactly the planned tenant id is stored (resume).</summary>
        AlreadyPresent,

        /// <summary>A different tenant id (or several rows) is stored: refuse, never overwrite.</summary>
        Conflict,

        /// <summary>The connection landed on a different physical database: refuse before touching data.</summary>
        DatabaseMismatch,
    }

    /// <summary>
    /// Decides from the observed <c>current_database()</c> and identity rows.
    /// A database mismatch wins over every identity state so a misdirected
    /// connection string is refused even when the wrong database happens to
    /// carry the planned identity.
    /// </summary>
    public static Decision Decide(
        string? actualDatabaseName,
        string? expectedDatabaseName,
        IReadOnlyList<Guid> existingTenantIds,
        Guid expectedTenantId)
    {
        ArgumentNullException.ThrowIfNull(existingTenantIds);

        if (!string.IsNullOrWhiteSpace(expectedDatabaseName)
            && !string.Equals(actualDatabaseName?.Trim(), expectedDatabaseName.Trim(), StringComparison.Ordinal))
        {
            return Decision.DatabaseMismatch;
        }

        if (existingTenantIds.Count == 0)
        {
            return Decision.InsertIdentity;
        }

        if (existingTenantIds.Count == 1 && existingTenantIds[0] == expectedTenantId)
        {
            return Decision.AlreadyPresent;
        }

        return Decision.Conflict;
    }
}

/// <summary>Pure guards for the step-5 reference seeding.</summary>
public static class SchoolReferenceRules
{
    /// <summary>
    /// School-owned academic tables that must be completely empty before a
    /// NEW school is seeded. Any row means the database already belongs to a
    /// school (or another tenant), and seeding official references into it
    /// could mutate a live school. Reference catalogs, the calendar row and
    /// document-identity keys are deliberately excluded: a resumed step 5
    /// legitimately finds its own partial output there.
    /// </summary>
    public static readonly IReadOnlyList<string> ForeignDataTables =
    [
        "students",
        "student_files",
        "teachers",
        "sections",
        "grades",
        "absences",
        "absence_days",
        "class_session_statuses",
        "grade_import_batches",
        "import_batches",
        "timetable_data",
    ];

    /// <summary>Returns one problem per non-empty foreign-data table (counts only, never row values).</summary>
    public static IReadOnlyList<string> ForeignDataProblems(IReadOnlyDictionary<string, long> countsByTable)
    {
        ArgumentNullException.ThrowIfNull(countsByTable);
        List<string> problems = [];
        foreach (string table in ForeignDataTables)
        {
            if (countsByTable.TryGetValue(table, out long count) && count > 0)
            {
                problems.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SchoolSetupErrorCodes.ForeignDataPresent}: Table '{table}' already holds {count} row(s); refusing to seed a database that contains school data."));
            }
        }

        return problems;
    }
}

/// <summary>Pure comparisons for the step-7 readiness report.</summary>
public static class SchoolReadinessRules
{
    /// <summary>
    /// True when the applied history is exactly the compiled migration set
    /// (order-free set equality; an empty expected or actual set never passes,
    /// matching the router's fail-closed head check).
    /// </summary>
    public static bool IsSchemaAtHead(
        IReadOnlyCollection<string> expectedMigrationIds,
        IReadOnlyCollection<string> appliedMigrationIds)
    {
        ArgumentNullException.ThrowIfNull(expectedMigrationIds);
        ArgumentNullException.ThrowIfNull(appliedMigrationIds);

        if (expectedMigrationIds.Count == 0 || appliedMigrationIds.Count == 0)
        {
            return false;
        }

        return new HashSet<string>(expectedMigrationIds, StringComparer.Ordinal)
            .SetEquals(appliedMigrationIds);
    }
}
