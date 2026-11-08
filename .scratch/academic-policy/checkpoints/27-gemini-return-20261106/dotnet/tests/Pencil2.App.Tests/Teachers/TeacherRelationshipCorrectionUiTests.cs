using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class TeacherRelationshipCorrectionUiTests
{
    private const string CurrentYear = "2026/2027";
    private const string HistoricalYear = "2025/2026";
    private const string Cycle = "collegial";

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession, ICorrectionSessionEvents
    {
        public ActorContext Current { get; set; } = new(1, Cycle, new HashSet<string> { Roles.Admin });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
        public event Action? ContextChanged;

        public void ChangeActor(ActorContext actor)
        {
            Current = actor;
            ContextChanged?.Invoke();
        }
    }

    private sealed class FakeSchoolYears : ISchoolYearProvider
    {
        public string ActiveYear { get; set; } = HistoricalYear;
        public IReadOnlyList<string> AvailableYears { get; set; } = [HistoricalYear, CurrentYear];
        public event EventHandler? ActiveYearChanged;

        public void SwitchYear(string year)
        {
            ActiveYear = year;
            ActiveYearChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeMessageService : IMessageService
    {
        public List<string> Toasts { get; } = [];
        public ConfirmResult NextConfirmResult { get; set; } = new(true, "Administrative correction reason");

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(NextConfirmResult);

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) =>
            Toasts.Add(message);
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public Teacher? Teacher { get; set; }
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Teacher is not null && Teacher.SchoolYear == schoolYear ? [Teacher] : [];
        public Teacher? Find(int id, CancellationToken ct = default) => Teacher;
        public int Add(Teacher teacher, CancellationToken ct = default) => teacher.Id;
        public void Update(Teacher teacher, CancellationToken ct = default) { }
        public void SoftDelete(int id, CancellationToken ct = default) { }
    }

    private sealed class FakeAffiliationRepository : IAffiliationRepository
    {
        public List<TeacherCycleAffiliation> Affiliations { get; } = [];
        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>(
                Affiliations.Where(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear).ToList());
        public Task<TeacherCycleAffiliation?> FindAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Affiliations.SingleOrDefault(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear && a.CycleCode == cycleCode));
        public Task<int> AddAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
        {
            Affiliations.Add(affiliation);
            return Task.FromResult(Affiliations.Count);
        }
        public Task UpdateAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
        {
            Affiliations.Remove(affiliation);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAffiliationCorrectionStore : IAffiliationCorrectionStore
    {
        public AffiliationCorrectionSnapshot? Snapshot { get; set; }
        public List<AffiliationCorrectionRequest> ExecutedRequests { get; } = [];

        public Task<AffiliationCorrectionSnapshot> ReadSnapshotAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(Snapshot ?? new AffiliationCorrectionSnapshot(
                teacherId, "Ahmed Alami", schoolYear, cycleCode, false, null, true, null, "HASH"));

        public Task CorrectAsync(AffiliationCorrectionRequest request, CancellationToken ct = default)
        {
            ExecutedRequests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAssignmentCorrectionStore : IAssignmentCorrectionStore
    {
        public AssignmentCorrectionSnapshot? Snapshot { get; set; }
        public List<AssignmentCorrectionRequest> ExecutedRequests { get; } = [];

        public Task<AssignmentCorrectionSnapshot?> ReadSnapshotAsync(
            int assignmentId, CancellationToken ct = default) =>
            Task.FromResult(Snapshot);

        public Task CorrectAsync(AssignmentCorrectionRequest request, CancellationToken ct = default)
        {
            ExecutedRequests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAssignmentReviewRepository : IAssignmentReviewRepository
    {
        public List<TeacherTeachingAssignment> Assignments { get; } = [];

        public Task<IReadOnlyList<AssignmentReviewRow>> GetUnreviewedAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>([]);
        public Task<IReadOnlyList<AssignmentReviewRow>> GetForTeacherAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>(
                Assignments.Where(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear)
                    .Select(a => new AssignmentReviewRow(a, "Ahmed Alami")).ToList());
        public Task<int> GetUnreviewedCountAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(0);
        public Task<bool> SaveDecisionAsync(AssignmentDecisionRequest decision, string decisionSource, int? decidedByUserId, string decidedAt, CancellationToken ct = default) =>
            Task.FromResult(true);
        public Task<int> InsertSuggestionsAsync(IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default) =>
            Task.FromResult(0);
    }

    private sealed class FakeAssignmentReviewLookupRepository : IAssignmentReviewLookupRepository
    {
        public Task<IReadOnlyList<string>> GetKnownCyclesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Cycle, "qualifiant"]);
        public Task<IReadOnlyList<string>> GetSupportedCyclesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Cycle, "qualifiant"]);
    }

    [Fact]
    public async Task HistoricalYear_EnablesCorrectionGuards()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new TestCommandErrorSink();
        var teacherRepo = new FakeTeacherRepository
        {
            Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" }
        };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(teacherRepo, affRepo, guard, affStore, clock);

        var assignRepo = new FakeAssignmentReviewRepository();
        var assignLookup = new FakeAssignmentReviewLookupRepository();
        var assignStore = new FakeAssignmentCorrectionStore();
        var assignService = new AssignmentReviewService(assignRepo, teacherRepo, assignLookup, session, guard, assignStore, clock);
        var teacherService = new TeacherService(teacherRepo, guard, clock);
        var execution = new CorrectionExecution(session, clock);

        var vm = new TeacherDetailViewModel(
            teacherService,
            teacherRepo,
            affRepo,
            affService,
            errors,
            messages,
            assignService,
            session,
            schoolYears,
            execution,
            clock);

        await vm.LoadTeacherAsync(10, HistoricalYear);

        Assert.True(vm.CanCorrectAffiliations);
        Assert.True(vm.CanCorrectAssignments);

        // Switch to current year -> guards become false
        await vm.LoadTeacherAsync(10, CurrentYear);
        Assert.False(vm.CanCorrectAffiliations);
        Assert.False(vm.CanCorrectAssignments);
    }

    [Fact]
    public async Task MinistryAffiliation_RefusesCorrectionWithNotice()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new TestCommandErrorSink();
        var teacherRepo = new FakeTeacherRepository
        {
            Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" }
        };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Ministry, true, null, "MINISTRY_HASH")
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(teacherRepo, affRepo, guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, guard, clock);
        var execution = new CorrectionExecution(session, clock);

        var vm = new TeacherDetailViewModel(
            teacherService,
            teacherRepo,
            affRepo,
            affService,
            errors,
            messages,
            null,
            session,
            schoolYears,
            execution,
            clock);

        await vm.LoadTeacherAsync(10, HistoricalYear);
        await vm.BeginAffiliationCorrectionAsync(Cycle, CancellationToken.None);

        // Should refuse ministry affiliation and not open editor
        Assert.False(vm.HasAffiliationCorrectionEditor);
        Assert.NotEmpty(messages.Toasts);
    }
}
