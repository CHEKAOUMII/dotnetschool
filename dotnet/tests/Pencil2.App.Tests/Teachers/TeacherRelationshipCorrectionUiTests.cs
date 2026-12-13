using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Pencil2.App.Common.Errors;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Teachers.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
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
        public ActorContext Current { get; set; } = new(1, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, HistoricalYear);
        public event Action? ContextChanged;

        public void ChangeActor(ActorContext actor)
        {
            Current = actor;
            ContextChanged?.Invoke();
        }

        public void ChangeStamp(CorrectionSessionStamp stamp)
        {
            CorrectionStamp = stamp;
            ContextChanged?.Invoke();
        }
    }

    private sealed class FakeSchoolYears :
        Pencil2.App.Common.Session.ISchoolYearProvider,
        Pencil2.Application.Staff.ISchoolYearProvider
    {
        public string ActiveYear { get; set; } = HistoricalYear;
        public IReadOnlyList<string> AvailableYears { get; set; } = [HistoricalYear, CurrentYear];
        public event Action<string>? ActiveYearChanged;

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult(AvailableYears);

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(ActiveYear);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }

        public void SwitchYear(string year)
        {
            ActiveYear = year;
            ActiveYearChanged?.Invoke(year);
        }
    }

    private sealed class FakeMessageService : IMessageService
    {
        public List<string> Toasts { get; } = [];
        public List<ConfirmRequest> Confirms { get; } = [];
        public ConfirmResult NextConfirmResult { get; set; } = new(true, "Administrative correction reason", false);
        public Func<Task>? DuringConfirm { get; set; }

        public async Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Confirms.Add(request);
            if (DuringConfirm is not null)
            {
                await DuringConfirm();
            }
            return NextConfirmResult;
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) =>
            Toasts.Add(message);

        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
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
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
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
        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult<Teacher?>(null);
        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) => Task.FromResult(true);
        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
        {
            var existing = Affiliations.SingleOrDefault(a => a.TeacherId == affiliation.TeacherId && a.SchoolYear == affiliation.SchoolYear && a.CycleCode == affiliation.CycleCode);
            if (existing is null)
            {
                Affiliations.Add(affiliation);
            }
            else
            {
                existing.Source = affiliation.Source;
                existing.IsActive = affiliation.IsActive;
                existing.Note = affiliation.Note;
                existing.Reason = affiliation.Reason;
            }
            return Task.CompletedTask;
        }
        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            var existing = Affiliations.SingleOrDefault(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear && a.CycleCode == cycleCode);
            if (existing is not null)
            {
                Affiliations.Remove(existing);
            }
            return Task.CompletedTask;
        }
        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source, IReadOnlyList<string> cycles, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeAffiliationCorrectionStore : IAffiliationCorrectionStore
    {
        public AffiliationCorrectionSnapshot? Snapshot { get; set; }
        public List<AffiliationCorrectionRequest> ExecutedRequests { get; } = [];

        public Task<AffiliationCorrectionSnapshot?> ReadSnapshotAsync(
            int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AffiliationCorrectionSnapshot?>(Snapshot ?? new AffiliationCorrectionSnapshot(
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

        public Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>(
                Assignments.Where(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear)
                    .Select(a => new AssignmentReviewRow(a, "Ahmed Alami")).ToList());

        public Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>([]);

        public Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default)
        {
            TeacherTeachingAssignment? a = Assignments.SingleOrDefault(x => x.Id == id);
            return Task.FromResult(a is null ? null : new AssignmentReviewRow(a, "Ahmed Alami"));
        }

        public Task UpdateDecisionAsync(
            int id, string cycleCode, string confidence, string decisionSource,
            int? decidedByUserId, string decidedAt, bool isActive, CancellationToken ct = default)
        {
            TeacherTeachingAssignment? row = Assignments.SingleOrDefault(x => x.Id == id);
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

        public Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
            IReadOnlyCollection<int> teacherIds, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<int>>(teacherIds.ToHashSet());

        public Task<int> AddSuggestionsAsync(IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default) =>
            Task.FromResult(0);
    }

    [Fact]
    public async Task HistoricalYearEnablesCorrectionGuards()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacherRepo = new FakeTeacherRepository
        {
            Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" }
        };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);

        var assignRepo = new FakeAssignmentReviewRepository();
        var assignStore = new FakeAssignmentCorrectionStore();
        var assignService = new AssignmentReviewService(assignRepo, session, schoolYears, clock: clock, guard: guard, correctionStore: assignStore);
        var teacherService = new TeacherService(teacherRepo, session, clock);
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

        await vm.LoadAsync(10);

        Assert.True(vm.CanCorrectAffiliations);
        Assert.True(vm.CanCorrectAssignments);

        // Switch to current year -> historical guards become false
        teacherRepo.Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = CurrentYear, Subject = "MATH" };
        await vm.LoadAsync(10);
        Assert.False(vm.CanCorrectAffiliations);
        Assert.False(vm.CanCorrectAssignments);
    }

    [Fact]
    public async Task MinistryAffiliationRefusesCorrectionWithNotice()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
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
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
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

        await vm.LoadAsync(10);
        await vm.BeginAffiliationCorrectionAsync(Cycle, CancellationToken.None);

        Assert.False(vm.HasAffiliationCorrectionEditor);
        Assert.NotEmpty(messages.Toasts);
    }

    [Fact]
    public void TeacherDetailAffiliationRealWpfRenderAndCommands()
    {
        WpfTestApp.Run(() =>
        {
            var snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Old note", "STATE_HASH", 5);

            bool confirmed = false;
            bool cancelled = false;

            var editor = new TeacherAffiliationCorrectionEditorViewModel(
                new RecordingErrorSink(),
                snapshot,
                () => { confirmed = true; return Task.CompletedTask; },
                () => { cancelled = true; },
                isRemoval: false);

            var view = new TeacherAffiliationCorrectionEditorView
            {
                DataContext = editor
            };

            Assert.NotNull(view);
            Assert.False(editor.HasChanges);
            Assert.False(editor.ConfirmCommand.CanExecute(null));

            // Mutate Note
            editor.ProposedNote = "Updated administrative note";
            Assert.True(editor.HasChanges);
            Assert.True(editor.ConfirmCommand.CanExecute(null));

            editor.ConfirmCommand.Execute(null);
            Assert.True(confirmed);

            editor.CancelCommand.Execute(null);
            Assert.True(cancelled);
        });
    }

    [Fact]
    public void TeacherDetailAssignmentRealWpfRenderAndCommands()
    {
        WpfTestApp.Run(() =>
        {
            var snapshot = new AssignmentCorrectionSnapshot(
                55, 10, "Ahmed Alami", HistoricalYear, Cycle, "1AC", "1", "MATH", "fet",
                AssignmentConfidence.ReviewRequired, true, "admin_decision", 1, "2025-09-01T08:00:00Z", "ASSIGN_HASH");

            bool confirmed = false;
            bool cancelled = false;

            var editor = new TeacherAssignmentCorrectionEditorViewModel(
                new RecordingErrorSink(),
                snapshot,
                () => { confirmed = true; return Task.CompletedTask; },
                () => { cancelled = true; });

            var view = new TeacherAssignmentCorrectionEditorView
            {
                DataContext = editor
            };

            Assert.NotNull(view);
            Assert.False(editor.HasChanges);
            Assert.False(editor.ConfirmCommand.CanExecute(null));

            view.Measure(new Size(1000, 700));
            view.Arrange(new Rect(0, 0, 1000, 700));
            view.UpdateLayout();
            RadioButton confirmedChoice = Assert.Single(Descendants(view).OfType<RadioButton>(),
                button => AutomationProperties.GetName(button) == "قرار مؤكد");
            RadioButton reviewChoice = Assert.Single(Descendants(view).OfType<RadioButton>(),
                button => AutomationProperties.GetName(button) == "قرار يحتاج مراجعة");
            RadioButton rejectedChoice = Assert.Single(Descendants(view).OfType<RadioButton>(),
                button => AutomationProperties.GetName(button) == "قرار مرفوض");
            Assert.True(reviewChoice.IsChecked);
            confirmedChoice.IsChecked = true;
            Assert.Equal(AssignmentConfidence.Confirmed, editor.ProposedConfidence);
            rejectedChoice.IsChecked = true;
            Assert.Equal(AssignmentConfidence.Rejected, editor.ProposedConfidence);
            Assert.False(editor.ProposedIsActive);
            reviewChoice.IsChecked = true;
            Assert.Equal(AssignmentConfidence.ReviewRequired, editor.ProposedConfidence);
            Assert.False(editor.HasChanges);

            // Cross-cycle move to qualifiant
            editor.ProposedTargetCycleCode = "qualifiant";
            Assert.True(editor.HasChanges);
            Assert.True(editor.IsMove);
            Assert.NotNull(editor.MoveWarning);
            Assert.True(editor.ConfirmCommand.CanExecute(null));

            editor.ConfirmCommand.Execute(null);
            Assert.True(confirmed);

            editor.CancelCommand.Execute(null);
            Assert.True(cancelled);
        });
    }

    [Fact]
    public async Task TeacherDetailAffiliationRejectsMutationDuringConfirmDialog()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacherRepo = new FakeTeacherRepository
        {
            Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" }
        };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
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

        await vm.LoadAsync(10);
        await vm.BeginAffiliationCorrectionAsync(Cycle, CancellationToken.None);

        Assert.True(vm.HasAffiliationCorrectionEditor);
        TeacherAffiliationCorrectionEditorViewModel editor = vm.AffiliationCorrectionEditor!;

        // Propose a change
        editor.ProposedNote = "Changed note";

        // Tamper during dialog: mutation occurs while ConfirmAsync is running
        messages.DuringConfirm = () =>
        {
            editor.ProposedIsActive = false; // Mutated during dialog!
            return Task.CompletedTask;
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        // Verification after dialog must reject mutation
        Assert.Equal("تغيرت قيم التصحيح أثناء نافذة التأكيد؛ يرجى إعادة المحاولة.", vm.StatusMessage);
        Assert.Empty(affStore.ExecutedRequests);
        Assert.False(vm.HasAffiliationCorrectionEditor);
    }

    [Fact]
    public async Task TeacherDetailAssignmentRejectsMutationDuringConfirmDialog()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacherRepo = new FakeTeacherRepository
        {
            Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" }
        };
        var affRepo = new FakeAffiliationRepository();
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), null, null, clock);

        var assignRow = new TeacherTeachingAssignment
        {
            Id = 55,
            TeacherId = 10,
            SchoolYear = HistoricalYear,
            CycleCode = Cycle,
            Confidence = AssignmentConfidence.ReviewRequired,
            IsActive = true,
        };
        var assignRepo = new FakeAssignmentReviewRepository();
        assignRepo.Assignments.Add(assignRow);
        var assignStore = new FakeAssignmentCorrectionStore
        {
            Snapshot = new AssignmentCorrectionSnapshot(
                55, 10, "Ahmed Alami", HistoricalYear, Cycle, "1AC", "1", "MATH", "fet",
                AssignmentConfidence.ReviewRequired, true, "admin_decision", 1, "2025-09-01T08:00:00Z", "ASSIGN_HASH")
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var assignService = new AssignmentReviewService(assignRepo, session, schoolYears, clock: clock, guard: guard, correctionStore: assignStore);
        var teacherService = new TeacherService(teacherRepo, session, clock);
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

        await vm.LoadAsync(10);
        var uiRow = Assert.Single(vm.AssignmentRows);
        await vm.BeginAssignmentCorrectionAsync(uiRow, CancellationToken.None);

        Assert.True(vm.HasAssignmentCorrectionEditor);
        TeacherAssignmentCorrectionEditorViewModel editor = vm.AssignmentCorrectionEditor!;

        // Propose confidence change
        editor.ProposedConfidence = AssignmentConfidence.Confirmed;

        // Tamper during dialog: mutate target cycle code while ConfirmAsync is running
        messages.DuringConfirm = () =>
        {
            editor.ProposedTargetCycleCode = "qualifiant"; // Mutated during dialog!
            return Task.CompletedTask;
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        // Verification after dialog must reject mutation
        Assert.Equal("تغيرت قيم التصحيح أثناء نافذة التأكيد؛ يرجى إعادة المحاولة.", vm.StatusMessage);
        Assert.Empty(assignStore.ExecutedRequests);
        Assert.False(vm.HasAssignmentCorrectionEditor);
    }

    [Fact]
    public async Task TeacherListAffiliationRejectsMutationDuringConfirmDialog()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" };
        var teacherRepo = new FakeTeacherRepository { Teacher = teacher };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
        var execution = new CorrectionExecution(session, clock);

        var vm = new TeachersViewModel(
            teacherService,
            affService,
            errors,
            messages,
            schoolYears,
            timeProvider: clock,
            actorProvider: session,
            corrections: execution);

        vm.SchoolYear = HistoricalYear;
        vm.AffiliationCycleCode = Cycle;
        var gridRow = new TeacherGridRow(1, new TeacherListItem(10, "Ahmed Alami", "123456", "MATH", TeacherScopeType.TeachingAssignment, false));
        await vm.BeginAffiliationCorrectionAsync(gridRow, CancellationToken.None);

        Assert.True(vm.HasAffiliationCorrectionEditor);
        TeacherAffiliationCorrectionEditorViewModel editor = vm.AffiliationCorrectionEditor!;

        editor.ProposedNote = "New note";

        messages.DuringConfirm = () =>
        {
            editor.ProposedIsActive = false; // Mutated during dialog
            return Task.CompletedTask;
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Equal("تغيرت قيم التصحيح أثناء نافذة التأكيد؛ يرجى إعادة المحاولة.", vm.StatusMessage);
        Assert.Empty(affStore.ExecutedRequests);
        Assert.False(vm.HasAffiliationCorrectionEditor);
    }

    [Fact]
    public async Task SessionContextInvalidationCancelsEditors()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacherRepo = new FakeTeacherRepository
        {
            Teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" }
        };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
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

        await vm.LoadAsync(10);
        await vm.BeginAffiliationCorrectionAsync(Cycle, CancellationToken.None);
        Assert.True(vm.HasAffiliationCorrectionEditor);

        // Away / back session invalidation event fires
        session.ChangeActor(new ActorContext(2, Cycle, new HashSet<string> { Roles.Directeur }));
        Assert.False(vm.HasAffiliationCorrectionEditor);

        // Reopen editor and switch school year
        await vm.BeginAffiliationCorrectionAsync(Cycle, CancellationToken.None);
        Assert.True(vm.HasAffiliationCorrectionEditor);

        schoolYears.SwitchYear(CurrentYear);
        Assert.False(vm.HasAffiliationCorrectionEditor);
    }

    [Fact]
    public async Task TeachersListAffiliationCycleCodeChangeInvalidatesListInputEditor()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" };
        var teacherRepo = new FakeTeacherRepository { Teacher = teacher };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
        var execution = new CorrectionExecution(session, clock);

        var vm = new TeachersViewModel(
            teacherService,
            affService,
            errors,
            messages,
            schoolYears,
            timeProvider: clock,
            actorProvider: session,
            corrections: execution);

        vm.SchoolYear = HistoricalYear;
        vm.AffiliationCycleCode = Cycle;

        // Select teacher in grid and start list-input toolbar correction (row is null)
        vm.SelectedTeacher = new TeacherListItem(10, "Ahmed Alami", "123456", "MATH", TeacherScopeType.TeachingAssignment, false);
        await vm.BeginAffiliationCorrectionAsync((TeacherGridRow?)null, CancellationToken.None);

        Assert.True(vm.HasAffiliationCorrectionEditor);

        // Relevant cycle change away on toolbar must invalidate originating list-input editor immediately
        vm.AffiliationCycleCode = "qualifiant";

        Assert.False(vm.HasAffiliationCorrectionEditor);
    }

    [Fact]
    public async Task TeachersListAffiliationAwayAndBackCycleChangeDuringConfirmRejectsConfirmation()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" };
        var teacherRepo = new FakeTeacherRepository { Teacher = teacher };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
        var execution = new CorrectionExecution(session, clock);

        var vm = new TeachersViewModel(
            teacherService,
            affService,
            errors,
            messages,
            schoolYears,
            timeProvider: clock,
            actorProvider: session,
            corrections: execution);

        vm.SchoolYear = HistoricalYear;
        vm.AffiliationCycleCode = Cycle;
        vm.SelectedTeacher = new TeacherListItem(10, "Ahmed Alami", "123456", "MATH", TeacherScopeType.TeachingAssignment, false);
        await vm.BeginAffiliationCorrectionAsync((TeacherGridRow?)null, CancellationToken.None);

        Assert.True(vm.HasAffiliationCorrectionEditor);
        TeacherAffiliationCorrectionEditorViewModel editor = vm.AffiliationCorrectionEditor!;
        editor.ProposedNote = "Staged note";

        // During confirm dialog, user changes cycle away to qualifiant and then back to collegial
        messages.DuringConfirm = () =>
        {
            vm.AffiliationCycleCode = "qualifiant";
            vm.AffiliationCycleCode = Cycle;
            return Task.CompletedTask;
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        // Stale drifted cycle input must be rejected, and store must not be called
        Assert.Empty(affStore.ExecutedRequests);
        Assert.False(vm.HasAffiliationCorrectionEditor);
    }

    [Fact]
    public async Task TeachersListAffiliationRowButtonDestinationNotCancelledByFilterCycleChange()
    {
        var clock = new Clock();
        var session = new Session();
        var schoolYears = new FakeSchoolYears();
        var messages = new FakeMessageService();
        var errors = new RecordingErrorSink();
        var teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" };
        var teacherRepo = new FakeTeacherRepository { Teacher = teacher };
        var affRepo = new FakeAffiliationRepository();
        var affStore = new FakeAffiliationCorrectionStore
        {
            Snapshot = new AffiliationCorrectionSnapshot(
                10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
        };
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
        var teacherService = new TeacherService(teacherRepo, session, clock);
        var execution = new CorrectionExecution(session, clock);

        var vm = new TeachersViewModel(
            teacherService,
            affService,
            errors,
            messages,
            schoolYears,
            timeProvider: clock,
            actorProvider: session,
            corrections: execution);

        vm.SchoolYear = HistoricalYear;
        vm.AffiliationCycleCode = Cycle;

        // Start correction from row button (gridRow is non-null)
        var gridRow = new TeacherGridRow(1, new TeacherListItem(10, "Ahmed Alami", "123456", "MATH", TeacherScopeType.TeachingAssignment, false));
        await vm.BeginAffiliationCorrectionAsync(gridRow, CancellationToken.None);

        Assert.True(vm.HasAffiliationCorrectionEditor);

        // Changing the toolbar filter cycle does NOT cancel the row button editor
        vm.AffiliationCycleCode = "qualifiant";

        Assert.True(vm.HasAffiliationCorrectionEditor);
    }

    [Fact]
    public async Task TeachersViewRealWpfRenderAndCommandBindings()
    {
        await WpfTestApp.Run(async () =>
        {
            var clock = new Clock();
            var session = new Session();
            var schoolYears = new FakeSchoolYears();
            var messages = new FakeMessageService();
            var errors = new RecordingErrorSink();
            var teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" };
            var teacherRepo = new FakeTeacherRepository { Teacher = teacher };
            var affRepo = new FakeAffiliationRepository();
            var affStore = new FakeAffiliationCorrectionStore
            {
                Snapshot = new AffiliationCorrectionSnapshot(
                    10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
            };
            var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
            var teacherService = new TeacherService(teacherRepo, session, clock);
            var execution = new CorrectionExecution(session, clock);

            var vm = new TeachersViewModel(
                teacherService,
                affService,
                errors,
                messages,
                schoolYears,
                timeProvider: clock,
                actorProvider: session,
                corrections: execution);

            vm.SchoolYear = HistoricalYear;
            vm.AffiliationCycleCode = Cycle;

            var view = new TeachersView
            {
                DataContext = vm
            };

            var window = new Window
            {
                Content = view,
                Width = 1000,
                Height = 700,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                Button toolbarBtn = Assert.Single(
                    Descendants(view).OfType<Button>(),
                    b => AutomationProperties.GetName(b) == "تصحيح انتماء الأستاذ المحدد");

                // Initially, no teacher is selected -> CanCorrectAffiliations is false
                Assert.False(vm.CanCorrectAffiliations);
                Assert.Null(toolbarBtn.CommandParameter);
                Assert.False(toolbarBtn.Command.CanExecute(toolbarBtn.CommandParameter));
                Assert.False(toolbarBtn.IsEnabled);

                // Select eligible teacher
                var teacherItem = new TeacherListItem(10, "Ahmed Alami", "123456", "MATH", TeacherScopeType.TeachingAssignment, false);
                vm.SelectedTeacher = teacherItem;
                window.UpdateLayout();

                Assert.True(vm.CanCorrectAffiliations);
                Assert.Null(toolbarBtn.CommandParameter);
                Assert.True(toolbarBtn.Command.CanExecute(toolbarBtn.CommandParameter));
                Assert.True(toolbarBtn.IsEnabled);

                // Verify row-level command remains functional and accepts TeacherGridRow
                var gridRow = new TeacherGridRow(1, teacherItem);
                Assert.True(vm.BeginAffiliationCorrectionCommand.CanExecute(gridRow));
                await vm.BeginAffiliationCorrectionCommand.ExecuteAsync(gridRow);
                Assert.True(vm.HasAffiliationCorrectionEditor);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task TeacherDetailViewToolbarAndRowCorrectionCommandsRenderAndExecuteProperly()
    {
        await WpfTestApp.Run(async () =>
        {
            var clock = new Clock();
            var session = new Session();
            var schoolYears = new FakeSchoolYears();
            var messages = new FakeMessageService();
            var errors = new RecordingErrorSink();
            var teacher = new Teacher { Id = 10, FullName = "Ahmed Alami", SchoolYear = HistoricalYear, Subject = "MATH" };
            var teacherRepo = new FakeTeacherRepository { Teacher = teacher };
            var affRepo = new FakeAffiliationRepository();
            var affStore = new FakeAffiliationCorrectionStore
            {
                Snapshot = new AffiliationCorrectionSnapshot(
                    10, "Ahmed Alami", HistoricalYear, Cycle, true, AffiliationSource.Manual, true, "Initial note", "STATE_HASH", 5)
            };
            var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            var affService = new AffiliationService(affRepo, session, new StubUnitOfWork(), guard, affStore, clock);
            var teacherService = new TeacherService(teacherRepo, session, clock);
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

            await vm.LoadAsync(10);
            vm.AffiliationCycleCode = Cycle;

            var view = new TeacherDetailView
            {
                DataContext = vm
            };

            var window = new Window
            {
                Content = view,
                Width = 1000,
                Height = 700,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000,
                Top = -10000,
            };

            try
            {
                window.Show();
                window.UpdateLayout();

                Button toolbarBtn = Assert.Single(
                    Descendants(view).OfType<Button>(),
                    b => AutomationProperties.GetName(b) == "تصحيح انتماء تاريخي");

                Assert.True(vm.CanCorrectAffiliations);
                Assert.Null(toolbarBtn.CommandParameter);
                Assert.True(toolbarBtn.Command.CanExecute(toolbarBtn.CommandParameter));
                Assert.True(toolbarBtn.IsEnabled);

                // Row-level command entry point remains functional
                var affRow = new TeacherAffiliationRow(Cycle, AffiliationSource.Manual, true, "Existing note", true);
                Assert.True(vm.BeginAffiliationCorrectionCommand.CanExecute(affRow));
                await vm.BeginAffiliationCorrectionCommand.ExecuteAsync(affRow);
                Assert.True(vm.HasAffiliationCorrectionEditor);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (DependencyObject nested in Descendants(child))
            {
                yield return nested;
            }
        }
    }
}
