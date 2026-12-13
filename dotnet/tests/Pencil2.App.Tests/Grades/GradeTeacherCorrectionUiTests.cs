using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Grades;
using Pencil2.App.Grades.Views;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.App.Tests.Grades;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class GradeTeacherCorrectionUiTests
{
    private const string HistoricalYear = "2024/2025";
    private const string CurrentYear = "2026/2027";
    private const string Cycle = "qualifiant";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 6, 1, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session(string year = HistoricalYear, string role = Roles.Directeur) : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(10, Cycle, new HashSet<string> { role });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, year);
    }

    private sealed class FakeTeacherCorrectionStore(string year) : IGradeStore, IGradeTeacherCorrectionStore
    {
        public GradeRecord Row { get; } = new()
        {
            Id = 1,
            SchoolYear = year,
            CycleCode = Cycle,
            StudentCode = "S100",
            Subject = "Math",
            Grade = 15.0,
            TeacherId = 1,
            TeacherName = "Old Teacher",
            TeacherResolution = "unresolved",
            Section = "A",
            Semester = "1",
            Assessment = "EXAM_1",
            UpdatedAt = new DateTime(2024, 11, 1, 0, 0, 0, DateTimeKind.Utc),
        };

        public List<GradeTeacherCorrectionRequest> ExecutedCorrections { get; } = [];

        public Task<GradeTeacherCorrectionSnapshot?> ReadSnapshotAsync(int gradeId, CancellationToken ct = default) =>
            Task.FromResult<GradeTeacherCorrectionSnapshot?>(new GradeTeacherCorrectionSnapshot(
                Row.Id, Row.SchoolYear, Row.CycleCode ?? Cycle, Row.StudentCode, "Student Full Name",
                Row.Subject, "MATH", Row.Assessment, Row.Semester, Row.Section, Row.Grade, Row.Absence,
                Row.TeacherId, Row.TeacherName, Row.TeacherResolution, Row.UpdatedAt, "HASH-123"));

        public Task<IReadOnlyList<EligibleTeacherOption>> ListEligibleTeachersAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EligibleTeacherOption>>(new List<EligibleTeacherOption>
            {
                new(2, "Prof. Alami", "Math", schoolYear, cycleCode, 201),
                new(3, "Prof. Bennani", "Math", schoolYear, cycleCode, 202),
            });

        public Task CorrectAsync(GradeTeacherCorrectionRequest request, CancellationToken ct = default)
        {
            ExecutedCorrections.Add(request);
            Row.TeacherId = request.ProposedTeacherId;
            Row.TeacherName = request.ProposedTeacherName;
            Row.TeacherResolution = GradeTeacherCorrection.ResolvedResolution;
            return Task.CompletedTask;
        }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage { Rows = [Row], Total = 1 });

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([Row]);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([Row]);

        public Task<int> CountAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(1);
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GradeRecord>>([]);
        public Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default) => Task.FromResult<GradeRecord?>(Row);
        public Task SaveAsync(GradeRecord record, string? actorUserId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actorUserId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(IReadOnlyList<GradeRecord> records, string? actorUserId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actorUserId, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ResolveTeacherAsync(ResolveGradeTeacherRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ReassignGradeTeacherResult> ReassignTeacherAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Messages : IMessageService
    {
        public ConfirmRequest? LastRequest { get; private set; }
        public ConfirmResult Answer { get; set; } = new(true, "Verified administrative correction", false);
        public Action? DuringDialog { get; set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            DuringDialog?.Invoke();
            return Task.FromResult(Answer);
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class Harness : IDisposable
    {
        public Harness(string year = HistoricalYear, string role = Roles.Directeur)
        {
            Clock = new FixedClock();
            Actor = new Session(year, role);
            Store = new FakeTeacherCorrectionStore(year);
            Messages = new Messages();
            var guard = new AcademicWriteGuard(Actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
            var service = new GradeService(Store, Actor, guard, null, Clock, Store);
            Vm = new GradesSheetsViewModel(
                service,
                new RecordingErrorSink(),
                guard,
                messages: Messages,
                correctionSession: Actor,
                corrections: new CorrectionExecution(Actor, Clock),
                clock: Clock);
            Vm.Filter.SchoolYear = year;
            Vm.Filter.CycleCode = Cycle;
            Vm.Filter.ClassName = "A";
            Vm.Filter.Subject = "Math";
            Vm.Filter.Semester = "1";
            Vm.Filter.CycleCode = Cycle;
        }

        public FixedClock Clock { get; }
        public Session Actor { get; }
        public FakeTeacherCorrectionStore Store { get; }
        public Messages Messages { get; }
        public GradesSheetsViewModel Vm { get; }

        public async Task InitializeAndSelectRowAsync()
        {
            await Assert.IsAssignableFrom<IAsyncRelayCommand>(Vm.LoadCommand).ExecuteAsync(null);
            Vm.SelectedRow = Vm.Rows.First();
        }

        public void Dispose() => Vm.Dispose();
    }

    [Fact]
    public async Task CanCorrectTeacherRequiresManagerAndHistoricalYearAndSelectedRow()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();

        Assert.True(harness.Vm.CanCorrectTeacher);

        // Deselecting row disables
        harness.Vm.SelectedRow = null;
        Assert.False(harness.Vm.CanCorrectTeacher);

        // Teacher role disables
        using var teacherHarness = new Harness(HistoricalYear, Roles.Censeur);
        await teacherHarness.InitializeAndSelectRowAsync();
        Assert.False(teacherHarness.Vm.CanCorrectTeacher);

        // Current year disables
        using var currentYearHarness = new Harness(CurrentYear, Roles.Directeur);
        await currentYearHarness.InitializeAndSelectRowAsync();
        Assert.False(currentYearHarness.Vm.CanCorrectTeacher);
    }

    [Fact]
    public async Task BeginTeacherCorrectionLoadsEligibleTeachersAndOpensEditor()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();

        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);

        Assert.NotNull(harness.Vm.TeacherCorrectionEditor);
        Assert.Equal(1, harness.Vm.TeacherCorrectionEditor.GradeId);
        Assert.Equal("Student Full Name", harness.Vm.TeacherCorrectionEditor.StudentName);
        Assert.Equal(2, harness.Vm.TeacherCorrectionEditor.AvailableTeachers.Count);

        // Warning text is populated
        Assert.Contains("لا يغير النقطة العددية", harness.Vm.TeacherCorrectionEditor.WarningNotice);
    }

    [Fact]
    public async Task ConfirmingWithReasonExecutesCorrectionAndReloads()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();
        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);

        var editor = harness.Vm.TeacherCorrectionEditor!;
        // Select target teacher
        editor.SelectedTeacher = editor.AvailableTeachers.First(t => t.TeacherId == 2);
        Assert.True(editor.HasSelectedTeacher);

        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Single(harness.Store.ExecutedCorrections);
        var req = harness.Store.ExecutedCorrections[0];
        Assert.Equal(2, req.ProposedTeacherId);
        Assert.Equal("Prof. Alami", req.ProposedTeacherName);
        Assert.Equal("Verified administrative correction", req.Reason);

        Assert.Contains("تم تصحيح هوية الأستاذ", harness.Vm.StatusMessage);
    }

    [Fact]
    public async Task BlankReasonOrCancellationAbortsWithoutWrite()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();
        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);

        var editor = harness.Vm.TeacherCorrectionEditor!;
        editor.SelectedTeacher = editor.AvailableTeachers.First(t => t.TeacherId == 2);

        // User cancelled dialog
        harness.Messages.Answer = new(false, null, false);
        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(harness.Store.ExecutedCorrections);
        Assert.Null(harness.Vm.TeacherCorrectionEditor);

        // Blank reason
        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);
        editor = harness.Vm.TeacherCorrectionEditor!;
        editor.SelectedTeacher = editor.AvailableTeachers.First(t => t.TeacherId == 2);
        harness.Messages.Answer = new(true, "   ", false);
        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(harness.Store.ExecutedCorrections);
        Assert.Equal("سبب التصحيح مطلوب.", harness.Vm.StatusMessage);
    }

    [Fact]
    public async Task ContextDriftDuringConfirmationModalAbortsCorrection()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();
        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);

        var editor = harness.Vm.TeacherCorrectionEditor!;
        editor.SelectedTeacher = editor.AvailableTeachers.First(t => t.TeacherId == 2);

        // Session stamp changes while modal is open
        harness.Messages.DuringDialog = () =>
        {
            harness.Actor.CorrectionStamp = new(1, 2, HistoricalYear);
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(harness.Store.ExecutedCorrections);
        Assert.Contains("تغير سياق التصحيح", harness.Vm.StatusMessage);
    }

    [Fact]
    public async Task ProposalDriftDuringConfirmationModalAbortsCorrection()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();
        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);

        var editor = harness.Vm.TeacherCorrectionEditor!;
        editor.SelectedTeacher = editor.AvailableTeachers.First(t => t.TeacherId == 2);

        // Same teacher id but mutated eligibility metadata while the modal is open.
        harness.Messages.DuringDialog = () =>
        {
            editor.SelectedTeacher = new EligibleTeacherOption(
                2, "Prof. Renamed", "Math", HistoricalYear, Cycle, 999);
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(harness.Store.ExecutedCorrections);
        Assert.Contains("تغير سياق التصحيح", harness.Vm.StatusMessage);
    }

    [Fact]
    public async Task LogoutDuringConfirmationModalAbortsCorrection()
    {
        using var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();
        await harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null);

        var editor = harness.Vm.TeacherCorrectionEditor!;
        editor.SelectedTeacher = editor.AvailableTeachers.First(t => t.TeacherId == 2);

        harness.Messages.DuringDialog = () =>
        {
            harness.Actor.Current = new ActorContext(99, Cycle, new HashSet<string> { Roles.Directeur });
        };

        await editor.ConfirmCommand.ExecuteAsync(null);

        Assert.Empty(harness.Store.ExecutedCorrections);
        Assert.Contains("تغير سياق التصحيح", harness.Vm.StatusMessage);
    }

    [Fact]
    public async Task DisposalInvalidatesTeacherCorrection()
    {
        var harness = new Harness(HistoricalYear, Roles.Directeur);
        await harness.InitializeAndSelectRowAsync();
        Assert.True(harness.Vm.CanCorrectTeacher);

        harness.Dispose();
        Assert.False(harness.Vm.CanCorrectTeacher);
        Assert.Null(harness.Vm.TeacherCorrectionEditor);
    }

    [Fact]
    public void CompositionHelperRegistersStore()
    {
        var services = new ServiceCollection();
        var keySource = new TestKeySource();
        services.AddSingleton(new AmbientDbScope(new Pencil2DbContextFactory("dummy.db", () => keySource.Key, encryptionEnabled: false)));
        services.AddSingleton<IUnitOfWork, StubUnitOfWork>();
        services.AddSingleton<IActorProvider>(new Session());
        services.AddGradeTeacherCorrections();

        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<IGradeTeacherCorrectionStore>();
        Assert.IsType<EfGradeTeacherCorrectionStore>(store);
    }

    [Fact]
    public void RenderedWpfVisualTreeBindsControlsCorrectly()
    {
        WpfTestApp.Run(() =>
        {
            var harness = new Harness(HistoricalYear, Roles.Directeur);
            harness.InitializeAndSelectRowAsync().GetAwaiter().GetResult();
            harness.Vm.BeginTeacherCorrectionCommand.ExecuteAsync(null).GetAwaiter().GetResult();

            var view = new GradesSheetsView
            {
                DataContext = harness.Vm
            };

            var window = new Window
            {
                Content = view,
                Width = 1000,
                Height = 700
            };
            window.Show();

            view.Measure(new Size(1000, 700));
            view.Arrange(new Rect(0, 0, 1000, 700));

            // Find teacher correction button
            var teacherCorrectionBtn = FindVisualChildByName<Button>(view, "تصحيح هوية الأستاذ لنقطة تاريخية بعد التأكيد");
            Assert.NotNull(teacherCorrectionBtn);
            Assert.True(teacherCorrectionBtn.IsEnabled);

            // Find ComboBox for selecting target teacher
            var combo = FindVisualChildByName<ComboBox>(view, "اختيار الأستاذ البديل");
            Assert.NotNull(combo);
            Assert.Equal(2, combo.Items.Count);

            // Find confirm button
            var confirmBtn = FindVisualChildByName<Button>(view, "تأكيد تصحيح هوية الأستاذ");
            Assert.NotNull(confirmBtn);

            window.Close();
        });
    }

    private static T? FindVisualChildByName<T>(DependencyObject parent, string automationName) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed && AutomationProperties.GetName(child) == automationName)
            {
                return typed;
            }

            var result = FindVisualChildByName<T>(child, automationName);
            if (result is not null)
            {
                return result;
            }
        }
        return null;
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> action, CancellationToken ct = default) =>
            action(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct = default) =>
            action(ct);
    }

    private sealed class TestKeySource
    {
        public byte[] Key { get; } = new byte[32];
    }
}
