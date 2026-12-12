// Independent repeatable acceptance test & benchmark for Pencil2 unified plan item 6:
// Real SQLCipher/WAL measurement with 3,000 active students in one education cycle
// plus background rows across other cycles, prior data school year, soft-deleted rows,
// legacy rows missing normalized_full_name, and child tables.
// Measures StudentListQuery and EfStudentRepository paths separately, captures
// verbatim EXPLAIN QUERY PLAN outputs, exercises concurrent reads during active writes,
// and verifies middle-of-code search, Arabic sorting, legacy-row behavior, and birth-date
// sort/fallback without altering any production matching behavior.

using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Infrastructure.Tests.Students;

public sealed class StudentSearchMeasurementAcceptanceTests(ITestOutputHelper output)
{
    private const string TargetYear = "2026/2027";
    private const string PriorYear = "2025/2026";
    private const string TargetCycle = CycleCodes.Collegial;
    private const string OtherCyclePrimary = CycleCodes.Primary;
    private const string OtherCycleQualifiant = CycleCodes.Qualifiant;

    private const int TargetActiveStudents = 3000;
    private const int TargetSoftDeletedStudents = 150;
    private const int PriorYearStudents = 1500;
    private const int PrimaryBackgroundStudents = 1200;
    private const int QualifiantBackgroundStudents = 1200;
    private const int LegacyUnnormalizedCount = 60;
    private const int MidCodeTargetCount = 15;
    private const int BirthDateFallbackTargetCount = 10;
    private const int NullBirthDateCount = 20;

    private const int WarmupIterations = 5;
    private const int MeasuredIterations = 25;
    private const int MinimumConcurrentWrites = 15;

    private static readonly string[] GivenNames =
    [
        "أحمد", "إبراهيم", "آمنة", "أسماء", "أنس", "إيمان", "إدريس", "يوسف",
        "فاطمة الزهراء", "خديجة", "عبد الرحمان", "محمد أمين", "سلمى", "مريم",
        "زكرياء", "عمر", "سارة", "ياسين", "هبة", "آدم", "أيوب", "إكرام",
        "أمين", "حفصة", "حمزة", "عثمان", "شيماء", "نهيلة", "وليد", "رشيد",
    ];

    private static readonly string[] FamilyNames =
    [
        "الإدريسي", "العلوي", "المنصوري", "بنعلي", "بناني", "الناصري", "المرابط",
        "البقالي", "الفاسي", "الشرقاوي", "التازي", "الزروالي", "الخمليشي", "الحسني",
        "اليعقوبي", "العماري", "الوزاني", "الصباحي", "الراضي", "المتوكل",
    ];

    private static readonly CultureInfo ArabicCulture = CultureInfo.GetCultureInfo("ar");

    [Fact]
    public async Task MeasureAndVerifyStudentSearchOnSqlCipherWalWith3000StudentsInOneCycle()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"p2-search-bench-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string dbPath = Path.Combine(dir, "search-bench.db");
        byte[] key = RandomNumberGenerator.GetBytes(32);

        try
        {
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), encryptionEnabled: true);

            await SeedBenchmarkDatabaseAsync(dbPath, key, factory);

            EnvironmentSnapshot env = await CaptureEnvironmentSnapshotAsync(dbPath, key);
            Assert.False(string.IsNullOrWhiteSpace(env.CipherVersion));
            Assert.Equal("wal", env.JournalMode);
            Assert.Equal(1L, env.ForeignKeys);
            Assert.Equal(TargetActiveStudents, env.TargetLiveCount);
            Assert.Equal(
                TargetActiveStudents + TargetSoftDeletedStudents + PriorYearStudents + PrimaryBackgroundStudents + QualifiantBackgroundStudents,
                env.TotalStudentRows);

            var actor = new FixedActorProvider(new ActorContext(
                7, TargetCycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Principal }));
            var repo = new EfStudentRepository(factory);
            var sectionLevels = new SectionLevelProvider(factory);
            var listService = new StudentListQueryService(repo, actor, sectionLevels);

            // 1. Functional & correctness verification (without modifying matching behavior).
            CorrectnessReport correctness = await VerifyCorrectnessInvariantsAsync(listService, repo);

            // 2. Capture exact runtime SQL and EXPLAIN QUERY PLAN for both paths.
            List<QueryPlanEntry> plans = await CaptureExplainQueryPlansAsync(dbPath, key);
            Assert.NotEmpty(plans);

            // 3. Measure Path A (StudentListQuery: DB load vs in-memory filter/sort/page vs QueryAsync).
            List<TimingResult> pathAMeasurements = await MeasureStudentListQueryPathAsync(listService, repo, sectionLevels);

            // 4. Measure Path B (EfStudentRepository direct DB queries).
            List<TimingResult> pathBMeasurements = await MeasureEfRepositoryPathAsync(repo);

            // 5. Measure Path C (Concurrent read-with-write under SQLCipher/WAL).
            ConcurrentReadWriteReport concurrent = await MeasureConcurrentReadWithWriteAsync(factory, listService, repo);
            Assert.Equal(0, concurrent.ReadErrors);
            Assert.Equal(0, concurrent.WriteErrors);
            Assert.True(concurrent.CommittedWrites >= MinimumConcurrentWrites,
                $"Expected at least {MinimumConcurrentWrites} concurrent writes, got {concurrent.CommittedWrites}.");
            Assert.True(concurrent.RowCountsConsistent, "Concurrent reads observed inconsistent row counts.");

            string summary = FormatSummaryMarkdown(env, correctness, pathAMeasurements, pathBMeasurements, concurrent, plans);
            output.WriteLine(summary);

            string? exportPath = Environment.GetEnvironmentVariable("PENCIL2_WRITE_SEARCH_MEASUREMENT_PATH");
            if (!string.IsNullOrWhiteSpace(exportPath))
            {
                string? parent = Path.GetDirectoryName(exportPath);
                if (!string.IsNullOrWhiteSpace(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                await File.WriteAllTextAsync(exportPath, summary, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        finally
        {
            TestDb.ClearPoolsIn(dir);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task SeedBenchmarkDatabaseAsync(
        string dbPath,
        byte[] key,
        Pencil2DbContextFactory factory)
    {
        await using (Pencil2DbContext init = factory.CreateDbContext())
        {
            await init.Database.MigrateAsync();
        }

        using SqliteConnection conn = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(conn, key);

        await using SqliteTransaction tx = conn.BeginTransaction();
        await ExecuteNonQueryAsync(conn, tx, """
            INSERT OR IGNORE INTO cycles (code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES
                ('primary', 'الابتدائي', 1, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('secondary_collegial', 'الثانوي الإعدادي', 2, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('secondary_qualifiant', 'الثانوي التأهيلي', 3, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO education_levels (level_code, cycle_code, label_ar, sort_order, is_active, is_wildcard, created_at, updated_at)
            VALUES
                ('1AP', 'primary', 'الأولى ابتدائي', 1, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('2AP', 'primary', 'الثانية ابتدائي', 2, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('1AC', 'secondary_collegial', 'الأولى إعدادي', 1, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('2AC', 'secondary_collegial', 'الثانية إعدادي', 2, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('3AC', 'secondary_collegial', 'الثالثة إعدادي', 3, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('TCS', 'secondary_qualifiant', 'الجذع المشترك', 1, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('1BAC', 'secondary_qualifiant', 'الأولى باكالوريا', 2, 1, 0, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');

            INSERT OR IGNORE INTO education_subjects (subject_code, label_ar, sort_order, is_active, created_at, updated_at)
            VALUES
                ('MATH', 'الرياضيات', 1, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z'),
                ('ARAB', 'اللغة العربية', 2, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');
            """);

        // Seed sections: 90 sections for target cycle/year, plus sections for prior year and other cycles.
        await using (SqliteCommand secCmd = conn.CreateCommand())
        {
            secCmd.Transaction = tx;
            secCmd.CommandText = """
                INSERT OR IGNORE INTO sections
                    (section_code, raw_name, normalized_name, normalizer_version, cycle_code, school_year, level_code, is_active, created_at, updated_at)
                VALUES
                    ($code, $code, $norm, 1, $cycle, $year, $level, 1, '2026-09-01T08:00:00.000Z', '2026-09-01T08:00:00.000Z');
                """;
            SqliteParameter pCode = secCmd.Parameters.Add("$code", SqliteType.Text);
            SqliteParameter pNorm = secCmd.Parameters.Add("$norm", SqliteType.Text);
            SqliteParameter pCycle = secCmd.Parameters.Add("$cycle", SqliteType.Text);
            SqliteParameter pYear = secCmd.Parameters.Add("$year", SqliteType.Text);
            SqliteParameter pLevel = secCmd.Parameters.Add("$level", SqliteType.Text);
            secCmd.Prepare();

            string[] collegialLevels = ["1AC", "2AC", "3AC"];
            foreach (string level in collegialLevels)
            {
                for (int s = 1; s <= 30; s++)
                {
                    string code = $"{level}-{s}";
                    pCode.Value = code;
                    pNorm.Value = LookupNormalizer.Normalize(code);
                    pCycle.Value = TargetCycle;
                    pYear.Value = TargetYear;
                    pLevel.Value = level;
                    await secCmd.ExecuteNonQueryAsync();

                    if (s <= 15)
                    {
                        pYear.Value = PriorYear;
                        await secCmd.ExecuteNonQueryAsync();
                    }
                }
            }

            for (int s = 1; s <= 20; s++)
            {
                string pSec = s <= 10 ? $"1AP-{s}" : $"2AP-{s - 10}";
                pCode.Value = pSec;
                pNorm.Value = LookupNormalizer.Normalize(pSec);
                pCycle.Value = OtherCyclePrimary;
                pYear.Value = TargetYear;
                pLevel.Value = s <= 10 ? "1AP" : "2AP";
                await secCmd.ExecuteNonQueryAsync();

                string qSec = s <= 10 ? $"TCS-{s}" : $"1BAC-{s - 10}";
                pCode.Value = qSec;
                pNorm.Value = LookupNormalizer.Normalize(qSec);
                pCycle.Value = OtherCycleQualifiant;
                pYear.Value = TargetYear;
                pLevel.Value = s <= 10 ? "TCS" : "1BAC";
                await secCmd.ExecuteNonQueryAsync();
            }
        }

        // Seed students deterministically.
        await using (SqliteCommand stuCmd = conn.CreateCommand())
        {
            stuCmd.Transaction = tx;
            stuCmd.CommandText = """
                INSERT INTO students
                    (code, full_name, family_name, normalized_full_name, normalizer_version, birth_date, birth_place,
                     gender, section, level, school_name, school_year, status, registration_type, cycle_code,
                     created_at, updated_at, deleted_at)
                VALUES
                    ($code, $full, $fam, $norm, $nver, $bdate, $bplace,
                     $gender, $sec, $lvl, 'ثانوية الأمل الإعدادية', $year, $status, 'new', $cycle,
                     '2026-09-02T08:00:00.000Z', '2026-09-02T08:00:00.000Z', $del);
                """;
            SqliteParameter pCode = stuCmd.Parameters.Add("$code", SqliteType.Text);
            SqliteParameter pFull = stuCmd.Parameters.Add("$full", SqliteType.Text);
            SqliteParameter pFam = stuCmd.Parameters.Add("$fam", SqliteType.Text);
            SqliteParameter pNorm = stuCmd.Parameters.Add("$norm", SqliteType.Text);
            SqliteParameter pNver = stuCmd.Parameters.Add("$nver", SqliteType.Integer);
            SqliteParameter pBdate = stuCmd.Parameters.Add("$bdate", SqliteType.Text);
            SqliteParameter pBplace = stuCmd.Parameters.Add("$bplace", SqliteType.Text);
            SqliteParameter pGender = stuCmd.Parameters.Add("$gender", SqliteType.Text);
            SqliteParameter pSec = stuCmd.Parameters.Add("$sec", SqliteType.Text);
            SqliteParameter pLvl = stuCmd.Parameters.Add("$lvl", SqliteType.Text);
            SqliteParameter pYear = stuCmd.Parameters.Add("$year", SqliteType.Text);
            SqliteParameter pStatus = stuCmd.Parameters.Add("$status", SqliteType.Text);
            SqliteParameter pCycle = stuCmd.Parameters.Add("$cycle", SqliteType.Text);
            SqliteParameter pDel = stuCmd.Parameters.Add("$del", SqliteType.Text);
            stuCmd.Prepare();

            string[] collegialLevels = ["1AC", "2AC", "3AC"];
            string[] nonActiveStatuses = ["dropout", "expelled", "not_enrolled", "transferred_in"];

            // A. 3,000 live students in target cycle & target year.
            for (int i = 0; i < TargetActiveStudents; i++)
            {
                bool isMidCode = i < MidCodeTargetCount;
                bool isLegacyUnnormalized = i >= 100 && i < 100 + LegacyUnnormalizedCount;
                bool isBirthFallback = i >= 200 && i < 200 + BirthDateFallbackTargetCount;
                bool isNullBirth = i >= 250 && i < 250 + NullBirthDateCount;

                string code = isMidCode
                    ? string.Create(CultureInfo.InvariantCulture, $"G134567{i:D3}")
                    : isLegacyUnnormalized && i < 105
                        ? string.Create(CultureInfo.InvariantCulture, $"G137766{i:D3}")
                        : string.Create(CultureInfo.InvariantCulture, $"G13{(1000000 + i):D7}");

                string given = isLegacyUnnormalized
                    ? (i < 105 ? "أحمد قديم" : i < 110 ? "إبراهيم قديم" : GivenNames[i % GivenNames.Length])
                    : GivenNames[i % GivenNames.Length];
                string family = FamilyNames[(i * 7 + (i / 30)) % FamilyNames.Length];
                string fullName = $"{given} {family}";

                string level = collegialLevels[i % 3];
                int secNum = (i / 3) % 30 + 1;
                string section = $"{level}-{secNum}";

                string? birthDate;
                if (isNullBirth)
                {
                    birthDate = null;
                }
                else if (isBirthFallback)
                {
                    birthDate = "2012-05-14";
                }
                else
                {
                    int yearNum = 2011 + (i % 4);
                    int monthNum = (i % 12) + 1;
                    int dayNum = (i % 27) + 1;
                    if (yearNum == 2012 && monthNum == 5 && dayNum == 14)
                    {
                        dayNum = 15;
                    }

                    birthDate = string.Create(CultureInfo.InvariantCulture, $"{yearNum:D4}-{monthNum:D2}-{dayNum:D2}");
                }

                string status = (i >= 2880) ? nonActiveStatuses[i % nonActiveStatuses.Length] : "active";

                pCode.Value = code;
                pFull.Value = fullName;
                pFam.Value = family;
                pNorm.Value = isLegacyUnnormalized ? DBNull.Value : LookupNormalizer.Normalize(fullName);
                pNver.Value = isLegacyUnnormalized ? DBNull.Value : LookupNormalizer.Version;
                pBdate.Value = (object?)birthDate ?? DBNull.Value;
                pBplace.Value = i % 2 == 0 ? "الرباط" : "فاس";
                pGender.Value = i % 2 == 0 ? "ذكر" : "أنثى";
                pSec.Value = section;
                pLvl.Value = isLegacyUnnormalized ? string.Empty : level;
                pYear.Value = TargetYear;
                pStatus.Value = status;
                pCycle.Value = TargetCycle;
                pDel.Value = DBNull.Value;
                await stuCmd.ExecuteNonQueryAsync();
            }

            // B. 150 soft-deleted students in target cycle & target year (including mid-code "4567" and "أحمد").
            for (int i = 0; i < TargetSoftDeletedStudents; i++)
            {
                string code = i < 10
                    ? string.Create(CultureInfo.InvariantCulture, $"G994567{i:D3}")
                    : string.Create(CultureInfo.InvariantCulture, $"G99{(2000000 + i):D7}");
                string fullName = $"{GivenNames[i % GivenNames.Length]} {FamilyNames[i % FamilyNames.Length]}";

                pCode.Value = code;
                pFull.Value = fullName;
                pFam.Value = FamilyNames[i % FamilyNames.Length];
                pNorm.Value = LookupNormalizer.Normalize(fullName);
                pNver.Value = LookupNormalizer.Version;
                pBdate.Value = "2012-05-14";
                pBplace.Value = "الرباط";
                pGender.Value = i % 2 == 0 ? "ذكر" : "أنثى";
                pSec.Value = $"1AC-{(i % 30) + 1}";
                pLvl.Value = "1AC";
                pYear.Value = TargetYear;
                pStatus.Value = "active";
                pCycle.Value = TargetCycle;
                pDel.Value = "2026-09-20T08:00:00.000Z";
                await stuCmd.ExecuteNonQueryAsync();
            }

            // C. 1,500 prior-year (2025/2026) students in target cycle.
            for (int i = 0; i < PriorYearStudents; i++)
            {
                string code = i < 10
                    ? string.Create(CultureInfo.InvariantCulture, $"G134567{i:D3}") // same code in prior year!
                    : string.Create(CultureInfo.InvariantCulture, $"G12{(3000000 + i):D7}");
                string level = collegialLevels[i % 3];
                string section = $"{level}-{(i % 15) + 1}";
                string fullName = $"{GivenNames[i % GivenNames.Length]} {FamilyNames[(i + 3) % FamilyNames.Length]}";

                pCode.Value = code;
                pFull.Value = fullName;
                pFam.Value = FamilyNames[(i + 3) % FamilyNames.Length];
                pNorm.Value = LookupNormalizer.Normalize(fullName);
                pNver.Value = LookupNormalizer.Version;
                pBdate.Value = "2011-05-14";
                pBplace.Value = "مكناس";
                pGender.Value = i % 2 == 0 ? "ذكر" : "أنثى";
                pSec.Value = section;
                pLvl.Value = level;
                pYear.Value = PriorYear;
                pStatus.Value = "active";
                pCycle.Value = TargetCycle;
                pDel.Value = DBNull.Value;
                await stuCmd.ExecuteNonQueryAsync();
            }

            // D. 1,200 background students in Primary cycle (2026/2027).
            for (int i = 0; i < PrimaryBackgroundStudents; i++)
            {
                string code = i < 10
                    ? string.Create(CultureInfo.InvariantCulture, $"P134567{i:D3}")
                    : string.Create(CultureInfo.InvariantCulture, $"P13{(4000000 + i):D7}");
                bool first = i % 2 == 0;
                string section = first ? $"1AP-{(i % 10) + 1}" : $"2AP-{(i % 10) + 1}";
                string fullName = $"{GivenNames[i % GivenNames.Length]} {FamilyNames[(i + 5) % FamilyNames.Length]}";

                pCode.Value = code;
                pFull.Value = fullName;
                pFam.Value = FamilyNames[(i + 5) % FamilyNames.Length];
                pNorm.Value = LookupNormalizer.Normalize(fullName);
                pNver.Value = LookupNormalizer.Version;
                pBdate.Value = "2018-05-14";
                pBplace.Value = "الرباط";
                pGender.Value = i % 2 == 0 ? "ذكر" : "أنثى";
                pSec.Value = section;
                pLvl.Value = first ? "1AP" : "2AP";
                pYear.Value = TargetYear;
                pStatus.Value = "active";
                pCycle.Value = OtherCyclePrimary;
                pDel.Value = DBNull.Value;
                await stuCmd.ExecuteNonQueryAsync();
            }

            // E. 1,200 background students in Qualifiant cycle (2026/2027).
            for (int i = 0; i < QualifiantBackgroundStudents; i++)
            {
                string code = i < 10
                    ? string.Create(CultureInfo.InvariantCulture, $"Q134567{i:D3}")
                    : string.Create(CultureInfo.InvariantCulture, $"Q13{(5000000 + i):D7}");
                bool tcs = i % 2 == 0;
                string section = tcs ? $"TCS-{(i % 10) + 1}" : $"1BAC-{(i % 10) + 1}";
                string fullName = $"{GivenNames[i % GivenNames.Length]} {FamilyNames[(i + 9) % FamilyNames.Length]}";

                pCode.Value = code;
                pFull.Value = fullName;
                pFam.Value = FamilyNames[(i + 9) % FamilyNames.Length];
                pNorm.Value = LookupNormalizer.Normalize(fullName);
                pNver.Value = LookupNormalizer.Version;
                pBdate.Value = "2009-05-14";
                pBplace.Value = "طنجة";
                pGender.Value = i % 2 == 0 ? "ذكر" : "أنثى";
                pSec.Value = section;
                pLvl.Value = tcs ? "TCS" : "1BAC";
                pYear.Value = TargetYear;
                pStatus.Value = "active";
                pCycle.Value = OtherCycleQualifiant;
                pDel.Value = DBNull.Value;
                await stuCmd.ExecuteNonQueryAsync();
            }
        }

        // Seed realistic background grades & absences (~4,500 rows) so the SQLCipher file spans realistic pages.
        await ExecuteNonQueryAsync(conn, tx, """
            INSERT INTO grades (school_year, cycle_code, student_id, student_code, section, subject, subject_code, assessment, semester, grade, created_at, updated_at)
            SELECT school_year, cycle_code, id, code, section, 'MATH', 'MATH', 'EXAM_1', '1', 14.5, '2026-10-15T08:00:00.000Z', '2026-10-15T08:00:00.000Z'
            FROM students
            WHERE school_year = '2026/2027' AND cycle_code = 'secondary_collegial' AND deleted_at IS NULL;

            INSERT INTO absences (student_id, student_code, month, absence_type, hours, days, school_year, cycle_code, created_at)
            SELECT id, code, '2026-10', 'unjustified', 2, 0, school_year, cycle_code, '2026-10-20T08:00:00.000Z'
            FROM students
            WHERE school_year = '2026/2027' AND cycle_code = 'secondary_collegial' AND deleted_at IS NULL
            LIMIT 1500;
            """);

        await tx.CommitAsync();
        await ExecuteNonQueryAsync(conn, null, "PRAGMA wal_checkpoint(TRUNCATE);");
    }

    private static async Task<CorrectnessReport> VerifyCorrectnessInvariantsAsync(
        StudentListQueryService listService,
        EfStudentRepository repo)
    {
        // A. Roster load count & strict scoping.
        StudentListLoad loaded = await listService.LoadListAsync(TargetYear);
        Assert.Equal(TargetActiveStudents, loaded.Roster.Count);
        Assert.All(loaded.Roster, s =>
        {
            Assert.Equal(TargetYear, s.SchoolYear);
            Assert.Equal(TargetCycle, s.CycleCode);
        });

        // B. Middle-of-code search ("4567"): must match exact 15 target-cycle live rows in BOTH paths.
        IReadOnlyList<StudentDto> listMidCode = await listService.ListAllAsync(
            new StudentListFilter(Text: "4567", SortColumn: StudentListSortColumns.Code), TargetYear);
        IReadOnlyList<Student> repoMidCode = await repo.SearchAsync(
            TargetYear, TargetCycle, name: string.Empty, className: string.Empty, code: "4567");

        Assert.Equal(MidCodeTargetCount, listMidCode.Count);
        Assert.Equal(MidCodeTargetCount, repoMidCode.Count);
        Assert.Equal(
            listMidCode.Select(s => s.Code).OrderBy(c => c, StringComparer.Ordinal).ToList(),
            repoMidCode.Select(s => s.Code).OrderBy(c => c, StringComparer.Ordinal).ToList());

        // C. Arabic collation sorting determinism on full_name (CultureInfo("ar"), IgnoreCase).
        List<StudentDto> sortedAr1 = StudentListFiltering.Sort(loaded.Roster, StudentListSortColumns.FullName, descending: false);
        List<StudentDto> sortedAr2 = StudentListFiltering.Sort(loaded.Roster, StudentListSortColumns.FullName, descending: false);
        Assert.Equal(sortedAr1.Select(s => s.Id), sortedAr2.Select(s => s.Id));
        CompareInfo arCompare = ArabicCulture.CompareInfo;
        for (int i = 1; i < sortedAr1.Count; i++)
        {
            int cmp = arCompare.Compare(
                sortedAr1[i - 1].FullName ?? string.Empty,
                sortedAr1[i].FullName ?? string.Empty,
                CompareOptions.IgnoreCase);
            Assert.True(cmp <= 0, $"Arabic sort violation at index {i}: '{sortedAr1[i - 1].FullName}' > '{sortedAr1[i].FullName}'.");
        }

        // D. Legacy rows missing normalized_full_name (60 rows, including 5 "أحمد قديم" with mid-code "7766").
        IReadOnlyList<StudentDto> listLegacyByName = StudentListFiltering.Apply(
            loaded.Roster, text: "أحمد قديم", level: "", className: "", gender: "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
        IReadOnlyList<Student> repoLegacyByName = await repo.SearchAsync(
            TargetYear, TargetCycle, name: "أحمد قديم", className: string.Empty, code: string.Empty);
        IReadOnlyList<Student> repoLegacyByCode = await repo.SearchAsync(
            TargetYear, TargetCycle, name: string.Empty, className: string.Empty, code: "7766");

        Assert.Equal(5, listLegacyByName.Count);
        Assert.Equal(listLegacyByName.Select(s => s.Code).Order(), repoLegacyByName.Select(s => s.Code).Order());
        Assert.Equal(5, repoLegacyByCode.Count);

        // Also check derived level for legacy rows whose stored students.level is empty: sections table supplies level!
        Assert.All(listLegacyByName, row =>
        {
            Assert.Equal(string.Empty, row.Level);
            string derived = StudentListFiltering.EffectiveLevel(row, loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
            Assert.False(string.IsNullOrWhiteSpace(derived));
        });

        // E. Birth-date fallback (dd/MM/yyyy normalized equality against stored ISO yyyy-MM-dd).
        IReadOnlyList<StudentDto> listBirthFallback = StudentListFiltering.Apply(
            loaded.Roster, text: "14/05/2012", level: "", className: "", gender: "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
        Assert.Equal(BirthDateFallbackTargetCount, listBirthFallback.Count);

        // F. Birth-date sort behavior on DB-loaded rows (ISO yyyy-MM-dd + empty/null) AND mixed-format DTO edge case.
        List<StudentDto> sortedBirthAsc = StudentListFiltering.Sort(loaded.Roster, StudentListSortColumns.BirthDate, descending: false);
        List<StudentDto> sortedBirthDesc = StudentListFiltering.Sort(loaded.Roster, StudentListSortColumns.BirthDate, descending: true);
        Assert.All(sortedBirthAsc.Take(NullBirthDateCount), s => Assert.True(string.IsNullOrEmpty(s.BirthDate)));
        Assert.All(sortedBirthDesc.TakeLast(NullBirthDateCount), s => Assert.True(string.IsNullOrEmpty(s.BirthDate)));

        List<string> nonNullDatesAsc = sortedBirthAsc.Skip(NullBirthDateCount).Select(s => s.BirthDate!).ToList();
        for (int i = 1; i < nonNullDatesAsc.Count; i++)
        {
            Assert.True(
                DateOnly.ParseExact(nonNullDatesAsc[i - 1], "yyyy-MM-dd", CultureInfo.InvariantCulture)
                <= DateOnly.ParseExact(nonNullDatesAsc[i], "yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        // Probe mixed non-ISO legacy string sorting in StudentListFiltering.Sort (pure string compare, not parsed DateOnly).
        StudentDto[] mixedBirthDtos =
        [
            new(1, "C1", "أ", null, "2011-09-01", "", "ذكر", "1AC-1", "1AC", "", TargetYear, "active", "new", TargetCycle),
            new(2, "C2", "ب", null, "15/03/2012", "", "ذكر", "1AC-1", "1AC", "", TargetYear, "active", "new", TargetCycle),
            new(3, "C3", "ت", null, "", "", "ذكر", "1AC-1", "1AC", "", TargetYear, "active", "new", TargetCycle),
        ];
        string[] mixedSortedOrder = StudentListFiltering
            .Sort(mixedBirthDtos, StudentListSortColumns.BirthDate, descending: false)
            .Select(s => s.BirthDate ?? string.Empty)
            .ToArray();
        bool mixedNonIsoSortsLexicographically = mixedSortedOrder[0] == string.Empty
            && mixedSortedOrder[1] == "15/03/2012"
            && mixedSortedOrder[2] == "2011-09-01";
        Assert.True(mixedNonIsoSortsLexicographically);

        // Compare total "أحمد" matches between StudentListQuery and EfStudentRepository.SearchAsync(name: "أحمد")
        IReadOnlyList<StudentDto> listAhmed = StudentListFiltering.Apply(
            loaded.Roster, text: "أحمد", level: "", className: "", gender: "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
        IReadOnlyList<Student> repoAhmed = await repo.SearchAsync(
            TargetYear, TargetCycle, name: "أحمد", className: string.Empty, code: string.Empty);

        return new CorrectnessReport(
            MidCodeListCount: listMidCode.Count,
            MidCodeRepoCount: repoMidCode.Count,
            ArabicSortDeterministic: true,
            ArabicSortCount: sortedAr1.Count,
            AhmedListCount: listAhmed.Count,
            AhmedRepoCount: repoAhmed.Count,
            LegacyUnnormalizedTotal: LegacyUnnormalizedCount,
            LegacyAhmedListCount: listLegacyByName.Count,
            LegacyAhmedRepoByNameCount: repoLegacyByName.Count,
            LegacyAhmedRepoByCodeCount: repoLegacyByCode.Count,
            BirthDateFallbackCount: listBirthFallback.Count,
            NullBirthDateCount: NullBirthDateCount,
            IsoBirthDateSortChronological: true,
            MixedNonIsoBirthDateSortsLexicographically: mixedNonIsoSortsLexicographically);
    }

    private static async Task<List<QueryPlanEntry>> CaptureExplainQueryPlansAsync(string dbPath, byte[] key)
    {
        var capture = new SqlCaptureInterceptor();
        var options = new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .AddInterceptors(
                new SqlitePragmaInterceptor(() => (byte[])key.Clone(), encryptionEnabled: true),
                capture)
            .Options;
        var factory = new InterceptedContextFactory(options);
        var repo = new EfStudentRepository(factory);
        var sections = new SectionLevelProvider(factory);

        var entries = new List<QueryPlanEntry>();

        async Task CaptureAsync(string label, Func<Task> action)
        {
            capture.Captured.Clear();
            await action();
            int idx = 0;
            foreach (CapturedSql item in capture.Captured.ToList())
            {
                idx++;
                string suffix = capture.Captured.Count > 1 ? $" (SQL #{idx})" : string.Empty;
                List<string> planLines = await ExplainAsync(dbPath, key, item);
                entries.Add(new QueryPlanEntry(label + suffix, item.CommandText, planLines));
            }
        }

        await CaptureAsync("EfStudentRepository.ListByYearAsync (StudentListQuery DB load)", () => repo.ListByYearAsync(TargetYear, TargetCycle));
        await CaptureAsync("SectionLevelProvider.GetLevelsAsync (StudentListQuery sections load)", () => sections.GetLevelsAsync(TargetYear, TargetCycle));
        await CaptureAsync("EfStudentRepository.ListPagedAsync (page 1, 20)", () => repo.ListPagedAsync(TargetYear, TargetCycle, 20, 0));
        await CaptureAsync("EfStudentRepository.SearchAsync(name: 'أحمد')", () => repo.SearchAsync(TargetYear, TargetCycle, "أحمد", "", ""));
        await CaptureAsync("EfStudentRepository.SearchAsync(name: 'أحمد', className: '1AC-1')", () => repo.SearchAsync(TargetYear, TargetCycle, "أحمد", "1AC-1", ""));
        await CaptureAsync("EfStudentRepository.SearchAsync(code: '4567' — middle of code)", () => repo.SearchAsync(TargetYear, TargetCycle, "", "", "4567"));
        await CaptureAsync("EfStudentRepository.SearchAsync(className: '1AC-1')", () => repo.SearchAsync(TargetYear, TargetCycle, "", "1AC-1", ""));
        await CaptureAsync("EfStudentRepository.GetByCodeAsync('G134567005')", () => repo.GetByCodeAsync("G134567005", TargetYear, TargetCycle));
        await CaptureAsync("EfStudentRepository.GetByStatusAsync(searchTerm: '4567')", () => repo.GetByStatusAsync(TargetYear, TargetCycle, "", "", "4567"));

        return entries;
    }

    private static async Task<List<string>> ExplainAsync(string dbPath, byte[] key, CapturedSql sql)
    {
        using SqliteConnection conn = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(conn, key);
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN " + sql.CommandText;
        foreach ((string name, object? value) in sql.Parameters)
        {
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var lines = new List<string>();
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            int id = reader.GetInt32(0);
            int parent = reader.GetInt32(1);
            string detail = reader.GetString(3);
            lines.Add($"[{id}/{parent}] {detail}");
        }

        return lines;
    }

    private static async Task<List<TimingResult>> MeasureStudentListQueryPathAsync(
        StudentListQueryService listService,
        EfStudentRepository repo,
        SectionLevelProvider sections)
    {
        var results = new List<TimingResult>();

        results.Add(await BenchmarkAsync("DB: EfStudentRepository.ListByYearAsync (3,000 rows)", async () =>
        {
            IReadOnlyList<Student> rows = await repo.ListByYearAsync(TargetYear, TargetCycle);
            return rows.Count;
        }));

        results.Add(await BenchmarkAsync("DB: SectionLevelProvider.GetLevelsAsync (90 sections)", async () =>
        {
            IReadOnlyDictionary<string, string> map = await sections.GetLevelsAsync(TargetYear, TargetCycle);
            return map.Count;
        }));

        StudentListLoad loaded = await listService.LoadListAsync(TargetYear);
        results.Add(await BenchmarkAsync("StudentListQueryService.LoadListAsync (DB + DTO + options)", async () =>
        {
            StudentListLoad load = await listService.LoadListAsync(TargetYear);
            return load.Roster.Count;
        }));

        // Isolated in-memory filter + Arabic sort + page (interactive UI typing/sorting path after LoadListAsync).
        results.Add(BenchmarkSync("Memory: Apply('أحمد') + Sort(full_name, ar) + Page(1,20)", () =>
        {
            IReadOnlyList<StudentDto> filtered = StudentListFiltering.Apply(
                loaded.Roster, "أحمد", "", "", "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
            List<StudentDto> sorted = StudentListFiltering.Sort(filtered, StudentListSortColumns.FullName, false);
            return StudentListFiltering.Page(sorted, 1, 20).Total;
        }));

        results.Add(BenchmarkSync("Memory: Apply('الإدريسي' family) + Sort(full_name, ar) + Page(1,20)", () =>
        {
            IReadOnlyList<StudentDto> filtered = StudentListFiltering.Apply(
                loaded.Roster, "الإدريسي", "", "", "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
            List<StudentDto> sorted = StudentListFiltering.Sort(filtered, StudentListSortColumns.FullName, false);
            return StudentListFiltering.Page(sorted, 1, 20).Total;
        }));

        results.Add(BenchmarkSync("Memory: Apply('4567' mid-code) + Sort(massar_code) + Page(1,20)", () =>
        {
            IReadOnlyList<StudentDto> filtered = StudentListFiltering.Apply(
                loaded.Roster, "4567", "", "", "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
            List<StudentDto> sorted = StudentListFiltering.Sort(filtered, StudentListSortColumns.Code, false);
            return StudentListFiltering.Page(sorted, 1, 20).Total;
        }));

        results.Add(BenchmarkSync("Memory: Apply('14/05/2012' birth-date fallback) + Sort(full_name, ar)", () =>
        {
            IReadOnlyList<StudentDto> filtered = StudentListFiltering.Apply(
                loaded.Roster, "14/05/2012", "", "", "", loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
            List<StudentDto> sorted = StudentListFiltering.Sort(filtered, StudentListSortColumns.FullName, false);
            return StudentListFiltering.Page(sorted, 1, 20).Total;
        }));

        results.Add(BenchmarkSync("Memory: Combined filter (level=2AC, section=2AC-5, gender=F, text='فاطمة')", () =>
        {
            IReadOnlyList<StudentDto> filtered = StudentListFiltering.Apply(
                loaded.Roster, "فاطمة", "2AC", "2AC-5", StudentGender.FemaleFilter, loaded.Options.SectionToLevel, loaded.Options.DerivedLevels);
            List<StudentDto> sorted = StudentListFiltering.Sort(filtered, StudentListSortColumns.FullName, false);
            return StudentListFiltering.Page(sorted, 1, 20).Total;
        }));

        results.Add(BenchmarkSync("Memory: Sort all 3,000 rows by full_name (ar, asc)", () =>
            StudentListFiltering.Sort(loaded.Roster, StudentListSortColumns.FullName, false).Count));

        results.Add(BenchmarkSync("Memory: Sort all 3,000 rows by birth_date (ar, asc)", () =>
            StudentListFiltering.Sort(loaded.Roster, StudentListSortColumns.BirthDate, false).Count));

        // End-to-end StudentListQueryService.QueryAsync (DB reload + in-memory filter + sort + page).
        results.Add(await BenchmarkAsync("End-to-end: QueryAsync(all, sort=full_name, page 1/20)", async () =>
        {
            PagedResult<StudentDto> page = await listService.QueryAsync(
                new StudentListFilter(SortColumn: StudentListSortColumns.FullName, Page: 1, PageSize: 20), TargetYear);
            return page.Total;
        }));

        results.Add(await BenchmarkAsync("End-to-end: QueryAsync(text='4567' mid-code, sort=massar_code)", async () =>
        {
            PagedResult<StudentDto> page = await listService.QueryAsync(
                new StudentListFilter(Text: "4567", SortColumn: StudentListSortColumns.Code, Page: 1, PageSize: 20), TargetYear);
            return page.Total;
        }));

        results.Add(await BenchmarkAsync("End-to-end: QueryAsync(text='أحمد', sort=full_name)", async () =>
        {
            PagedResult<StudentDto> page = await listService.QueryAsync(
                new StudentListFilter(Text: "أحمد", SortColumn: StudentListSortColumns.FullName, Page: 1, PageSize: 20), TargetYear);
            return page.Total;
        }));

        results.Add(await BenchmarkAsync("End-to-end: QueryAsync(text='14/05/2012' birth-date fallback)", async () =>
        {
            PagedResult<StudentDto> page = await listService.QueryAsync(
                new StudentListFilter(Text: "14/05/2012", SortColumn: StudentListSortColumns.BirthDate, Page: 1, PageSize: 20), TargetYear);
            return page.Total;
        }));

        return results;
    }

    private static async Task<List<TimingResult>> MeasureEfRepositoryPathAsync(EfStudentRepository repo)
    {
        return
        [
            await BenchmarkAsync("EfStudentRepository.ListPagedAsync (page 1, 20 + COUNT)", async () =>
            {
                (IReadOnlyList<Student> rows, int total) = await repo.ListPagedAsync(TargetYear, TargetCycle, 20, 0);
                return total > 0 ? rows.Count : 0;
            }),
            await BenchmarkAsync("EfStudentRepository.SearchAsync(name: 'أحمد')", async () =>
                (await repo.SearchAsync(TargetYear, TargetCycle, "أحمد", "", "")).Count),
            await BenchmarkAsync("EfStudentRepository.SearchAsync(name: 'أحمد', className: '1AC-1')", async () =>
                (await repo.SearchAsync(TargetYear, TargetCycle, "أحمد", "1AC-1", "")).Count),
            await BenchmarkAsync("EfStudentRepository.SearchAsync(code: '4567' mid-code)", async () =>
                (await repo.SearchAsync(TargetYear, TargetCycle, "", "", "4567")).Count),
            await BenchmarkAsync("EfStudentRepository.SearchAsync(className: '1AC-1')", async () =>
                (await repo.SearchAsync(TargetYear, TargetCycle, "", "1AC-1", "")).Count),
            await BenchmarkAsync("EfStudentRepository.GetByCodeAsync('G134567005')", async () =>
                await repo.GetByCodeAsync("G134567005", TargetYear, TargetCycle) is not null ? 1 : 0),
            await BenchmarkAsync("EfStudentRepository.GetByStatusAsync(searchTerm: '4567')", async () =>
                (await repo.GetByStatusAsync(TargetYear, TargetCycle, "", "", "4567")).Rows.Count),
        ];
    }

    private static async Task<ConcurrentReadWriteReport> MeasureConcurrentReadWithWriteAsync(
        Pencil2DbContextFactory factory,
        StudentListQueryService listService,
        EfStudentRepository repo)
    {
        using var stopWriter = new CancellationTokenSource();
        int committedWrites = 0;
        int writeErrors = 0;
        int readErrors = 0;
        bool countsConsistent = true;

        // Pick a stable non-midcode student id in the target scope to update continuously on a separate connection.
        int targetStudentId;
        await using (Pencil2DbContext lookup = factory.CreateDbContext())
        {
            targetStudentId = await lookup.Students.AsNoTracking()
                .Where(s => s.SchoolYear == TargetYear && s.CycleCode == TargetCycle && s.Code == "G131000500")
                .Select(s => s.Id)
                .SingleAsync();
        }

        var writerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var intervalBetweenWrites = TimeSpan.FromMilliseconds(2);
        Task writerTask = Task.Run(async () =>
        {
            while (!stopWriter.IsCancellationRequested)
            {
                try
                {
                    await using Pencil2DbContext writer = factory.CreateDbContext();
                    Student student = await writer.Students.SingleAsync(s => s.Id == targetStudentId, stopWriter.Token);
                    student.BirthPlace = student.BirthPlace == "الرباط" ? "سلا" : "الرباط";
                    await writer.SaveChangesAsync(stopWriter.Token);
                    if (Interlocked.Increment(ref committedWrites) == 3)
                    {
                        writerReady.SetResult();
                    }
                    await Task.Delay(intervalBetweenWrites, stopWriter.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    Interlocked.Increment(ref writeErrors);
                }
            }
        });

        async Task<int> ReadByCodeAsync()
        {
            try
            {
                IReadOnlyList<Student> rows = await repo.SearchAsync(TargetYear, TargetCycle, "", "", "4567");
                if (rows.Count != MidCodeTargetCount)
                {
                    countsConsistent = false;
                }

                return rows.Count;
            }
            catch
            {
                Interlocked.Increment(ref readErrors);
                throw;
            }
        }

        var readTimings = new List<TimingResult>();
        int writesBeforeReads;
        try
        {
            await writerReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
            writesBeforeReads = Volatile.Read(ref committedWrites);
            readTimings.Add(await BenchmarkAsync("Concurrent WAL: StudentListQueryService.LoadListAsync", async () =>
            {
                try
                {
                    StudentListLoad load = await listService.LoadListAsync(TargetYear);
                    if (load.Roster.Count != TargetActiveStudents)
                    {
                        countsConsistent = false;
                    }

                    return load.Roster.Count;
                }
                catch
                {
                    Interlocked.Increment(ref readErrors);
                    throw;
                }
            }));

            readTimings.Add(await BenchmarkAsync("Concurrent WAL: StudentListQueryService.QueryAsync('4567')", async () =>
            {
                try
                {
                    PagedResult<StudentDto> page = await listService.QueryAsync(
                        new StudentListFilter(Text: "4567", SortColumn: StudentListSortColumns.Code), TargetYear);
                    if (page.Total != MidCodeTargetCount)
                    {
                        countsConsistent = false;
                    }

                    return page.Total;
                }
                catch
                {
                    Interlocked.Increment(ref readErrors);
                    throw;
                }
            }));

            readTimings.Add(await BenchmarkAsync("Concurrent WAL: EfStudentRepository.SearchAsync(name: 'أحمد')", async () =>
            {
                try
                {
                    IReadOnlyList<Student> rows = await repo.SearchAsync(TargetYear, TargetCycle, "أحمد", "", "");
                    return rows.Count;
                }
                catch
                {
                    Interlocked.Increment(ref readErrors);
                    throw;
                }
            }));

            readTimings.Add(await BenchmarkAsync("Concurrent WAL: EfStudentRepository.SearchAsync(code: '4567')",
                ReadByCodeAsync));

            // Keep checking reads under write load when the fixed timing samples finish first.
            var overlapDeadline = Stopwatch.StartNew();
            while (Volatile.Read(ref committedWrites) - writesBeforeReads < MinimumConcurrentWrites
                && Volatile.Read(ref writeErrors) == 0 && overlapDeadline.Elapsed < TimeSpan.FromSeconds(30))
            {
                await ReadByCodeAsync();
                await Task.Yield();
            }
        }
        finally
        {
            await stopWriter.CancelAsync();
            await writerTask;
        }

        return new ConcurrentReadWriteReport(
            CommittedWrites: Volatile.Read(ref committedWrites) - writesBeforeReads,
            WriteErrors: Volatile.Read(ref writeErrors),
            ReadErrors: Volatile.Read(ref readErrors),
            RowCountsConsistent: countsConsistent,
            ReadTimings: readTimings);
    }

    private static async Task<TimingResult> BenchmarkAsync(string label, Func<Task<int>> operation)
    {
        int lastCount = 0;
        for (int i = 0; i < WarmupIterations; i++)
        {
            lastCount = await operation();
        }

        double[] samples = new double[MeasuredIterations];
        for (int i = 0; i < MeasuredIterations; i++)
        {
            long start = Stopwatch.GetTimestamp();
            lastCount = await operation();
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        return TimingResult.FromSamples(label, samples, lastCount);
    }

    private static TimingResult BenchmarkSync(string label, Func<int> operation)
    {
        int lastCount = 0;
        for (int i = 0; i < WarmupIterations; i++)
        {
            lastCount = operation();
        }

        double[] samples = new double[MeasuredIterations];
        for (int i = 0; i < MeasuredIterations; i++)
        {
            long start = Stopwatch.GetTimestamp();
            lastCount = operation();
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        return TimingResult.FromSamples(label, samples, lastCount);
    }

    private static async Task<EnvironmentSnapshot> CaptureEnvironmentSnapshotAsync(string dbPath, byte[] key)
    {
        using SqliteConnection conn = SqliteConnectionFactory.Create(dbPath);
        await SqliteConnectionFactory.ApplyKeyAndPragmasAsync(conn, key);

        string sqliteVer = await ScalarStringAsync(conn, "SELECT sqlite_version();");
        string cipherVer = await ScalarStringAsync(conn, "PRAGMA cipher_version;");
        string journal = (await ScalarStringAsync(conn, "PRAGMA journal_mode;")).ToLowerInvariant();
        long fk = await ScalarInt64Async(conn, "PRAGMA foreign_keys;");
        long sync = await ScalarInt64Async(conn, "PRAGMA synchronous;");
        long tempStore = await ScalarInt64Async(conn, "PRAGMA temp_store;");
        long busyTimeout = await ScalarInt64Async(conn, "PRAGMA busy_timeout;");
        long targetLive = await ScalarInt64Async(conn,
            "SELECT COUNT(*) FROM students WHERE school_year = '2026/2027' AND cycle_code = 'secondary_collegial' AND deleted_at IS NULL;");
        long totalStudents = await ScalarInt64Async(conn, "SELECT COUNT(*) FROM students;");
        long totalGrades = await ScalarInt64Async(conn, "SELECT COUNT(*) FROM grades;");
        long totalAbsences = await ScalarInt64Async(conn, "SELECT COUNT(*) FROM absences;");
        long dbBytes = new FileInfo(dbPath).Length;
        long walBytes = File.Exists(dbPath + "-wal") ? new FileInfo(dbPath + "-wal").Length : 0L;

#if DEBUG
        const string buildConfig = "Debug";
#else
        const string buildConfig = "Release";
#endif

        return new EnvironmentSnapshot(
            OsDescription: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.ProcessArchitecture.ToString(),
            LogicalCores: Environment.ProcessorCount,
            DotNetVersion: RuntimeInformation.FrameworkDescription,
            BuildConfiguration: buildConfig,
            SqliteVersion: sqliteVer,
            CipherVersion: cipherVer,
            JournalMode: journal,
            ForeignKeys: fk,
            Synchronous: sync,
            TempStore: tempStore,
            BusyTimeoutMs: busyTimeout,
            TargetLiveCount: targetLive,
            TotalStudentRows: totalStudents,
            TotalGradeRows: totalGrades,
            TotalAbsenceRows: totalAbsences,
            DbBytes: dbBytes,
            WalBytes: walBytes,
            MeasuredAtUtc: DateTime.UtcNow);
    }

    private static string FormatSummaryMarkdown(
        EnvironmentSnapshot env,
        CorrectnessReport c,
        List<TimingResult> pathA,
        List<TimingResult> pathB,
        ConcurrentReadWriteReport concurrent,
        List<QueryPlanEntry> plans)
    {
        var sb = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        sb.AppendLine("# Pencil2 — تقرير قياس بحث التلاميذ على SQLCipher/WAL");
        sb.AppendLine();
        sb.AppendLine("## 1. البيئة وإعداد قاعدة البيانات الاصطناعية");
        sb.AppendLine();
        sb.AppendLine("| البند | القيمة المقاسة |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine(inv, $"| وقت القياس (UTC) | `{env.MeasuredAtUtc:yyyy-MM-dd HH:mm:ss}Z` |");
        sb.AppendLine(inv, $"| نظام التشغيل والمعمارية | `{env.OsDescription}` (`{env.Architecture}`، `{env.LogicalCores}` نوى منطقية) |");
        sb.AppendLine(inv, $"| بيئة التشغيل وإعداد البناء | `{env.DotNetVersion}` · `{env.BuildConfiguration}` |");
        sb.AppendLine(inv, $"| SQLite / SQLCipher | SQLite `{env.SqliteVersion}` · SQLCipher `{env.CipherVersion}` |");
        sb.AppendLine(inv, $"| إعدادات الاتصال (PRAGMA) | `journal_mode={env.JournalMode}`, `foreign_keys={env.ForeignKeys}`, `synchronous={env.Synchronous}`, `temp_store={env.TempStore}`, `busy_timeout={env.BusyTimeoutMs}` |");
        sb.AppendLine(inv, $"| حجم الملف المشفّر | `{env.DbBytes / (1024.0 * 1024.0):F2} MiB` (`{env.DbBytes:N0}` بايت)، WAL `{env.WalBytes / 1024.0:F1} KiB` |");
        sb.AppendLine(inv, $"| عدد تلاميذ السلك المختار (`{TargetCycle}` / `{TargetYear}`) | `{env.TargetLiveCount:N0}` تلميذ حي (منها `{LegacyUnnormalizedCount}` صفًا قديمًا بلا `normalized_full_name`، و`{NullBirthDateCount}` بلا تاريخ ميلاد، و`120` بوضعيات غير نشطة) |");
        sb.AppendLine(inv, $"| إجمالي صفوف جدول `students` | `{env.TotalStudentRows:N0}` صف (`{TargetActiveStudents:N0}` هدف + `{TargetSoftDeletedStudents:N0}` محذوف منطقيًا + `{PriorYearStudents:N0}` سنة سابقة + `{PrimaryBackgroundStudents:N0}` ابتدائي + `{QualifiantBackgroundStudents:N0}` تأهيلي) |");
        sb.AppendLine(inv, $"| بيانات خلفية إضافية | `{env.TotalGradeRows:N0}` نقطة في `grades` + `{env.TotalAbsenceRows:N0}` سجل في `absences` + `165` قسمًا في `sections` |");
        sb.AppendLine(inv, $"| التكرارات لكل قياس | `{WarmupIterations}` إحماء + `{MeasuredIterations}` قياسًا فعليًا |");
        sb.AppendLine();
        sb.AppendLine("## 2. مسار `StudentListQuery` (تحميل اللائحة مقابل التصفية/الترتيب في الذاكرة مقابل الاستعلام الكامل)");
        sb.AppendLine();
        AppendTimingTable(sb, pathA);
        sb.AppendLine();
        sb.AppendLine("## 3. مسار `EfStudentRepository` (الاستعلام المباشر في SQLCipher)");
        sb.AppendLine();
        AppendTimingTable(sb, pathB);
        sb.AppendLine();
        sb.AppendLine("## 4. القراءة أثناء كتابة متزامنة على SQLCipher/WAL");
        sb.AppendLine();
        sb.AppendLine(inv, $"- عدد الكتابات الملتزمة المتزامنة أثناء نافذة القياس: `{concurrent.CommittedWrites}`");
        sb.AppendLine(inv, $"- أخطاء القراءة / الكتابة (`SQLITE_BUSY` أو غيرها): `{concurrent.ReadErrors}` / `{concurrent.WriteErrors}`");
        sb.AppendLine(inv, $"- ثبات عدد الصفوف والنتائج أثناء الكتابة: `{(concurrent.RowCountsConsistent ? "متسق 100%" : "غير متسق")}`");
        sb.AppendLine();
        AppendTimingTable(sb, concurrent.ReadTimings);
        sb.AppendLine();
        sb.AppendLine("## 5. التحقق من المطابقة والترتيب العربي والصفوف القديمة وتاريخ الميلاد");
        sb.AppendLine();
        sb.AppendLine("| الفحص | النتيجة الفعلية |");
        sb.AppendLine("| --- | --- |");
        sb.AppendLine(inv, $"| البحث من وسط الرمز (`\"4567\"`) | `StudentListQuery`: `{c.MidCodeListCount}` نتيجة · `EfStudentRepository.SearchAsync(code)`: `{c.MidCodeRepoCount}` نتيجة (متطابقتان 100% ومحصورتان في السلك والسنة الحية فقط) |");
        sb.AppendLine(inv, $"| الترتيب العربي (`CultureInfo(\"ar\")`, `IgnoreCase`) | حتمي وثابت عبر `{c.ArabicSortCount:N0}` صفًا (`ArabicSortDeterministic={c.ArabicSortDeterministic}`) |");
        sb.AppendLine(inv, $"| بحث الاسم `\"أحمد\"` | `StudentListQuery`: `{c.AhmedListCount}` نتيجة · `EfStudentRepository.SearchAsync(name)`: `{c.AhmedRepoCount}` نتيجة (تبحث اللائحة داخل الاسم، ويطابق المستودع بداية الاسم) |");
        sb.AppendLine(inv, $"| الصفوف القديمة بلا `normalized_full_name` (`\"أحمد قديم\"` / وسط رمز `\"7766\"`) | `StudentListQuery`: `{c.LegacyAhmedListCount}/5` · `EfStudentRepository.SearchAsync(name)`: `{c.LegacyAhmedRepoByNameCount}/5` · `EfStudentRepository.SearchAsync(code: \"7766\")`: `{c.LegacyAhmedRepoByCodeCount}/5` |");
        sb.AppendLine(inv, $"| بديل تاريخ الميلاد (`\"14/05/2012\"`) | `StudentListQuery`: `{c.BirthDateFallbackCount}/{BirthDateFallbackTargetCount}` مطابقة معيارية ضد ISO `2012-05-14` |");
        sb.AppendLine(inv, $"| فرز تاريخ الميلاد (`birth_date`) | على صفوف قاعدة البيانات (`DateOnly?` → ISO `yyyy-MM-dd` أو فارغ): زمني صحيح، وتظهر الصفوف الفارغة (`{c.NullBirthDateCount}`) أولًا تصاعديًا وآخرًا تنازليًا. أما السلاسل المختلطة غير المعيارية في الذاكرة (مثل `\"15/03/2012\"` مع `\"2011-09-01\"`) فتُفرز معجميًا (`\"15/03/2012\"` قبل `\"2011-09-01\"`) لأن `SortKey` يقارن النص عبر `ArabicCulture.CompareInfo`. |");
        sb.AppendLine();
        sb.AppendLine("## 6. خطط الاستعلام (`EXPLAIN QUERY PLAN`)");
        sb.AppendLine();
        foreach (QueryPlanEntry plan in plans)
        {
            sb.AppendLine(inv, $"### {plan.Label}");
            sb.AppendLine("```sql");
            sb.AppendLine(plan.Sql.Trim());
            sb.AppendLine("```");
            sb.AppendLine("```text");
            foreach (string line in plan.PlanLines)
            {
                sb.AppendLine(line);
            }

            sb.AppendLine("```");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static void AppendTimingTable(StringBuilder sb, IReadOnlyList<TimingResult> timings)
    {
        sb.AppendLine("| المسار / العملية | عدد الصفوف | الوسيط (ms) | P95 (ms) | الأدنى (ms) | الأعلى (ms) |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: |");
        foreach (TimingResult item in timings)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {item.Label} | {item.RowCount:N0} | {item.MedianMs:F3} | {item.P95Ms:F3} | {item.MinMs:F3} | {item.MaxMs:F3} |"));
        }
    }

    private static async Task ExecuteNonQueryAsync(SqliteConnection conn, SqliteTransaction? tx, string sql)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<string> ScalarStringAsync(SqliteConnection conn, string sql)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static async Task<long> ScalarInt64Async(SqliteConnection conn, string sql)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    private sealed class FixedActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class InterceptedContextFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }

    private sealed record CapturedSql(string CommandText, IReadOnlyList<(string Name, object? Value)> Parameters);

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<CapturedSql> Captured { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var parameters = new List<(string, object?)>();
            foreach (DbParameter p in command.Parameters)
            {
                parameters.Add((p.ParameterName, p.Value is DBNull ? null : p.Value));
            }

            Captured.Add(new CapturedSql(command.CommandText, parameters));
        }
    }

    private sealed record TimingResult(
        string Label,
        int RowCount,
        double MedianMs,
        double P95Ms,
        double MinMs,
        double MaxMs)
    {
        public static TimingResult FromSamples(string label, double[] samples, int rowCount)
        {
            double[] sorted = [.. samples.OrderBy(v => v)];
            int mid = sorted.Length / 2;
            double median = sorted.Length % 2 == 1
                ? sorted[mid]
                : (sorted[mid - 1] + sorted[mid]) / 2.0;
            int p95Index = Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1);
            return new TimingResult(label, rowCount, median, sorted[p95Index], sorted[0], sorted[^1]);
        }
    }

    private sealed record EnvironmentSnapshot(
        string OsDescription,
        string Architecture,
        int LogicalCores,
        string DotNetVersion,
        string BuildConfiguration,
        string SqliteVersion,
        string CipherVersion,
        string JournalMode,
        long ForeignKeys,
        long Synchronous,
        long TempStore,
        long BusyTimeoutMs,
        long TargetLiveCount,
        long TotalStudentRows,
        long TotalGradeRows,
        long TotalAbsenceRows,
        long DbBytes,
        long WalBytes,
        DateTime MeasuredAtUtc);

    private sealed record CorrectnessReport(
        int MidCodeListCount,
        int MidCodeRepoCount,
        bool ArabicSortDeterministic,
        int ArabicSortCount,
        int AhmedListCount,
        int AhmedRepoCount,
        int LegacyUnnormalizedTotal,
        int LegacyAhmedListCount,
        int LegacyAhmedRepoByNameCount,
        int LegacyAhmedRepoByCodeCount,
        int BirthDateFallbackCount,
        int NullBirthDateCount,
        bool IsoBirthDateSortChronological,
        bool MixedNonIsoBirthDateSortsLexicographically);

    private sealed record ConcurrentReadWriteReport(
        int CommittedWrites,
        int WriteErrors,
        int ReadErrors,
        bool RowCountsConsistent,
        IReadOnlyList<TimingResult> ReadTimings);

    private sealed record QueryPlanEntry(
        string Label,
        string Sql,
        IReadOnlyList<string> PlanLines);
}
