using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Migrator.Schools.Adoption;
using Pencil2.Migrator.Schools.Setup;
using Xunit;

namespace Pencil2.Migrator.Tests;

/// <summary>
/// §4.1 adoption-rehearsal baseline (spec §4.1): fingerprint of database
/// identity + schema and the per-(school year, cycle) business counts,
/// against a throwaway PostgreSQL database seeded with synthetic rows
/// only. Gated exactly like <see cref="PostgresSchemaUpgradeTests"/>:
/// skipped unless <c>PENCIL2_TEST_POSTGRES_CS</c> is set.
/// </summary>
[Collection("Pencil2MigratorPostgres")]
public sealed class SchoolBaselineTests
{
    private const string Year = "2026/2027";
    private const string PrimaryCycle = "primary";
    private const string SecondaryCycle = "secondary";
    private const string SyntheticPasswordHash = "synthetic-hash-DO-NOT-EXPORT";
    private const string SyntheticStudentCode = "SYN-STD-001";
    private const string SyntheticStudentName = "Synthetic Student One";

    [Fact]
    public async Task CaptureReturnsIdentityFingerprintAndScopeCounts()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        Guid tenantId = await SeedSyntheticSchoolAsync(database.ConnectionString);

        SchoolBaselineSnapshot snapshot = await SchoolBaseline.CaptureAsync(database.ConnectionString);

        Assert.Equal(1, snapshot.FormatVersion);
        Assert.Equal(tenantId, snapshot.TenantId);
        Assert.True(snapshot.HasTenantIdentity);
        Assert.Equal(database.DatabaseName, snapshot.DatabaseName);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.ServerVersion));
        Assert.False(string.IsNullOrWhiteSpace(snapshot.CapturedAtUtc));
        Assert.Matches("^[0-9a-f]{64}$", snapshot.SchemaFingerprint);
        Assert.NotEmpty(snapshot.AppliedMigrationIds);
        Assert.Equal(
            snapshot.AppliedMigrationIds.OrderBy(static id => id, StringComparer.Ordinal),
            snapshot.AppliedMigrationIds);

        Assert.Equal(new SchoolBaselineRoleCount("directeur", 1, 1, 0), Assert.Single(snapshot.UsersByRole, row => row.Role == "directeur"));
        Assert.Equal(new SchoolBaselineRoleCount("censeur", 1, 0, 1), Assert.Single(snapshot.UsersByRole, row => row.Role == "censeur"));
        Assert.Equal(new SchoolBaselineRoleCount("specialiste", 1, 1, 0), Assert.Single(snapshot.UsersByRole, row => row.Role == "specialiste"));
        Assert.Equal(new SchoolBaselineRoleCount("surveillant", 1, 1, 0), Assert.Single(snapshot.UsersByRole, row => row.Role == "surveillant"));

        Assert.Equal(new SchoolBaselineScopeCount(Year, PrimaryCycle, 2), Assert.Single(snapshot.StudentsByScope, row => row.CycleCode == PrimaryCycle));
        Assert.Equal(new SchoolBaselineScopeCount(Year, SecondaryCycle, 1), Assert.Single(snapshot.StudentsByScope, row => row.CycleCode == SecondaryCycle));
        Assert.Equal(new SchoolBaselineScopeCount(Year, PrimaryCycle, 2), Assert.Single(snapshot.TeachersByScope, row => row.CycleCode == PrimaryCycle));
        Assert.Equal(new SchoolBaselineScopeCount(Year, PrimaryCycle, 1), Assert.Single(snapshot.SectionsByScope, row => row.CycleCode == PrimaryCycle));
        Assert.Equal(
            new SchoolBaselineGradeScopeCount(Year, PrimaryCycle, Total: 2, WithMark: 1, JustifiedAbsence: 1),
            Assert.Single(snapshot.GradesByScope, row => row.CycleCode == PrimaryCycle));
        Assert.Equal(new SchoolBaselineScopeCount(Year, PrimaryCycle, 2), Assert.Single(snapshot.AbsenceDaysByScope, row => row.CycleCode == PrimaryCycle));
        Assert.Equal(new SchoolBaselineScopeCount(Year, PrimaryCycle, 1), Assert.Single(snapshot.AbsenceTotalsByScope, row => row.CycleCode == PrimaryCycle));
        Assert.Equal(new SchoolBaselineSchoolYearState(Year, "active"), Assert.Single(snapshot.SchoolYears, row => row.SchoolYear == Year));

        // Unchanged database: two captures match (capture instant excluded).
        SchoolBaselineSnapshot recaptured = await SchoolBaseline.CaptureAsync(database.ConnectionString);
        Assert.True(SchoolBaseline.Matches(snapshot, recaptured));
        Assert.Equal(snapshot.SchemaFingerprint, recaptured.SchemaFingerprint);
    }

    [Fact]
    public async Task MatchesDetectsCountChangeAfterSyntheticInsert()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        await SeedSyntheticSchoolAsync(database.ConnectionString);
        SchoolBaselineSnapshot before = await SchoolBaseline.CaptureAsync(database.ConnectionString);

        await ExecuteAsync(
            database.ConnectionString,
            """
            INSERT INTO public.students
                (code, full_name, cycle_code, level, registration_type, school_name, school_year, status, birth_place, created_at, updated_at)
            VALUES
                ('SYN-STD-999', 'Synthetic Student Extra', @cycle, 'L1', 'regulaire', 'Synthetic School', @year, 'enrolled', 'Synthetic',
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z');
            """,
            ("cycle", PrimaryCycle),
            ("year", Year));

        SchoolBaselineSnapshot after = await SchoolBaseline.CaptureAsync(database.ConnectionString);

        Assert.Equal(before.SchemaFingerprint, after.SchemaFingerprint);
        Assert.Equal(before.TenantId, after.TenantId);
        Assert.False(SchoolBaseline.Matches(before, after));
        Assert.Equal(
            3,
            Assert.Single(after.StudentsByScope, row => row.CycleCode == PrimaryCycle).Count);
    }

    [Fact]
    public async Task JsonExportContainsNoSecretOrPersonalData()
    {
        await using MigratorPostgresDatabase? database = await MigratorPostgresDatabase.TryCreateAsync();
        if (database is null)
        {
            return;
        }

        await SeedSyntheticSchoolAsync(database.ConnectionString);
        SchoolBaselineSnapshot snapshot = await SchoolBaseline.CaptureAsync(database.ConnectionString);

        string json = JsonSerializer.Serialize(snapshot);

        Assert.DoesNotContain(SyntheticPasswordHash, json, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticStudentCode, json, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticStudentName, json, StringComparison.Ordinal);
        Assert.DoesNotContain("Synthetic Student Two", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Synthetic Teacher One", json, StringComparison.Ordinal);
        Assert.DoesNotContain(database.ConnectionString, json, StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", json, StringComparison.OrdinalIgnoreCase);

        SchoolBaselineSnapshot? roundTripped = JsonSerializer.Deserialize<SchoolBaselineSnapshot>(json);
        Assert.NotNull(roundTripped);
        Assert.True(SchoolBaseline.Matches(snapshot, roundTripped));
    }

    [Fact]
    public void MatchesIgnoresCaptureInstantAndDatabaseNameOnly()
    {
        SchoolBaselineSnapshot before = ManualSnapshot();
        SchoolBaselineSnapshot sameFacts = ManualSnapshot() with
        {
            CapturedAtUtc = "2030-01-01T00:00:00.0000000",
            DatabaseName = "pencil2_restored_copy",
            ServerVersion = "19.9",
        };
        Assert.True(SchoolBaseline.Matches(before, sameFacts));

        Assert.False(SchoolBaseline.Matches(before, ManualSnapshot() with { TenantId = Guid.NewGuid() }));
        Assert.False(SchoolBaseline.Matches(before, ManualSnapshot() with { SchemaFingerprint = new string('0', 64) }));
        Assert.False(SchoolBaseline.Matches(before, ManualSnapshot() with
        {
            StudentsByScope = [new SchoolBaselineScopeCount(Year, PrimaryCycle, 99)],
        }));
        Assert.False(SchoolBaseline.Matches(before, ManualSnapshot() with
        {
            UsersByRole = [new SchoolBaselineRoleCount("directeur", 2, 2, 0)],
        }));
    }

    [Fact]
    public async Task CaptureRejectsBlankConnectionString()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => SchoolBaseline.CaptureAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => SchoolBaseline.CaptureAsync("   "));
    }

    [Fact]
    public void MatchesRejectsNullSnapshots()
    {
        SchoolBaselineSnapshot snapshot = ManualSnapshot();
        Assert.Throws<ArgumentNullException>(() => SchoolBaseline.Matches(null!, snapshot));
        Assert.Throws<ArgumentNullException>(() => SchoolBaseline.Matches(snapshot, null!));
    }

    private static SchoolBaselineSnapshot ManualSnapshot() => new()
    {
        FormatVersion = 1,
        CapturedAtUtc = "2026-09-15T00:00:00.0000000",
        DatabaseName = "pencil2_synthetic_school",
        ServerVersion = "19.0",
        TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111"),
        SchemaFingerprint = new string('a', 64),
        AppliedMigrationIds = ["20261214120000_0008_SchoolIdentity"],
        UsersByRole = [new SchoolBaselineRoleCount("directeur", 1, 1, 0)],
        StudentsByScope = [new SchoolBaselineScopeCount(Year, PrimaryCycle, 2)],
        TeachersByScope = [new SchoolBaselineScopeCount(Year, PrimaryCycle, 2)],
        SectionsByScope = [new SchoolBaselineScopeCount(Year, PrimaryCycle, 1)],
        GradesByScope = [new SchoolBaselineGradeScopeCount(Year, PrimaryCycle, 2, 1, 1)],
        AbsenceDaysByScope = [new SchoolBaselineScopeCount(Year, PrimaryCycle, 2)],
        AbsenceTotalsByScope = [new SchoolBaselineScopeCount(Year, PrimaryCycle, 1)],
        SchoolYears = [new SchoolBaselineSchoolYearState(Year, "active")],
    };

    /// <summary>
    /// Applies the full PostgreSQL schema, fixes a synthetic tenant identity
    /// and inserts the minimal synthetic rows the §4.1 counts aggregate.
    /// Returns the tenant id written to <c>school_identity.identity</c>.
    /// </summary>
    private static async Task<Guid> SeedSyntheticSchoolAsync(string connectionString)
    {
        SchemaApplyResult schema = await new PostgresSchoolSchemaApplicator()
            .ApplyAsync(connectionString, dryRun: false);
        Assert.True(schema.Succeeded, string.Join("; ", schema.Errors));

        Guid tenantId = Guid.NewGuid();
        await ExecuteAsync(
            connectionString,
            "INSERT INTO school_identity.identity (tenant_id) VALUES (@tenant_id);",
            ("tenant_id", tenantId));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.cycles (code,label_ar,sort_order,is_active,created_at,updated_at)
            VALUES ('primary','Synthetic P',1,TRUE,'2026-09-15','2026-09-15'),
                   ('secondary','Synthetic S',2,TRUE,'2026-09-15','2026-09-15');
            INSERT INTO public.school_years (school_year, start_date, end_date, state, created_at, updated_at)
            VALUES (@year, '2026-09-01', '2027-06-30', 'active', '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z');
            """,
            ("year", Year));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.users
                (name, full_name, role, password_hash, disabled, must_change_password, revision, created_at)
            VALUES
                ('directeur', 'Synthetic Directeur', 'directeur', @hash, FALSE, FALSE, 0, '2026-09-15T00:00:00.000Z'),
                ('censeur', 'Synthetic Censeur', 'censeur', @hash, TRUE, FALSE, 0, '2026-09-15T00:00:00.000Z'),
                ('surveillant', 'Synthetic Surveillant', 'surveillant', @hash, FALSE, FALSE, 0, '2026-09-15T00:00:00.000Z'),
                ('specialiste', 'Synthetic Specialiste', 'specialiste', @hash, FALSE, FALSE, 0, '2026-09-15T00:00:00.000Z');
            """,
            ("hash", SyntheticPasswordHash));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.students
                (code, full_name, cycle_code, level, registration_type, school_name, school_year, status, birth_place, created_at, updated_at)
            VALUES
                (@code1, @name1, @primary, 'L1', 'regulaire', 'Synthetic School', @year, 'enrolled', 'Synthetic',
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z'),
                ('SYN-STD-002', 'Synthetic Student Two', @primary, 'L1', 'regulaire', 'Synthetic School', @year, 'enrolled', 'Synthetic',
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z'),
                ('SYN-STD-003', 'Synthetic Student Three', @secondary, 'L2', 'regulaire', 'Synthetic School', @year, 'enrolled', 'Synthetic',
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z');
            """,
            ("code1", SyntheticStudentCode),
            ("name1", SyntheticStudentName),
            ("primary", PrimaryCycle),
            ("secondary", SecondaryCycle),
            ("year", Year));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.teachers (is_surplus,is_assigned,active,full_name, school_year, created_at, updated_at)
            VALUES
                (FALSE,FALSE,TRUE,'Synthetic Teacher One', @year, '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z'),
                (FALSE,FALSE,TRUE,'Synthetic Teacher Two', @year, '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z')
            RETURNING id;
            """,
            ("year", Year));

        // Affiliations reference the two synthetic teachers by their sorted ids.
        List<int> teacherIds = await QueryTeacherIdsAsync(connectionString);
        Assert.Equal(2, teacherIds.Count);
        foreach (int teacherId in teacherIds)
        {
            await ExecuteAsync(
                connectionString,
                """
                INSERT INTO public.teacher_cycle_affiliations
                    (teacher_id, cycle_code, school_year, source, is_active)
                VALUES (@teacher_id, @cycle, @year, 'synthetic', TRUE);
                """,
                ("teacher_id", teacherId),
                ("cycle", PrimaryCycle),
                ("year", Year));
        }

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.education_levels
                (level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
            VALUES ('L1',@primary,'Synthetic L1',1,TRUE,FALSE,'2026-09-15','2026-09-15');
            INSERT INTO public.sections
                (cycle_code, level_code, normalized_name, raw_name, school_year, section_code, normalizer_version, is_active, created_at, updated_at)
            VALUES
                (@primary, 'L1', 'synthetic-section-1', 'Synthetic Section 1', @year, 'SYN-SEC-1', 1, TRUE,
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z');
            """,
            ("primary", PrimaryCycle),
            ("year", Year));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.education_subjects
                (subject_code,label_ar,sort_order,is_active,created_at,updated_at)
            VALUES ('Mathematics','Synthetic M',1,TRUE,'2026-09-15','2026-09-15'),
                   ('Physics','Synthetic P',2,TRUE,'2026-09-15','2026-09-15');
            INSERT INTO public.grades
                (cycle_code, school_year, student_code, subject, grade, absence, created_at, updated_at)
            VALUES
                (@primary, @year, @code1, 'Mathematics', 9.5, NULL,
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z'),
                (@primary, @year, @code1, 'Physics', NULL, 'justified',
                 '2026-09-15T00:00:00.000Z', '2026-09-15T00:00:00.000Z');
            """,
            ("primary", PrimaryCycle),
            ("year", Year),
            ("code1", SyntheticStudentCode));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.absence_days
                (absence_date, absence_type, cycle_code, school_year, student_code, slots, source, hours, is_full_day, created_at)
            VALUES
                ('2026-09-10', 'justified', @primary, @year, @code1, 'full', 'synthetic', 6, TRUE, '2026-09-15T00:00:00.000Z'),
                ('2026-09-11', 'unjustified', @primary, @year, @code1, 'full', 'synthetic', 6, TRUE, '2026-09-15T00:00:00.000Z');
            """,
            ("primary", PrimaryCycle),
            ("year", Year),
            ("code1", SyntheticStudentCode));

        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO public.absences
                (absence_type, cycle_code, school_year, student_code, month, days, hours, created_at)
            VALUES
                ('justified', @primary, @year, @code1, '2026-09', 1, 6, '2026-09-15T00:00:00.000Z');
            """,
            ("primary", PrimaryCycle),
            ("year", Year),
            ("code1", SyntheticStudentCode));

        return tenantId;
    }

    private static async Task<List<int>> QueryTeacherIdsAsync(string connectionString)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            "SELECT id FROM public.teachers WHERE full_name LIKE 'Synthetic Teacher%' ORDER BY id;",
            connection);
        List<int> ids = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetInt32(0));
        }

        return ids;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.Add(value switch
            {
                Guid guid => new NpgsqlParameter(name, NpgsqlDbType.Uuid) { Value = guid },
                int number => new NpgsqlParameter(name, NpgsqlDbType.Integer) { Value = number },
                _ => new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = value },
            });
        }

        await command.ExecuteNonQueryAsync();
    }
}
