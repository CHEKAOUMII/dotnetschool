using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.PostgreSql;

/// <summary>
/// Phase B migration-backed coverage (docs/reviews/postgresql-backend-remediation-plan-2026-12-12.md):
/// the schema is provisioned through the real PostgreSQL EF migrations assembly
/// (<c>Pencil2.Infrastructure.PostgreSql</c>) on a separate empty database per test,
/// never through <c>EnsureCreatedAsync</c>. Assertions derive the known migration
/// list from the assembly instead of hard-coding the latest migration, so later
/// migrations (for example the teaching-assignment uniqueness index in phase C)
/// extend these tests without modification. Live tests return cleanly when no
/// disposable PostgreSQL 19 connection is configured, exactly like the other
/// PostgreSQL fixtures; in required mode the environment fails explicitly instead.
/// </summary>
public sealed class PostgresMigrationTests
{
    private const string DummyPostgresConnectionString =
        "Host=localhost;Database=pencil2_migration_test;Username=test;Password=test";

    private const string BaselineMigrationSuffix = "_0001_PostgreSqlBaseline";
    private const string GradeConcurrencyMigrationSuffix = "_0002_GradeRecordConcurrencyToken";

    private const string Year = "2025/2026";
    private const string CycleCodeValue = "C";
    private const string SubjectCodeValue = "MATH";

    private static readonly DateTime SeedStamp = new(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc);

    // Audit baseline for 0001+0002 (remediation plan, Baseline section): 61 model
    // tables, 79 foreign keys, 40 check constraints and 226 indexes including the
    // key indexes. Later additive migrations only increase these counts, so the
    // live assertions use them as lower bounds rather than exact totals.
    private const long BaselineTableCount = 61;
    private const long BaselineForeignKeyCount = 79;
    private const long BaselineCheckConstraintCount = 40;
    private const long BaselineIndexCount = 226;

    private static readonly string[] CoreTables =
    [
        "students",
        "users",
        "cycles",
        "grades",
        "grade_import_batches",
        "grade_import_changes",
        "absences",
        "absence_days",
        "audit_log",
        "school_years",
    ];

    [Fact]
    public async Task KnownMigrationsStartWithBaselineThenGradeConcurrencyToken()
    {
        // Offline guard for the migrations-assembly wiring: the PostgreSQL factory
        // names the "Pencil2.Infrastructure.PostgreSql" migrations assembly, so
        // GetMigrations fails loudly if the test output does not carry it.
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(DummyPostgresConnectionString);
        await using Pencil2DbContext db = factory.CreateDbContext();

        List<string> known = db.Database.GetMigrations().ToList();

        Assert.True(known.Count >= 2, "Expected at least the 0001 baseline and 0002 migrations to be known.");
        Assert.EndsWith(BaselineMigrationSuffix, known[0]);
        Assert.EndsWith(GradeConcurrencyMigrationSuffix, known[1]);
        Assert.Equal(known, known.OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(known.Count, known.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task BlankInstallMigratesEmptyDatabaseToLatestWithHistoryAndConstraints()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        List<string> known = db.Database.GetMigrations().ToList();
        Assert.True(known.Count >= 2, "Expected at least the 0001 baseline and 0002 migrations to be known.");

        IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(known, applied);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        List<(string MigrationId, string ProductVersion)> history = await ReadHistoryAsync(env);
        Assert.Equal(known, history.Select(row => row.MigrationId).ToList());
        Assert.All(history, row => Assert.False(string.IsNullOrWhiteSpace(row.ProductVersion)));

        Assert.True(await ScalarCountAsync(env, """
            SELECT COUNT(*)
            FROM pg_class t
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public' AND t.relkind = 'r';
            """) >= BaselineTableCount);
        Assert.True(await ScalarCountAsync(env, """
            SELECT COUNT(*)
            FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public' AND c.contype = 'f';
            """) >= BaselineForeignKeyCount);
        Assert.True(await ScalarCountAsync(env, """
            SELECT COUNT(*)
            FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public' AND c.contype = 'c';
            """) >= BaselineCheckConstraintCount);
        Assert.True(await ScalarCountAsync(env, """
            SELECT COUNT(*)
            FROM pg_indexes
            WHERE schemaname = 'public';
            """) >= BaselineIndexCount);

        HashSet<string> tables = await ReadPublicTableNamesAsync(env);
        foreach (string table in CoreTables)
        {
            Assert.Contains(table, tables);
        }

        HashSet<string> constraints = await ReadPublicConstraintNamesAsync(env);
        Assert.Contains("PK_students", constraints);
        Assert.Contains("AK_students_id_school_year", constraints);
        Assert.Contains("FK_students_cycles_cycle_code", constraints);
        Assert.Contains("FK_grades_students_student_id_school_year", constraints);
        Assert.Contains("CK_grades_mark_absence", constraints);
        Assert.Contains("CK_cycle_profiles_assessment_model", constraints);
        Assert.Contains("CK_cycles_source", constraints);

        // The migrated schema is usable through EF, not only present in the catalog.
        db.Cycles.Add(new Cycle { Code = "MIG", LabelAr = "Migrated", IsActive = true });
        await db.SaveChangesAsync();
        Assert.True(await db.Cycles.AsNoTracking().AnyAsync(c => c.Code == "MIG"));
    }

    [Fact]
    public async Task PopulatedBaselineUpgradesThroughLaterMigrationsPreservingRowsSequencesAndGradeUndoLinks()
    {
        // Resolve the known migrations offline first so the baseline target is the
        // actual 0001 migration id from the assembly, whatever later migrations add.
        List<string> known = await GetKnownMigrationIdsAsync();
        string baselineId = known[0];
        Assert.EndsWith(BaselineMigrationSuffix, baselineId);
        Assert.EndsWith(GradeConcurrencyMigrationSuffix, known[1]);

        await using PostgresTestEnvironment? env =
            await PostgresTestEnvironment.TryCreateMigratedAsync(targetMigration: baselineId);
        if (env is null)
        {
            return;
        }

        SeededRows seed = await SeedPopulatedBaselineAsync(env.Factory);

        await using (Pencil2DbContext before = env.Factory.CreateDbContext())
        {
            Assert.Equal(new[] { baselineId }, (await before.Database.GetAppliedMigrationsAsync()).ToList());
            Assert.Equal(known.Skip(1).ToList(), (await before.Database.GetPendingMigrationsAsync()).ToList());
        }

        // Populated upgrade with every baseline table present: apply all pending
        // migrations (0002 changes EF concurrency metadata only; later migrations
        // are applied in the same step and must preserve the same data).
        await using (Pencil2DbContext upgrade = env.Factory.CreateDbContext())
        {
            await upgrade.Database.MigrateAsync();
        }

        await using (Pencil2DbContext after = env.Factory.CreateDbContext())
        {
            Assert.Equal(known, (await after.Database.GetAppliedMigrationsAsync()).ToList());
            Assert.Empty(await after.Database.GetPendingMigrationsAsync());
            Assert.Equal(known, (await ReadHistoryAsync(env)).Select(row => row.MigrationId).ToList());

            Student student = await after.Students.AsNoTracking().SingleAsync(s => s.Id == seed.StudentId);
            Assert.Equal("S1", student.Code);
            Assert.Equal(Year, student.SchoolYear);
            Assert.Equal(CycleCodeValue, student.CycleCode);

            GradeRecord grade = await after.Grades.AsNoTracking().SingleAsync(g => g.Id == seed.GradeId);
            Assert.Equal(12.5, grade.Grade);
            Assert.Equal(seed.StudentId, grade.StudentId);
            Assert.Equal(seed.BatchId, grade.ImportBatchId);
            Assert.Equal(SeedStamp, grade.UpdatedAt);

            GradeImportBatch batch = await after.GradeImportBatches.AsNoTracking()
                .SingleAsync(b => b.Id == seed.BatchId);
            Assert.Equal(1, batch.Inserted);
            Assert.Equal(SubjectCodeValue, batch.SubjectCode);

            // Grade undo link: the import change still ties batch to grade record.
            GradeImportChange change = await after.GradeImportChanges.AsNoTracking()
                .SingleAsync(c => c.BatchId == seed.BatchId);
            Assert.Equal(seed.GradeId, change.GradeId);
            Assert.Equal(GradeImportChangeActions.Insert, change.Action);

            Assert.Equal(seed.StudentCount, await after.Students.AsNoTracking().CountAsync());
            Assert.Equal(seed.GradeCount, await after.Grades.AsNoTracking().CountAsync());
            Assert.Equal(seed.BatchCount, await after.GradeImportBatches.AsNoTracking().CountAsync());
            Assert.Equal(seed.ChangeCount, await after.GradeImportChanges.AsNoTracking().CountAsync());

            // Sequence high-water mark preserved: a post-upgrade insert continues
            // after the seeded identity instead of restarting at 1.
            var nextStudent = new Student
            {
                Code = "S2",
                FullName = "تلميذ 2",
                SchoolYear = Year,
                CycleCode = CycleCodeValue,
                Level = "1",
                SchoolName = "ثانوية اختبار",
            };
            after.Students.Add(nextStudent);
            await after.SaveChangesAsync();
            Assert.True(nextStudent.Id > seed.StudentId);
        }
    }

    [Fact]
    public async Task RepeatMigrationRunAtLatestIsNoOp()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await using (Pencil2DbContext sentinel = env.Factory.CreateDbContext())
        {
            sentinel.Cycles.Add(new Cycle { Code = "SENTINEL", LabelAr = "حارس", IsActive = true });
            await sentinel.SaveChangesAsync();
        }

        List<(string MigrationId, string ProductVersion)> historyBefore = await ReadHistoryAsync(env);
        long cyclesBefore = await ScalarCountAsync(env, "SELECT COUNT(*) FROM public.cycles;");

        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        List<string> known = db.Database.GetMigrations().ToList();
        await db.Database.MigrateAsync();

        Assert.Equal(known, (await db.Database.GetAppliedMigrationsAsync()).ToList());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(historyBefore, await ReadHistoryAsync(env));
        Assert.Equal(cyclesBefore, await ScalarCountAsync(env, "SELECT COUNT(*) FROM public.cycles;"));
        Assert.True(await db.Cycles.AsNoTracking().AnyAsync(c => c.Code == "SENTINEL"));
    }

    [Fact]
    public async Task MigratedSchemaEnforcesCheckUniquePrimaryKeyAndForeignKeyConstraints()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await using (Pencil2DbContext seed = env.Factory.CreateDbContext())
        {
            seed.Cycles.Add(new Cycle { Code = CycleCodeValue, LabelAr = "الثانوي", IsActive = true });
            seed.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = SubjectCodeValue,
                LabelAr = SubjectCodeValue,
                IsActive = true,
            });
            await seed.SaveChangesAsync();
        }

        // Check constraint from the baseline model (CK_cycles_source).
        PostgresException checkViolation = await ExecuteExpectingPostgresErrorAsync(env, """
            INSERT INTO public.cycles (code, label_ar, sort_order, is_active, source, created_at, updated_at)
            VALUES ('BADCK', 'x', 1, true, 'bogus', '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
            """);
        Assert.Equal("23514", checkViolation.SqlState);

        // Primary key on cycles.code (PK_cycles): a duplicate code is rejected.
        PostgresException duplicateViolation = await ExecuteExpectingPostgresErrorAsync(env, """
            INSERT INTO public.cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('C', 'duplicate', 1, true, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
            """);
        Assert.Equal("23505", duplicateViolation.SqlState);

        // Foreign key grades.cycle_code -> cycles.code (FK_grades_cycles_cycle_code).
        PostgresException foreignKeyViolation = await ExecuteExpectingPostgresErrorAsync(env, """
            INSERT INTO public.grades (school_year, cycle_code, student_code, subject, grade, created_at, updated_at)
            VALUES ('2025/2026', 'NOPE', 'S1', 'MATH', 10, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
            """);
        Assert.Equal("23503", foreignKeyViolation.SqlState);

        // Grade-record mark-range check (CK_grades_mark_absence) with otherwise
        // valid references: 25 is outside the 0-20 scale for this cycle.
        PostgresException markViolation = await ExecuteExpectingPostgresErrorAsync(env, """
            INSERT INTO public.grades (school_year, cycle_code, student_code, subject, subject_code, assessment, grade, created_at, updated_at)
            VALUES ('2025/2026', 'C', 'S1', 'MATH', 'MATH', 'EXAM_1', 25, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
            """);
        Assert.Equal("23514", markViolation.SqlState);
        Assert.Equal("CK_grades_mark_absence", markViolation.ConstraintName);

        // The failures above rolled back only their own statements; a valid row
        // still inserts on the migrated schema.
        Assert.Equal(1, await ExecuteAsync(env, """
            INSERT INTO public.cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES ('AFTER', 'after', 1, true, '2026-01-01T00:00:00.000Z', '2026-01-01T00:00:00.000Z');
            """));
    }

    [Fact]
    public async Task UnknownMigrationsHistoryEntryIsDetectableAgainstKnownMigrations()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        List<(string MigrationId, string ProductVersion)> history = await ReadHistoryAsync(env);
        Assert.NotEmpty(history);
        string productVersion = history[0].ProductVersion;
        const string unknownId = "99990101000000_9999_SyntheticUnknownMigration";

        await using (NpgsqlConnection connection = new(env.ConnectionString))
        {
            await connection.OpenAsync();
            await using NpgsqlCommand command = new(
                """INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES (@p1, @p2);""",
                connection);
            command.Parameters.AddWithValue("p1", unknownId);
            command.Parameters.AddWithValue("p2", productVersion);
            await command.ExecuteNonQueryAsync();
        }

        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        List<string> known = db.Database.GetMigrations().ToList();
        IReadOnlyList<string> applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();

        // Detection primitive for the phase B apply-schema refusal rule: an applied
        // id that is not a known migration must be visible, never silently ignored.
        Assert.Contains(unknownId, applied);
        Assert.Equal(new[] { unknownId }, applied.Except(known, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task CorrectingStudentCodeUpdatesLinkedGradesAndAttendanceAndPreservesIssuance()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        SeededRows seed = await SeedPopulatedBaselineAsync(env.Factory);
        await ExecuteAsync(env, """
            INSERT INTO absence_days(student_id,student_code,school_year,cycle_code,absence_date,
                is_full_day,slots,hours,absence_type,source,created_at)
            SELECT id,code,school_year,cycle_code,'2025-10-01',true,'[]',2,'justified','manual',created_at FROM students;
            INSERT INTO absences(student_id,student_code,school_year,cycle_code,month,absence_type,hours,days,created_at)
            SELECT id,code,school_year,cycle_code,'10','justified',2,1,created_at FROM students;
            INSERT INTO calculation_issuances(issuance_key,document_school_year,data_school_year,cycle_code,
                student_code,student_id,status,is_blank,is_legacy,is_provisional,grading_snapshot_json,
                grading_snapshot_hash,actor_user_id,prepared_at,created_at,updated_at)
            SELECT 'issued',school_year,school_year,cycle_code,code,id,'submitted',false,false,false,
                '{"code":"S1"}','frozen','1',created_at,created_at,updated_at FROM students;
            """);

        await using Pencil2DbContext stale = env.Factory.CreateDbContext();
        GradeRecord original = await stale.Grades.SingleAsync();
        await using (Pencil2DbContext db = env.Factory.CreateDbContext())
        {
            Student student = await db.Students.SingleAsync();
            student.Code = "S2";
            await db.SaveChangesAsync();
        }

        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        GradeRecord grade = await verify.Grades.SingleAsync();
        Assert.Equal(seed.GradeId, grade.Id);
        Assert.Equal("S2", grade.StudentCode);
        Assert.True(grade.UpdatedAt > original.UpdatedAt);
        Assert.Equal("S2", (await verify.AbsenceDays.SingleAsync()).StudentCode);
        Assert.Equal("S2", (await verify.Absences.SingleAsync()).StudentCode);
        Assert.Equal(1, await ScalarCountAsync(env, """
            SELECT count(*) FROM calculation_issuances WHERE student_code='S1'
              AND grading_snapshot_json='{"code":"S1"}' AND grading_snapshot_hash='frozen'
            """));
        original.Grade = 9;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.SaveChangesAsync());

        await ExecuteAsync(env, """
            INSERT INTO absences(student_code,school_year,cycle_code,month,absence_type,hours,days,created_at)
            SELECT 'S3',school_year,cycle_code,month,absence_type,hours,days,created_at FROM absences;
            """);
        Assert.Equal("23505", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE students SET code='S3' WHERE code='S2'")).SqlState);
        Assert.Equal("S2", (await verify.Students.AsNoTracking().SingleAsync()).Code);
        Assert.Equal("S2", (await verify.Grades.AsNoTracking().SingleAsync()).StudentCode);
    }

    [Fact]
    public async Task InvalidAcademicRowsAreRefusedAndLegacyNullIdentityIsAllowed()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await SeedPopulatedBaselineAsync(env.Factory);
        Assert.Equal("23503", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE grades SET student_code='S2'")).SqlState);
        Assert.Equal("23514", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE grades SET assessment=NULL")).SqlState);
        Assert.Equal("23514", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE grades SET assessment='  '")).SqlState);
        await ExecuteAsync(env, """
            UPDATE grades SET assessment=NULL,subject_code=NULL;
            INSERT INTO absence_days(student_code,school_year,cycle_code,absence_date,
                is_full_day,slots,hours,absence_type,source,created_at)
            SELECT code,school_year,cycle_code,'2025-10-01',true,'[]',0,'justified','manual',created_at FROM students;
            INSERT INTO stage_rule_sets(school_year,revision,status,reason,created_at,updated_at)
            SELECT school_year,1,'active','first',created_at,updated_at FROM students;
            """);
        Assert.Equal("23503", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE absence_days SET student_id=9999999999")).SqlState);
        Assert.Equal("23514", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE absence_days SET hours=-1")).SqlState);
        Assert.Equal("23514", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE absence_days SET hours='NaN'")).SqlState);
        Assert.Equal("23514", (await ExecuteExpectingPostgresErrorAsync(env,
            "UPDATE absence_days SET absence_type='unknown'")).SqlState);
        Assert.Equal("23505", (await ExecuteExpectingPostgresErrorAsync(env, """
            INSERT INTO stage_rule_sets(school_year,revision,status,reason,created_at,updated_at)
            SELECT school_year,2,'active','second',created_at,updated_at FROM students;
            """)).SqlState);
    }

    [Fact]
    public async Task DuplicateAssignmentStopsUpgradeWithoutDataLossAndCleanRetrySucceeds()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync(
            targetMigration: "20261209214628_0002_GradeRecordConcurrencyToken");
        if (env is null)
        {
            return;
        }

        await SeedPopulatedBaselineAsync(env.Factory);
        await ExecuteAsync(env, """
            INSERT INTO teachers(school_year,full_name,created_at,updated_at)
            SELECT school_year,'Teacher',created_at,updated_at FROM students;
            INSERT INTO teacher_teaching_assignments(teacher_id,school_year,cycle_code,source,is_active)
            SELECT id,school_year,'C','manual',true FROM teachers CROSS JOIN generate_series(1,2);
            """);
        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        PostgresException error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
        Assert.Equal("23505", error.SqlState);
        Assert.Equal(2, await ScalarCountAsync(env, "SELECT count(*) FROM teacher_teaching_assignments"));
        Assert.Equal(2, (await db.Database.GetAppliedMigrationsAsync()).Count());

        // Only the deliberately duplicated fixture row is removed.
        await ExecuteAsync(env, """
            DELETE FROM teacher_teaching_assignments WHERE id=(SELECT max(id) FROM teacher_teaching_assignments);
            """);
        await db.Database.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal("23505", (await ExecuteExpectingPostgresErrorAsync(env, """
            INSERT INTO teacher_teaching_assignments(teacher_id,school_year,cycle_code,source,is_active)
            SELECT id,school_year,'C','manual',false FROM teachers;
            """)).SqlState);
    }

    [Fact]
    public async Task OperationalAdoptionRefusesDriftThenPreservesExistingState()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync(
            targetMigration: "20261212003545_0005_StudentRecordOwnership");
        if (env is null)
        {
            return;
        }

        await ExecuteAsync(env, """
            CREATE TABLE server_config_state(id integer PRIMARY KEY,version integer NOT NULL,updated_at_utc text NOT NULL);
            INSERT INTO server_config_state VALUES (1,42,'2026-01-01T00:00:00.000Z');
            """);
        await using Pencil2DbContext db = env.Factory.CreateDbContext();
        PostgresException error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.MigrateAsync());
        Assert.Contains("server_config_state", error.MessageText, StringComparison.Ordinal);
        await ExecuteAsync(env, "ALTER TABLE server_config_state ALTER COLUMN version TYPE bigint");
        await db.Database.MigrateAsync();
        Assert.Equal(42, await ScalarCountAsync(env, "SELECT version FROM server_config_state WHERE id=1"));
        // 0006 adopts the seven operational tables. 0009 adds one-use password change references.
        Assert.Equal(1, await ScalarCountAsync(env, """
            SELECT count(*) FROM pg_tables WHERE schemaname='public' AND tablename='server_password_change_references'
            """));
        Assert.Equal(8, await ScalarCountAsync(env, """
            SELECT count(*) FROM pg_tables WHERE schemaname='public' AND tablename LIKE 'server\_%'
            """));
    }

    [Fact]
    public async Task RulePublicationReplacesThePredecessorAtomicallyAndRejectsAStalePublisher()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        async Task<RuleSet> PublishAsync(RuleSet? previous, bool fail = false)
        {
            await using Pencil2DbContext db = env.Factory.CreateDbContext();
            return await RuleRevisionPublisher.InTransactionAsync(db, async () =>
            {
                RuleSet draft = await RuleRevisionPublisher.CreateDraftAsync(db,
                    new RuleSet { SchoolYear = Year, Reason = "test" }, CancellationToken.None);
                await RuleRevisionPublisher.PublishAsync(db, draft, previous, CancellationToken.None);
                if (fail)
                {
                    throw new OperationCanceledException();
                }

                return draft;
            }, CancellationToken.None);
        }

        RuleSet first = await PublishAsync(null);
        await Assert.ThrowsAsync<OperationCanceledException>(() => PublishAsync(first, fail: true));
        await using Pencil2DbContext verify = env.Factory.CreateDbContext();
        Assert.Equal(first.Id, await verify.RuleSets.Where(x => x.Status == "active").Select(x => x.Id).SingleAsync());
        Task<RuleSet>[] contenders = [PublishAsync(first), PublishAsync(first)];
        await Assert.ThrowsAsync<InvalidOperationException>(() => Task.WhenAll(contenders));
        RuleSet winner = await Assert.Single(contenders, task => task.IsCompletedSuccessfully);
        Assert.Equal(2, winner.Revision);
        Assert.Equal(2, await verify.RuleSets.CountAsync());
        Assert.Equal(2, await verify.RuleSets.Where(x => x.Status == "active").Select(x => x.Revision).SingleAsync());
    }

    [Fact]
    public async Task WeeklyMarksOnMigratedPostgresAreLimitedToOneSectionAndWeek()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await SeedPopulatedBaselineAsync(env.Factory);
        await ExecuteAsync(env, """
            INSERT INTO education_levels(level_code,cycle_code,label_ar,sort_order,is_active,is_wildcard,created_at,updated_at)
            SELECT 'L1',cycle_code,'L1',1,true,false,created_at,updated_at FROM students;
            INSERT INTO sections(section_code,raw_name,normalized_name,cycle_code,level_code,school_year,
                is_active,normalizer_version,created_at,updated_at)
            SELECT 'T1','T1','T1',cycle_code,'L1',school_year,true,1,created_at,updated_at FROM students;
            UPDATE students SET section='T1';
            INSERT INTO absences(student_id,student_code,school_year,cycle_code,month,absence_date,absence_type,hours,days,created_at)
            SELECT id,code,school_year,cycle_code,'10','2025-10-06','justified',2,1,created_at FROM students;
            INSERT INTO absences(student_code,school_year,cycle_code,month,absence_date,absence_type,hours,days,created_at)
            SELECT code,school_year,cycle_code,'10','2025-10-12','unjustified',2,1,created_at FROM students;
            """);
        var repository = new EfAbsenceRepository(env.Factory);
        var monday = new DateOnly(2025, 10, 6);
        var marks = await repository.GetWeeklyLegacyMarksAsync("T1", Year, CycleCodeValue, monday, monday.AddDays(5));
        Assert.Equal("S1", Assert.Single(marks).StudentCode);
        Assert.Empty(await repository.GetWeeklyLegacyMarksAsync("T2", Year, CycleCodeValue, monday, monday.AddDays(5)));
    }

    [Fact]
    public async Task ConcurrentSuggestionBatchesInsertOneNullableIdentityAndPreserveTheDecision()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await SeedPopulatedBaselineAsync(env.Factory);
        await ExecuteAsync(env, """
            INSERT INTO teachers(school_year,full_name,created_at,updated_at)
            SELECT school_year,'Teacher',created_at,updated_at FROM students;
            """);
        int teacherId = checked((int)await ScalarCountAsync(env, "SELECT id::bigint FROM teachers"));
        TeacherTeachingAssignment Suggestion() => new()
        {
            TeacherId = teacherId,
            SchoolYear = Year,
            CycleCode = CycleCodeValue,
            Source = "manual",
        };

        Task<int> SubmitAsync() => new EfAssignmentReviewRepository(env.Factory)
            .AddSuggestionsAsync([Suggestion(), Suggestion()]);
        int[] counts = await Task.WhenAll(SubmitAsync(), SubmitAsync());
        Assert.Equal([0, 1], counts.Order());
        await ExecuteAsync(env, "UPDATE teacher_teaching_assignments SET is_active = false");
        Assert.Equal(0, await SubmitAsync());
        Assert.Equal(1, await ScalarCountAsync(env, "SELECT count(*) FROM teacher_teaching_assignments WHERE NOT is_active"));
    }

    [Fact]
    public async Task RosterSearchCombinesStoredAndMissingNamesBeforePagingOnPostgres()
    {
        await using PostgresTestEnvironment? env = await PostgresTestEnvironment.TryCreateMigratedAsync();
        if (env is null)
        {
            return;
        }

        await SeedPopulatedBaselineAsync(env.Factory);
        await using (Pencil2DbContext db = env.Factory.CreateDbContext())
        {
            Student first = await db.Students.SingleAsync();
            first.FamilyName = "ÉCOLE%_";
            first.NormalizedFullName = LookupNormalizer.Normalize(first.FullName);
            db.Students.Add(new Student
            {
                Code = "S2",
                FullName = "تِلْمِيذ 2",
                SchoolYear = Year,
                CycleCode = CycleCodeValue,
                Level = "1",
                SchoolName = "ثانوية اختبار",
            });
            await db.SaveChangesAsync();
        }

        await ExecuteAsync(env, "UPDATE students SET normalized_full_name=NULL WHERE code='S2'");
        var store = new EfStudentListPageStore(env.Factory);
        var query = new StudentListScopeRead(Year, CycleCodeValue, "", 1, 1,
            DatabasePage: true, Status: "active", Search: "تلميذ", IncludeChoices: false);
        StudentListScopeReadResult page = await store.ReadAsync(query);
        Assert.Equal(2, page.Total);
        StudentListScopeReadResult next = await store.ReadAsync(query with { Page = 2 });
        Assert.NotEqual(Assert.Single(page.Rows).Code, Assert.Single(next.Rows).Code);
        Assert.Empty((await store.ReadAsync(query with { Page = 1073741825, PageSize = 4 })).Rows);
        Assert.Empty((await store.ReadAsync(query with { Status = "inactive" })).Rows);
        Assert.Equal("S1", Assert.Single((await store.ReadAsync(query with { Search = "école" })).Rows).Code);
        Assert.Equal("S1", Assert.Single((await store.ReadAsync(query with { Search = "%_" })).Rows).Code);
    }

    private sealed record SeededRows(
        int StudentId,
        int GradeId,
        int BatchId,
        int StudentCount,
        int GradeCount,
        int BatchCount,
        int ChangeCount);

    private static async Task<List<string>> GetKnownMigrationIdsAsync()
    {
        Pencil2DbContextFactory factory = Pencil2DbContextFactory.CreatePostgreSql(DummyPostgresConnectionString);
        await using Pencil2DbContext db = factory.CreateDbContext();
        return db.Database.GetMigrations().ToList();
    }

    private static async Task<SeededRows> SeedPopulatedBaselineAsync(Pencil2DbContextFactory factory)
    {
        int studentId;
        int batchId;
        int gradeId;
        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            db.SchoolYears.Add(new SchoolYearRow
            {
                SchoolYear = Year,
                State = SchoolYearState.Active,
                StartDate = new DateOnly(2025, 8, 1),
                EndDate = new DateOnly(2026, 7, 31),
            });
            db.Cycles.Add(new Cycle { Code = CycleCodeValue, LabelAr = "الثانوي", IsActive = true });
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = SubjectCodeValue,
                LabelAr = SubjectCodeValue,
                IsActive = true,
            });
            var student = new Student
            {
                Code = "S1",
                FullName = "تلميذ 1",
                SchoolYear = Year,
                CycleCode = CycleCodeValue,
                Level = "1",
                SchoolName = "ثانوية اختبار",
            };
            db.Students.Add(student);
            await db.SaveChangesAsync();
            studentId = student.Id;

            var batch = new GradeImportBatch
            {
                SchoolYear = Year,
                CycleCode = CycleCodeValue,
                Section = "1AS",
                SubjectCode = SubjectCodeValue,
                Semester = "1",
                FileName = "synthetic-grades.csv",
                CreatedAt = SeedStamp,
                Inserted = 1,
            };
            db.GradeImportBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.Id;

            var grade = new GradeRecord
            {
                SchoolYear = Year,
                CycleCode = CycleCodeValue,
                StudentId = studentId,
                StudentCode = "S1",
                Subject = SubjectCodeValue,
                SubjectCode = SubjectCodeValue,
                Assessment = "EXAM_1",
                Grade = 12.5,
                Semester = "1",
                Section = "1AS",
                ImportBatchId = batchId,
                UpdatedAt = SeedStamp,
            };
            db.Grades.Add(grade);
            await db.SaveChangesAsync();
            gradeId = grade.Id;

            db.GradeImportChanges.Add(new GradeImportChange
            {
                BatchId = batchId,
                GradeId = gradeId,
                Action = GradeImportChangeActions.Insert,
                NewGrade = 12.5,
            });
            await db.SaveChangesAsync();
        }

        await using Pencil2DbContext verify = factory.CreateDbContext();
        return new SeededRows(
            studentId,
            gradeId,
            batchId,
            await verify.Students.AsNoTracking().CountAsync(),
            await verify.Grades.AsNoTracking().CountAsync(),
            await verify.GradeImportBatches.AsNoTracking().CountAsync(),
            await verify.GradeImportChanges.AsNoTracking().CountAsync());
    }

    private static async Task<List<(string MigrationId, string ProductVersion)>> ReadHistoryAsync(
        PostgresTestEnvironment env)
    {
        var rows = new List<(string MigrationId, string ProductVersion)>();
        await using NpgsqlConnection connection = new(env.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            """SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";""",
            connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }

    private static async Task<HashSet<string>> ReadPublicTableNamesAsync(PostgresTestEnvironment env)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        await using NpgsqlConnection connection = new(env.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE';",
            connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<HashSet<string>> ReadPublicConstraintNamesAsync(PostgresTestEnvironment env)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        await using NpgsqlConnection connection = new(env.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new("""
            SELECT c.conname
            FROM pg_constraint c
            JOIN pg_class t ON t.oid = c.conrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            WHERE n.nspname = 'public';
            """, connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Callers pass only compile-time constant SQL defined in this test class; no user input reaches the command text.")]
    private static async Task<long> ScalarCountAsync(PostgresTestEnvironment env, string sql)
    {
        await using NpgsqlConnection connection = new(env.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        object? value = await command.ExecuteScalarAsync();
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Callers pass only compile-time constant SQL defined in this test class; no user input reaches the command text.")]
    private static async Task<int> ExecuteAsync(PostgresTestEnvironment env, string sql)
    {
        await using NpgsqlConnection connection = new(env.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Callers pass only compile-time constant SQL defined in this test class; no user input reaches the command text.")]
    private static async Task<PostgresException> ExecuteExpectingPostgresErrorAsync(
        PostgresTestEnvironment env,
        string sql)
    {
        await using NpgsqlConnection connection = new(env.ConnectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await command.ExecuteNonQueryAsync();
        });
    }
}
