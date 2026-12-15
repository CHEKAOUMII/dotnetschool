using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableFrozenOutputSnapshotTests
{
    private const string SchoolYear = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;

    [Theory]
    [InlineData(TimetableTab.Teachers, TimetableOutputKind.Teacher, "T1")]
    [InlineData(TimetableTab.Students, TimetableOutputKind.Class, "C1")]
    [InlineData(TimetableTab.Rooms, TimetableOutputKind.Room, "R1")]
    public async Task PrintAndPdfReceiveIdenticalRowsDocumentSchoolYearAndSummariesAcrossAllFourSelections(
        TimetableTab tab,
        TimetableOutputKind kind,
        string resource)
    {
        var harness = new OutputHarness();
        using TimetableViewModel viewModel = harness.CreateTimetableViewModel();
        await viewModel.ActivateAsync();
        SelectResource(viewModel, tab, resource);

        await ExecuteAsync(viewModel.PrintCommand);
        await ExecuteAsync(viewModel.PdfPreviewCommand);

        TimetablePdfSnapshot print = Assert.Single(harness.Printer.Snapshots);
        TimetablePdfSnapshot pdf = ExtractSnapshot(Assert.Single(harness.Documents.Requests));
        AssertFrozenParity(print, pdf, kind);
        Assert.NotNull(print.ResourceHeading);
        Assert.NotEmpty(print.Context);

        switch (kind)
        {
            case TimetableOutputKind.Teacher:
                Assert.NotEmpty(print.TeacherAssignedClasses);
                break;
            case TimetableOutputKind.Class:
                Assert.NotEmpty(print.ClassAssignments);
                break;
            case TimetableOutputKind.Room:
                Assert.NotEmpty(print.RoomBookings);
                break;
            default:
                throw new InvalidOperationException($"Unexpected output kind {kind}.");
        }

        Assert.Empty(harness.Errors.Reported);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task RemoteRoomPrintAndPdfUseTheSameScopedSnapshot()
    {
        var harness = new OutputHarness();
        var source = new RoomReadSource();
        using var viewModel = new TimetableViewModel(
            new TestWorkspaceSession(harness.Workspace), harness.Context, harness.Context, harness.Errors,
            output: harness.Output, documentOutput: harness.Documents, identityStore: harness.IdentityStore, remoteSource: source);
        viewModel.SetNavigationParameter("rooms");
        await viewModel.ActivateAsync();

        Assert.Null(viewModel.Workspace);
        Assert.Equal("Lab 1", viewModel.SelectedRoom);
        Assert.True(viewModel.PrintCommand.CanExecute(null));
        Assert.True(viewModel.PdfPreviewCommand.CanExecute(null));
        await ExecuteAsync(viewModel.PrintCommand);
        await ExecuteAsync(viewModel.PdfPreviewCommand);

        TimetablePdfSnapshot print = Assert.Single(harness.Printer.Snapshots);
        TimetablePdfSnapshot pdf = ExtractSnapshot(Assert.Single(harness.Documents.Requests));
        AssertFrozenParity(print, pdf, TimetableOutputKind.Room);
        Assert.Single(print.RoomBookings);
        Assert.Equal(1, source.RequestCount);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task PrintAndPdfReceiveIdenticalRedistributionRowsDocumentSchoolYearAndSummaries()
    {
        var harness = new OutputHarness();
        using TimetableRedistributionViewModel viewModel = harness.CreateRedistributionViewModel();
        await viewModel.ActivateAsync();
        viewModel.PagedRows.First(row => row.ClassName == "C2").SelectedTargetTeacher = harness.Candidates[0];

        await viewModel.PrintCommand.ExecuteAsync(null);
        await viewModel.PdfPreviewCommand.ExecuteAsync(null);

        TimetablePdfSnapshot print = Assert.Single(harness.Printer.Snapshots);
        TimetablePdfSnapshot pdf = ExtractSnapshot(Assert.Single(harness.Documents.Requests));
        AssertFrozenParity(print, pdf, TimetableOutputKind.Redistribution);
        Assert.Equal("إعادة توزيع أقسام المادة", print.ResourceHeading);
        Assert.NotEmpty(print.RedistributionRows);
        Assert.Empty(print.Activities);
        Assert.Empty(harness.Errors.Reported);
        Assert.False(viewModel.IsBusy);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task MutatingDraftDocumentActiveSelectionAndFiltersDuringBrandingAwaitDoesNotTearPrintOrPdf(
        bool redistribution,
        bool pdf)
    {
        var identity = new DelayedIdentityStore();
        var harness = new OutputHarness(identity);

        if (redistribution)
        {
            using TimetableRedistributionViewModel viewModel = harness.CreateRedistributionViewModel();
            await viewModel.ActivateAsync();
            viewModel.SearchText = "C2";
            TimetableRedistributionRowItemViewModel capturedRow = Assert.Single(viewModel.PagedRows);
            capturedRow.SelectedTargetTeacher = harness.Candidates[0];
            string expectedContext =
                $"المستوى: {viewModel.SelectedLevel} — المادة: {viewModel.SelectedSubject} — الأستاذ: {viewModel.SelectedTeacher} — البحث: C2";

            ICommand command = pdf ? viewModel.PdfPreviewCommand : viewModel.PrintCommand;
            Task operation = ExecuteAsync(command);
            await identity.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(viewModel.IsBusy);

            capturedRow.SelectedTargetTeacher = harness.Candidates[1];
            viewModel.SelectedLevel = "different-level";
            viewModel.SelectedSubject = "different-subject";
            viewModel.SelectedTeacher = "different-teacher";
            viewModel.SearchText = "C3";
            Assert.True(harness.Workspace.DeleteLesson(
                harness.Workspace.DraftDocument.Activities.Single(activity => activity.Id == "a2")).Success);

            identity.Complete();
            await operation;

            TimetablePdfSnapshot snapshot = pdf
                ? ExtractSnapshot(Assert.Single(harness.Documents.Requests))
                : Assert.Single(harness.Printer.Snapshots);
            TimetablePdfRedistributionRow row = Assert.Single(snapshot.RedistributionRows);
            Assert.Equal("C2", row.FormattedGroup);
            Assert.Equal(harness.Candidates[0].DisplayName, row.TargetTeacher);
            Assert.Equal("إعادة توزيع أقسام المادة", snapshot.ResourceHeading);
            Assert.Equal(expectedContext, snapshot.Context);
            Assert.False(snapshot.HasUnsavedChanges);
            Assert.True(harness.Workspace.IsDirty);
            Assert.False(viewModel.IsBusy);
            Assert.Empty(harness.Errors.Reported);
            AssertFrozenBranding(snapshot);
            return;
        }

        using TimetableViewModel page = harness.CreateTimetableViewModel();
        await page.ActivateAsync();
        page.TeacherSearchText = "Alice";
        page.TeacherSubjectFilter = "Math";
        page.StudentLevelFilter = "جميع المستويات";
        page.SelectedTeacher = Assert.Single(page.TeacherOptions, item => item.Key == "T1");
        page.ActiveTab = TimetableTab.Teachers;
        const string expectedTeacherContext =
            "بحث الأساتذة: Alice — المادة: Math — المستوى: جميع المستويات";

        ICommand outputCommand = pdf ? page.PdfPreviewCommand : page.PrintCommand;
        Task outputOperation = ExecuteAsync(outputCommand);
        await identity.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(page.IsBusy);

        Assert.True(harness.Workspace.DeleteLesson(
            harness.Workspace.DraftDocument.Activities.Single(activity => activity.Id == "a1")).Success);
        page.TeacherSearchText = "Bob";
        page.TeacherSubjectFilter = "Language";
        page.SelectedTeacher = Assert.Single(page.TeacherOptions, item => item.Key == "T2");
        page.StudentLevelFilter = "different-level";
        page.ActiveTab = TimetableTab.Rooms;
        page.SelectedRoom = "R2";
        page.SelectedClass = "C3";

        identity.Complete();
        await outputOperation;

        TimetablePdfSnapshot captured = pdf
            ? ExtractSnapshot(Assert.Single(harness.Documents.Requests))
            : Assert.Single(harness.Printer.Snapshots);
        string[] expectedActivityIds = ["a1", "a2"];
        Assert.Equal(expectedActivityIds, captured.Activities.Select(activity => activity.Id).OrderBy(id => id).ToArray());
        Assert.Equal("Alice", captured.ResourceHeading);
        Assert.Equal(expectedTeacherContext, captured.Context);
        Assert.Equal(TimetableOutputKind.Teacher, captured.Kind);
        Assert.False(captured.HasUnsavedChanges);
        Assert.True(harness.Workspace.IsDirty);
        Assert.False(page.IsBusy);
        Assert.Empty(harness.Errors.Reported);
        AssertFrozenBranding(captured);
    }

    [Fact]
    public async Task PreviewAdmissionClosingEmitsNormalizedWarningToastAndInlineStatus()
    {
        var harness = new OutputHarness(admission: PreviewAdmission.Closing);

        using TimetableViewModel timetable = harness.CreateTimetableViewModel();
        await timetable.ActivateAsync();
        SelectResource(timetable, TimetableTab.Teachers, "T1");

        await ExecuteAsync(timetable.PdfPreviewCommand);

        Assert.Equal(DocumentPreviewFeedback.ClosingMessage, timetable.StatusMessage);
        var timetableToast = Assert.Single(harness.Messages.Toasts);
        Assert.Equal((DocumentPreviewFeedback.ClosingMessage, MessageSeverity.Warning), timetableToast);
        Assert.False(timetable.IsBusy);
        Assert.Empty(harness.Errors.Reported);

        harness.Messages.Toasts.Clear();
        harness.Documents.Requests.Clear();
        using TimetableRedistributionViewModel redistribution = harness.CreateRedistributionViewModel(useOutput: false);
        await redistribution.ActivateAsync();

        await redistribution.PdfPreviewCommand.ExecuteAsync(null);

        Assert.Equal(DocumentPreviewFeedback.ClosingMessage, redistribution.ValidationSummary);
        var redistributionToast = Assert.Single(harness.Messages.Toasts);
        Assert.Equal((DocumentPreviewFeedback.ClosingMessage, MessageSeverity.Warning), redistributionToast);
        Assert.False(redistribution.IsBusy);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task PrintPathRemainsDecoupledFromDocumentOutputServiceAdmission()
    {
        var harness = new OutputHarness();
        harness.Documents.ThrowOnOpen = true;

        using TimetableViewModel timetable = harness.CreateTimetableViewModel();
        await timetable.ActivateAsync();
        SelectResource(timetable, TimetableTab.Rooms, "R1");

        await ExecuteAsync(timetable.PrintCommand);

        using TimetableRedistributionViewModel redistribution = harness.CreateRedistributionViewModel();
        await redistribution.ActivateAsync();

        await redistribution.PrintCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Printer.Snapshots.Count);
        Assert.Equal(0, harness.Documents.OpenCalls);
        Assert.Empty(harness.Documents.Requests);
        Assert.Empty(harness.Errors.Reported);
        Assert.False(timetable.IsBusy);
        Assert.False(redistribution.IsBusy);
    }

    [Fact]
    public async Task PdfSizeIncludesTitleAndStatusBeforeBrandingWithoutLimitingPrint()
    {
        var identity = new DelayedIdentityStore();
        identity.Complete();
        var harness = new OutputHarness(identity);
        var request = new TimetablePrintRequest(
            SchoolYear, Cycle, false, TimetableOutputKind.Room, "R1", new TimetableDocument(), []);
        var shortDocument = new TimetablePdfDocument(
            TimetablePdfSnapshot.Capture(request, DateTimeOffset.UnixEpoch, "x"));
        int singleCharacterSize = shortDocument.InputSize.TextCharacters;
        string context = new('x', DocumentOutputService.MaxInputCharacters - singleCharacterSize + 2);
        TimetablePdfSnapshot Capture() => TimetablePdfSnapshot.Capture(request, DateTimeOffset.UnixEpoch, context);

        await Assert.ThrowsAsync<DocumentOutputLimitException>(
            () => harness.Output.PreviewPdfAsync(Capture, harness.Documents));
        Assert.False(identity.Requested.Task.IsCompleted);
        Assert.Empty(harness.Documents.Requests);

        Assert.True(await harness.Output.PrintPreparedAsync(Capture));
        Assert.True(identity.Requested.Task.IsCompleted);
        Assert.Equal(context, Assert.Single(harness.Printer.Snapshots).Context);
    }

    [Fact]
    public async Task ReassignedUnsavedTeacherUsesSafeDisplayNameAcrossHeadingAndSummariesWithoutDocumentClone()
    {
        var identity = new DelayedIdentityStore();
        identity.Complete();
        var harness = new OutputHarness(identity);
        var originalActivity = Assert.Single(
            harness.Workspace.DraftDocument.Activities,
            activity => activity.Id == "a1");
        var reassignedTeacher = new TeacherIdentity("dbteacher:99", 99, "الأستاذ المعاد إسناده", "الأستاذ المعاد إسناده");
        TimetableActivity updated = originalActivity.WithTeacher("dbteacher:99", reassignedTeacher);
        TimetableApplyResult applyResult = harness.Workspace.EditLesson(originalActivity, updated);
        Assert.True(applyResult.Success);
        Assert.False(harness.Workspace.DraftDocument.TeacherMetaByKey.ContainsKey("dbteacher:99"));

        foreach (TimetableOutputKind kind in new[] { TimetableOutputKind.Teacher, TimetableOutputKind.Class, TimetableOutputKind.Room })
        {
            string label = kind switch
            {
                TimetableOutputKind.Teacher => "dbteacher:99",
                TimetableOutputKind.Class => "C1",
                TimetableOutputKind.Room => "R1",
                _ => throw new ArgumentOutOfRangeException(),
            };
            TimetablePdfSnapshot capture() => TimetablePdfSnapshot.Capture(
                new TimetablePrintRequest(
                    SchoolYear,
                    Cycle,
                    harness.Workspace.IsDirty,
                    kind,
                    label,
                    harness.Workspace.DraftDocument,
                    []),
                DateTimeOffset.UnixEpoch);

            await harness.Output.PreviewPdfAsync(capture, harness.Documents);
        }

        Assert.Equal(3, harness.Documents.Requests.Count);
        var teacherSnapshot = ((TimetablePdfDocument)harness.Documents.Requests[0].Document).Snapshot;
        Assert.Equal("الأستاذ المعاد إسناده", teacherSnapshot.ResourceHeading);

        var classSnapshot = ((TimetablePdfDocument)harness.Documents.Requests[1].Document).Snapshot;
        Assert.Contains(classSnapshot.ClassAssignments, a => a.Teacher == "الأستاذ المعاد إسناده");
        Assert.DoesNotContain(classSnapshot.ClassAssignments, a => a.Teacher.Contains("dbteacher:99", StringComparison.OrdinalIgnoreCase));

        var roomSnapshot = ((TimetablePdfDocument)harness.Documents.Requests[2].Document).Snapshot;
        Assert.Contains(roomSnapshot.RoomBookings, b => b.Teacher == "الأستاذ المعاد إسناده");
        Assert.DoesNotContain(roomSnapshot.RoomBookings, b => b.Teacher.Contains("dbteacher:99", StringComparison.OrdinalIgnoreCase));
    }

    private static void SelectResource(TimetableViewModel viewModel, TimetableTab tab, string resource)
    {
        viewModel.ActiveTab = tab;
        switch (tab)
        {
            case TimetableTab.Teachers:
                viewModel.SelectedTeacher = Assert.Single(viewModel.TeacherOptions, item => item.Key == resource);
                break;
            case TimetableTab.Students:
                Assert.Contains(resource, viewModel.ClassOptions);
                viewModel.SelectedClass = resource;
                break;
            case TimetableTab.Rooms:
                Assert.Contains(resource, viewModel.RoomOptions);
                viewModel.SelectedRoom = resource;
                break;
            default:
                throw new InvalidOperationException($"Unexpected timetable tab {tab}.");
        }
    }

    private static Task ExecuteAsync(ICommand command) =>
        Assert.IsAssignableFrom<IAsyncRelayCommand>(command).ExecuteAsync(null);

    private static TimetablePdfSnapshot ExtractSnapshot(PdfPreviewRequest request)
    {
        var document = Assert.IsType<TimetablePdfDocument>(request.Document);
        Assert.Equal(document.Snapshot.InputSize, request.InputSize);
        Assert.Equal(document.Snapshot.DocumentSchoolYear, request.Metadata.SchoolYear);
        return document.Snapshot;
    }

    private static void AssertFrozenParity(
        TimetablePdfSnapshot print,
        TimetablePdfSnapshot pdf,
        TimetableOutputKind kind)
    {
        Assert.Equal(kind, print.Kind);
        Assert.Equal(print.Kind, pdf.Kind);
        AssertActivityParity(print.Activities, pdf.Activities);
        AssertRedistributionParity(print.RedistributionRows, pdf.RedistributionRows);
        Assert.Equal(print.DocumentSchoolYear, pdf.DocumentSchoolYear);
        Assert.Equal(print.ResourceHeading, pdf.ResourceHeading);
        Assert.Equal(print.Context, pdf.Context);
        Assert.Equal(print.HasUnsavedChanges, pdf.HasUnsavedChanges);
        Assert.Equal(print.InputSize, pdf.InputSize);
        Assert.Equal(print.TotalHours, pdf.TotalHours);
        Assert.Equal(print.RoomBookingsCount, pdf.RoomBookingsCount);
        Assert.Equal(print.RoomUtilizationPercentage, pdf.RoomUtilizationPercentage);
        Assert.True(print.TeacherAssignedClasses.SequenceEqual(pdf.TeacherAssignedClasses));
        Assert.True(print.ClassAssignments.SequenceEqual(pdf.ClassAssignments));
        Assert.True(print.RoomBookings.SequenceEqual(pdf.RoomBookings));
        AssertFrozenBranding(print);
        AssertFrozenBranding(pdf);
    }

    private static void AssertActivityParity(
        IReadOnlyList<TimetablePdfActivity> expected,
        IReadOnlyList<TimetablePdfActivity> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            TimetablePdfActivity left = expected[index];
            TimetablePdfActivity right = actual[index];
            Assert.Equal(left.Id, right.Id);
            Assert.Equal(left.Teacher, right.Teacher);
            Assert.Equal(left.Subject, right.Subject);
            Assert.Equal(left.Groups, right.Groups);
            Assert.Equal(left.Room, right.Room);
            Assert.Equal(left.Day, right.Day);
            Assert.Equal(left.DayPeriod, right.DayPeriod);
            Assert.Equal(left.StartPeriodIndex, right.StartPeriodIndex);
            Assert.Equal(left.Duration, right.Duration);
            Assert.Equal(left.HasClash, right.HasClash);
            Assert.True(left.Classes.SequenceEqual(right.Classes));
            Assert.True(left.GroupLabels.SequenceEqual(right.GroupLabels));
            Assert.Equal(left.ClassSubgroups, right.ClassSubgroups);
        }
    }

    private static void AssertRedistributionParity(
        IReadOnlyList<TimetablePdfRedistributionRow> expected,
        IReadOnlyList<TimetablePdfRedistributionRow> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int index = 0; index < expected.Count; index++)
        {
            TimetablePdfRedistributionRow left = expected[index];
            TimetablePdfRedistributionRow right = actual[index];
            Assert.Equal(left.FormattedGroup, right.FormattedGroup);
            Assert.Equal(left.SubjectName, right.SubjectName);
            Assert.Equal(left.OriginalTeacherLabel, right.OriginalTeacherLabel);
            Assert.Equal(left.TargetTeacher, right.TargetTeacher);
            Assert.Equal(left.WeeklyPeriodsCount, right.WeeklyPeriodsCount);
            Assert.True(left.TimeChips.SequenceEqual(right.TimeChips));
        }
    }

    private static void AssertFrozenBranding(TimetablePdfSnapshot snapshot)
    {
        Assert.Equal(SchoolYear, snapshot.DocumentSchoolYear);
        DocumentBrandingSnapshot branding = Assert.IsType<DocumentBrandingSnapshot>(snapshot.Branding);
        Assert.Equal(SchoolYear, branding.DocumentSchoolYear);
        Assert.Equal("Frozen snapshot school", branding.SchoolName);
        Assert.False(branding.ShowSeal);
    }

    private sealed class OutputHarness
    {
        public OutputHarness(
            ISchoolIdentityStore? identityStore = null,
            PreviewAdmission admission = PreviewAdmission.Accepted)
        {
            IdentityStore = identityStore
                ?? new ImmediateIdentityStore(SchoolIdentity.Defaults with
                {
                    SchoolName = "Frozen snapshot school",
                    SchoolYear = "identity-year-must-not-leak",
                });
            Documents = new RecordingDocuments { Admission = admission };
            Output = new TimetableOutputService(
                Printer,
                Actor,
                new UnusedPicker(),
                identityStore: IdentityStore);
            var document = CreateDocument();
            Workspace = new TimetableWorkspace(Validator, SchoolYear, Cycle);
            Workspace.Initialize(document, revision: 1, generationId: "initial");
        }

        public RecordingErrorSink Errors { get; } = new();
        public RecordingMessages Messages { get; } = new();
        public RecordingPrinter Printer { get; } = new();
        public RecordingDocuments Documents { get; }
        public ISchoolIdentityStore IdentityStore { get; }
        public TimetableOutputService Output { get; }
        public TimetableWorkspace Workspace { get; }
        public TimetableValidator Validator { get; } = new();
        public TestActor Actor { get; } = new();
        public TestContextProvider Context { get; } = new();
        public RedistributionCandidateTeacher[] Candidates { get; } =
        [
            new(3, "T3", "Replacement one", "Math", false),
            new(4, "T4", "Replacement two", "Physics", false),
        ];

        public TimetableViewModel CreateTimetableViewModel(bool useOutput = true) =>
            new(
                new TestWorkspaceSession(Workspace),
                Context,
                Context,
                Errors,
                actorProvider: Actor,
                output: useOutput ? Output : null,
                documentOutput: Documents,
                identityStore: IdentityStore,
                messages: Messages);

        public TimetableRedistributionViewModel CreateRedistributionViewModel(bool useOutput = true) =>
            new(
                new TestWorkspaceSession(Workspace),
                Context,
                Context,
                new UnusedSave(),
                Validator,
                Errors,
                candidateProvider: new CandidateProvider(Candidates),
                actorProvider: Actor,
                output: useOutput ? Output : null,
                documentOutput: Documents,
                identityStore: IdentityStore,
                messages: Messages);

        private static TimetableDocument CreateDocument()
        {
            var alice = new TeacherIdentity("T1", 1, "Alice", "Alice");
            var bob = new TeacherIdentity("T2", 2, "Bob", "Bob");
            TimetableTeacherMeta[] teachers =
            [
                new()
                {
                    Key = alice.TeacherKey,
                    TeacherId = alice.TeacherId,
                    DisplayName = alice.DisplayName,
                    TeacherName = alice.TeacherName,
                    MatchStatus = "matched",
                },
                new()
                {
                    Key = bob.TeacherKey,
                    TeacherId = bob.TeacherId,
                    DisplayName = bob.DisplayName,
                    TeacherName = bob.TeacherName,
                    MatchStatus = "matched",
                },
            ];

            return new TimetableDocument
            {
                Teachers = teachers,
                TeacherMetaByKey = teachers.ToDictionary(teacher => teacher.Key, StringComparer.Ordinal),
                Classes = ["C1", "C2", "C3"],
                Activities =
                [
                    Lesson("a1", alice, "MATH", "Math", "C1", "R1",
                        TimetableDays.Monday, DayPeriod.Morning, "H1", 2),
                    Lesson("a2", alice, "PHY", "Physics", "C2", "R1",
                        TimetableDays.Wednesday, DayPeriod.Afternoon, "H2", 1),
                    Lesson("a3", bob, "MATH", "Math", "C1", "R2",
                        TimetableDays.Monday, DayPeriod.Morning, "H3", 1),
                    Lesson("a4", bob, "LANG", "Language", "C3", "R1",
                        TimetableDays.Tuesday, DayPeriod.Morning, "H1", 1),
                ],
            };
        }

        private static TimetableActivity Lesson(
            string id,
            TeacherIdentity teacher,
            string subjectCode,
            string subjectName,
            string className,
            string room,
            string day,
            DayPeriod period,
            string slot,
            int duration) =>
            new(
                id,
                teacher.TeacherKey,
                new SubjectIdentity(subjectCode, subjectName),
                className,
                RoomIdentity.Create(room),
                TimetableSpan.Create(day, period, slot, duration),
                teacher);
    }

    private sealed class RecordingPrinter : ITimetablePrintService
    {
        public List<TimetablePdfSnapshot> Snapshots { get; } = [];

        public Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default)
        {
            Snapshots.Add(snapshot);
            return Task.FromResult(true);
        }

        public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default) =>
            PrintAsync(
                TimetablePdfSnapshot.Capture(
                    request,
                    request.CapturedAt ?? TimeProvider.System.GetLocalNow()),
                ct);
    }

    private sealed class RoomReadSource : ITimetableReadSliceSource
    {
        public bool IsRemote => true;
        public bool CanReadRoomScope => true;
        public int RequestCount { get; private set; }

        public Task<TimetableReadScreenResponse> LoadScreenAsync(string schoolYear, string cycleCode, string viewKind,
            string? key, bool autoSelectDefault = false, CancellationToken ct = default)
        {
            RequestCount++;
            Assert.Equal(TimetableReadScopeKinds.Room, viewKind);
            var group = new ScopedStudentGroupDto("C1", null, "C1", "C1");
            return Task.FromResult(new TimetableReadScreenResponse(cycleCode, schoolYear, viewKind, key, "lab 1",
                true, 1, "generation", 1, 1, 1, ["Math"], [], [],
                [new ScopedTimetableActivityDto("remote-activity", "T1", 1, "Alice", "MATH", "Math", "C1",
                    [group], [group], null, "Lab 1", "Monday", 0, "morning", "H1", 1, 1, null)])
            {
                AvailableRooms = [new TimetableRoomOptionDto("lab 1", "Lab 1")],
            });
        }
    }

    private sealed class RecordingDocuments : IDocumentOutputService
    {
        public List<PdfPreviewRequest> Requests { get; } = [];
        public PreviewAdmission Admission { get; set; } = PreviewAdmission.Accepted;
        public bool ThrowOnOpen { get; set; }
        public int OpenCalls { get; private set; }

        public Task<PreviewAdmission> TryOpenPreviewAsync(
            PdfPreviewRequest request,
            CancellationToken cancellationToken = default)
        {
            OpenCalls++;
            Requests.Add(request);
            if (ThrowOnOpen)
            {
                throw new InvalidOperationException("Print must not enter document preview admission.");
            }

            return Task.FromResult(Admission);
        }

        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class ImmediateIdentityStore(SchoolIdentity identity) : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(identity);

        public Task SaveAsync(SchoolIdentity value, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class DelayedIdentityStore : ISchoolIdentityStore
    {
        private readonly TaskCompletionSource<SchoolIdentity> _identity =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Requested { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            Requested.TrySetResult();
            return _identity.Task.WaitAsync(ct);
        }

        public void Complete() =>
            _identity.TrySetResult(SchoolIdentity.Defaults with
            {
                SchoolName = "Frozen snapshot school",
                SchoolYear = "identity-year-after-await",
            });

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingMessages : IMessageService
    {
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) => Toasts.Add((message, severity));
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) => throw new NotSupportedException();
    }

    private sealed class TestActor : IActorProvider
    {
        public ActorContext Current { get; } =
            new(1, Cycle, new HashSet<string> { Roles.Directeur }, "test-actor");
    }

    private sealed class CandidateProvider(IReadOnlyList<RedistributionCandidateTeacher> candidates)
        : ICandidateTeachersProvider
    {
        public IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(
            string schoolYear,
            string cycleCode,
            TimetableDocument document) => candidates;

        public IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(
            string schoolYear,
            string cycleCode,
            TimetableDocument document,
            string subjectCode,
            string subjectName) => candidates;
    }

    private sealed class TestContextProvider : ISchoolYearProvider, ICycleProvider
    {
        public event Action<string>? ActiveYearChanged { add { } remove { } }
        Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(SchoolYear);
        Task<string?> ICycleProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(Cycle);
        Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        Task<IReadOnlyList<(string, string, bool, string)>> ICycleProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SetActiveAsync(string value, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class TestWorkspaceSession(ITimetableWorkspace workspace) : ITimetableWorkspaceSession
    {
        public ITimetableWorkspace CurrentWorkspace => workspace;
        public string CurrentSchoolYear => workspace.SchoolYear;
        public string CurrentCycleCode => workspace.CycleCode;
        public Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(string year, string cycle, CancellationToken ct) =>
            Task.FromResult(workspace);
        public ITimetableWorkspace GetOrCreateWorkspace(
            string year,
            string cycle,
            TimetableDocument baseline,
            int revision,
            string generationId,
            TimetableValidationPolicy? policy,
            OtherCycleOccupancy? otherCycles) => throw new NotSupportedException();
        public void ResetWorkspace(string? schoolYear, string? cycleCode) => throw new NotSupportedException();
        public void NotifyExternalModification(string year, string cycle) => throw new NotSupportedException();
        public Task NotifyExternalModificationAsync(string year, string cycle, CancellationToken ct) =>
            throw new NotSupportedException();
        public bool IsInternalDestination(string? pageId) => throw new NotSupportedException();
        public Task<bool> HandleExitAsync(Func<Task<WorkspaceExitChoice>> promptChoice, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<bool> HandleExitAsync(WorkspaceExitChoice choice, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class UnusedPicker : ITimetableSaveFilePicker
    {
        public string? ChooseFile(string fileName, string filter) => null;
    }

    private sealed class UnusedSave : ITimetableSaveService
    {
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct) =>
            throw new NotSupportedException();
    }
}
