using System.Globalization;
using Pencil2.Migrator.Schools.Database;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// Stateful in-memory stand-in for a PostgreSQL 19 cluster for school-database
/// provisioning tests. It mirrors the semantics the provisioner depends on:
/// CREATE DATABASE outside transaction blocks (SQLSTATE 25001 inside one),
/// default PUBLIC CONNECT on a fresh database, transactional role+comment
/// creation, and privilege-denied CREATE TABLE for a restricted runtime role.
/// Synthetic data only; never touches a real server.
/// </summary>
internal sealed class SchoolDatabaseFakeCluster : ISchoolDatabaseSqlExecutor
{
    internal sealed class FakeRole
    {
        internal bool CanLogin { get; set; }
        internal bool Superuser { get; set; }
        internal bool CreateDb { get; set; }
        internal bool CreateRole { get; set; }
        internal bool Replication { get; set; }
        internal bool BypassRls { get; set; }
        internal bool Inherit { get; set; }
        internal int ConnectionLimit { get; set; } = -1;
        internal string? Comment { get; set; }
        internal bool PasswordLiteralSeen { get; set; }
    }

    internal Dictionary<string, FakeRole> Roles { get; } = new(StringComparer.Ordinal);

    internal List<string> Executed { get; } = [];

    internal List<string> Queries { get; } = [];

    internal bool DatabaseExists { get; set; }
    internal string? DatabaseOwner { get; set; }
    internal string? DatabaseComment { get; set; }
    internal bool PublicConnect { get; set; }
    internal bool RuntimeConnect { get; set; }
    internal bool SchemaUsageGranted { get; set; }
    internal bool RuntimeCanCreate { get; set; }
    internal bool TableDmlGranted { get; set; }
    // Wave-11 (agent-4 P1-1): carve-out outcome flags. The broad public grant
    // sets AuditLogUpdateAllowed; the audit_log REVOKE clears it. Tests may
    // set it directly to simulate a cluster where the carve-out is missing.
    internal bool AuditLogUpdateAllowed { get; set; }
    internal bool MigrationHistoryUpdateAllowed { get; set; }
    internal bool SequenceGranted { get; set; }
    internal bool DefaultPrivilegesSet { get; set; }
    internal bool ProbeTableCreated { get; set; }
    internal bool InTransaction { get; set; }
    internal bool Disposed { get; private set; }

    internal bool HistoryTablePresent { get; set; } = true;
    internal string? AppliedHeadMigration { get; set; }
    internal string? CurrentUserName { get; set; }
    internal bool CurrentUserSuperuser { get; set; }
    internal string? FirstPublicTable { get; set; }

    internal Func<string, Exception?>? ExecuteFault { get; set; }

    internal int IndexOfExecuted(string fragment) =>
        Executed.FindIndex(sql => sql.Contains(fragment, StringComparison.Ordinal));

    internal int CountExecuted(string fragment) =>
        Executed.Count(sql => sql.Contains(fragment, StringComparison.Ordinal));

    internal static FakeRole StampedOwnerRole(SchoolDatabaseProvisionRequest request) =>
        new()
        {
            CanLogin = false,
            ConnectionLimit = -1,
            Comment =
                $"pencil2:v1 kind=school-role role=owner tenant={request.TenantId:N} " +
                $"database={request.DatabaseName} operation={request.OperationId}",
        };

    internal static FakeRole StampedRuntimeRole(SchoolDatabaseProvisionRequest request) =>
        new()
        {
            CanLogin = true,
            ConnectionLimit = request.RuntimeConnectionLimit,
            Comment =
                $"pencil2:v1 kind=school-role role=runtime tenant={request.TenantId:N} " +
                $"database={request.DatabaseName} operation={request.OperationId}",
        };

    public Task ExecuteAsync(string sql, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Executed.Add(sql);
        if (ExecuteFault?.Invoke(sql) is { } fault)
        {
            throw fault;
        }

        if (string.Equals(sql, "BEGIN", StringComparison.Ordinal))
        {
            InTransaction = true;
            return Task.CompletedTask;
        }

        if (string.Equals(sql, "COMMIT", StringComparison.Ordinal)
            || string.Equals(sql, "ROLLBACK", StringComparison.Ordinal))
        {
            InTransaction = false;
            return Task.CompletedTask;
        }

        if (sql.Contains("pg_advisory_lock", StringComparison.Ordinal)
            || sql.Contains("pg_advisory_unlock", StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        if (sql.StartsWith("CREATE DATABASE", StringComparison.Ordinal))
        {
            if (InTransaction)
            {
                throw new SchoolDatabaseSqlException("25001");
            }

            if (DatabaseExists)
            {
                throw new SchoolDatabaseSqlException("42P04");
            }

            DatabaseExists = true;
            DatabaseOwner = FirstQuotedIdentifierAfter(sql, "OWNER");
            DatabaseComment = null;
            PublicConnect = true;
            return Task.CompletedTask;
        }

        if (sql.StartsWith("CREATE ROLE", StringComparison.Ordinal))
        {
            string name = FirstQuotedIdentifier(sql);
            if (Roles.ContainsKey(name))
            {
                throw new SchoolDatabaseSqlException("42710");
            }

            int limit = -1;
            int limitIndex = sql.IndexOf("CONNECTION LIMIT", StringComparison.Ordinal);
            if (limitIndex >= 0)
            {
                string rest = sql[(limitIndex + "CONNECTION LIMIT".Length)..].TrimStart();
                int space = rest.IndexOf(' ');
                string number = space < 0 ? rest : rest[..space];
                limit = int.Parse(number, CultureInfo.InvariantCulture);
            }

            Roles[name] = new FakeRole
            {
                CanLogin = !sql.Contains("NOLOGIN", StringComparison.Ordinal),
                ConnectionLimit = limit,
                PasswordLiteralSeen = sql.Contains("PASSWORD", StringComparison.Ordinal),
            };
            return Task.CompletedTask;
        }

        if (sql.StartsWith("COMMENT ON ROLE", StringComparison.Ordinal))
        {
            string name = FirstQuotedIdentifier(sql);
            Roles[name].Comment = StringLiteralAfter(sql, " IS ");
            return Task.CompletedTask;
        }

        if (sql.StartsWith("COMMENT ON DATABASE", StringComparison.Ordinal))
        {
            DatabaseComment = StringLiteralAfter(sql, " IS ");
            return Task.CompletedTask;
        }

        if (sql.StartsWith("REVOKE ALL ON DATABASE", StringComparison.Ordinal))
        {
            PublicConnect = false;
            return Task.CompletedTask;
        }

        if (sql.StartsWith("GRANT CONNECT ON DATABASE", StringComparison.Ordinal))
        {
            RuntimeConnect = true;
            return Task.CompletedTask;
        }

        if (sql.StartsWith("CREATE TABLE", StringComparison.Ordinal))
        {
            if (!RuntimeCanCreate)
            {
                throw new SchoolDatabaseSqlException("42501");
            }

            ProbeTableCreated = true;
            return Task.CompletedTask;
        }

        if (sql.Contains("GRANT USAGE ON SCHEMA public", StringComparison.Ordinal))
        {
            SchemaUsageGranted = true;
        }

        if (sql.Contains("ON ALL TABLES IN SCHEMA public", StringComparison.Ordinal))
        {
            TableDmlGranted = true;
            AuditLogUpdateAllowed = true;
        }

        if (sql.Contains("REVOKE UPDATE, DELETE ON public.\"audit_log\"", StringComparison.Ordinal))
        {
            AuditLogUpdateAllowed = false;
        }

        if (sql.Contains("REVOKE INSERT, UPDATE, DELETE ON public.\"__EFMigrationsHistory\"", StringComparison.Ordinal))
        {
            MigrationHistoryUpdateAllowed = false;
        }

        if (sql.Contains("ON ALL SEQUENCES IN SCHEMA public", StringComparison.Ordinal))
        {
            SequenceGranted = true;
        }

        if (sql.Contains("ALTER DEFAULT PRIVILEGES", StringComparison.Ordinal))
        {
            DefaultPrivilegesSet = true;
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string?>> QuerySingleRowAsync(
        string sql,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Queries.Add(sql);

        if (sql.Contains("rolsuper, rolcreatedb, rolcreaterole FROM pg_roles WHERE rolname = current_user", StringComparison.Ordinal))
        {
            return Task.FromResult<IReadOnlyList<string?>>(
                [Bool(CurrentUserSuperuser), "f", "f"]);
        }

        if (sql.Contains("FROM pg_roles WHERE rolname", StringComparison.Ordinal))
        {
            string name = FirstStringLiteral(sql[(sql.IndexOf("WHERE rolname", StringComparison.Ordinal))..]);
            if (!Roles.TryGetValue(name, out FakeRole? role))
            {
                return Task.FromResult<IReadOnlyList<string?>>([]);
            }

            return Task.FromResult<IReadOnlyList<string?>>(
            [
                Bool(role.CanLogin),
                Bool(role.Superuser),
                Bool(role.CreateDb),
                Bool(role.CreateRole),
                Bool(role.Replication),
                Bool(role.BypassRls),
                Bool(role.Inherit),
                role.ConnectionLimit.ToString(CultureInfo.InvariantCulture),
                role.Comment,
            ]);
        }

        return Task.FromResult<IReadOnlyList<string?>>([]);
    }

    public Task<string?> QuerySingleScalarAsync(string sql, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Queries.Add(sql);

        // Wave-11: table-privilege probes must be answered before the
        // migration-history branch below, whose SELECT form shares the
        // __EFMigrationsHistory fragment.
        if (sql.Contains("has_table_privilege", StringComparison.Ordinal))
        {
            if (sql.Contains("\"audit_log\"", StringComparison.Ordinal))
            {
                bool allowed = sql.Contains("'INSERT'", StringComparison.Ordinal)
                    || sql.Contains("'SELECT'", StringComparison.Ordinal)
                    ? TableDmlGranted
                    : AuditLogUpdateAllowed;
                return Task.FromResult<string?>(Bool(allowed));
            }

            if (sql.Contains("__EFMigrationsHistory", StringComparison.Ordinal))
            {
                bool allowed = sql.Contains("'SELECT'", StringComparison.Ordinal)
                    ? TableDmlGranted
                    : MigrationHistoryUpdateAllowed;
                return Task.FromResult<string?>(Bool(allowed));
            }

            return Task.FromResult<string?>(Bool(TableDmlGranted));
        }

        if (sql.Contains("__EFMigrationsHistory", StringComparison.Ordinal))
        {
            if (!HistoryTablePresent)
            {
                throw new SchoolDatabaseSqlException("42P01");
            }

            return Task.FromResult(AppliedHeadMigration);
        }

        if (sql.Contains("datdba::regrole", StringComparison.Ordinal))
        {
            return Task.FromResult(DatabaseExists ? DatabaseOwner : null);
        }

        if (sql.Contains("obj_description(oid, 'pg_database')", StringComparison.Ordinal))
        {
            return Task.FromResult(DatabaseExists ? DatabaseComment : null);
        }

        if (sql.Contains("a.grantee = 0", StringComparison.Ordinal))
        {
            return Task.FromResult<string?>(Bool(PublicConnect));
        }

        if (sql.Contains("has_database_privilege(", StringComparison.Ordinal))
        {
            return Task.FromResult<string?>(Bool(RuntimeConnect));
        }

        if (sql.Contains("has_schema_privilege", StringComparison.Ordinal)
            && sql.Contains("'USAGE'", StringComparison.Ordinal))
        {
            return Task.FromResult<string?>(Bool(SchemaUsageGranted));
        }

        if (sql.Contains("has_schema_privilege", StringComparison.Ordinal)
            && sql.Contains("'CREATE'", StringComparison.Ordinal))
        {
            return Task.FromResult<string?>(Bool(RuntimeCanCreate));
        }

        if (sql.Contains("current_user::text", StringComparison.Ordinal))
        {
            return Task.FromResult(CurrentUserName);
        }

        if (sql.Contains("FROM pg_tables", StringComparison.Ordinal))
        {
            return Task.FromResult(FirstPublicTable);
        }

        if (sql.Contains("has_table_privilege", StringComparison.Ordinal))
        {
            return Task.FromResult<string?>(Bool(TableDmlGranted));
        }

        return Task.FromResult<string?>(null);
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private static string Bool(bool value) => value ? "t" : "f";

    private static string FirstQuotedIdentifier(string sql)
    {
        int start = sql.IndexOf('"');
        int end = sql.IndexOf('"', start + 1);
        return sql[(start + 1)..end].Replace("\"\"", "\"", StringComparison.Ordinal);
    }

    private static string? FirstQuotedIdentifierAfter(string sql, string marker)
    {
        int markerIndex = sql.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return null;
        }

        return FirstQuotedIdentifier(sql[markerIndex..]);
    }

    private static string FirstStringLiteral(string sql) => StringLiteralAfter(sql, "'") is { } value
        ? value
        : throw new InvalidOperationException("No string literal found in fake query.");

    private static string? StringLiteralAfter(string sql, string marker)
    {
        int markerIndex = sql.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return null;
        }

        int start = sql.IndexOf('\'', markerIndex + marker.Length - 1);
        if (start < 0)
        {
            return null;
        }

        var chars = new List<char>();
        for (int i = start + 1; i < sql.Length; i++)
        {
            char c = sql[i];
            if (c == '\'')
            {
                if (i + 1 < sql.Length && sql[i + 1] == '\'')
                {
                    chars.Add('\'');
                    i++;
                    continue;
                }

                return new string(chars.ToArray());
            }

            chars.Add(c);
        }

        return new string(chars.ToArray());
    }
}
