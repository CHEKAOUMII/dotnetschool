using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pencil2.Infrastructure.Data;

namespace Pencil2.Migrator.Schools.Adoption;

/// <summary>
/// Read-only baseline snapshot of one school PostgreSQL database for the
/// adoption rehearsal (multi-school spec §4.1): the in-database tenant
/// identity, a schema fingerprint, the applied migration ids, and the
/// §4.1 business counts (users by role; students, teachers, sections,
/// grade records and absences per school year and education cycle).
///
/// The snapshot is JSON-exportable and carries no secrets and no personal
/// data: it never reads passwords or password hashes, student or teacher
/// names/codes, e-mails, or connection-string material — only the fixed
/// tenant GUID, the physical database name, the server version string,
/// schema shape, migration ids, school-year states and aggregate counts.
/// </summary>
public sealed record SchoolBaselineSnapshot
{
    /// <summary>Snapshot format version. <see cref="SchoolBaseline.Matches"/> requires equality.</summary>
    public int FormatVersion { get; init; } = 1;

    /// <summary>Capture instant (database <c>clock_timestamp()</c>), ISO-8601 round-trip text. Excluded from matching.</summary>
    public string CapturedAtUtc { get; init; } = string.Empty;

    /// <summary>Physical database the capture ran against (<c>current_database()</c>). Informational; excluded from matching so a restore/adoption rehearsal on a differently named database still compares.</summary>
    public string DatabaseName { get; init; } = string.Empty;

    /// <summary>PostgreSQL server version string. Informational; excluded from matching.</summary>
    public string ServerVersion { get; init; } = string.Empty;

    /// <summary>Tenant identity fixed in <c>school_identity.identity</c>, or null when the identity table/row is absent.</summary>
    public Guid? TenantId { get; init; }

    /// <summary>True when exactly one tenant identity row is stored in the database.</summary>
    public bool HasTenantIdentity => TenantId.HasValue;

    /// <summary>Lowercase SHA-256 hex over the canonical <c>schema.table.column:udt:is_nullable</c> lines of the <c>public</c> and <c>school_identity</c> schemas, in ordinal position order.</summary>
    public string SchemaFingerprint { get; init; } = string.Empty;

    /// <summary>Applied EF migration ids (<c>__EFMigrationsHistory</c>), sorted ordinally. Empty when the history table is absent.</summary>
    public IReadOnlyList<string> AppliedMigrationIds { get; init; } = [];

    /// <summary>Accounts per stored role (unscoped: <c>users</c> has no school year/cycle), split enabled/disabled.</summary>
    public IReadOnlyList<SchoolBaselineRoleCount> UsersByRole { get; init; } = [];

    /// <summary>Live student records (<c>deleted_at IS NULL</c>) per (school year, cycle).</summary>
    public IReadOnlyList<SchoolBaselineScopeCount> StudentsByScope { get; init; } = [];

    /// <summary>Teachers with an active cycle affiliation (<c>teacher_cycle_affiliations.is_active</c>) per (school year, cycle); a teacher affiliated to several cycles counts once in each. Teachers without an active affiliation appear in no cell.</summary>
    public IReadOnlyList<SchoolBaselineScopeCount> TeachersByScope { get; init; } = [];

    /// <summary>Live sections (<c>deleted_at IS NULL</c>) per (school year, cycle).</summary>
    public IReadOnlyList<SchoolBaselineScopeCount> SectionsByScope { get; init; } = [];

    /// <summary>Live grade records (<c>deleted_at IS NULL</c>) per (school year, cycle), split marks vs justified-absence markers.</summary>
    public IReadOnlyList<SchoolBaselineGradeScopeCount> GradesByScope { get; init; } = [];

    /// <summary>Live absence days (<c>absence_days</c>, <c>deleted_at IS NULL</c>) per (school year, cycle).</summary>
    public IReadOnlyList<SchoolBaselineScopeCount> AbsenceDaysByScope { get; init; } = [];

    /// <summary>Live absence totals (<c>absences</c>, <c>deleted_at IS NULL</c>) per (school year, cycle).</summary>
    public IReadOnlyList<SchoolBaselineScopeCount> AbsenceTotalsByScope { get; init; } = [];

    /// <summary>Configured school years and their lifecycle states (<c>deleted_at IS NULL</c>), by year.</summary>
    public IReadOnlyList<SchoolBaselineSchoolYearState> SchoolYears { get; init; } = [];
}

/// <summary>Account counts for one stored role.</summary>
public sealed record SchoolBaselineRoleCount(string Role, long Total, long Enabled, long Disabled);

/// <summary>Row count for one (school year, education cycle) scope.</summary>
public sealed record SchoolBaselineScopeCount(string SchoolYear, string CycleCode, long Count);

/// <summary>Grade-record counts for one scope, split between numeric marks and justified-absence markers.</summary>
public sealed record SchoolBaselineGradeScopeCount(string SchoolYear, string CycleCode, long Total, long WithMark, long JustifiedAbsence);

/// <summary>Lifecycle state of one configured school year.</summary>
public sealed record SchoolBaselineSchoolYearState(string SchoolYear, string State);

/// <summary>
/// Captures and compares <see cref="SchoolBaselineSnapshot"/> values.
/// PostgreSQL only, strictly read-only: every capture runs inside a
/// REPEATABLE READ READ ONLY transaction on a dedicated (unpooled)
/// connection, so a baseline can never mutate the school it describes.
/// Driver failures surface as sanitized <see cref="InvalidOperationException"/>
/// carrying only the PostgreSQL state — never connection data or row values.
/// </summary>
public static class SchoolBaseline
{
    /// <summary>Captures the §4.1 baseline of the database addressed by <paramref name="connectionString"/>.</summary>
    public static async Task<SchoolBaselineSnapshot> CaptureAsync(string connectionString, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        string normalized = PostgresConnectionStringHelper.BuildConnectionString(connectionString);

        await using NpgsqlConnection connection = SchoolConnections.Create(normalized);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction transaction = await connection
                .BeginTransactionAsync(ct)
                .ConfigureAwait(false);
            await using (NpgsqlCommand setReadOnly = new(
                "SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;",
                connection,
                transaction))
            {
                await setReadOnly.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            (string databaseName, string serverVersion, string capturedAtUtc) = await ReadSessionFactsAsync(connection, transaction, ct).ConfigureAwait(false);
            Guid? tenantId = await ReadTenantIdentityAsync(connection, transaction, ct).ConfigureAwait(false);
            IReadOnlyList<string> migrationIds = await ReadAppliedMigrationIdsAsync(connection, transaction, ct).ConfigureAwait(false);
            string schemaFingerprint = await ReadSchemaFingerprintAsync(connection, transaction, ct).ConfigureAwait(false);

            IReadOnlyList<SchoolBaselineRoleCount> usersByRole = await ReadUsersByRoleAsync(connection, transaction, ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineScopeCount> studentsByScope = await ReadScopeCountsAsync(
                connection, transaction,
                """
                SELECT school_year, cycle_code, count(*)
                FROM public.students
                WHERE deleted_at IS NULL
                GROUP BY school_year, cycle_code
                ORDER BY school_year, cycle_code;
                """,
                ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineScopeCount> teachersByScope = await ReadScopeCountsAsync(
                connection, transaction,
                """
                SELECT a.school_year, a.cycle_code, count(DISTINCT a.teacher_id)
                FROM public.teacher_cycle_affiliations a
                JOIN public.teachers t ON t.id = a.teacher_id
                WHERE a.is_active AND t.deleted_at IS NULL
                GROUP BY a.school_year, a.cycle_code
                ORDER BY a.school_year, a.cycle_code;
                """,
                ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineScopeCount> sectionsByScope = await ReadScopeCountsAsync(
                connection, transaction,
                """
                SELECT school_year, cycle_code, count(*)
                FROM public.sections
                WHERE deleted_at IS NULL
                GROUP BY school_year, cycle_code
                ORDER BY school_year, cycle_code;
                """,
                ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineGradeScopeCount> gradesByScope = await ReadGradesByScopeAsync(connection, transaction, ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineScopeCount> absenceDaysByScope = await ReadScopeCountsAsync(
                connection, transaction,
                """
                SELECT school_year, cycle_code, count(*)
                FROM public.absence_days
                WHERE deleted_at IS NULL
                GROUP BY school_year, cycle_code
                ORDER BY school_year, cycle_code;
                """,
                ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineScopeCount> absenceTotalsByScope = await ReadScopeCountsAsync(
                connection, transaction,
                """
                SELECT school_year, cycle_code, count(*)
                FROM public.absences
                WHERE deleted_at IS NULL
                GROUP BY school_year, cycle_code
                ORDER BY school_year, cycle_code;
                """,
                ct).ConfigureAwait(false);
            IReadOnlyList<SchoolBaselineSchoolYearState> schoolYears = await ReadSchoolYearsAsync(connection, transaction, ct).ConfigureAwait(false);

            await transaction.CommitAsync(ct).ConfigureAwait(false);

            return new SchoolBaselineSnapshot
            {
                FormatVersion = 1,
                CapturedAtUtc = capturedAtUtc,
                DatabaseName = databaseName,
                ServerVersion = serverVersion,
                TenantId = tenantId,
                SchemaFingerprint = schemaFingerprint,
                AppliedMigrationIds = migrationIds,
                UsersByRole = usersByRole,
                StudentsByScope = studentsByScope,
                TeachersByScope = teachersByScope,
                SectionsByScope = sectionsByScope,
                GradesByScope = gradesByScope,
                AbsenceDaysByScope = absenceDaysByScope,
                AbsenceTotalsByScope = absenceTotalsByScope,
                SchoolYears = schoolYears,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PostgresException pg)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"School baseline capture failed (PostgreSQL error {pg.SqlState})."));
        }
        catch (NpgsqlException npg)
        {
            throw new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"School baseline capture failed (PostgreSQL connection or execution failure, state {(npg.SqlState ?? "unknown")})."));
        }
    }

    /// <summary>
    /// True when both snapshots describe the same identity, schema, migration
    /// history and §4.1 counts. <c>CapturedAtUtc</c>, <c>DatabaseName</c> and
    /// <c>ServerVersion</c> are informational and excluded, so a rehearsal
    /// restore onto a differently named database still compares equal.
    /// </summary>
    public static bool Matches(SchoolBaselineSnapshot before, SchoolBaselineSnapshot after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        return before.FormatVersion == after.FormatVersion
            && before.TenantId == after.TenantId
            && string.Equals(before.SchemaFingerprint, after.SchemaFingerprint, StringComparison.Ordinal)
            && SequenceEqual(before.AppliedMigrationIds, after.AppliedMigrationIds)
            && SequenceEqual(before.UsersByRole, after.UsersByRole)
            && SequenceEqual(before.StudentsByScope, after.StudentsByScope)
            && SequenceEqual(before.TeachersByScope, after.TeachersByScope)
            && SequenceEqual(before.SectionsByScope, after.SectionsByScope)
            && SequenceEqual(before.GradesByScope, after.GradesByScope)
            && SequenceEqual(before.AbsenceDaysByScope, after.AbsenceDaysByScope)
            && SequenceEqual(before.AbsenceTotalsByScope, after.AbsenceTotalsByScope)
            && SequenceEqual(before.SchoolYears, after.SchoolYears);
    }

    private static bool SequenceEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right) =>
        left is null || right is null
            ? left is null && right is null
            : left.SequenceEqual(right);

    private static async Task<(string DatabaseName, string ServerVersion, string CapturedAtUtc)> ReadSessionFactsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            "SELECT current_database(), current_setting('server_version'), clock_timestamp();",
            connection,
            transaction);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await reader.ReadAsync(ct).ConfigureAwait(false);
        string databaseName = reader.GetString(0);
        string serverVersion = reader.GetString(1);
        DateTime captured = reader.GetFieldValue<DateTime>(2);
        string capturedAtUtc = captured.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        return (databaseName, serverVersion, capturedAtUtc);
    }

    private static async Task<Guid?> ReadTenantIdentityAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        bool tablePresent;
        await using (NpgsqlCommand existsCommand = new(
            "SELECT to_regclass('school_identity.identity') IS NOT NULL;",
            connection,
            transaction))
        {
            object? value = await existsCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
            tablePresent = value is true;
        }

        if (!tablePresent)
        {
            return null;
        }

        await using NpgsqlCommand command = new(
            "SELECT tenant_id FROM school_identity.identity LIMIT 2;",
            connection,
            transaction);
        List<Guid> ids = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids.Count == 1 ? ids[0] : null;
    }

    private static async Task<IReadOnlyList<string>> ReadAppliedMigrationIdsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        bool tablePresent;
        await using (NpgsqlCommand existsCommand = new(
            "SELECT to_regclass('public.\"__EFMigrationsHistory\"') IS NOT NULL;",
            connection,
            transaction))
        {
            object? value = await existsCommand.ExecuteScalarAsync(ct).ConfigureAwait(false);
            tablePresent = value is true;
        }

        if (!tablePresent)
        {
            return [];
        }

        await using NpgsqlCommand command = new(
            """SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId";""",
            connection,
            transaction);
        List<string> ids = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private static async Task<string> ReadSchemaFingerprintAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT table_schema, table_name, column_name, udt_name, is_nullable
            FROM information_schema.columns
            WHERE table_schema IN ('public', 'school_identity')
            ORDER BY table_schema, table_name, ordinal_position;
            """,
            connection,
            transaction);
        StringBuilder canonical = new();
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (canonical.Length > 0)
            {
                canonical.Append('\n');
            }

            canonical.Append(reader.GetString(0)).Append('.')
                .Append(reader.GetString(1)).Append('.')
                .Append(reader.GetString(2)).Append(':')
                .Append(reader.GetString(3)).Append(':')
                .Append(reader.GetString(4));
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<IReadOnlyList<SchoolBaselineRoleCount>> ReadUsersByRoleAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT role,
                   count(*),
                   count(*) FILTER (WHERE NOT disabled),
                   count(*) FILTER (WHERE disabled)
            FROM public.users
            GROUP BY role
            ORDER BY role;
            """,
            connection,
            transaction);
        List<SchoolBaselineRoleCount> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new SchoolBaselineRoleCount(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<SchoolBaselineScopeCount>> ReadScopeCountsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string sql,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(sql, connection, transaction);
        List<SchoolBaselineScopeCount> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new SchoolBaselineScopeCount(reader.GetString(0), reader.GetString(1), reader.GetInt64(2)));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<SchoolBaselineGradeScopeCount>> ReadGradesByScopeAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT school_year,
                   cycle_code,
                   count(*),
                   count(*) FILTER (WHERE grade IS NOT NULL),
                   count(*) FILTER (WHERE absence IS NOT NULL)
            FROM public.grades
            WHERE deleted_at IS NULL
            GROUP BY school_year, cycle_code
            ORDER BY school_year, cycle_code;
            """,
            connection,
            transaction);
        List<SchoolBaselineGradeScopeCount> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new SchoolBaselineGradeScopeCount(
                reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4)));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<SchoolBaselineSchoolYearState>> ReadSchoolYearsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        CancellationToken ct)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT school_year, state
            FROM public.school_years
            WHERE deleted_at IS NULL
            ORDER BY school_year;
            """,
            connection,
            transaction);
        List<SchoolBaselineSchoolYearState> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(new SchoolBaselineSchoolYearState(reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }
}
