// Candidate 01 regression: ComputeGradeGroupedResultsAsync over the production EF
// grade store on disposable SQLite. The old page-one read clamped to 500 rows and
// silently omitted the tail of the grade input (an omitted student and partial
// marks for a retained student). The scoped read must return the complete input,
// stay scoped by data school year / education cycle / optional section, and keep
// official export available for a complete, eligible input.
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Grades;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Data;

public sealed class ClassResultsScopedGradeReadTests
{
    private const string Year = "2026/2027";
    private const string OtherYear = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;
    private const string OtherCycle = CycleCodes.Collegial;
    private const string Section = "SEC1";
    private const string OtherSection = "SEC2";

    private const int RecordsPerStudent = 20;

    [Theory]
    [InlineData(499)]
    [InlineData(500)]
    [InlineData(502)]
    public async Task ScopedReadReturnsEveryGradeRecordAroundTheOldCutoff(int totalRecords)
    {
        string dbPath = TempDbPath();
        try
        {
            List<(string StudentCode, string Subject, double Value)> seeded = await SeedAsync(dbPath, totalRecords, decoys: false);
            var store = new EfGradeStore(Factory(dbPath));

            // The prior paged path: page one with the maximum page size is still clamped
            // to 500 rows while the total reports the full scope.
            GradePage paged = await store.ListAsync(new GradeFilter
            {
                SchoolYear = Year,
                CycleCode = Cycle,
                ClassName = Section,
                Page = 1,
                PageSize = int.MaxValue,
            });
            Assert.Equal(totalRecords, paged.Total);
            Assert.Equal(Math.Min(totalRecords, 500), paged.Rows.Count);

            // The complete scoped read returns rows and total for the same scope.
            GradePage scoped = await store.ListScopedAsync(Year, Cycle, Section);
            Assert.Equal(totalRecords, scoped.Total);
            Assert.Equal(totalRecords, scoped.Rows.Count);

            GradePage scopedAllSections = await store.ListScopedAsync(Year, Cycle, null);
            Assert.Equal(totalRecords, scopedAllSections.Total);
            Assert.Equal(totalRecords, scopedAllSections.Rows.Count);

            var service = CreateService(store, StudentsFor(seeded));
            ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery(Year, Cycle, Section));

            Assert.Null(output.GradeReadException);
            Assert.False(output.OfficialExportBlocked);
            Assert.True(output.RulesAvailable);
            Assert.True(output.PolicyAvailable);

            var expectedStudents = seeded
                .GroupBy(r => r.StudentCode, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Select(r => r.Value).ToList(), StringComparer.Ordinal);
            Assert.Equal(expectedStudents.Count, output.Rows.Count);
            foreach (ComputedStudentResult row in output.Rows)
            {
                Assert.Equal(Section, row.Section);
                Assert.True(expectedStudents.TryGetValue(row.StudentCode, out List<double>? marks));
                Assert.Equal(GradeValues.Round2(marks!.Average()), row.Term1Average);
                Assert.True(row.HasGrades);
                Assert.False(row.IsIncomplete);
            }
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task ScopedResultsKeepOtherYearCycleAndSectionOutsideTheCalculation()
    {
        string dbPath = TempDbPath();
        try
        {
            // 24x20 + 21 + 1 = 502 records in SEC1; the last student group straddles the
            // old 500-row cutoff, so the capped path would both omit the last student
            // and drop marks from the retained student before it.
            const int totalRecords = 502;
            List<(string StudentCode, string Subject, double Value)> seeded =
                await SeedAsync(dbPath, totalRecords, decoys: true);
            var store = new EfGradeStore(Factory(dbPath));

            GradePage scoped = await store.ListScopedAsync(Year, Cycle, Section);
            Assert.Equal(totalRecords, scoped.Total);
            Assert.Equal(totalRecords, scoped.Rows.Count);
            Assert.All(scoped.Rows, r => Assert.Equal(Section, r.Section));

            // No section selected: the other section of the same year/cycle is in scope,
            // other years and other cycles stay outside.
            GradePage scopedAll = await store.ListScopedAsync(Year, Cycle, null);
            Assert.Equal(totalRecords + 3, scopedAll.Total);
            Assert.Equal(2, (await store.ListScopedAsync(OtherYear, Cycle, null)).Total);
            Assert.Equal(2, (await store.ListScopedAsync(Year, OtherCycle, null)).Total);

            var service = CreateService(store, StudentsFor(seeded, includeDecoyStudents: true));

            ClassResultsOutput sectionOutput = await service.ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery(Year, Cycle, Section));
            Assert.False(sectionOutput.OfficialExportBlocked);
            Assert.Null(sectionOutput.GradeReadException);
            Assert.Equal(26, sectionOutput.Rows.Count);
            Assert.DoesNotContain(sectionOutput.Rows, r => r.StudentCode is "SX1" or "SY1" or "SC1");

            // The student whose records sat entirely past the old cutoff, and the one
            // whose marks were cut by it, are both present with their complete marks.
            ComputedStudentResult omitted = sectionOutput.Rows.Single(r => r.StudentCode == "S26");
            List<double> s26Marks = seeded.Where(r => r.StudentCode == "S26").Select(r => r.Value).ToList();
            Assert.Single(s26Marks);
            Assert.Equal(GradeValues.Round2(s26Marks.Average()), omitted.Term1Average);

            ComputedStudentResult partial = sectionOutput.Rows.Single(r => r.StudentCode == "S25");
            List<double> s25Marks = seeded.Where(r => r.StudentCode == "S25").Select(r => r.Value).ToList();
            Assert.Equal(21, s25Marks.Count);
            Assert.Equal(GradeValues.Round2(s25Marks.Average()), partial.Term1Average);

            ClassResultsOutput allSections = await service.ComputeGradeGroupedResultsAsync(
                new ClassResultsQuery(Year, Cycle, ClassName: null));
            Assert.Equal(27, allSections.Rows.Count);
            Assert.Contains(allSections.Rows, r => r.StudentCode == "SX1");
            Assert.DoesNotContain(allSections.Rows, r => r.StudentCode is "SY1" or "SC1");
        }
        finally
        {
            DeleteDb(dbPath);
        }
    }

    [Fact]
    public async Task HistoricalCollegialResultsPreviewUsesExistingMarksWhenTheYearHasNoRuleSet()
    {
        const string historicalSection = "1APIC-1";
        string dbPath = TempDbPath();
        try
        {
            await using Pencil2DbContext db = await OpenAsync(dbPath);
            db.Cycles.Add(new Cycle { Code = OtherCycle, LabelAr = "الثانوي الإعدادي", IsActive = true });
            db.EducationSubjects.AddRange(
                new EducationSubject { SubjectCode = "ARABIC", LabelAr = "اللغة العربية", IsActive = true },
                new EducationSubject { SubjectCode = "MATH", LabelAr = "الرياضيات", IsActive = true });
            GradeRecord[] marks =
            [
                Mark("ARABIC", "اللغة العربية (فرض 1)", "EXAM_1", 12),
                Mark("ARABIC", "اللغة العربية (الأنشطة المندمجة)", "ACTIVITIES", 16),
                Mark("MATH", "الرياضيات (فرض 1)", "EXAM_1", 16),
            ];
            db.EducationSubjects.AddRange(marks.Select(mark => new EducationSubject
            {
                SubjectCode = mark.Subject, LabelAr = mark.Subject, IsActive = true,
            }));
            db.Grades.AddRange(marks);
            await db.SaveChangesAsync();

            var factory = Factory(dbPath);
            var rules = new EfStageRuleSetStore(factory);
            var service = new ClassResultsCalculationService(new EfGradeStore(factory), rules, clock: new FixedClock());
            var query = new ClassResultsQuery(OtherYear, OtherCycle, historicalSection, ReferenceDate: new DateOnly(2026, 7, 31));
            ClassResultsOutput output = await service.ComputeGradeGroupedResultsAsync(query);

            Assert.Null(output.GradeReadException);
            ComputedStudentResult student = Assert.Single(output.Rows);
            Assert.Equal(13, student.AnnualSubjectAverages.Single(subject => subject.SubjectCode == "ARABIC").Average);
            Assert.Equal(16, student.AnnualSubjectAverages.Single(subject => subject.SubjectCode == "MATH").Average);
            Assert.Equal(14.5, student.Term1Average);
            Assert.Equal(14.5, student.GeneralAverage);
            Assert.True(output.OfficialExportBlocked);
            Assert.Null(await rules.GetForCalculationAsync(OtherYear, OtherCycle, new DateOnly(2026, 7, 31)));
            Assert.Empty(await db.RuleSets.ToListAsync());
        }
        finally
        {
            DeleteDb(dbPath);
        }

        static GradeRecord Mark(string subjectCode, string subject, string assessment, double value) => new()
        {
            SchoolYear = OtherYear,
            CycleCode = OtherCycle,
            Section = historicalSection,
            StudentCode = "S01",
            Subject = subject,
            SubjectCode = subjectCode,
            Assessment = assessment,
            Semester = "1",
            Grade = value,
        };
    }

    private static ClassResultsCalculationService CreateService(
        IGradeStore store, List<Student> students)
    {
        var studentRepo = DispatchProxy.Create<IStudentRepository, StudentRepoProxy>();
        ((StudentRepoProxy)studentRepo).Students = students;
        return new ClassResultsCalculationService(
            store, new FakeRuleSetStore(CompleteRules()), studentRepo, sectionLevels: null, new FixedClock());
    }

    private static List<Student> StudentsFor(
        List<(string StudentCode, string Subject, double Value)> seeded, bool includeDecoyStudents = false)
    {
        var students = seeded
            .Select(r => r.StudentCode)
            .Distinct(StringComparer.Ordinal)
            .Select(code => new Student
            {
                Id = Math.Abs(code.GetHashCode(StringComparison.Ordinal)) + 1,
                Code = code,
                FullName = $"تلميذ {code}",
                Section = string.Equals(code, "SX1", StringComparison.Ordinal) ? OtherSection : Section,
                Level = "2BAC",
                SchoolYear = Year,
                CycleCode = Cycle,
                Status = StudentStatus.Active,
            })
            .ToList();
        if (includeDecoyStudents)
        {
            students.Add(new Student
            {
                Id = 900001,
                Code = "SX1",
                FullName = "تلميذ infiltre",
                Section = OtherSection,
                Level = "2BAC",
                SchoolYear = Year,
                CycleCode = Cycle,
                Status = StudentStatus.Active,
            });
        }

        return students;
    }

    /// <summary>
    /// Seeds <paramref name="totalRecords"/> grade records in <see cref="Section"/>,
    /// distributed 20 per student (S01, S02, ...), one distinct "فرض" subject per
    /// record so every record survives the legacy subject/semester dedup. Optionally
    /// adds decoy records in another section, another data school year, and another
    /// education cycle.
    /// </summary>
    private static async Task<List<(string StudentCode, string Subject, double Value)>> SeedAsync(
        string dbPath, int totalRecords, bool decoys)
    {
        await using Pencil2DbContext db = await OpenAsync(dbPath);
        db.Cycles.AddRange(
            new Cycle { Code = Cycle, LabelAr = "الثانوي التأهيلي", IsActive = true },
            new Cycle { Code = OtherCycle, LabelAr = "الثانوي الإعدادي", IsActive = true });

        var subjects = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<(string StudentCode, string Subject, double Value)>(totalRecords + 7);
        var subjectCounters = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < totalRecords; i++)
        {
            // S01..S24 get 20 records each (480), S25 straddles the old 500-row cutoff
            // with 21 records (positions 480..500), and any record past 500 belongs to
            // S26, which the capped path omits entirely.
            int studentIndex = i < 480 ? i / RecordsPerStudent : (i <= 500 ? 24 : 25);
            string studentCode = $"S{studentIndex + 1:D2}";
            // One distinct "فرض" subject per record of the same student: the legacy
            // (year, student, subject, semester) key must stay unique and the
            // subject/semester dedup must keep every record.
            int subjectIndex = subjectCounters.TryGetValue(studentCode, out int c) ? c : 0;
            subjectCounters[studentCode] = subjectIndex + 1;
            string subject = $"الرياضيات (فرض {subjectIndex + 1})";
            double value = 8 + (i % 13) * 0.75;
            subjects.Add(subject);
            records.Add((studentCode, subject, value));
        }

        if (decoys)
        {
            for (int i = 1; i <= 3; i++)
            {
                string subject = $"الرياضيات (فرض {i})";
                records.Add(("SX1", subject, 12 + i));
            }

            records.Add(("SY1", "الرياضيات (فرض 1)", 11));
            records.Add(("SY1", "الرياضيات (فرض 2)", 13));
            records.Add(("SC1", "الرياضيات (فرض 1)", 9));
            records.Add(("SC1", "الرياضيات (فرض 2)", 15));
        }

        foreach (string subject in subjects)
        {
            db.EducationSubjects.Add(new EducationSubject
            {
                SubjectCode = subject,
                LabelAr = subject,
                IsActive = true,
            });
        }

        var stamp = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc);
        int id = 0;
        foreach ((string studentCode, string subject, double value) in records)
        {
            string year = Year;
            string cycle = Cycle;
            string? section = Section;
            if (studentCode == "SX1")
            {
                section = OtherSection;
            }
            else if (studentCode == "SY1")
            {
                year = OtherYear;
            }
            else if (studentCode == "SC1")
            {
                cycle = OtherCycle;
            }

            db.Grades.Add(new GradeRecord
            {
                Id = ++id,
                SchoolYear = year,
                CycleCode = cycle,
                StudentCode = studentCode,
                Section = section,
                Subject = subject,
                Semester = "1",
                Grade = value,
                CreatedAt = stamp,
                UpdatedAt = stamp,
            });
        }

        await db.SaveChangesAsync();
        return records.Where(r => r.StudentCode is not ("SX1" or "SY1" or "SC1")).ToList();
    }

    private static RuleSetPayload CompleteRules() => new()
    {
        RuleSet = new StageRuleSet { Id = 10, Revision = 2, SchoolYear = Year, Status = RuleSetStatuses.Active },
        CalculationPolicy = CalculationPolicy.Legacy(10, 2, Cycle),
        Coefficients =
        [
            new CoefficientRuleRow
            {
                RuleSetId = 10,
                CycleCode = Cycle,
                LevelCode = "*",
                StreamCode = "*",
                SubjectCode = "MATH",
                Coefficient = 3,
                Source = RuleSource.Official,
            },
        ],
    };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeRuleSetStore(RuleSetPayload? payload) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(payload);

        public Task<RuleSetPayload?> GetForCalculationAsync(
            string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult(payload);
    }

    public class StudentRepoProxy : DispatchProxy
    {
        public IReadOnlyList<Student> Students { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IStudentRepository.ListByYearAsync) => Task.FromResult(Students),
            _ => throw new NotSupportedException(),
        };
    }

    private static async Task<Pencil2DbContext> OpenAsync(string dbPath)
    {
        var db = new Pencil2DbContext(Options(dbPath));
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    private static DbContextOptions<Pencil2DbContext> Options(string dbPath) =>
        new DbContextOptionsBuilder<Pencil2DbContext>()
            .UseSqlite(SqliteConnectionFactory.BuildConnectionString(dbPath))
            .Options;

    private static TestFactory Factory(string dbPath) => new(Options(dbPath));

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"pencil2-scoped-grades-{Guid.NewGuid():N}.db");

    private static void DeleteDb(string dbPath)
    {
        TestDb.ClearPool(dbPath);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            string path = dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private sealed class TestFactory(DbContextOptions<Pencil2DbContext> options)
        : IDbContextFactory<Pencil2DbContext>
    {
        public Pencil2DbContext CreateDbContext() => new(options);
    }
}
