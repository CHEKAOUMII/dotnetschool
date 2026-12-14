using System.Security.Cryptography;
using System.Globalization;

namespace Pencil2.Migrator.Schools.Database;

/// <summary>
/// One SQL statement plus its redacted twin. <see cref="Sql"/> is executed;
/// <see cref="RedactedSql"/> is the only form that may be printed, logged or put
/// in a plan/report (it replaces any password literal with <c>***</c>).
/// </summary>
internal sealed record SchoolDatabaseStatement(string Sql, string RedactedSql)
{
    public override string ToString() => RedactedSql;
}

/// <summary>
/// Statement builders and provenance encoding for school-database provisioning.
/// Every identifier passed here must already have passed
/// <see cref="SchoolDatabaseIdentifiers"/> validation; quoting is defense in depth.
/// </summary>
internal static class SchoolDatabaseSql
{
    internal const string DatabaseProvenanceKind = "school-database";
    internal const string RoleProvenanceKind = "school-role";
    internal const string OwnerRoleKind = "owner";
    internal const string RuntimeRoleKind = "runtime";

    internal static string QuoteIdentifier(string identifier) =>
        "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    internal static string QuoteLiteral(string value) =>
        "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    // CREATE ROLE has no parameter slot. Supply a salted SCRAM verifier so even
    // PostgreSQL statement logging never sees the runtime password in clear.
    private static string Verifier(string password)
    {
        const int iterations = 32768;
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] salted = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        try
        {
            byte[] storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
            byte[] serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
            return FormattableString.Invariant(
                $"SCRAM-SHA-256${iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salted);
        }
    }
    internal static string DatabaseProvenance(SchoolDatabaseProvisionRequest request) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"pencil2:v1 kind={DatabaseProvenanceKind} tenant={request.TenantId:N} cluster={request.ClusterId} database={request.DatabaseName} operation={request.OperationId}");

    internal static string RoleProvenance(SchoolDatabaseProvisionRequest request, string roleKind) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"pencil2:v1 kind={RoleProvenanceKind} role={roleKind} tenant={request.TenantId:N} database={request.DatabaseName} operation={request.OperationId}");

    internal static bool TryParseProvenance(
        string? comment,
        string expectedKind,
        out Guid tenantId,
        out IReadOnlyDictionary<string, string> fields)
    {
        tenantId = Guid.Empty;
        fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(comment))
        {
            return false;
        }

        string[] parts = comment.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2
            || !string.Equals(parts[0], "pencil2:v1", StringComparison.Ordinal))
        {
            return false;
        }

        var parsed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string part in parts.Skip(1))
        {
            int separator = part.IndexOf('=');
            if (separator <= 0 || separator == part.Length - 1)
            {
                return false;
            }

            parsed[part[..separator]] = part[(separator + 1)..];
        }

        if (!parsed.TryGetValue("kind", out string? kind)
            || !string.Equals(kind, expectedKind, StringComparison.Ordinal)
            || !parsed.TryGetValue("tenant", out string? tenantText)
            || !Guid.TryParseExact(tenantText, "N", out tenantId))
        {
            return false;
        }

        fields = parsed;
        return true;
    }

    internal static bool DatabaseProvenanceMatches(
        string? comment,
        SchoolDatabaseProvisionRequest request,
        out bool present)
    {
        present = !string.IsNullOrWhiteSpace(comment);
        if (!present)
        {
            return false;
        }

        return TryParseProvenance(comment, DatabaseProvenanceKind, out Guid tenantId, out var fields)
            && tenantId == request.TenantId
            && fields.TryGetValue("database", out string? database)
            && string.Equals(database, request.DatabaseName, StringComparison.Ordinal)
            && fields.TryGetValue("cluster", out string? cluster)
            && string.Equals(cluster, request.ClusterId, StringComparison.Ordinal);
    }

    internal static bool RoleProvenanceMatches(
        string? comment,
        SchoolDatabaseProvisionRequest request,
        string roleKind)
    {
        return TryParseProvenance(comment, RoleProvenanceKind, out Guid tenantId, out var fields)
            && tenantId == request.TenantId
            && fields.TryGetValue("role", out string? kind)
            && string.Equals(kind, roleKind, StringComparison.Ordinal)
            && fields.TryGetValue("database", out string? database)
            && string.Equals(database, request.DatabaseName, StringComparison.Ordinal);
    }

    internal static string LockKey(SchoolDatabaseProvisionRequest request) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"pencil2-school-db:{request.DatabaseName}:{request.TenantId:N}");

    internal static SchoolDatabaseStatement AcquireLock(SchoolDatabaseProvisionRequest request) =>
        Plain($"SELECT pg_advisory_lock(hashtextextended({QuoteLiteral(LockKey(request))}, 20261214))");

    internal static SchoolDatabaseStatement ReleaseLock(SchoolDatabaseProvisionRequest request) =>
        Plain($"SELECT pg_advisory_unlock(hashtextextended({QuoteLiteral(LockKey(request))}, 20261214))");

    internal static SchoolDatabaseStatement Begin() => Plain("BEGIN");

    internal static SchoolDatabaseStatement Commit() => Plain("COMMIT");

    internal static SchoolDatabaseStatement Rollback() => Plain("ROLLBACK");

    /// <summary>Role attributes + provenance comment. Columns: canlogin, superuser, createdb, createrole, replication, bypassrls, inherit, connection limit, comment.</summary>
    internal static string SelectRole(string roleName) =>
        "SELECT rolcanlogin, rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls, " +
        $"rolinherit, rolconnlimit, shobj_description(oid, 'pg_authid') FROM pg_roles WHERE rolname = {QuoteLiteral(roleName)}";

    internal static SchoolDatabaseStatement CreateOwnerRole(SchoolDatabaseProvisionRequest request) =>
        Plain(
            $"CREATE ROLE {QuoteIdentifier(request.OwnerRoleName)} NOLOGIN NOSUPERUSER NOCREATEDB " +
            "NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT");

    internal static SchoolDatabaseStatement CreateRuntimeRole(SchoolDatabaseProvisionRequest request)
    {
        string prefix = $"CREATE ROLE {QuoteIdentifier(request.RuntimeRoleName)} LOGIN NOSUPERUSER NOCREATEDB " +
            "NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT " +
            string.Create(
                CultureInfo.InvariantCulture,
                $"CONNECTION LIMIT {request.RuntimeConnectionLimit} PASSWORD ");
        return new SchoolDatabaseStatement(prefix + QuoteLiteral(Verifier(request.RuntimeRolePassword)), prefix + "'***'");
    }

    internal static SchoolDatabaseStatement CommentOnRole(
        SchoolDatabaseProvisionRequest request,
        string roleName,
        string roleKind) =>
        Plain(
            $"COMMENT ON ROLE {QuoteIdentifier(roleName)} IS " +
            QuoteLiteral(RoleProvenance(request, roleKind)));

    internal static string SelectDatabaseOwner(SchoolDatabaseProvisionRequest request) =>
        $"SELECT datdba::regrole::text FROM pg_database WHERE datname = {QuoteLiteral(request.DatabaseName)}";

    internal static string SelectDatabaseComment(SchoolDatabaseProvisionRequest request) =>
        $"SELECT shobj_description(oid, 'pg_database') FROM pg_database WHERE datname = {QuoteLiteral(request.DatabaseName)}";

    /// <summary>
    /// Creates the isolated database. Runs outside any transaction (PostgreSQL
    /// restriction); <c>template0</c> plus <c>LC_COLLATE/LC_CTYPE 'C' ALLOW_CONNECTIONS false</c> mirror the
    /// deterministic-collation baseline of ADR-0003.
    /// </summary>
    internal static SchoolDatabaseStatement CreateDatabase(SchoolDatabaseProvisionRequest request) =>
        Plain(
            $"CREATE DATABASE {QuoteIdentifier(request.DatabaseName)} OWNER {QuoteIdentifier(request.OwnerRoleName)} " +
            "TEMPLATE template0 ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' ALLOW_CONNECTIONS false");

    internal static SchoolDatabaseStatement CommentOnDatabase(SchoolDatabaseProvisionRequest request) =>
        Plain(
            $"COMMENT ON DATABASE {QuoteIdentifier(request.DatabaseName)} IS " +
            QuoteLiteral(DatabaseProvenance(request)));

    /// <summary>
    /// Revokes every PUBLIC database privilege (CONNECT, TEMPORARY, CREATE).
    /// Emitted from the maintenance connection immediately after CREATE DATABASE
    /// and before the school database is opened for schema work.
    /// </summary>
    internal static SchoolDatabaseStatement RevokePublicOnDatabase(SchoolDatabaseProvisionRequest request) =>
        Plain($"REVOKE ALL ON DATABASE {QuoteIdentifier(request.DatabaseName)} FROM PUBLIC");

    internal static SchoolDatabaseStatement EnableConnections(SchoolDatabaseProvisionRequest request) =>
        Plain($"ALTER DATABASE {QuoteIdentifier(request.DatabaseName)} ALLOW_CONNECTIONS true");

    internal static SchoolDatabaseStatement GrantConnect(SchoolDatabaseProvisionRequest request) =>
        Plain(
            $"GRANT CONNECT ON DATABASE {QuoteIdentifier(request.DatabaseName)} " +
            $"TO {QuoteIdentifier(request.RuntimeRoleName)}");

    internal static string SelectPublicConnect(SchoolDatabaseProvisionRequest request) =>
        $"SELECT EXISTS (SELECT FROM pg_database d CROSS JOIN LATERAL aclexplode(coalesce(d.datacl, acldefault('d', d.datdba))) a WHERE d.datname = {QuoteLiteral(request.DatabaseName)} AND a.grantee = 0 AND a.privilege_type = 'CONNECT')";

    internal static string SelectRuntimeConnect(SchoolDatabaseProvisionRequest request) =>
        $"SELECT has_database_privilege({QuoteLiteral(request.RuntimeRoleName)}, {QuoteLiteral(request.DatabaseName)}, 'CONNECT')";

    internal static string SelectSchemaUsage(string roleName) =>
        $"SELECT has_schema_privilege({QuoteLiteral(roleName)}, 'public', 'USAGE')";

    internal static string SelectSchemaCreate(string roleName) =>
        $"SELECT has_schema_privilege({QuoteLiteral(roleName)}, 'public', 'CREATE')";

    internal static string SelectTablePrivilege(string roleName, string tableName, string privilege) =>
        $"SELECT has_table_privilege({QuoteLiteral(roleName)}, {QuoteLiteral("public." + QuoteIdentifier(tableName))}, {QuoteLiteral(privilege)})";

    internal static string SelectFirstPublicTable() =>
        "SELECT tablename FROM pg_tables WHERE schemaname = 'public' AND tablename = 'users' LIMIT 1";

    internal static string SelectCurrentUser() => "SELECT current_user::text";

    internal static string SelectCurrentUserRoleFlags() =>
        "SELECT rolsuper, rolcreatedb, rolcreaterole FROM pg_roles WHERE rolname = current_user";

    internal static string SelectAppliedHeadMigration() =>
        $"SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\" ORDER BY \"MigrationId\" DESC LIMIT 1";

    /// <summary>
    /// Target-database grants applied only after the schema exists (mirrors
    /// <c>deploy/postgresql/initdb/01-create-app-role.sh</c>): PUBLIC stripped from
    /// the schema, runtime gets USAGE + DML on tables/sequences, never CREATE.
    /// </summary>
    internal static IReadOnlyList<SchoolDatabaseStatement> RuntimeSchemaGrants(
        SchoolDatabaseProvisionRequest request) =>
    [
        Plain("REVOKE ALL ON SCHEMA public FROM PUBLIC"),
        Plain($"GRANT USAGE ON SCHEMA school_identity TO {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain($"GRANT SELECT ON school_identity.identity TO {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain($"GRANT USAGE ON SCHEMA public TO {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain($"REVOKE CREATE ON SCHEMA public FROM {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain(
            $"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public " +
            $"TO {QuoteIdentifier(request.RuntimeRoleName)}"),
        // Wave-11 (agent-4 P1-1): carve the academic audit log back out of
        // the broad grant (parity with deploy/postgresql/initdb/01-create-app-role.sh
        // and scripts/harden-postgresql.sh): the runtime role appends audit
        // rows but must never rewrite history. audit_log exists whenever the
        // schema history is non-empty (migration 0001), which
        // GrantRuntimeAccessAfterSchemaAsync has just proven.
        Plain(
            $"REVOKE UPDATE, DELETE ON public.\"audit_log\" FROM {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain(
            $"REVOKE INSERT, UPDATE, DELETE ON public.\"__EFMigrationsHistory\" FROM {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain(
            $"GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public " +
            $"TO {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain(
            $"ALTER DEFAULT PRIVILEGES FOR ROLE {QuoteIdentifier(request.OwnerRoleName)} IN SCHEMA public " +
            $"GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO {QuoteIdentifier(request.RuntimeRoleName)}"),
        Plain(
            $"ALTER DEFAULT PRIVILEGES FOR ROLE {QuoteIdentifier(request.OwnerRoleName)} IN SCHEMA public " +
            $"GRANT USAGE, SELECT ON SEQUENCES TO {QuoteIdentifier(request.RuntimeRoleName)}"),
    ];

    internal static SchoolDatabaseStatement CreateProbeTable() =>
        Plain("CREATE TABLE \"pencil2_school_probe\" (\"id\" integer)");

    private static SchoolDatabaseStatement Plain(string sql) => new(sql, sql);
}
