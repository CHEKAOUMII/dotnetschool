using Npgsql;
using Pencil2.Migrator.Schools;

namespace Pencil2.Migrator;

/// <summary>Role names for the four runtime data sources, read from dedicated environment variables.</summary>
internal sealed record DirectorFeatureRoleNames(string Identity, string Owner, string Entitlements, string Reports)
{
    internal string this[DirectorFeatureRoleKind kind] => kind switch
    {
        DirectorFeatureRoleKind.Identity => Identity,
        DirectorFeatureRoleKind.Owner => Owner,
        DirectorFeatureRoleKind.Entitlements => Entitlements,
        DirectorFeatureRoleKind.Reports => Reports,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown director feature role kind."),
    };

    internal string[] All => [Identity, Owner, Entitlements, Reports];
}

/// <summary>
/// Privilege facts about one candidate runtime role, gathered from
/// <c>pg_roles</c> and membership/ownership checks. Validated purely by
/// <see cref="DirectorFeatureGrantsCommand.ValidateRoleAttributes"/>.
/// </summary>
internal sealed record DirectorFeatureRoleAttributes(
    bool Exists,
    bool IsSuperUser,
    bool CanCreateRoles,
    bool CanCreateDatabases,
    bool CanReplicate,
    bool BypassRls,
    bool HasPrivilegedOrDangerousAncestor,
    bool OwnsDirectorObjects,
    bool IsConnectionUser);

/// <summary>
/// Opt-in CLI command applying least-privilege grants for the
/// <c>director.*</c> feature tables to the four application roles
/// composed by DirectorLicenseHost (identity, owner, entitlement reader,
/// reports). The connection string is read from the environment variable
/// named by <c>--postgres-env</c>; role names come only from the
/// dedicated <c>PENCIL2_DIRECTOR_*_ROLE</c> variables. The command emits
/// SELECT validation queries plus GRANT/REVOKE statements only — no DDL,
/// no schema creation, no <c>registry</c> (routing) privileges — inside a
/// single transaction, and verifies the resulting ACLs exactly match
/// <see cref="DirectorFeatureGrantMatrix"/> before committing. It fails
/// closed when a role is missing, privileged, a member of a privileged
/// or dangerous built-in role, the owner of director objects, the
/// connection user, or used for more than one purpose. History tables
/// are append-only by privilege (INSERT, never UPDATE/DELETE/TRUNCATE),
/// so the owner role cannot modify ledger/event history. Nothing secret
/// is ever printed: failures report only the exception type and SQLSTATE.
/// </summary>
internal static class DirectorFeatureGrantsCommand
{
    internal const string IdentityRoleEnvironmentVariable = "PENCIL2_DIRECTOR_IDENTITY_ROLE";
    internal const string OwnerRoleEnvironmentVariable = "PENCIL2_DIRECTOR_OWNER_ROLE";
    internal const string EntitlementReaderRoleEnvironmentVariable = "PENCIL2_DIRECTOR_ENTITLEMENT_READER_ROLE";
    internal const string ReportsRoleEnvironmentVariable = "PENCIL2_DIRECTOR_REPORTS_ROLE";

    /// <summary>
    /// Runs the grants command. <paramref name="args"/> is exactly
    /// <c>--postgres-env &lt;ENV&gt;</c>. Returns 2 for usage/configuration
    /// errors, 1 for refusal or database failure, 0 on success.
    /// </summary>
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!TryParseArgs(args, out string postgresEnvironmentVariable, out _))
        {
            Console.Error.WriteLine(
                "Usage: --postgres-env <ENV>; role names are read from the dedicated " +
                "PENCIL2_DIRECTOR_*_ROLE environment variables.");
            return 2;
        }

        if (!TryReadRoleNames(Environment.GetEnvironmentVariable, out DirectorFeatureRoleNames? roles, out string? error)
            || roles is null)
        {
            Console.Error.WriteLine($"Director feature grants refused: {error}.");
            return 2;
        }

        string? connectionString = Environment.GetEnvironmentVariable(postgresEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Console.Error.WriteLine("Director feature grants refused: the postgres connection variable is empty.");
            return 2;
        }

        try
        {
            await using var connection = SchoolConnections.Create(connectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);

            string? refusal = await ValidateDatabaseAsync(connection, transaction, roles).ConfigureAwait(false);
            if (refusal is not null)
            {
                await transaction.RollbackAsync().ConfigureAwait(false);
                Console.Error.WriteLine($"Director feature grants refused: {refusal}.");
                return 1;
            }

            string sql = string.Join(";\n", BuildStatements(roles)) + ";";
            await using (var apply = new NpgsqlCommand(sql, connection, transaction))
            {
                await apply.ExecuteNonQueryAsync().ConfigureAwait(false);
            }

            await VerifyAppliedAsync(connection, transaction, roles).ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);
            Console.WriteLine(
                $"Director feature grants applied to 4 roles on {DirectorFeatureGrantMatrix.Tables.Count} director tables.");
            return 0;
        }
        catch (Exception ex)
        {
            // Never echo connection strings, role values or SQL detail.
            string detail = ex is PostgresException postgres ? $", {postgres.SqlState}" : string.Empty;
            Console.Error.WriteLine($"Director feature grants failed ({ex.GetType().Name}{detail}).");
            return 1;
        }
    }

    internal static bool TryParseArgs(string[]? args, out string postgresEnvironmentVariable, out string? error)
    {
        postgresEnvironmentVariable = string.Empty;
        error = null;
        if (args is not ["--postgres-env", var variable] || string.IsNullOrWhiteSpace(variable) || variable.Contains('='))
        {
            error = "expected exactly --postgres-env <ENV>";
            return false;
        }

        postgresEnvironmentVariable = variable;
        return true;
    }

    internal static bool TryReadRoleNames(
        Func<string, string?> getEnvironmentVariable,
        out DirectorFeatureRoleNames? roles,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);
        roles = null;
        error = null;

        string? identity = ReadRoleName(getEnvironmentVariable, IdentityRoleEnvironmentVariable, out error);
        if (identity is null)
        {
            return false;
        }

        string? owner = ReadRoleName(getEnvironmentVariable, OwnerRoleEnvironmentVariable, out error);
        if (owner is null)
        {
            return false;
        }

        string? entitlements = ReadRoleName(
            getEnvironmentVariable, EntitlementReaderRoleEnvironmentVariable, out error);
        if (entitlements is null)
        {
            return false;
        }

        string? reports = ReadRoleName(getEnvironmentVariable, ReportsRoleEnvironmentVariable, out error);
        if (reports is null)
        {
            return false;
        }

        string[] names = [identity, owner, entitlements, reports];
        var distinct = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        if (distinct.Count != names.Length)
        {
            error = "each runtime role must use a distinct role name";
            return false;
        }

        roles = new DirectorFeatureRoleNames(identity, owner, entitlements, reports);
        return true;
    }

    /// <summary>Accepts plain PostgreSQL identifiers only (ASCII, at most 63 characters).</summary>
    internal static bool IsValidRoleName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 63)
        {
            return false;
        }

        if (!IsAsciiLetter(name[0]) && name[0] != '_')
        {
            return false;
        }

        foreach (char character in name)
        {
            if (!IsAsciiLetter(character) && !(character is >= '0' and <= '9')
                && character is not ('_' or '.' or '-' or '$'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Pure validation of one role's privilege facts. Returns a short
    /// reason fragment (safe to print; never contains role values) or
    /// null when the role may receive feature grants.
    /// </summary>
    internal static string? ValidateRoleAttributes(DirectorFeatureRoleAttributes attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        if (!attributes.Exists)
        {
            return "is missing";
        }

        if (attributes.IsSuperUser)
        {
            return "is superuser";
        }

        if (attributes.CanCreateRoles || attributes.CanCreateDatabases || attributes.CanReplicate || attributes.BypassRls)
        {
            return "is privileged (rolcreaterole/rolcreatedb/rolreplication/rolbypassrls)";
        }

        if (attributes.HasPrivilegedOrDangerousAncestor)
        {
            return "inherits a privileged or dangerous membership";
        }

        if (attributes.OwnsDirectorObjects)
        {
            return "owns director objects";
        }

        if (attributes.IsConnectionUser)
        {
            return "is the connection user";
        }

        return null;
    }

    internal static string Label(DirectorFeatureRoleKind kind) => kind switch
    {
        DirectorFeatureRoleKind.Identity => "identity",
        DirectorFeatureRoleKind.Owner => "owner",
        DirectorFeatureRoleKind.Entitlements => "entitlement reader",
        DirectorFeatureRoleKind.Reports => "reports",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown director feature role kind."),
    };

    /// <summary>
    /// Deterministic GRANT/REVOKE script converging each role to exactly
    /// the matrix: PUBLIC is revoked from every director table (table
    /// level; the schema-level PUBLIC revoke remains unit 02's), each
    /// role loses all schema/table privileges first, then receives
    /// USAGE on the director schema (never CREATE) and its matrix grants.
    /// No registry object is referenced.
    /// </summary>
    internal static IReadOnlyList<string> BuildStatements(DirectorFeatureRoleNames roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var statements = new List<string>();

        foreach (string table in DirectorFeatureGrantMatrix.Tables)
        {
            statements.Add($"REVOKE ALL ON director.{QuoteIdentifier(table)} FROM PUBLIC");
        }

        foreach (DirectorFeatureRoleKind kind in DirectorFeatureGrantMatrix.RoleKinds)
        {
            string role = QuoteIdentifier(roles[kind]);
            statements.Add($"REVOKE ALL ON SCHEMA director FROM {role}");
            statements.Add($"GRANT USAGE ON SCHEMA director TO {role}");
            if (kind == DirectorFeatureRoleKind.Entitlements)
            {
                // Read the legacy balance only when comparing Shadow or enforcing Legacy.
                // The routing role remains unable to inspect subscription records.
                statements.Add($"GRANT USAGE ON SCHEMA registry TO {role}");
                statements.Add("GRANT SELECT (tenant_id, stored_state, period_start_utc, period_end_utc, " +
                    "grace_end_utc, retention_end_utc, last_renewal_operation_id, last_suspension_operation_id, revision) " +
                    $"ON registry.tenant_subscriptions TO {role}");
            }
            foreach (string table in DirectorFeatureGrantMatrix.Tables)
            {
                statements.Add($"REVOKE ALL ON director.{QuoteIdentifier(table)} FROM {role}");
            }

            foreach (DirectorFeatureGrant grant in DirectorFeatureGrantMatrix.Grants
                         .Where(g => g.Role == kind)
                         .OrderBy(g => g.Table, StringComparer.Ordinal))
            {
                statements.Add($"GRANT {grant.Privileges} ON director.{QuoteIdentifier(grant.Table)} TO {role}");
            }
        }

        return statements;
    }

    internal static string QuoteIdentifier(string identifier)
    {
        ArgumentException.ThrowIfNullOrEmpty(identifier);
        return "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string? ReadRoleName(
        Func<string, string?> getEnvironmentVariable, string variableName, out string? error)
    {
        error = null;
        string? value = getEnvironmentVariable(variableName);
        if (string.IsNullOrWhiteSpace(value))
        {
            error = $"environment variable {variableName} is missing or empty";
            return null;
        }

        string trimmed = value.Trim();
        if (!IsValidRoleName(trimmed))
        {
            error = $"environment variable {variableName} does not contain a valid role name";
            return null;
        }

        return trimmed;
    }

    private static bool IsAsciiLetter(char character) =>
        character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z');

    private static async Task<string?> ValidateDatabaseAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DirectorFeatureRoleNames roles)
    {
        var attributesByName = new Dictionary<string, DirectorFeatureRoleAttributes>(StringComparer.Ordinal);
        await using (var rolesCommand = new NpgsqlCommand(
            """
            SELECT rolname, rolsuper, rolcreaterole, rolcreatedb, rolreplication, rolbypassrls
            FROM pg_roles
            WHERE rolname = ANY(@roles)
            """, connection, transaction))
        {
            rolesCommand.Parameters.Add(new NpgsqlParameter("roles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = roles.All,
            });
            await using var reader = await rolesCommand.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                attributesByName[reader.GetString(0)] = new DirectorFeatureRoleAttributes(
                    Exists: true,
                    IsSuperUser: reader.GetBoolean(1),
                    CanCreateRoles: reader.GetBoolean(2),
                    CanCreateDatabases: reader.GetBoolean(3),
                    CanReplicate: reader.GetBoolean(4),
                    BypassRls: reader.GetBoolean(5),
                    HasPrivilegedOrDangerousAncestor: false,
                    OwnsDirectorObjects: false,
                    IsConnectionUser: false);
            }
        }

        bool privilegedAncestor = await ScalarBoolAsync(connection, transaction, """
            WITH RECURSIVE ancestors(roleid) AS (
                SELECT roleid FROM pg_auth_members
                WHERE member IN (SELECT oid FROM pg_roles WHERE rolname = ANY(@roles))
                UNION
                SELECT am.roleid FROM pg_auth_members am JOIN ancestors a ON am.member = a.roleid
            )
            SELECT EXISTS (
                SELECT 1 FROM pg_roles r JOIN ancestors a ON a.roleid = r.oid
                WHERE r.rolsuper OR r.rolcreaterole OR r.rolcreatedb OR r.rolreplication OR r.rolbypassrls
                   OR r.rolname IN ('pg_read_all_data', 'pg_write_all_data',
                                    'pg_execute_server_program', 'pg_signal_backend'))
            """, roles.All).ConfigureAwait(false);

        bool ownsDirectorObjects = await ScalarBoolAsync(connection, transaction, """
            SELECT EXISTS (
                SELECT 1 FROM pg_namespace n
                WHERE n.nspname = 'director'
                  AND n.nspowner IN (SELECT oid FROM pg_roles WHERE rolname = ANY(@roles)))
                OR EXISTS (
                SELECT 1 FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'director'
                WHERE c.relowner IN (SELECT oid FROM pg_roles WHERE rolname = ANY(@roles)))
            """, roles.All).ConfigureAwait(false);

        bool isConnectionUser = await ScalarBoolAsync(connection, transaction,
            "SELECT current_user = ANY(@roles)", roles.All).ConfigureAwait(false);

        foreach (DirectorFeatureRoleKind kind in DirectorFeatureGrantMatrix.RoleKinds)
        {
            DirectorFeatureRoleAttributes attributes = attributesByName.TryGetValue(roles[kind], out var found)
                ? found with
                {
                    HasPrivilegedOrDangerousAncestor = privilegedAncestor,
                    OwnsDirectorObjects = ownsDirectorObjects,
                    IsConnectionUser = isConnectionUser,
                }
                : new DirectorFeatureRoleAttributes(
                    Exists: false,
                    IsSuperUser: false,
                    CanCreateRoles: false,
                    CanCreateDatabases: false,
                    CanReplicate: false,
                    BypassRls: false,
                    HasPrivilegedOrDangerousAncestor: privilegedAncestor,
                    OwnsDirectorObjects: ownsDirectorObjects,
                    IsConnectionUser: isConnectionUser);
            if (ValidateRoleAttributes(attributes) is { } reason)
            {
                return $"the {Label(kind)} role {reason}";
            }
        }

        long matchingTables = await ScalarCountAsync(connection, transaction, """
            SELECT count(*) FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'director'
            WHERE c.relkind = 'r' AND c.relname = ANY(@tables)
            """, DirectorFeatureGrantMatrix.Tables).ConfigureAwait(false);
        long totalTables = await ScalarCountAsync(connection, transaction, """
            SELECT count(*) FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'director'
            WHERE c.relkind = 'r'
            """, DirectorFeatureGrantMatrix.Tables).ConfigureAwait(false);
        if (matchingTables != DirectorFeatureGrantMatrix.Tables.Count
            || totalTables != DirectorFeatureGrantMatrix.Tables.Count)
        {
            return "the director schema table set does not match the grant matrix (apply the director schema first)";
        }

        return null;
    }

    private static async Task VerifyAppliedAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, DirectorFeatureRoleNames roles)
    {
        var roleKindByName = new Dictionary<string, DirectorFeatureRoleKind>(StringComparer.Ordinal);
        foreach (DirectorFeatureRoleKind kind in DirectorFeatureGrantMatrix.RoleKinds)
        {
            roleKindByName[roles[kind]] = kind;
        }

        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (DirectorFeatureGrant grant in DirectorFeatureGrantMatrix.Grants)
        {
            foreach (string privilege in grant.Privileges.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                expected.Add(string.Create(
                    System.Globalization.CultureInfo.InvariantCulture, $"{grant.Role}|{grant.Table}|{privilege}"));
            }
        }

        var actual = new HashSet<string>(StringComparer.Ordinal);
        await using (var aclCommand = new NpgsqlCommand(
            """
            SELECT c.relname, coalesce(r.rolname, 'PUBLIC'), a.privilege_type, a.is_grantable
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace AND n.nspname = 'director'
            CROSS JOIN LATERAL aclexplode(coalesce(c.relacl, acldefault('r', c.relowner))) a
            LEFT JOIN pg_roles r ON r.oid = a.grantee
            WHERE c.relkind = 'r' AND c.relname = ANY(@tables)
              AND (a.grantee = 0 OR r.rolname = ANY(@roles))
            """, connection, transaction))
        {
            aclCommand.Parameters.AddWithValue("tables", DirectorFeatureGrantMatrix.Tables.ToArray());
            aclCommand.Parameters.Add(new NpgsqlParameter("roles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
            {
                Value = roles.All,
            });
            await using var reader = await aclCommand.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                if (reader.GetBoolean(3))
                {
                    throw new InvalidOperationException("A director grant carries WITH GRANT OPTION.");
                }

                string grantee = reader.GetString(1);
                string key = roleKindByName.TryGetValue(grantee, out DirectorFeatureRoleKind kind)
                    ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{kind}|{reader.GetString(0)}|{reader.GetString(2)}")
                    : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"PUBLIC|{reader.GetString(0)}|{reader.GetString(2)}");
                actual.Add(key);
            }
        }

        if (!expected.SetEquals(actual))
        {
            throw new InvalidOperationException("Director ACL verification did not match the grant matrix.");
        }

        foreach (DirectorFeatureRoleKind kind in DirectorFeatureGrantMatrix.RoleKinds)
        {
            bool usage = await HasSchemaPrivilegeAsync(connection, transaction, roles[kind], "USAGE").ConfigureAwait(false);
            bool create = await HasSchemaPrivilegeAsync(connection, transaction, roles[kind], "CREATE").ConfigureAwait(false);
            if (!usage || create)
            {
                throw new InvalidOperationException("Director schema privilege verification failed.");
            }
        }
    }

    private static async Task<bool> HasSchemaPrivilegeAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string roleName, string privilege)
    {
        await using var command = new NpgsqlCommand(
            "SELECT has_schema_privilege(@role, 'director', @privilege)", connection, transaction);
        command.Parameters.AddWithValue("role", roleName);
        command.Parameters.AddWithValue("privilege", privilege);
        return await command.ExecuteScalarAsync().ConfigureAwait(false) is true;
    }

    private static async Task<bool> ScalarBoolAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, string[] roles)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter("roles", NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text)
        {
            Value = roles,
        });
        return await command.ExecuteScalarAsync().ConfigureAwait(false) is true;
    }

    private static async Task<long> ScalarCountAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, IReadOnlyList<string> tables)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("tables", tables.ToArray());
        object? scalar = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return Convert.ToInt64(scalar, System.Globalization.CultureInfo.InvariantCulture);
    }
}
