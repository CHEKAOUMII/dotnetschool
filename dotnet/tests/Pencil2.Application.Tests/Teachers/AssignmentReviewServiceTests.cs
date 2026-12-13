using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

/// <summary>Teachers-list gap §6.1: assignment review decisions and role gating.</summary>
public sealed class AssignmentReviewServiceTests
{
    private const string Year = "2025/2026";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static AcademicWriteGuard Guard(IActorProvider actor) =>
        new(actor, PermissiveSchoolYearCalendarSnapshot.Instance, new FixedClock());

    private sealed class FakeAssignmentRepository : IAssignmentReviewRepository
    {
        public List<AssignmentReviewRow> Rows { get; } = [];

        public Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>(
                Rows.Where(row => row.Assignment.TeacherId == teacherId).ToList());

        public Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>(
                Rows.Where(row => row.Assignment.Confidence == AssignmentConfidence.ReviewRequired
                    && row.Assignment.IsActive).ToList());

        public Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(row => row.Assignment.Id == id));

        public List<TeacherTeachingAssignment> Suggestions { get; } = [];

        public int ScopeCalls { get; private set; }

        public HashSet<int>? TeachersInScope { get; set; }

        public Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
            IReadOnlyCollection<int> teacherIds, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ScopeCalls++;
            IEnumerable<int> matched = TeachersInScope is null
                ? teacherIds
                : teacherIds.Where(TeachersInScope.Contains);
            return Task.FromResult<IReadOnlySet<int>>(matched.ToHashSet());
        }

        public Task<int> AddSuggestionsAsync(
            IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default)
        {
            Suggestions.AddRange(suggestions);
            return Task.FromResult(suggestions.Count);
        }

        public Task UpdateDecisionAsync(
            int id, string cycleCode, string confidence, string decisionSource,
            int? decidedByUserId, string decidedAt, bool isActive, CancellationToken ct = default)
        {
            TeacherTeachingAssignment? row = Rows
                .Select(item => item.Assignment)
                .FirstOrDefault(item => item.Id == id);
            if (row is not null)
            {
                row.CycleCode = cycleCode;
                row.Confidence = confidence;
                row.DecisionSource = decisionSource;
                row.DecidedByUserId = decidedByUserId;
                row.DecidedAt = decidedAt;
                row.IsActive = isActive;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeSchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class FakeGradeStore : IGradeStore
    {
        public List<GradeRecord> Unresolved { get; } = [];
        public List<ResolveGradeTeacherRequest> ResolveRequests { get; } = [];

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<GradeRecord>> ListUnresolvedTeacherAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>(Unresolved);

        public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(
            ResolveGradeTeacherRequest request, CancellationToken ct = default)
        {
            ResolveRequests.Add(request);
            List<GradeRecord> matched = Unresolved
                .Where(row => string.Equals(
                        row.TeacherName?.Trim(), request.TeacherName, StringComparison.Ordinal)
                    && string.Equals(row.Subject.Trim(), request.Subject, StringComparison.Ordinal)
                    && (request.Section is null
                        || string.Equals(row.Section?.Trim(), request.Section, StringComparison.Ordinal)))
                .ToList();
            return Task.FromResult<IReadOnlyList<GradeRecord>>(matched);
        }

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task DeleteAsync(
            int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeTeacherRepository(Teacher? teacher) : ITeacherRepository
    {
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            teacher is null ? [] : [teacher];
        public Teacher? Find(int id, CancellationToken ct = default) =>
            teacher is not null && teacher.Id == id ? teacher : null;
        public int Add(Teacher row, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher row, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static ActorStub Actor(params string[] roles) => new(
        new ActorContext(7, CycleCodes.Collegial, new HashSet<string>(roles)));

    private static AssignmentReviewRow Row(
        int id = 1,
        string confidence = AssignmentConfidence.ReviewRequired,
        bool active = true,
        int teacherId = 3) =>
        new(new TeacherTeachingAssignment
        {
            Id = id,
            TeacherId = teacherId,
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            LevelCode = "1",
            Section = "A",
            SubjectCode = "MATH",
            SubjectLabel = "الرياضيات",
            Source = "agent_xml",
            Confidence = confidence,
            IsActive = active,
        }, "أحمد العلمي");

    private static AssignmentReviewService CreateService(FakeAssignmentRepository repo, IActorProvider? actor = null)
    {
        actor ??= Actor(Roles.Directeur);
        return new(repo, actor, new FakeSchoolYear(), clock: new FixedClock(), guard: Guard(actor));
    }

    [Fact]
    public async Task DirecteurConfirmMarksConfirmedAndActive()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row());
        AssignmentReviewService service = CreateService(repo);

        AssignmentReviewResult result = await service.ReviewAsync(
            new AssignmentDecisionRequest(1, AssignmentConfidence.Confirmed));

        Assert.Null(result.Error);
        Assert.NotNull(result.Assignment);
        TeacherTeachingAssignment row = result.Assignment!.Assignment;
        Assert.Equal(AssignmentConfidence.Confirmed, row.Confidence);
        Assert.True(row.IsActive);
        Assert.Equal(AssignmentDecisionSource.PrincipalDecision, row.DecisionSource);
        Assert.Equal(7, row.DecidedByUserId);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", row.DecidedAt);
    }

    [Fact]
    public async Task DirecteurRejectDeactivatesAndUsesPrincipalDecision()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row());
        AssignmentReviewService service = CreateService(repo, Actor(Roles.Directeur));

        AssignmentReviewResult result = await service.ReviewAsync(
            new AssignmentDecisionRequest(1, AssignmentConfidence.Rejected));

        Assert.Null(result.Error);
        TeacherTeachingAssignment row = result.Assignment!.Assignment;
        Assert.Equal(AssignmentConfidence.Rejected, row.Confidence);
        Assert.False(row.IsActive);
        Assert.Equal(AssignmentDecisionSource.PrincipalDecision, row.DecisionSource);
    }

    [Fact]
    public async Task MoveUsesTheTargetCycleAndConfirm()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row());
        AssignmentReviewService service = CreateService(repo);

        // The target cycle must be the session cycle (ADR 0004); surrounding
        // whitespace is trimmed before it is applied.
        AssignmentReviewResult result = await service.ReviewAsync(
            new AssignmentDecisionRequest(1, AssignmentConfidence.Confirmed, " " + CycleCodes.Collegial + " "));

        Assert.Null(result.Error);
        Assert.Equal(CycleCodes.Collegial, result.Assignment!.Assignment.CycleCode);
        Assert.Equal(AssignmentConfidence.Confirmed, result.Assignment.Assignment.Confidence);
    }

    [Fact]
    public async Task NonManagerCannotReview()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row());
        AssignmentReviewService service = CreateService(repo, Actor(Roles.Specialiste));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.ReviewAsync(
            new AssignmentDecisionRequest(1, AssignmentConfidence.Confirmed)));
    }

    [Fact]
    public async Task InvalidConfidenceAndIdsReturnUserFacingErrors()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row());
        AssignmentReviewService service = CreateService(repo);

        Assert.Equal("حالة التعيين غير صالحة",
            (await service.ReviewAsync(new AssignmentDecisionRequest(1, "bogus"))).Error);
        Assert.Equal("معرف التعيين غير صالح",
            (await service.ReviewAsync(new AssignmentDecisionRequest(0, AssignmentConfidence.Confirmed))).Error);
        Assert.Equal("التعيين غير موجود",
            (await service.ReviewAsync(new AssignmentDecisionRequest(99, AssignmentConfidence.Confirmed))).Error);
    }

    [Fact]
    public async Task NonManagersSeeOnlyConfirmedActiveRowsAndNoQueue()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row(id: 1, confidence: AssignmentConfidence.ReviewRequired));
        repo.Rows.Add(Row(id: 2, confidence: AssignmentConfidence.Confirmed));
        repo.Rows.Add(Row(id: 3, confidence: AssignmentConfidence.Confirmed, active: false));
        AssignmentReviewService service = CreateService(repo, Actor(Roles.Specialiste));

        IReadOnlyList<AssignmentReviewRow> rows = await service.GetForTeacherAsync(3, Year);
        IReadOnlyList<AssignmentReviewRow> queue = await service.GetReviewQueueAsync();

        AssignmentReviewRow row = Assert.Single(rows);
        Assert.Equal(2, row.Assignment.Id);
        Assert.Empty(queue);
        Assert.False(service.CanReview);
    }

    [Fact]
    public async Task ManagersSeeEveryRowAndTheReviewQueue()
    {
        FakeAssignmentRepository repo = new();
        repo.Rows.Add(Row(id: 1));
        repo.Rows.Add(Row(id: 2, confidence: AssignmentConfidence.Confirmed));
        AssignmentReviewService service = CreateService(repo, Actor(Roles.Directeur));

        IReadOnlyList<AssignmentReviewRow> rows = await service.GetForTeacherAsync(3, Year);
        IReadOnlyList<AssignmentReviewRow> queue = await service.GetReviewQueueAsync();

        Assert.Equal(2, rows.Count);
        Assert.Equal(1, Assert.Single(queue).Assignment.Id);
        Assert.True(service.CanReview);
    }

    private static AssignmentReviewService CreateResolveService(
        FakeAssignmentRepository repo,
        FakeGradeStore grades,
        Teacher? teacher = null,
        IActorProvider? actor = null)
    {
        actor ??= Actor(Roles.Directeur);
        return new(repo, actor, new FakeSchoolYear(), grades, new FakeTeacherRepository(teacher),
            new FixedClock(), Guard(actor));
    }

    private static Teacher TeacherRow(int id = 7) => new()
    {
        Id = id,
        SchoolYear = Year,
        FullName = "أحمد العلمي",
        Active = true,
    };

    private static GradeRecord UnresolvedGrade(
        string teacherName = "أ. العلمي",
        string subject = "رياضيات",
        string? section = "1AS",
        int id = 1) =>
        new()
        {
            Id = id,
            SchoolYear = Year,
            CycleCode = CycleCodes.Collegial,
            StudentCode = $"S{id}",
            Section = section,
            Subject = subject,
            Grade = 12,
            TeacherId = null,
            TeacherName = teacherName,
        };

    [Fact]
    public async Task ManagerResolvesGradesAndCreatesAssignmentSuggestions()
    {
        FakeAssignmentRepository repo = new();
        FakeGradeStore grades = new();
        grades.Unresolved.AddRange(
        [
            UnresolvedGrade(id: 1),
            UnresolvedGrade(id: 2),
            UnresolvedGrade(subject: "فيزياء", section: "2AS", id: 3),
        ]);
        AssignmentReviewService service = CreateResolveService(repo, grades, TeacherRow());

        ResolveGradeResult result = await service.ResolveGradesAsync(
            new ResolveGradeRequest(7, "أ. العلمي", "رياضيات", "1AS"));

        Assert.Null(result.Error);
        Assert.Equal(2, result.Updated);
        Assert.Equal(1, result.SuggestionsCreated);
        ResolveGradeTeacherRequest request = Assert.Single(grades.ResolveRequests);
        Assert.Equal(7, request.TeacherId);
        Assert.Equal("أحمد العلمي", request.CanonicalTeacherName);
        TeacherTeachingAssignment suggestion = Assert.Single(repo.Suggestions);
        Assert.Equal(7, suggestion.TeacherId);
        Assert.Equal("1AS", suggestion.Section);
        Assert.Equal("رياضيات", suggestion.SubjectCode);
        Assert.Equal("manager_review", suggestion.Source);
        Assert.Equal(AssignmentConfidence.ReviewRequired, suggestion.Confidence);
        Assert.Equal(AssignmentDecisionSource.ImportSuggestion, suggestion.DecisionSource);
        Assert.Equal(0, repo.ScopeCalls);
    }

    [Fact]
    public async Task NonManagerCannotResolveGrades()
    {
        AssignmentReviewService service = CreateResolveService(
            new FakeAssignmentRepository(), new FakeGradeStore(), TeacherRow(), Actor(Roles.Specialiste));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.ResolveGradesAsync(
            new ResolveGradeRequest(7, "أ. العلمي", "رياضيات")));
    }

    [Fact]
    public async Task ResolveRejectsUnknownTeacherAndEmptyMatches()
    {
        FakeAssignmentRepository repo = new();
        FakeGradeStore grades = new();
        AssignmentReviewService service = CreateResolveService(repo, grades, TeacherRow());

        ResolveGradeResult unknown = await service.ResolveGradesAsync(
            new ResolveGradeRequest(99, "أ. العلمي", "رياضيات"));
        ResolveGradeResult empty = await service.ResolveGradesAsync(
            new ResolveGradeRequest(7, "أ. العلمي", "رياضيات"));
        ResolveGradeResult incomplete = await service.ResolveGradesAsync(
            new ResolveGradeRequest(7, "", "رياضيات"));

        Assert.Equal("الأستاذ المحدد غير موجود في السنة الدراسية", unknown.Error);
        Assert.Equal("لا توجد سجلات نقط غير محسومة بهذه المواصفات", empty.Error);
        Assert.Equal("بيانات المطابقة غير مكتملة", incomplete.Error);
        Assert.Empty(repo.Suggestions);
    }

    [Fact]
    public async Task UnresolvedQueueGroupsByRawNameSubjectAndSection()
    {
        FakeGradeStore grades = new();
        grades.Unresolved.AddRange(
        [
            UnresolvedGrade(id: 1),
            UnresolvedGrade(id: 2),
            UnresolvedGrade(subject: "فيزياء", section: "2AS", id: 3),
        ]);
        AssignmentReviewService service = CreateResolveService(
            new FakeAssignmentRepository(), grades, TeacherRow());

        IReadOnlyList<UnresolvedGradeGroup> groups = await service.GetUnresolvedGradesAsync();
        IReadOnlyList<UnresolvedGradeGroup> viewerGroups = await CreateResolveService(
                new FakeAssignmentRepository(), grades, TeacherRow(), Actor(Roles.Specialiste))
            .GetUnresolvedGradesAsync();

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Count);
        Assert.Equal("أ. العلمي", groups[0].TeacherName);
        Assert.Equal("رياضيات", groups[0].Subject);
        Assert.Equal("1AS", groups[0].Section);
        Assert.Empty(viewerGroups);
    }

    [Fact]
    public async Task ImportSuggestionsUseTheRequestContextAndCollapseTheExactIdentity()
    {
        FakeAssignmentRepository repo = new() { TeachersInScope = [7] };
        AssignmentReviewService service = CreateResolveService(repo, new FakeGradeStore(), TeacherRow());
        var first = new TeacherTeachingAssignment
        {
            TeacherId = 7,
            SchoolYear = "1990/1991",
            CycleCode = CycleCodes.Primary,
            LevelCode = null,
            Section = null,
            SubjectCode = null,
            SubjectLabel = "الأولى",
            Source = "first-file",
            SourceFileName = "a.xlsx",
            DecisionSource = AssignmentDecisionSource.AdminDecision,
            Confidence = AssignmentConfidence.Confirmed,
            IsActive = false,
        };
        var repeated = new TeacherTeachingAssignment
        {
            TeacherId = 7,
            SchoolYear = "1999/2000",
            CycleCode = CycleCodes.Qualifiant,
            SubjectLabel = "الثانية",
            Source = "second-file",
            Confidence = AssignmentConfidence.Rejected,
        };
        var differentCase = new TeacherTeachingAssignment
        {
            TeacherId = 7,
            SubjectCode = "math",
            Source = "case",
        };
        var differentWhitespace = new TeacherTeachingAssignment
        {
            TeacherId = 7,
            SubjectCode = " math",
            Source = "space",
        };

        AssignmentSuggestionBatchResult result = await service.AddImportSuggestionsAsync(
            [first, repeated, differentCase, differentWhitespace], Year, CycleCodes.Collegial);

        Assert.False(result.OutOfScope);
        Assert.Equal(3, result.InsertedCount);
        Assert.Equal(1, repo.ScopeCalls);
        Assert.Equal(3, repo.Suggestions.Count);
        TeacherTeachingAssignment kept = repo.Suggestions[0];
        Assert.Equal(Year, kept.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, kept.CycleCode);
        Assert.Equal("first-file", kept.Source);
        Assert.Equal("a.xlsx", kept.SourceFileName);
        Assert.Equal("الأولى", kept.SubjectLabel);
        Assert.Equal(AssignmentDecisionSource.ImportSuggestion, kept.DecisionSource);
        Assert.Equal(AssignmentConfidence.ReviewRequired, kept.Confidence);
        Assert.True(kept.IsActive);
        Assert.Equal(["case", "space"], repo.Suggestions.Skip(1).Select(row => row.Source).ToArray());
    }

    [Fact]
    public async Task ImportSuggestionsRejectTheBatchBeforeWritingWhenATeacherIsOutOfScope()
    {
        FakeAssignmentRepository repo = new() { TeachersInScope = [7] };
        AssignmentReviewService service = CreateResolveService(repo, new FakeGradeStore(), TeacherRow());

        AssignmentSuggestionBatchResult result = await service.AddImportSuggestionsAsync(
            [
                new TeacherTeachingAssignment { TeacherId = 7, Source = "kept" },
                new TeacherTeachingAssignment { TeacherId = 8, Source = "blocked" },
            ],
            Year,
            CycleCodes.Collegial);

        Assert.True(result.OutOfScope);
        Assert.Equal(0, result.InsertedCount);
        Assert.Empty(repo.Suggestions);
        Assert.Equal(1, repo.ScopeCalls);
    }

    [Fact]
    public async Task ImportSuggestionsRejectHistoricalYearBeforeReadingTheTeacherScope()
    {
        FakeAssignmentRepository repo = new() { TeachersInScope = [7] };
        AssignmentReviewService service = CreateService(repo);
        BusinessRuleException error = await Assert.ThrowsAsync<BusinessRuleException>(() => service.AddImportSuggestionsAsync(
            [new TeacherTeachingAssignment { TeacherId = 7, Source = "file" }],
            "2024/2025", CycleCodes.Collegial));
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, error.Code);
        Assert.Equal(0, repo.ScopeCalls);
        Assert.Empty(repo.Suggestions);
    }

    [Fact]
    public async Task EmptyImportSuggestionsDoNotQueryTeachers()
    {
        FakeAssignmentRepository repo = new();
        AssignmentReviewService service = CreateResolveService(repo, new FakeGradeStore(), TeacherRow());

        AssignmentSuggestionBatchResult result = await service.AddImportSuggestionsAsync(
            [], Year, CycleCodes.Collegial);

        Assert.Equal(0, result.InsertedCount);
        Assert.False(result.OutOfScope);
        Assert.Equal(0, repo.ScopeCalls);
    }

    [Fact]
    public async Task NonManagerCannotAddImportSuggestions()
    {
        AssignmentReviewService service = CreateResolveService(
            new FakeAssignmentRepository(), new FakeGradeStore(), TeacherRow(), Actor(Roles.Specialiste));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.AddImportSuggestionsAsync(
            [new TeacherTeachingAssignment { TeacherId = 7, Source = "file" }],
            Year,
            CycleCodes.Collegial));
    }
}
