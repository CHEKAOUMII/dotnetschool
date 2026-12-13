using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator;

/// <summary>
/// Outcome of the read-only four-school-roles account preflight. Aggregate counts
/// only: the report never contains usernames, emails, role values from the database,
/// password hashes or session tokens.
/// </summary>
public sealed record AccountPreflightResult(
    bool Passed,
    bool UsersTablePresent,
    bool HasRequiredAccountColumns,
    bool AlreadyMigrated,
    long TotalUsers,
    IReadOnlyDictionary<string, long> UsersByCurrentRole,
    long UnknownRoleUsers,
    long DistinctUnknownRoles,
    long BlankUsernames,
    long BlankEmails,
    long IdentifierCollisionPairs,
    long IdentifierCollisionUsers,
    long ResultingDirecteurs,
    long ResultingActiveDirecteurs,
    long DisabledUsers,
    long RetiredPlaceholderUsers,
    long PageRoleAccessRows,
    long UserCycleAccessRows,
    long UsersWithCycleAccess,
    bool ServerSessionsTablePresent,
    long ServerSessionRows,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings);

internal sealed record AccountPreflightCounts(
    bool UsersTablePresent,
    bool HasRequiredAccountColumns,
    bool AlreadyMigrated,
    long TotalUsers,
    IReadOnlyDictionary<string, long> UsersByCurrentRole,
    long UnknownRoleUsers,
    long DistinctUnknownRoles,
    long BlankUsernames,
    long BlankEmails,
    long IdentifierCollisionPairs,
    long IdentifierCollisionUsers,
    long ResultingDirecteurs,
    long ResultingActiveDirecteurs,
    long DisabledUsers,
    long RetiredPlaceholderUsers,
    long PageRoleAccessRows,
    long UserCycleAccessRows,
    long UsersWithCycleAccess,
    bool ServerSessionsTablePresent,
    long ServerSessionRows);

/// <summary>
/// The legacy-to-four-roles mapping (ADR 0004, spec "Data migration") and the
/// blocking rules for a populated upgrade. Pure SQL mirrors live in migration
/// 0007_FourSchoolRoles; these rules decide the preflight verdict.
/// </summary>
internal static class AccountPreflightRules
{
    internal static readonly string[] KnownCurrentRoles =
    [
        "admin", "principal", "director", "staff", "directeur",
        "supervisor", "censeur",
        "external-guardian", "internal-guardian", "surveillant",
        "educational-specialist", "social-specialist", "specialiste",
        "teacher", "admin-assistant", "viewer",
    ];

    private static readonly HashSet<string> KnownCurrentRoleSet =
        new(KnownCurrentRoles, StringComparer.Ordinal);

    private static readonly HashSet<string> DirecteurInputs =
        new(StringComparer.Ordinal) { "admin", "principal", "director", "staff", "directeur" };

    private static readonly HashSet<string> RetiredPlaceholderRoles =
        new(StringComparer.Ordinal) { "teacher", "admin-assistant", "viewer" };

    /// <summary>Maps one stored value (trimmed, case-folded) to its four-role slug, or null when unknown.</summary>
    internal static string? MapRole(string? role) =>
        Pencil2.Infrastructure.Importer.LegacyAccountRole.ConvertRole(role).Role;

    internal static bool IsKnownCurrentRole(string? role)
    {
        string key = (role ?? string.Empty).Trim().ToLowerInvariant();
        return KnownCurrentRoleSet.Contains(key);
    }

    internal static (IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings) Evaluate(
        AccountPreflightCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);
        List<string> problems = [];
        List<string> warnings = [];

        if (!counts.UsersTablePresent)
        {
            problems.Add("The users table does not exist. Apply the schema to an empty database first, then provision the first Directeur.");
            return (problems, warnings);
        }

        if (!counts.HasRequiredAccountColumns)
        {
            problems.Add("The users table is missing expected account columns (id, name, email, role, disabled). Restore the pre-upgrade schema before running the upgrade.");
            return (problems, warnings);
        }

        if (counts.UnknownRoleUsers > 0)
        {
            problems.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.UnknownRoleUsers} account(s) have an unknown stored role ({counts.DistinctUnknownRoles} distinct value(s), values not reported). Resolve them before the upgrade."));
        }

        if (counts.BlankUsernames > 0)
        {
            problems.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.BlankUsernames} account(s) have a blank username. Resolve them before the upgrade."));
        }

        if (counts.IdentifierCollisionPairs > 0)
        {
            problems.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.IdentifierCollisionPairs} account pair(s) involving {counts.IdentifierCollisionUsers} account(s) share a sign-in identifier (username or email) after trimming and case-folding. Resolve the collisions before the upgrade."));
        }

        if (counts.TotalUsers > 0 && counts.ResultingActiveDirecteurs == 0)
        {
            problems.Add("A populated database would have no active Directeur after role mapping. Restore an active Directeur account before the upgrade.");
        }

        if (counts.TotalUsers == 0)
        {
            warnings.Add("The users table is empty; the upgrade is allowed and the first Directeur must be provisioned afterwards. No default credential is created.");
        }

        long staff = CountOf(counts, "staff");
        if (staff > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{staff} legacy staff account(s) gain Directeur rights; flag them for review before cutover."));
        }

        long internalGuardians = CountOf(counts, "internal-guardian");
        if (internalGuardians > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{internalGuardians} former internal-guardian account(s) gain the wider Surveillant rights; flag them for review before cutover."));
        }

        if (counts.RetiredPlaceholderUsers > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.RetiredPlaceholderUsers} account(s) in retired teacher/admin-assistant/viewer roles become disabled specialiste placeholders; a Directeur must explicitly choose a role to reactivate them."));
        }

        if (counts.PageRoleAccessRows > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.PageRoleAccessRows} page_role_access row(s) are retained as inactive history and will no longer grant or deny access."));
        }

        if (counts.UserCycleAccessRows > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.UserCycleAccessRows} user_cycle_access row(s) for {counts.UsersWithCycleAccess} account(s) are retained as inactive history; cycle selection is no longer restricted per account."));
        }

        if (counts.BlankEmails > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.BlankEmails} account(s) have a blank email that will be stored as null."));
        }

        if (counts.AlreadyMigrated)
        {
            warnings.Add("The four-role schema objects are already present; reported roles are the stored canonical values.");
        }

        if (counts.ServerSessionsTablePresent && counts.ServerSessionRows > 0)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{counts.ServerSessionRows} existing server session(s) will be invalidated at cutover; every user must sign in again."));
        }

        return (problems, warnings);
    }

    private static long CountOf(AccountPreflightCounts counts, string role) =>
        counts.UsersByCurrentRole.TryGetValue(role, out long value) ? value : 0;

    internal static bool IsDirecteurInput(string normalizedRole) => DirecteurInputs.Contains(normalizedRole);

    internal static bool IsRetiredPlaceholder(string normalizedRole) => RetiredPlaceholderRoles.Contains(normalizedRole);
}

/// <summary>
/// Runs the account preflight against PostgreSQL inside one REPEATABLE READ
/// READ ONLY transaction. It selects aggregates only and writes nothing, so the
/// report is safe to produce before (and independently of) apply-schema.
/// </summary>
internal static class AccountPreflight
{
    // Match String.Trim() for account identifiers, including tabs and nonbreaking spaces.
    private const string TrimCharactersSql = """U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000'""";

    private static readonly (string Alias, string Role)[] RoleCountColumns =
    [
        ("c_admin", "admin"),
        ("c_principal", "principal"),
        ("c_director", "director"),
        ("c_staff", "staff"),
        ("c_directeur", "directeur"),
        ("c_supervisor", "supervisor"),
        ("c_censeur", "censeur"),
        ("c_external_guardian", "external-guardian"),
        ("c_internal_guardian", "internal-guardian"),
        ("c_surveillant", "surveillant"),
        ("c_educational_specialist", "educational-specialist"),
        ("c_social_specialist", "social-specialist"),
        ("c_specialiste", "specialiste"),
        ("c_teacher", "teacher"),
        ("c_admin_assistant", "admin-assistant"),
        ("c_viewer", "viewer"),
    ];

    public static async Task<AccountPreflightResult> RunAsync(
        string postgresConnectionString,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(postgresConnectionString);
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(postgresConnectionString);
        await using NpgsqlConnection connection = new(normalized);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return await RunAsync(connection, ct).ConfigureAwait(false);
    }

    /// <summary>Runs on an already-open connection, which stays open and owned by the caller.</summary>
    public static async Task<AccountPreflightResult> RunAsync(
        NpgsqlConnection connection,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await ExecuteAsync(connection, "BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;", ct)
            .ConfigureAwait(false);
        try
        {
            AccountPreflightCounts counts = await ReadCountsAsync(connection, ct).ConfigureAwait(false);
            await ExecuteAsync(connection, "COMMIT;", ct).ConfigureAwait(false);
            (IReadOnlyList<string> problems, IReadOnlyList<string> warnings) =
                AccountPreflightRules.Evaluate(counts);
            return new AccountPreflightResult(
                Passed: problems.Count == 0,
                UsersTablePresent: counts.UsersTablePresent,
                HasRequiredAccountColumns: counts.HasRequiredAccountColumns,
                AlreadyMigrated: counts.AlreadyMigrated,
                TotalUsers: counts.TotalUsers,
                UsersByCurrentRole: counts.UsersByCurrentRole,
                UnknownRoleUsers: counts.UnknownRoleUsers,
                DistinctUnknownRoles: counts.DistinctUnknownRoles,
                BlankUsernames: counts.BlankUsernames,
                BlankEmails: counts.BlankEmails,
                IdentifierCollisionPairs: counts.IdentifierCollisionPairs,
                IdentifierCollisionUsers: counts.IdentifierCollisionUsers,
                ResultingDirecteurs: counts.ResultingDirecteurs,
                ResultingActiveDirecteurs: counts.ResultingActiveDirecteurs,
                DisabledUsers: counts.DisabledUsers,
                RetiredPlaceholderUsers: counts.RetiredPlaceholderUsers,
                PageRoleAccessRows: counts.PageRoleAccessRows,
                UserCycleAccessRows: counts.UserCycleAccessRows,
                UsersWithCycleAccess: counts.UsersWithCycleAccess,
                ServerSessionsTablePresent: counts.ServerSessionsTablePresent,
                ServerSessionRows: counts.ServerSessionRows,
                Problems: problems,
                Warnings: warnings);
        }
        catch
        {
            try
            {
                await ExecuteAsync(connection, "ROLLBACK;", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The transaction is abandoned with the connection; the original failure matters.
            }

            throw;
        }
    }

    private static async Task<AccountPreflightCounts> ReadCountsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        Dictionary<string, long> byRole = new(StringComparer.Ordinal);
        foreach (string role in AccountPreflightRules.KnownCurrentRoles)
        {
            byRole[role] = 0;
        }

        bool usersPresent = await ScalarBoolAsync(
            connection,
            "SELECT to_regclass('public.users') IS NOT NULL;",
            ct).ConfigureAwait(false);
        if (!usersPresent)
        {
            return new AccountPreflightCounts(
                UsersTablePresent: false,
                HasRequiredAccountColumns: false,
                AlreadyMigrated: false,
                TotalUsers: 0,
                UsersByCurrentRole: byRole,
                UnknownRoleUsers: 0,
                DistinctUnknownRoles: 0,
                BlankUsernames: 0,
                BlankEmails: 0,
                IdentifierCollisionPairs: 0,
                IdentifierCollisionUsers: 0,
                ResultingDirecteurs: 0,
                ResultingActiveDirecteurs: 0,
                DisabledUsers: 0,
                RetiredPlaceholderUsers: 0,
                PageRoleAccessRows: 0,
                UserCycleAccessRows: 0,
                UsersWithCycleAccess: 0,
                ServerSessionsTablePresent: false,
                ServerSessionRows: 0);
        }

        HashSet<string> columns = await ReadUsersColumnsAsync(connection, ct).ConfigureAwait(false);
        bool hasAccountColumns = columns.Contains("id")
            && columns.Contains("name")
            && columns.Contains("email")
            && columns.Contains("role")
            && columns.Contains("disabled");
        if (!hasAccountColumns)
        {
            // Report through the same aggregate shape: missing columns block the upgrade,
            // but no partial account read is attempted.
            return new AccountPreflightCounts(
                UsersTablePresent: true,
                HasRequiredAccountColumns: false,
                AlreadyMigrated: false,
                TotalUsers: 0,
                UsersByCurrentRole: byRole,
                UnknownRoleUsers: 0,
                DistinctUnknownRoles: 0,
                BlankUsernames: 0,
                BlankEmails: 0,
                IdentifierCollisionPairs: 0,
                IdentifierCollisionUsers: 0,
                ResultingDirecteurs: 0,
                ResultingActiveDirecteurs: 0,
                DisabledUsers: 0,
                RetiredPlaceholderUsers: 0,
                PageRoleAccessRows: 0,
                UserCycleAccessRows: 0,
                UsersWithCycleAccess: 0,
                ServerSessionsTablePresent: false,
                ServerSessionRows: 0);
        }

        bool hasRoleCheck = await ScalarBoolAsync(
            connection,
            """
            SELECT EXISTS (
                SELECT 1 FROM pg_constraint c
                JOIN pg_class t ON t.oid = c.conrelid
                WHERE t.relnamespace = 'public'::regnamespace
                  AND t.relname = 'users' AND c.conname = 'CK_users_role');
            """,
            ct).ConfigureAwait(false);
        bool alreadyMigrated = hasRoleCheck && columns.Contains("full_name") && columns.Contains("revision");

        (long total, long unknownUsers, long distinctUnknown, long blankNames, long blankEmails,
            long disabledUsers, long resultingDirecteurs, long resultingActive, long retired) =
            await ReadRoleAggregatesAsync(connection, byRole, ct).ConfigureAwait(false);

        (long collisionPairs, long collisionUsers) = await ReadCollisionsAsync(connection, ct).ConfigureAwait(false);

        long pageRows = await OptionalTableCountAsync(connection, "public.page_role_access", ct).ConfigureAwait(false);
        long cycleRows = await OptionalTableCountAsync(connection, "public.user_cycle_access", ct).ConfigureAwait(false);
        long cycleUsers = cycleRows == 0
            ? 0
            : await ScalarLongAsync(
                connection,
                "SELECT count(DISTINCT user_id) FROM public.user_cycle_access;",
                ct).ConfigureAwait(false);
        bool sessionsPresent = await ScalarBoolAsync(
            connection,
            "SELECT to_regclass('public.server_sessions') IS NOT NULL;",
            ct).ConfigureAwait(false);
        long sessionRows = sessionsPresent
            ? await ScalarLongAsync(connection, "SELECT count(*) FROM public.server_sessions;", ct).ConfigureAwait(false)
            : 0;

        return new AccountPreflightCounts(
            UsersTablePresent: true,
            HasRequiredAccountColumns: true,
            AlreadyMigrated: alreadyMigrated,
            TotalUsers: total,
            UsersByCurrentRole: byRole,
            UnknownRoleUsers: unknownUsers,
            DistinctUnknownRoles: distinctUnknown,
            BlankUsernames: blankNames,
            BlankEmails: blankEmails,
            IdentifierCollisionPairs: collisionPairs,
            IdentifierCollisionUsers: collisionUsers,
            ResultingDirecteurs: resultingDirecteurs,
            ResultingActiveDirecteurs: resultingActive,
            DisabledUsers: disabledUsers,
            RetiredPlaceholderUsers: retired,
            PageRoleAccessRows: pageRows,
            UserCycleAccessRows: cycleRows,
            UsersWithCycleAccess: cycleUsers,
            ServerSessionsTablePresent: sessionsPresent,
            ServerSessionRows: sessionRows);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The aggregate SQL is built only from the fixed known-role and alias constants in this type; no caller or database value is interpolated.")]
    private static async Task<(long, long, long, long, long, long, long, long, long)>
        ReadRoleAggregatesAsync(
            NpgsqlConnection connection,
            Dictionary<string, long> byRole,
            CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = BuildAggregateSql();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);

        long Get(string name) => reader.GetInt64(reader.GetOrdinal(name));

        foreach ((string alias, string role) in RoleCountColumns)
        {
            byRole[role] = Get(alias);
        }

        return (
            Get("total"),
            Get("unknown_users"),
            Get("distinct_unknown_roles"),
            Get("blank_usernames"),
            Get("blank_emails"),
            Get("disabled_users"),
            Get("resulting_directeurs"),
            Get("resulting_active_directeurs"),
            Get("retired_placeholders"));
    }

    private static string BuildAggregateSql()
    {
        string knownList = string.Join(
            ", ",
            AccountPreflightRules.KnownCurrentRoles.Select(static role => $"'{role}'"));
        List<string> roleCounts = RoleCountColumns
            .Select(static entry => $"count(*) FILTER (WHERE role_key = '{entry.Role}') AS {entry.Alias}")
            .ToList();
        string roleSql = string.Join(",\n                ", roleCounts);
        return $$"""
            WITH normalized AS (
                SELECT lower(btrim(role, {{TrimCharactersSql}})) AS role_key, disabled, name, email
                FROM public.users
            )
            SELECT
                count(*) AS total,
                {{roleSql}},
                count(*) FILTER (WHERE role_key IS NULL OR role_key NOT IN ({{knownList}})) AS unknown_users,
                count(DISTINCT role_key) FILTER (WHERE role_key IS NULL OR role_key NOT IN ({{knownList}})) AS distinct_unknown_roles,
                count(*) FILTER (WHERE btrim(name, {{TrimCharactersSql}}) = '') AS blank_usernames,
                count(*) FILTER (WHERE email IS NOT NULL AND btrim(email, {{TrimCharactersSql}}) = '') AS blank_emails,
                count(*) FILTER (WHERE disabled) AS disabled_users,
                count(*) FILTER (WHERE role_key IN ('admin', 'principal', 'director', 'staff', 'directeur')) AS resulting_directeurs,
                count(*) FILTER (WHERE role_key IN ('admin', 'principal', 'director', 'staff', 'directeur') AND NOT disabled) AS resulting_active_directeurs,
                count(*) FILTER (WHERE role_key IN ('teacher', 'admin-assistant', 'viewer')) AS retired_placeholders
            FROM normalized;
            """;
    }

    private static async Task<(long Pairs, long Users)> ReadCollisionsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = $$"""
            WITH normalized AS (
                SELECT id,
                       btrim(name, {{TrimCharactersSql}}) COLLATE pencil2_nocase AS username_key,
                       CASE WHEN email IS NULL OR btrim(email, {{TrimCharactersSql}}) = '' THEN NULL
                            ELSE btrim(email, {{TrimCharactersSql}}) END COLLATE pencil2_nocase AS email_key
                FROM public.users
            ), pairs AS (
                SELECT a.id AS left_id, b.id AS right_id
                FROM normalized a
                JOIN normalized b ON a.id < b.id
                WHERE a.username_key = b.username_key
                   OR (a.email_key IS NOT NULL AND a.email_key = b.email_key)
                   OR (a.email_key IS NOT NULL AND a.email_key = b.username_key)
                   OR (b.email_key IS NOT NULL AND b.email_key = a.username_key)
            )
            SELECT (SELECT count(*) FROM pairs) AS pair_count,
                   (SELECT count(*) FROM (
                        SELECT left_id AS user_id FROM pairs
                        UNION
                        SELECT right_id AS user_id FROM pairs) affected) AS user_count;
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private static async Task<HashSet<string>> ReadUsersColumnsAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        HashSet<string> columns = new(StringComparer.Ordinal);
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT column_name
            FROM information_schema.columns
            WHERE table_schema = 'public' AND table_name = 'users';
            """;
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private static async Task<long> OptionalTableCountAsync(NpgsqlConnection connection, string table, CancellationToken ct)
    {
        bool present = await ScalarBoolAsync(
            connection,
            "SELECT to_regclass(@table) IS NOT NULL;",
            ct,
            static (command, value) => command.Parameters.AddWithValue("@table", value),
            table).ConfigureAwait(false);
        if (!present)
        {
            return 0;
        }

        string sql = table switch
        {
            "public.page_role_access" => "SELECT count(*) FROM public.page_role_access;",
            "public.user_cycle_access" => "SELECT count(*) FROM public.user_cycle_access;",
            _ => throw new InvalidOperationException("Unexpected preflight table."),
        };
        return await ScalarLongAsync(connection, sql, ct).ConfigureAwait(false);
    }

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection,
        string sql,
        CancellationToken ct,
        Action<NpgsqlCommand, string>? bind = null,
        string? parameterValue = null)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        bind?.Invoke(command, parameterValue!);
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is bool flag && flag;
    }

    private static async Task<long> ScalarLongAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using NpgsqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>Parsed <c>account-preflight</c> arguments. Always read-only; never accepts a source database.</summary>
internal sealed record AccountPreflightArguments(string PostgresEnvironment, string? ReportOut)
{
    public const string DefaultPostgresEnvironment = ApplySchemaArguments.DefaultPostgresEnvironment;

    public static bool TryParse(
        ReadOnlySpan<string> args,
        [NotNullWhen(true)] out AccountPreflightArguments? parsed,
        [NotNullWhen(false)] out string? error)
    {
        parsed = null;
        error = null;
        string postgresEnvironment = DefaultPostgresEnvironment;
        string? reportOut = null;
        bool sawPostgresEnvironment = false;
        bool sawReportOut = false;

        for (int i = 0; i < args.Length; i++)
        {
            string current = args[i];
            if (current.Equals("--postgres-env", StringComparison.OrdinalIgnoreCase))
            {
                if (sawPostgresEnvironment)
                {
                    error = "Option '--postgres-env' was specified more than once.";
                    return false;
                }

                if (!TryReadValue(args, ref i, "--postgres-env", out string? value, out error))
                {
                    return false;
                }

                if (!IsEnvironmentName(value))
                {
                    error = "--postgres-env must name an environment variable.";
                    return false;
                }

                sawPostgresEnvironment = true;
                postgresEnvironment = value;
                continue;
            }

            if (current.Equals("--report-out", StringComparison.OrdinalIgnoreCase))
            {
                if (sawReportOut)
                {
                    error = "Option '--report-out' was specified more than once.";
                    return false;
                }

                if (!TryReadValue(args, ref i, "--report-out", out string? value, out error))
                {
                    return false;
                }

                sawReportOut = true;
                reportOut = value;
                continue;
            }

            error = $"Unknown or malformed option '{current}'. account-preflight is read-only and accepts only --postgres-env and --report-out.";
            return false;
        }

        parsed = new AccountPreflightArguments(postgresEnvironment, reportOut);
        return true;
    }

    private static bool TryReadValue(
        ReadOnlySpan<string> args,
        ref int index,
        string option,
        [NotNullWhen(true)] out string? value,
        [NotNullWhen(false)] out string? error)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            value = null;
            error = $"Option '{option}' requires a value.";
            return false;
        }

        index++;
        value = args[index];
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"Option '{option}' requires a value.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsEnvironmentName(string value)
    {
        if (value.Length == 0 || !(char.IsAsciiLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            char ch = value[i];
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '_')
            {
                return false;
            }
        }

        return true;
    }
}
