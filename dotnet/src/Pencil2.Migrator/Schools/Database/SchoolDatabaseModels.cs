using System.Globalization;

namespace Pencil2.Migrator.Schools.Database;

/// <summary>
/// Ordered steps of PostgreSQL 19 school-database provisioning (spec §3.1–3.2).
/// The migrator integrator maps these steps to persisted provisioning progress
/// in the platform registry; this component only executes and reports them.
/// </summary>
public enum SchoolDatabaseStep
{
    ValidateRequest,
    AcquireAdvisoryLock,
    EnsureOwnerRole,
    EnsureRuntimeRole,
    EnsureDatabase,
    StampDatabaseProvenance,
    RevokePublicDatabasePrivileges,
    VerifyDatabaseOwnership,
    VerifySchemaApplied,
    GrantRuntimeConnect,
    GrantRuntimeSchemaAccess,
    ReleaseAdvisoryLock,
}

/// <summary>
/// One provisioning request for a single school destination
/// (<c>ClusterId + DatabaseName</c>, unique in the platform registry).
/// <para>
/// <see cref="RuntimeRolePassword"/> is a secret supplied by the integrator from a
/// secret store. It is never printed, logged or included in result/step text:
/// <see cref="ToString"/> redacts it and every SQL description built from this
/// request is redacted before it can reach a report.
/// </para>
/// </summary>
public sealed record SchoolDatabaseProvisionRequest
{
    public SchoolDatabaseProvisionRequest(
        Guid tenantId,
        string clusterId,
        string databaseName,
        string ownerRoleName,
        string runtimeRoleName,
        string operationId,
        string runtimeRolePassword,
        int runtimeConnectionLimit = 40)
    {
        TenantId = tenantId;
        ClusterId = clusterId;
        DatabaseName = databaseName;
        OwnerRoleName = ownerRoleName;
        RuntimeRoleName = runtimeRoleName;
        OperationId = operationId;
        RuntimeRolePassword = runtimeRolePassword;
        RuntimeConnectionLimit = runtimeConnectionLimit;
    }

    /// <summary>Stable tenant identity, also stamped into database/role provenance comments.</summary>
    public Guid TenantId { get; init; }

    /// <summary>Operator-owned cluster identifier from the registry (not a host name).</summary>
    public string ClusterId { get; init; }

    /// <summary>School database name. Registry-unique per cluster; never derived from the login code.</summary>
    public string DatabaseName { get; init; }

    /// <summary>
    /// NOLOGIN role that owns the database (and therefore the schema objects).
    /// Separated from the runtime role so application credentials never own objects.
    /// </summary>
    public string OwnerRoleName { get; init; }

    /// <summary>LOGIN runtime role used by <c>Pencil2.Server</c> for this school only.</summary>
    public string RuntimeRoleName { get; init; }

    /// <summary>Stable provisioning operation identifier recorded in provenance comments.</summary>
    public string OperationId { get; init; }

    /// <summary>Secret for the runtime role. Redacted from every printed command and result.</summary>
    public string RuntimeRolePassword { get; init; }

    /// <summary>PostgreSQL CONNECTION LIMIT for the runtime role (-1 = unlimited). Repository default is 40.</summary>
    public int RuntimeConnectionLimit { get; init; }

    /// <summary>Redacted description; the password is never included.</summary>
    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"SchoolDatabaseProvisionRequest(TenantId={TenantId:N}, ClusterId={ClusterId}, DatabaseName={DatabaseName}, OwnerRoleName={OwnerRoleName}, RuntimeRoleName={RuntimeRoleName}, OperationId={OperationId}, RuntimeRolePassword=***, RuntimeConnectionLimit={RuntimeConnectionLimit})");

    /// <summary>Validates every identifier and secret-policy rule before any database is touched.</summary>
    public void Validate() => SchoolDatabaseIdentifiers.ValidateRequest(this);
}

/// <summary>
/// Identifier rules shared by provisioning. Database and role names are restricted to
/// unquoted-safe lowercase PostgreSQL identifiers so generated SQL can never break out
/// of its quoting; anything else is rejected before a connection is opened.
/// </summary>
public static class SchoolDatabaseIdentifiers
{
    private static readonly HashSet<string> ReservedDatabaseNames = new(StringComparer.Ordinal)
    {
        "postgres",
        "template0",
        "template1",
        "public",
    };

    private static readonly HashSet<string> ReservedRoleNames = new(StringComparer.Ordinal)
    {
        "postgres",
        "public",
        "pg_database_owner",
        "pg_read_all_data",
        "pg_write_all_data",
    };

    /// <summary>Derives the conventional owner role name for a database (<c>&lt;database&gt;_owner</c>).</summary>
    public static string DeriveOwnerRoleName(string databaseName)
    {
        ValidateDatabaseName(databaseName, nameof(databaseName));
        string derived = databaseName + "_owner";
        ValidateRoleName(derived, nameof(databaseName));
        return derived;
    }

    /// <summary>Derives the conventional runtime role name for a database (<c>&lt;database&gt;_app</c>).</summary>
    public static string DeriveRuntimeRoleName(string databaseName)
    {
        ValidateDatabaseName(databaseName, nameof(databaseName));
        string derived = databaseName + "_app";
        ValidateRoleName(derived, nameof(databaseName));
        return derived;
    }

    internal static void ValidateRequest(SchoolDatabaseProvisionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.TenantId == Guid.Empty)
        {
            throw new SchoolDatabaseValidationException(nameof(request.TenantId), "TenantId must not be empty.");
        }

        ValidateToken(request.ClusterId, nameof(request.ClusterId));
        ValidateToken(request.OperationId, nameof(request.OperationId));
        ValidateDatabaseName(request.DatabaseName, nameof(request.DatabaseName));
        ValidateRoleName(request.OwnerRoleName, nameof(request.OwnerRoleName));
        ValidateRoleName(request.RuntimeRoleName, nameof(request.RuntimeRoleName));
        if (string.Equals(request.OwnerRoleName, request.RuntimeRoleName, StringComparison.Ordinal))
        {
            throw new SchoolDatabaseValidationException(
                nameof(request.RuntimeRoleName),
                "Owner and runtime roles must be different roles (owner separation).");
        }

        if (request.RuntimeConnectionLimit is not (-1 or >= 1 and <= 100_000))
        {
            throw new SchoolDatabaseValidationException(
                nameof(request.RuntimeConnectionLimit),
                "RuntimeConnectionLimit must be -1 (unlimited) or between 1 and 100000.");
        }

        if (string.IsNullOrEmpty(request.RuntimeRolePassword)
            || request.RuntimeRolePassword.Length < 12
            || request.RuntimeRolePassword.Any(c => c is < ' ' or > '~'))
        {
            throw new SchoolDatabaseValidationException(
                nameof(request.RuntimeRolePassword),
                "RuntimeRolePassword must be at least 12 printable ASCII characters.");
        }
    }

    internal static void ValidateDatabaseName(string? value, string field)
    {
        ValidateIdentifier(value, field);
        if (ReservedDatabaseNames.Contains(value!))
        {
            throw new SchoolDatabaseValidationException(field, $"'{value}' is a reserved database name.");
        }
    }

    internal static void ValidateRoleName(string? value, string field)
    {
        ValidateIdentifier(value, field);
        if (ReservedRoleNames.Contains(value!))
        {
            throw new SchoolDatabaseValidationException(field, $"'{value}' is a reserved role name.");
        }
    }

    private static void ValidateIdentifier(string? value, string field)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 63)
        {
            throw new SchoolDatabaseValidationException(field, "Identifier must be 1 to 63 characters.");
        }

        char first = value[0];
        if (first is not (>= 'a' and <= 'z' or '_'))
        {
            throw new SchoolDatabaseValidationException(
                field,
                "Identifier must start with a lowercase ASCII letter or underscore.");
        }

        foreach (char c in value)
        {
            if (c is not (>= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
            {
                throw new SchoolDatabaseValidationException(
                    field,
                    "Identifier may contain only lowercase ASCII letters, digits and underscores.");
            }
        }
    }

    private static void ValidateToken(string? value, string field)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64)
        {
            throw new SchoolDatabaseValidationException(field, "Value must be 1 to 64 characters.");
        }

        char first = value[0];
        if (!char.IsAsciiLetterOrDigit(first))
        {
            throw new SchoolDatabaseValidationException(field, "Value must start with an ASCII letter or digit.");
        }

        foreach (char c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                throw new SchoolDatabaseValidationException(
                    field,
                    "Value may contain only ASCII letters, digits, '.', '_' and '-'.");
            }
        }
    }
}

/// <summary>A request field failed validation. Raised before any connection is opened.</summary>
public sealed class SchoolDatabaseValidationException : Exception
{
    public SchoolDatabaseValidationException(string field, string message)
        : base(message)
    {
        Field = field;
    }

    /// <summary>Name of the rejected request field. Never contains the field value.</summary>
    public string Field { get; }
}

/// <summary>
/// An existing role or database cannot be proven to belong to this tenant/operation
/// (spec O02 and §3.2 step 2: "عزل أي مورد مجهول المصدر"). Provisioning stops before
/// changing anything; an operator must review ownership out of band. The message
/// contains only the resource kind/name and the expected owner role, never secrets.
/// </summary>
public sealed class SchoolDatabaseAmbiguousResourceException : Exception
{
    public SchoolDatabaseAmbiguousResourceException(string resourceKind, string resourceName, string detail)
        : base(detail)
    {
        ResourceKind = resourceKind;
        ResourceName = resourceName;
    }

    /// <summary>Stable machine code for the O02 stop condition.</summary>
    public string Code { get; } = "SCHOOL_DB_AMBIGUOUS_O02";

    /// <summary><c>database</c> or <c>role</c>.</summary>
    public string ResourceKind { get; }

    /// <summary>Name of the ambiguous resource.</summary>
    public string ResourceName { get; }
}

/// <summary>
/// A provisioning step failed for a non-ambiguity reason. <see cref="SqlState"/> is the
/// PostgreSQL SQLSTATE when available; server detail text and SQL are never propagated,
/// so passwords cannot leak through exception messages or logs.
/// </summary>
public sealed class SchoolDatabaseProvisionException : Exception
{
    public SchoolDatabaseProvisionException(SchoolDatabaseStep step, string message, string? sqlState = null)
        : base(message)
    {
        Step = step;
        SqlState = sqlState;
    }

    /// <summary>Step that was executing when the failure occurred (the resume point).</summary>
    public SchoolDatabaseStep Step { get; }

    /// <summary>PostgreSQL SQLSTATE, when the failure came from the server.</summary>
    public string? SqlState { get; }
}

/// <summary>Outcome of one executed provisioning step. <see cref="Detail"/> is always secret-free.</summary>
public sealed record SchoolDatabaseStepResult(SchoolDatabaseStep Step, bool Changed, string Detail);

/// <summary>
/// Result of <see cref="SchoolDatabaseProvisioner.ProvisionAsync"/>: roles ensured,
/// database ensured with <c>PUBLIC</c> privileges revoked, provenance stamped and
/// ownership verified. Schema application and runtime grants are separate later steps
/// (spec §3.2 steps 3–4); the runtime role has no CONNECT until they run.
/// </summary>
public sealed record SchoolDatabaseProvisionResult(
    Guid TenantId,
    string ClusterId,
    string DatabaseName,
    bool DatabaseCreated,
    bool DatabaseResumed,
    IReadOnlyList<SchoolDatabaseStepResult> Steps);

/// <summary>One previewed command. <see cref="Command"/> is always the redacted form.</summary>
public sealed record SchoolDatabasePlanStep(SchoolDatabaseStep Step, string Command);

/// <summary>
/// Dry-run preview (<c>school plan</c>, spec §3.1): ordered steps with redacted SQL and
/// no database contact. Assumes fresh resources; resume differences are evaluated live
/// by <see cref="SchoolDatabaseProvisioner.ProvisionAsync"/>.
/// </summary>
public sealed record SchoolDatabaseProvisionPlan(
    Guid TenantId,
    string ClusterId,
    string DatabaseName,
    string OwnerRoleName,
    string RuntimeRoleName,
    IReadOnlyList<SchoolDatabasePlanStep> Steps)
{
    /// <summary>Renders one <c>STEP command</c> line per step. Safe to print: passwords are redacted.</summary>
    public string Render() =>
        string.Join(
            '\n',
            Steps.Select(static step => $"{step.Step} {step.Command}"));
}

/// <summary>One practical verification check. <see cref="Detail"/> is always secret-free.</summary>
public sealed record SchoolDatabaseCheckResult(string Name, bool Passed, string Detail);

/// <summary>
/// Practical verification outcome. Every check must pass before the registry may move
/// the tenant to <c>Active</c>; a failed check names the resume point in its detail.
/// </summary>
public sealed record SchoolDatabaseVerificationResult(IReadOnlyList<SchoolDatabaseCheckResult> Checks)
{
    /// <summary>True only when every check passed.</summary>
    public bool Passed => Checks.Count > 0 && Checks.All(static check => check.Passed);
}
