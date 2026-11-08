using Pencil2.App.Common.Session;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableRedistributionInteractionTests
{
    [Fact]
    public async Task TeacherEditToolbarNotificationsExposeTheNewModeImmediately()
    {
        using var fixture = new Fixture();
        var context = new ContextProvider();
        using var page = new TimetableViewModel(new WorkspaceSession(fixture.Workspace), context, context,
            fixture.Errors, actorProvider: new ActorProvider());
        await page.ActivateAsync();
        List<bool> notifiedModes = [];
        page.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(page.IsEditMode))
            {
                notifiedModes.Add(page.IsEditMode);
            }
        };

        page.ToggleEditModeCommand.Execute(null);
        Assert.True(page.TeacherTab!.CanEdit);
        page.ToggleEditModeCommand.Execute(null);

        Assert.Equal([true, false], notifiedModes);
        Assert.False(page.TeacherTab.CanEdit);
    }

    [Fact]
    public async Task DefaultOffAppliesTimetableOnlyThroughTheCommand()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);
        row.SelectedTargetTeacher = fixture.Candidates[0];
        Assert.False(fixture.ViewModel.SyncGrades);
        await fixture.ViewModel.ApplyBatchCommand.ExecuteAsync(null);
        Assert.Equal("T2", Assert.Single(fixture.Workspace.DraftDocument.Activities).TeacherKey);
        Assert.Empty(fixture.Workspace.GradeSyncIntents);
        Assert.Empty(fixture.Errors.Reported);
    }

    [Fact]
    public async Task ReviewedBatchAndGradeIntentUndoTogetherAndTargetChangesInvalidateReview()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);
        row.SelectedTargetTeacher = fixture.Candidates[0];
        fixture.ViewModel.SyncGrades = true;
        fixture.ViewModel.SemesterOne = true;
        Assert.False(fixture.ViewModel.CanApplyBatch);
        await fixture.ViewModel.ReviewGradesCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(fixture.ViewModel.GradeReviewItems).CanSync);
        row.SelectedTargetTeacher = fixture.Candidates[1];
        Assert.False(fixture.ViewModel.CanApplyBatch);
        await fixture.ViewModel.ReviewGradesCommand.ExecuteAsync(null);
        await fixture.ViewModel.ApplyBatchCommand.ExecuteAsync(null);

        Assert.Single(fixture.Workspace.PendingOperations);
        Assert.Equal(3, Assert.Single(fixture.Workspace.GradeSyncIntents).NewTeacherId);
        Assert.True(fixture.Workspace.Undo());
        Assert.Equal("T1", Assert.Single(fixture.Workspace.DraftDocument.Activities).TeacherKey);
        Assert.Empty(fixture.Workspace.GradeSyncIntents);
        Assert.False(fixture.Workspace.IsDirty);
        Assert.Empty(fixture.Errors.Reported);
    }

    [Fact]
    public async Task PrintingIncludesAllFilteredRowsBeyondTheVisiblePage()
    {
        using var fixture = new Fixture(21);
        await fixture.ViewModel.ActivateAsync();
        Assert.Equal(20, fixture.ViewModel.PagedRows.Count);
        await fixture.ViewModel.PrintCommand.ExecuteAsync(null);
        Assert.Equal(21, fixture.Output.Request!.RedistributionRows.Count);
    }

    private sealed class Fixture : IDisposable
    {
        public TimetableWorkspace Workspace { get; }
        public TimetableRedistributionViewModel ViewModel { get; }
        public RecordingErrorSink Errors { get; } = new();
        public CapturingOutput Output { get; } = new();
        public RedistributionCandidateTeacher[] Candidates { get; } =
            [new(2, "T2", "New teacher", "Math", false), new(3, "T3", "Other teacher", "Math", false)];

        public Fixture(int rows = 1)
        {
            var teacher = new TeacherIdentity("T1", 1, "Old teacher", "Old teacher");
            var document = new TimetableDocument
            {
                Activities = Enumerable.Range(1, rows).Select(i => new TimetableActivity($"lesson-{i}", "T1",
                    new SubjectIdentity("MATH", "Math"), $"C{i}", RoomIdentity.Create($"R{i}"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), teacher)).ToArray(),
            };
            var validator = new TimetableValidator();
            Workspace = new TimetableWorkspace(validator, "2026/2027", CycleCodes.Qualifiant);
            Workspace.Initialize(document, 1, "initial");
            var actor = new ActorProvider();
            var context = new ContextProvider();
            var review = new GradeReassignmentReviewService(new PreviewGrades(),
                new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance));
            ViewModel = new TimetableRedistributionViewModel(new WorkspaceSession(Workspace), context, context,
                new UnusedSave(), validator, Errors, new CandidateProvider(Candidates), actor, review, Output);
        }
        public void Dispose() => ViewModel.Dispose();
    }

    private sealed class ActorProvider : IActorProvider
    {
        public ActorContext Current { get; } = new(1, CycleCodes.Qualifiant, new HashSet<string> { Roles.Principal });
    }

    private sealed class CandidateProvider(IReadOnlyList<RedistributionCandidateTeacher> candidates) : ICandidateTeachersProvider
    {
        public IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(string schoolYear, TimetableDocument document) => candidates;
        public IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(string schoolYear, TimetableDocument document, string subjectCode, string subjectName) => candidates;
    }

    private sealed class ContextProvider : ISchoolYearProvider, ICycleProvider
    {
        public event Action<string>? ActiveYearChanged { add { } remove { } }
        Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>("2026/2027");
        Task<string?> ICycleProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(CycleCodes.Qualifiant);
        Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        Task<IReadOnlyList<(string, string, bool, string)>> ICycleProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SetActiveAsync(string value, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class WorkspaceSession(ITimetableWorkspace workspace) : ITimetableWorkspaceSession
    {
        public ITimetableWorkspace CurrentWorkspace => workspace;
        public string CurrentSchoolYear => workspace.SchoolYear;
        public string CurrentCycleCode => workspace.CycleCode;
        public Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(string year, string cycle, CancellationToken ct) => Task.FromResult(workspace);
        public ITimetableWorkspace GetOrCreateWorkspace(string year, string cycle, TimetableDocument baseline, int revision, string generationId, TimetableValidationPolicy? policy, OtherCycleOccupancy? otherCycles) => throw new NotSupportedException();
        public void ResetWorkspace(string? schoolYear, string? cycleCode) => throw new NotSupportedException();
        public void NotifyExternalModification(string year, string cycle) => throw new NotSupportedException();
        public Task NotifyExternalModificationAsync(string year, string cycle, CancellationToken ct) => throw new NotSupportedException();
        public bool IsInternalDestination(string? pageId) => throw new NotSupportedException();
        public Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class UnusedSave : ITimetableSaveService
    {
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class CapturingOutput : ITimetableOutputService
    {
        public TimetablePrintRequest? Request { get; private set; }
        public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct) { Request = request; return Task.FromResult(true); }
        public Task<bool> ExportTeachersXmlAsync(ITimetableWorkspace workspace, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ExportChangesAsync(ITimetableWorkspace workspace, TimetableChangeReportFormat format, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class PreviewGrades : IGradeStore
    {
        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([new GradeRecord { Id = 10, TeacherId = 1 }]);
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct) => throw new NotSupportedException();
    }
}
