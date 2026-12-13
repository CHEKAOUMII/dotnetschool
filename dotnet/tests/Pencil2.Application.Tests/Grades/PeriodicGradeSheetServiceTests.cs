using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class PeriodicGradeSheetServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 10, 9, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task BuildSheetSucceedsForClassWithZeroGradesAndSortsDeterministically()
    {
        var students = new FakeStudentRepository(
        [
            new Student { Id = 1, Code = "D1002", FullName = "ياسين العلمي", Section = "3APIC-1", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 2, Code = "D1003", FullName = "أمين بنعلي", Section = "3APIC-1", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 3, Code = "D1001", FullName = "أمين بنعلي", Section = "3APIC-1", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
            new Student { Id = 4, Code = "D1004", FullName = "سلمى المنسحبة", Section = "3APIC-1", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Dropout },
            new Student { Id = 5, Code = "D1005", FullName = "خالد قسم آخر", Section = "3APIC-2", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
        ]);
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "3APIC-1", RawName = "الثالثة إعدادي 1", CycleCode = CycleCodes.Collegial, LevelCode = "3APIC", SchoolYear = "2025/2026" },
        ]);
        var rules = new FakeRuleStore(BuildCollegialRules("2025/2026", "MATH", "3APIC", examCount: 3));
        var assignments = new FakeAssignmentReader(
        [
            new PeriodicTeachingAssignmentOption(10, 5, "ذ. كريم الإدريسي", "P123", "3APIC-1", "3APIC", "MATH", "الرياضيات", AssignmentConfidence.Confirmed),
        ]);

        var service = CreateService(students, sections, rules, assignments: assignments);

        PeriodicGradeSheetDocumentData sheet = await service.BuildSheetAsync(new PeriodicGradeSheetRequest
        {
            SchoolYear = "2025/2026",
            Section = "3APIC-1",
            Semester = "1",
            SubjectCode = "MATH",
            TeacherId = 5,
            TeacherName = "ذ. كريم الإدريسي",
            IncludeIntegratedActivities = true,
            IncludeGuardianSignature = true,
        });

        Assert.Equal("2025/2026", sheet.SchoolYear);
        Assert.Equal("الثالثة إعدادي 1", sheet.Section);
        Assert.Equal("الدورة الأولى", sheet.SemesterLabel);
        Assert.Equal("الرياضيات", sheet.SubjectLabel);
        Assert.Equal("ذ. كريم الإدريسي", sheet.TeacherName);
        Assert.Equal(3, sheet.ExamCount);
        Assert.False(sheet.IsGeneralSheet);
        Assert.Null(sheet.AssignmentWarning);
        Assert.True(sheet.IncludeGuardianSignature);
        Assert.Equal(["الفرض 1", "الفرض 2", "الفرض 3", "الأنشطة المندمجة"], sheet.Columns.Select(c => c.Header));
        Assert.Equal(["D1001", "D1003", "D1002"], sheet.Students.Select(s => s.StudentCode));
        Assert.Equal([1, 2, 3], sheet.Students.Select(s => s.OrderNumber));
    }

    [Fact]
    public async Task BuildSheetAllowsGeneralBlankSheetWhenExplicitExamCountProvided()
    {
        var students = new FakeStudentRepository(
        [
            new Student { Id = 1, Code = "C100", FullName = "مريم الزاهي", Section = "2APIC-1", SchoolYear = "2025/2026", CycleCode = CycleCodes.Collegial, Status = StudentStatus.Active },
        ]);
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "2APIC-1", RawName = "2APIC-1", CycleCode = CycleCodes.Collegial, LevelCode = "2APIC", SchoolYear = "2025/2026" },
        ]);
        var service = CreateService(students, sections, new FakeRuleStore(null));

        PeriodicGradeSheetDocumentData sheet = await service.BuildSheetAsync(new PeriodicGradeSheetRequest
        {
            SchoolYear = "2025/2026",
            Section = "2APIC-1",
            Semester = "2",
            ExamCount = 4,
            IncludeIntegratedActivities = false,
        });

        Assert.True(sheet.IsGeneralSheet);
        Assert.Null(sheet.SubjectLabel);
        Assert.Null(sheet.TeacherName);
        Assert.Equal(4, sheet.ExamCount);
        Assert.Equal(4, sheet.Columns.Count);
        Assert.Single(sheet.Students);
    }

    [Fact]
    public async Task BuildSheetGeneralSheetWithoutExamCountThrows()
    {
        var service = CreateService(
            new FakeStudentRepository([]),
            new FakeSectionStore([]),
            new FakeRuleStore(null));

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.BuildSheetAsync(new PeriodicGradeSheetRequest
            {
                SchoolYear = "2025/2026",
                Section = "1APIC-1",
                Semester = "1",
            }));

        Assert.Equal("EXAM_COUNT_REQUIRED", ex.Code);
    }

    [Fact]
    public async Task SuggestExamCountResolvesFromStageRulesAndReportsMissingRules()
    {
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "3APIC-1", RawName = "3APIC-1", CycleCode = CycleCodes.Collegial, LevelCode = "3APIC", SchoolYear = "2025/2026" },
        ]);
        var rules = new FakeRuleStore(BuildCollegialRules("2025/2026", "FRENCH", "3APIC", examCount: 4));
        var service = CreateService(new FakeStudentRepository([]), sections, rules);

        PeriodicExamCountSuggestion found = await service.SuggestExamCountAsync("2025/2026", "3APIC-1", "اللغة الفرنسية");
        Assert.True(found.HasRule);
        Assert.Equal(4, found.SuggestedExamCount);

        PeriodicExamCountSuggestion missing = await service.SuggestExamCountAsync("2025/2026", "3APIC-1", "الفلسفة");
        Assert.False(missing.HasRule);
        Assert.Equal(StageRuleErrorCodes.MissingRule, missing.ErrorCode);
    }

    [Fact]
    public async Task BuildSheetEmptyClassReturnsEmptyStudentsListWithoutThrowing()
    {
        var sections = new FakeSectionStore(
        [
            new Section { SectionCode = "1APIC-EMPTY", RawName = "1APIC-EMPTY", CycleCode = CycleCodes.Collegial, LevelCode = "1APIC", SchoolYear = "2025/2026" },
        ]);
        var service = CreateService(new FakeStudentRepository([]), sections, new FakeRuleStore(null));

        PeriodicGradeSheetDocumentData sheet = await service.BuildSheetAsync(new PeriodicGradeSheetRequest
        {
            SchoolYear = "2025/2026",
            Section = "1APIC-EMPTY",
            Semester = "1",
            ExamCount = 2,
        });

        Assert.True(sheet.IsEmptyClass);
        Assert.Empty(sheet.Students);
    }

    [Fact]
    public async Task BuildSheetEnforcesCycleMatchAndExcludesNonExamSubjects()
    {
        var service = CreateService(
            new FakeStudentRepository([]),
            new FakeSectionStore([]),
            new FakeRuleStore(null));

        BusinessRuleException cycleEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.BuildSheetAsync(new PeriodicGradeSheetRequest
            {
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                Section = "3APIC-1",
                Semester = "1",
                ExamCount = 2,
            }));
        Assert.Equal("CYCLE_SCOPE_MISMATCH", cycleEx.Code);

        BusinessRuleException conductEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.BuildSheetAsync(new PeriodicGradeSheetRequest
            {
                SchoolYear = "2025/2026",
                Section = "3APIC-1",
                Semester = "1",
                SubjectCode = "CONDUCT",
                ExamCount = 1,
            }));
        Assert.Equal("NON_EXAM_SUBJECT", conductEx.Code);
    }

    [Fact]
    public async Task UnauthorizedActorIsRejected()
    {
        var actor = new FakeActorProvider(new ActorContext(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal)));
        var service = CreateService(
            new FakeStudentRepository([]),
            new FakeSectionStore([]),
            new FakeRuleStore(null),
            actor: actor);

        await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.LoadOptionsAsync("2025/2026"));
    }

    private static PeriodicGradeSheetService CreateService(
        IStudentRepository students,
        ISectionStore sections,
        IStageRuleSetStore rules,
        IPeriodicTeachingAssignmentReader? assignments = null,
        IActorProvider? actor = null)
    {
        actor ??= new FakeActorProvider(new ActorContext(1, CycleCodes.Collegial, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur }));
        return new PeriodicGradeSheetService(
            students,
            sections,
            rules,
            actor,
            assignments: assignments,
            clock: new FixedTimeProvider(FixedNow));
    }

    private static RuleSetPayload BuildCollegialRules(string year, string subjectCode, string levelCode, int examCount) =>
        new()
        {
            RuleSet = new StageRuleSet { Id = 1, SchoolYear = year, Revision = 1, Status = RuleSetStatuses.Active },
            ExamCounts =
            [
                new ExamCountRuleRow
                {
                    Id = 1,
                    RuleSetId = 1,
                    CycleCode = CycleCodes.Collegial,
                    LevelCode = levelCode,
                    SubjectCode = subjectCode,
                    ExamCount = examCount,
                    Source = RuleSource.Official,
                },
            ],
        };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeActorProvider(ActorContext current) : IActorProvider
    {
        public ActorContext Current { get; } = current;
    }

    private sealed class FakeSectionStore(IReadOnlyList<Section> sections) : ISectionStore
    {
        public Task<IReadOnlyList<Section>> ListActiveByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Section>>(sections
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.IsActive)
                .ToList());

        public Task<IReadOnlyList<SectionAlias>> ListAliasesByCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SectionAlias>>([]);
    }

    private sealed class FakeRuleStore(RuleSetPayload? payload) : IStageRuleSetStore
    {
        public Task<RuleSetPayload?> GetActiveAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(payload);

        public Task<RuleSetPayload?> GetForCalculationAsync(string schoolYear, string cycleCode, DateOnly referenceDate, CancellationToken ct = default) =>
            Task.FromResult(payload);
    }

    private sealed class FakeAssignmentReader(IReadOnlyList<PeriodicTeachingAssignmentOption> rows) : IPeriodicTeachingAssignmentReader
    {
        public Task<IReadOnlyList<PeriodicTeachingAssignmentOption>> ListActiveByYearAndCycleAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);
    }

    private sealed class FakeStudentRepository(IReadOnlyList<Student> students) : IStudentRepository
    {
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(students
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode && s.Status == StudentStatus.Active)
                .ToList());

        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Student>>(students
                .Where(s => s.SchoolYear == schoolYear && s.CycleCode == cycleCode)
                .ToList());

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }
}
