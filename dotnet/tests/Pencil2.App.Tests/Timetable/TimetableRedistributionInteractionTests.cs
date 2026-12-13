using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Timetable;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableRedistributionInteractionTests
{
    [Fact]
    public async Task StudentTimetableWaitsForAnExplicitClassSelection()
    {
        using var fixture = new Fixture();
        var context = new ContextProvider();
        using var page = new TimetableViewModel(new WorkspaceSession(fixture.Workspace), context, context,
            fixture.Errors, actorProvider: new ActorProvider());
        page.SetNavigationParameter("students");

        await page.ActivateAsync();

        string section = Assert.Single(page.ClassOptions);
        Assert.False(page.HasSelectedClass);
        Assert.Empty(page.ClassGridModel.Cells);

        page.SelectedClass = section;
        Assert.True(page.HasSelectedClass);
        Assert.NotEmpty(page.ClassGridModel.Cells);

        page.SetNavigationParameter("students");
        Assert.False(page.HasSelectedClass);
        Assert.Empty(page.ClassGridModel.Cells);
    }

    [Fact]
    public async Task StudentTimetableListsWholeSectionsInNumericOrderForSelectedLevel()
    {
        using var fixture = new Fixture();
        var document = new TimetableDocument
        {
            Classes = ["1APIC-10", "1APIC-2 G1", "1APIC-2:G2", "2APIC-1"],
            Activities =
            [
                new TimetableActivity("group-lesson", "T1", new SubjectIdentity("MATH", "Math"),
                    "1APIC-2 G1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1)),
            ],
        };
        fixture.Workspace.Initialize(document, 1, "initial");
        var context = new ContextProvider();
        using var page = new TimetableViewModel(new WorkspaceSession(fixture.Workspace), context, context,
            fixture.Errors, actorProvider: new ActorProvider());
        await page.ActivateAsync();

        page.StudentLevelFilter = "1APIC";

        Assert.Equal(["1APIC-2", "1APIC-10"], page.ClassOptions);
        page.SelectedClass = page.ClassOptions[0];
        Assert.NotEmpty(page.ClassGridModel.Cells);
    }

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
        Assert.Equal(21, fixture.Output.Snapshot!.RedistributionRows.Length);
    }

    [Fact]
    public async Task FailedRedistributionSaveToastsErrorAndPopulatesValidationSummary()
    {
        var teacher = new TeacherIdentity("T1", 1, "Old teacher", "Old teacher");
        var document = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("lesson-1", "T1", new SubjectIdentity("MATH", "Math"),
                    "C1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), teacher),
            ],
        };
        var validator = new TimetableValidator();
        var workspace = new TimetableWorkspace(validator, "2026/2027", CycleCodes.Qualifiant);
        workspace.Initialize(document, 1, "initial");
        var candidates = new[] { new RedistributionCandidateTeacher(2, "T2", "New teacher", "Math", false) };
        var errors = new RecordingErrorSink();
        var messages = new RecordingMessages();
        var failingSave = new FixedSave(TimetableSaveResult.ConcurrencyConflict());
        var context = new ContextProvider();
        using var vm = new TimetableRedistributionViewModel(
            new WorkspaceSession(workspace),
            context,
            context,
            failingSave,
            validator,
            errors,
            new CandidateProvider(candidates),
            new ActorProvider(),
            messages: messages);

        await vm.ActivateAsync();
        vm.PagedRows[0].SelectedTargetTeacher = candidates[0];
        Assert.True(await vm.ApplyBatchAsync());

        bool saved = await vm.SaveChangesAsync();

        Assert.False(saved);
        Assert.True(workspace.IsDirty);
        Assert.False(string.IsNullOrWhiteSpace(vm.ValidationSummary));
        var toast = Assert.Single(messages.Toasts);
        Assert.Equal(MessageSeverity.Error, toast.Severity);
        Assert.Equal(vm.ValidationSummary, toast.Message);
    }

    [Fact]
    public async Task ReviewGradesRejectsIneligibleTargetTeacherAndPreventsSyncIntent()
    {
        using var fixture = new Fixture();
        fixture.Grades.EligibleTeacherIds.Remove(2);
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);
        row.SelectedTargetTeacher = fixture.Candidates[0];
        fixture.ViewModel.SyncGrades = true;
        fixture.ViewModel.SemesterOne = true;

        await fixture.ViewModel.ReviewGradesCommand.ExecuteAsync(null);

        GradeSyncReviewItem item = Assert.Single(fixture.ViewModel.GradeReviewItems);
        Assert.False(item.CanSync);
        Assert.False(fixture.Grades.PreviewCalled);
        Assert.True(fixture.ViewModel.CanApplyBatch);

        await fixture.ViewModel.ApplyBatchCommand.ExecuteAsync(null);

        Assert.Equal("T2", Assert.Single(fixture.Workspace.DraftDocument.Activities).TeacherKey);
        Assert.Empty(fixture.Workspace.GradeSyncIntents);
    }

    [Fact]
    public async Task RefreshDropsPendingSelectionWhenTargetTeacherLosesCycleEligibility()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);
        row.SelectedTargetTeacher = fixture.Candidates[0];
        Assert.Equal(1, fixture.ViewModel.PendingChangesCount);
        Assert.True(fixture.ViewModel.CanApplyBatch);

        fixture.CandidateSource.Replace([fixture.Candidates[1]]);
        await fixture.ViewModel.ActivateAsync();

        Assert.Equal(0, fixture.ViewModel.PendingChangesCount);
        Assert.Null(Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher);
        Assert.False(fixture.ViewModel.CanApplyBatch);
    }

    [Fact]
    public async Task RefreshPreservesAndRebindsPendingSelectionWhenTeacherIdIsStable()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher = fixture.Candidates[0];

        var rebound = new RedistributionCandidateTeacher(2, "T2-RENAMED", "Renamed teacher", "Math", false);
        fixture.CandidateSource.Replace([rebound]);
        await fixture.ViewModel.ActivateAsync();

        Assert.Equal(rebound, Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher);
        Assert.Equal(1, fixture.ViewModel.PendingChangesCount);
        Assert.True(await fixture.ViewModel.ApplyBatchAsync());
        Assert.Equal("T2-RENAMED", Assert.Single(fixture.Workspace.DraftDocument.Activities).TeacherKey);
    }

    [Fact]
    public async Task RefreshDropsPendingSelectionWhenTeacherKeyIsReboundToAnotherIdentity()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher = fixture.Candidates[0];

        fixture.CandidateSource.Replace([
            new RedistributionCandidateTeacher(20, "T2", "Different teacher", "Math", false)
        ]);
        await fixture.ViewModel.ActivateAsync();

        Assert.Equal(0, fixture.ViewModel.PendingChangesCount);
        Assert.Null(Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher);
        Assert.False(fixture.ViewModel.CanApplyBatch);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WorkspaceChangesDropPendingSelectionWhenTheAssignmentIsGoneOrAlreadyMade(bool activityRemoved)
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher = fixture.Candidates[0];
        TimetableActivity activity = Assert.Single(fixture.Workspace.DraftDocument.Activities);
        var target = new TeacherIdentity("T2", 2, "New teacher");
        TimetableChangeSet edit = activityRemoved
            ? TimetableChangeSet.DeleteLesson(activity)
            : TimetableChangeSet.EditLesson(activity, activity.WithTeacher(target.TeacherKey, target));

        Assert.True(fixture.Workspace.ApplyChangeSet(edit).Success);

        Assert.Equal(0, fixture.ViewModel.PendingChangesCount);
        Assert.False(fixture.ViewModel.CanApplyBatch);
    }

    [Fact]
    public async Task ReplacementWorkspaceDoesNotInheritAnUnappliedAssignment()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher = fixture.Candidates[0];
        var replacement = new TimetableWorkspace(new TimetableValidator(), "2026/2027", CycleCodes.Qualifiant);
        replacement.Initialize(fixture.Workspace.BaselineDocument, 2, "replacement");
        fixture.Session.CurrentWorkspace = replacement;

        Assert.False(fixture.ViewModel.CanApplyBatch);
        await fixture.ViewModel.ActivateAsync();

        Assert.Equal(0, fixture.ViewModel.PendingChangesCount);
        Assert.Null(Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher);
    }

    [Fact]
    public async Task LatestActivationKeepsItsWorkspaceWhenAnEarlierLoadCompletesLate()
    {
        var validator = new TimetableValidator();
        var save = new UnusedSave();
        var store = new DelayedTimetableStore();
        var session = new TimetableWorkspaceSession(validator, save, store);
        var context = new ContextProvider();
        using var page = new TimetableRedistributionViewModel(session, context, context, save, validator, new RecordingErrorSink());

        Task earlier = page.ActivateAsync();
        Assert.False(earlier.IsCompleted);
        context.SchoolYear = "2027/2028";
        await page.ActivateAsync();
        store.EarlierLoad.SetResult(null);
        await earlier;

        Assert.True(store.EarlierToken.IsCancellationRequested);
        Assert.Equal("2027/2028", page.SchoolYear);
        Assert.Equal("2027/2028", session.CurrentSchoolYear);
    }

    [Fact]
    public async Task ChangedTargetCancelsGradeReviewAndIgnoresTheObsoleteError()
    {
        using var fixture = new Fixture();
        var preview = new TaskCompletionSource<IReadOnlyList<GradeRecord>>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Grades.DelayedPreview = preview.Task;
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);
        row.SelectedTargetTeacher = fixture.Candidates[0];
        fixture.ViewModel.SyncGrades = true;
        fixture.ViewModel.SemesterOne = true;
        Task earlier = fixture.ViewModel.ReviewGradesCommand.ExecuteAsync(null);
        Assert.False(earlier.IsCompleted);

        row.SelectedTargetTeacher = fixture.Candidates[1];
        preview.SetException(new InvalidOperationException("Earlier grade preview failed."));
        await earlier;

        Assert.True(fixture.Grades.PreviewToken.IsCancellationRequested);
        Assert.Empty(fixture.ViewModel.GradeReviewItems);
        Assert.Empty(fixture.Errors.Reported);
        Assert.False(fixture.ViewModel.CanApplyBatch);

        fixture.Grades.DelayedPreview = null;
        await fixture.ViewModel.ReviewGradesCommand.ExecuteAsync(null);
        Assert.Equal(3, Assert.Single(fixture.ViewModel.GradeReviewItems).NewTeacherId);
    }

    [Fact]
    public async Task ConflictMarksOnlyTheRowWithTheOverlappingActivity()
    {
        using var fixture = new Fixture();
        var assigned = new TeacherIdentity("T2", 2, "Alex Senior");
        var original = new TeacherIdentity("T1", 1, "Old teacher");
        var overlapping = new RedistributionCandidateTeacher(2, "T2", "Alex Senior", "Math", false);
        var similarName = new RedistributionCandidateTeacher(3, "T3", "Alex", "Math", false);
        fixture.CandidateSource.Replace([overlapping, similarName]);
        fixture.Workspace.Initialize(new TimetableDocument
        {
            Activities =
            [
                Lesson("C1", TimetableDays.Monday, assigned),
                Lesson("C2", TimetableDays.Monday, original),
                Lesson("C3", TimetableDays.Tuesday, original),
                Lesson("C4", TimetableDays.Wednesday, original),
            ],
        }, 1, "initial");
        await fixture.ViewModel.ActivateAsync();
        var rows = fixture.ViewModel.PagedRows.ToDictionary(row => row.ClassName);

        rows["C2"].SelectedTargetTeacher = overlapping;
        rows["C3"].SelectedTargetTeacher = similarName;
        rows["C4"].SelectedTargetTeacher = overlapping;

        Assert.Equal("C2", Assert.Single(rows.Values, row => row.HasConflict).ClassName);
        Assert.True(fixture.ViewModel.HasValidationConflicts);
        Assert.NotEmpty(fixture.ViewModel.ValidationErrors);

        static TimetableActivity Lesson(string section, string day, TeacherIdentity teacher) =>
            new($"lesson-{section}", teacher.TeacherKey, new SubjectIdentity("MATH", "Math"),
                section, RoomIdentity.Create($"room-{section}"),
                TimetableSpan.Create(day, DayPeriod.Morning, "H1", 1), teacher);
    }

    [Fact]
    public async Task CrossCycleConflictDoesNotAttributeItsExternalActivityToAnotherLocalRow()
    {
        var violation = new TimetableViolation(
            TimetableViolationKind.TeacherOverlap,
            ViolationSeverity.Blocking,
            "Cross-cycle conflict",
            teacherKey: "T2",
            cycleCode: CycleCodes.Collegial,
            activityId: "lesson-1",
            conflictingActivityId: "lesson-2");
        using var fixture = new Fixture(2, new FixedValidator(new TimetableValidationResult([violation])));
        await fixture.ViewModel.ActivateAsync();
        var rows = fixture.ViewModel.PagedRows.ToDictionary(row => row.ClassName);

        rows["C1"].SelectedTargetTeacher = fixture.Candidates[0];
        rows["C2"].SelectedTargetTeacher = fixture.Candidates[1];

        Assert.True(rows["C1"].HasConflict);
        Assert.False(rows["C2"].HasConflict);
        Assert.Equal("Cross-cycle conflict", Assert.Single(fixture.ViewModel.ValidationErrors));
    }

    [Fact]
    public async Task UnattributedBlockingViolationRemainsPageLevelWithoutFlaggingRows()
    {
        var violation = new TimetableViolation(
            TimetableViolationKind.TeacherOverlap,
            ViolationSeverity.Blocking,
            "Unattributed conflict",
            teacherKey: "external-teacher");
        using var fixture = new Fixture(validator: new FixedValidator(new TimetableValidationResult([violation])));
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);

        row.SelectedTargetTeacher = fixture.Candidates[0];

        Assert.False(row.HasConflict);
        Assert.Equal("راجع تعارضات التوزيع", row.ValidationMessage);
        Assert.Equal("Unattributed conflict", Assert.Single(fixture.ViewModel.ValidationErrors));
    }

    [Fact]
    public async Task StrictGapOnSharedTargetShowsBatchStatusUntilSelectionIsCleared()
    {
        var firstTeacher = new TeacherIdentity("T1", 1, "Old teacher", "Old teacher");
        var secondTeacher = new TeacherIdentity("T4", 4, "Second teacher", "Second teacher");
        using var fixture = new Fixture();
        fixture.Workspace.Initialize(new TimetableDocument
        {
            Activities =
            [
                MondayLesson("lesson-c1", "C1", "H1", firstTeacher),
                MondayLesson("lesson-c2", "C2", "H3", secondTeacher),
            ],
        }, 2, "strict", new TimetableValidationPolicy(internalGapSeverity: ViolationSeverity.Blocking));
        await fixture.ViewModel.ActivateAsync();
        var rows = fixture.ViewModel.PagedRows.ToDictionary(row => row.ClassName);
        var target = fixture.Candidates[0];

        rows["C1"].SelectedTargetTeacher = target;
        Assert.Equal("صالح", rows["C1"].ValidationMessage);

        rows["C2"].SelectedTargetTeacher = target;

        Assert.True(fixture.ViewModel.HasValidationConflicts);
        string gap = Assert.Single(fixture.ViewModel.ValidationErrors);
        Assert.Contains("New teacher", gap);
        Assert.Contains("H2", gap);
        Assert.False(rows["C1"].HasConflict);
        Assert.False(rows["C2"].HasConflict);
        Assert.Equal("راجع تعارضات التوزيع", rows["C1"].ValidationMessage);
        Assert.Equal("راجع تعارضات التوزيع", rows["C2"].ValidationMessage);

        Assert.False(await fixture.ViewModel.ApplyBatchAsync());
        Assert.False(fixture.Workspace.IsDirty);
        Assert.Equal("T1", fixture.Workspace.DraftDocument.Activities.Single(a => a.Id == "lesson-c1").TeacherKey);
        Assert.Equal("T4", fixture.Workspace.DraftDocument.Activities.Single(a => a.Id == "lesson-c2").TeacherKey);

        rows["C2"].SelectedTargetTeacher = null;

        Assert.Equal("صالح", rows["C1"].ValidationMessage);
        Assert.Null(rows["C2"].ValidationMessage);
        Assert.False(fixture.ViewModel.HasValidationConflicts);
        Assert.Empty(fixture.ViewModel.ValidationErrors);
    }

    [Fact]
    public async Task StrictGapOnOriginalTeacherShowsBatchStatusAndPreventsApply()
    {
        var original = new TeacherIdentity("T1", 1, "Old teacher", "Old teacher");
        using var fixture = new Fixture();
        fixture.Workspace.Initialize(new TimetableDocument
        {
            Activities =
            [
                MondayLesson("lesson-c1", "C1", "H1", original),
                MondayLesson("lesson-c2", "C2", "H2", original),
                MondayLesson("lesson-c3", "C3", "H3", original),
            ],
        }, 2, "strict", new TimetableValidationPolicy(internalGapSeverity: ViolationSeverity.Blocking));
        await fixture.ViewModel.ActivateAsync();
        var rows = fixture.ViewModel.PagedRows.ToDictionary(row => row.ClassName);

        rows["C2"].SelectedTargetTeacher = fixture.Candidates[0];

        Assert.True(fixture.ViewModel.HasValidationConflicts);
        string gap = Assert.Single(fixture.ViewModel.ValidationErrors);
        Assert.Contains("Old teacher", gap);
        Assert.Contains("H2", gap);
        Assert.False(rows["C2"].HasConflict);
        Assert.Equal("راجع تعارضات التوزيع", rows["C2"].ValidationMessage);

        Assert.False(await fixture.ViewModel.ApplyBatchAsync());
        Assert.False(fixture.Workspace.IsDirty);
        Assert.Equal("T1", fixture.Workspace.DraftDocument.Activities.Single(a => a.Id == "lesson-c2").TeacherKey);
    }

    [Fact]
    public async Task PendingSpecialtyWarningTakesPrecedenceOverRejectedBatchStatus()
    {
        var violation = new TimetableViolation(
            TimetableViolationKind.TeacherOverlap,
            ViolationSeverity.Blocking,
            "Unattributed conflict",
            teacherKey: "external-teacher");
        using var fixture = new Fixture(validator: new FixedValidator(new TimetableValidationResult([violation])));
        fixture.CandidateSource.Replace([
            new RedistributionCandidateTeacher(2, "T2", "New teacher", "Physics", false)
        ]);
        await fixture.ViewModel.ActivateAsync();
        var row = Assert.Single(fixture.ViewModel.PagedRows);
        RedistributionCandidateTeacher candidate = Assert.Single(row.CandidateTeachers);

        row.SelectedTargetTeacher = candidate;

        Assert.True(fixture.ViewModel.HasValidationConflicts);
        Assert.Equal("Unattributed conflict", Assert.Single(fixture.ViewModel.ValidationErrors));
        Assert.False(row.HasConflict);
        Assert.Equal("تخصص: Physics", row.ValidationMessage);
    }

    private static TimetableActivity MondayLesson(
        string id,
        string section,
        string slot,
        TeacherIdentity teacher) =>
        new(id, teacher.TeacherKey, new SubjectIdentity("MATH", "Math"), section,
            RoomIdentity.Create($"room-{section}"),
            TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, slot, 1), teacher);

    [Fact]
    public void BatchBuilderIgnoresBaselineOnlyAndRejectsNewOrWorsenedBlockingViolations()
    {
        var originalTeacher = new TeacherIdentity("T1", 1, "Old teacher", "Old teacher");
        var document = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("lesson-1", "T1", new SubjectIdentity("MATH", "Math"),
                    "C1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), originalTeacher),
            ],
        };
        TimetableRedistributionRow row = Assert.Single(TimetableRedistributionRow.BuildRows(document));
        IReadOnlyDictionary<string, RedistributionCandidateTeacher> assignments =
            new Dictionary<string, RedistributionCandidateTeacher>
            {
                [row.RowKey] = new(2, "T2", "New teacher", "Math", false),
            };
        var baselineOnly = new TimetableViolation(
            TimetableViolationKind.TeacherOverlap,
            ViolationSeverity.Blocking,
            "Existing conflict",
            isBaseline: true);

        TimetableRedistributionBatchResult accepted = TimetableRedistributionBatchBuilder.BuildBatch(new RedistributionBatchRequest(
            document,
            [row],
            assignments,
            new FixedValidator(new TimetableValidationResult([baselineOnly])),
            document));

        Assert.True(accepted.Success);
        Assert.NotNull(accepted.ChangeSet);
        Assert.Empty(accepted.Conflicts);

        TimetableViolation[] blockingChanges =
        [
            new(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking, "New conflict"),
            new(TimetableViolationKind.TeacherOverlap, ViolationSeverity.Blocking, "Worsened conflict",
                isBaseline: true, isWorsened: true),
        ];
        foreach (TimetableViolation violation in blockingChanges)
        {
            TimetableRedistributionBatchResult rejected = TimetableRedistributionBatchBuilder.BuildBatch(new RedistributionBatchRequest(
                document,
                [row],
                assignments,
                new FixedValidator(new TimetableValidationResult([violation])),
                document));

            Assert.False(rejected.Success);
            Assert.Null(rejected.ChangeSet);
            Assert.Equal(violation.Message, Assert.Single(rejected.Conflicts));
        }
    }

    [Fact]
    public async Task WorkspaceRefreshPreservesFiltersUsingTheUpdatedOptionSpelling()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();
        fixture.ViewModel.SelectedSubject = "Math";
        fixture.ViewModel.SelectedTeacher = "Old teacher";
        TimetableActivity original = Assert.Single(fixture.Workspace.DraftDocument.Activities);
        var teacher = new TeacherIdentity("T1", 1, "OLD TEACHER", "OLD TEACHER");
        var renamed = new TimetableActivity(original.Id, original.TeacherKey,
            new SubjectIdentity("MATH", "MATH"), original.StudentsLabel, original.Room, original.Span, teacher);

        Assert.True(fixture.Workspace.EditLesson(original, renamed).Success);

        Assert.Equal("MATH", fixture.ViewModel.SelectedSubject);
        Assert.Equal("OLD TEACHER", fixture.ViewModel.SelectedTeacher);
        Assert.Single(fixture.ViewModel.PagedRows);
    }

    [Fact]
    public async Task TeacherFilterOptionsNarrowToSelectedSubjectAndLevelAndResetIncompatibleSelection()
    {
        var mathTeacher = new TeacherIdentity("T-MATH", 10, "أستاذ الرياضيات", "أستاذ الرياضيات");
        var socialTeacher1 = new TeacherIdentity("T-SOC1", 11, "بركة ابتسام", "بركة ابتسام");
        var socialTeacher2 = new TeacherIdentity("T-SOC2", 12, "عبد المجيد بوكرين", "عبد المجيد بوكرين");
        var document = new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("l1", "T-MATH", new SubjectIdentity("MATH", "الرياضيات"),
                    "TCSF-1", RoomIdentity.Create("R1"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), mathTeacher),
                new TimetableActivity("l2", "T-SOC1", new SubjectIdentity("SOCIAL", "الاجتماعيات"),
                    "TCSF-1", RoomIdentity.Create("R2"),
                    TimetableSpan.Create(TimetableDays.Tuesday, DayPeriod.Morning, "H1", 1), socialTeacher1),
                new TimetableActivity("l3", "T-SOC2", new SubjectIdentity("SOCIAL", "الاجتماعيات"),
                    "1BACSE-1", RoomIdentity.Create("R3"),
                    TimetableSpan.Create(TimetableDays.Wednesday, DayPeriod.Morning, "H1", 1), socialTeacher2),
            ],
        };

        var validator = new TimetableValidator();
        var workspace = new TimetableWorkspace(validator, "2026/2027", CycleCodes.Qualifiant);
        workspace.Initialize(document, 1, "initial");
        var context = new ContextProvider();
        using var vm = new TimetableRedistributionViewModel(
            new WorkspaceSession(workspace),
            context,
            context,
            new UnusedSave(),
            validator,
            new RecordingErrorSink(),
            new CandidateProvider([]),
            new ActorProvider());

        await vm.ActivateAsync();

        // 1. All teachers initially available.
        Assert.Equal(4, vm.TeacherOptions.Count);
        Assert.Contains("أستاذ الرياضيات", vm.TeacherOptions);
        Assert.Contains("بركة ابتسام", vm.TeacherOptions);
        Assert.Contains("عبد المجيد بوكرين", vm.TeacherOptions);

        // 2. Selecting الاجتماعيات narrows TeacherOptions to only Social Studies teachers.
        vm.SelectedSubject = "الاجتماعيات";
        Assert.Equal(["كل الأساتذة", "بركة ابتسام", "عبد المجيد بوكرين"], vm.TeacherOptions);
        Assert.DoesNotContain("أستاذ الرياضيات", vm.TeacherOptions);

        // 3. Selecting a matching teacher filters the rows.
        vm.SelectedTeacher = "بركة ابتسام";
        TimetableRedistributionRowItemViewModel filteredRow = Assert.Single(vm.PagedRows);
        Assert.Equal("TCSF-1", filteredRow.ClassName);

        // 4. Switching subject to الرياضيات updates TeacherOptions and resets incompatible SelectedTeacher.
        vm.SelectedSubject = "الرياضيات";
        Assert.Equal(["كل الأساتذة", "أستاذ الرياضيات"], vm.TeacherOptions);
        Assert.Equal("كل الأساتذة", vm.SelectedTeacher);
        Assert.Equal("الرياضيات", Assert.Single(vm.PagedRows).SubjectName);

        // 5. Clearing subject filter restores all teachers.
        vm.SelectedSubject = "كل المواد";
        Assert.Equal(4, vm.TeacherOptions.Count);

        // 6. Selecting a specific level narrows both SubjectOptions and TeacherOptions to that level.
        string bacLevel = Assert.Single(vm.LevelOptions, l => l != "كل المستويات" && l != Assert.Single(vm.LevelOptions, x => x.Contains("جذع", StringComparison.Ordinal) || x.StartsWith("TC", StringComparison.OrdinalIgnoreCase)));
        vm.SelectedLevel = bacLevel;
        Assert.Equal(["كل المواد", "الاجتماعيات"], vm.SubjectOptions);
        Assert.Equal(["كل الأساتذة", "عبد المجيد بوكرين"], vm.TeacherOptions);
        Assert.Equal("1BACSE-1", Assert.Single(vm.PagedRows).ClassName);
    }

    [Fact]
    public async Task RedistributionViewModelCachesValidationErrorsAndOverridesPageDirtyAndCancellation()
    {
        using var fixture = new Fixture();
        await fixture.ViewModel.ActivateAsync();

        Assert.Same(fixture.ViewModel.ValidationErrors, fixture.ViewModel.ValidationErrors);

        TimetableRedistributionRowItemViewModel row = Assert.Single(fixture.ViewModel.PagedRows);
        row.SelectedTargetTeacher = fixture.Candidates[0];
        Assert.True(await fixture.ViewModel.ApplyBatchAsync());

        PageViewModel asPage = fixture.ViewModel;
        Assert.True(fixture.ViewModel.IsDirty);
        Assert.True(asPage.IsDirty);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.ViewModel.ApplyBatchAsync(cts.Token));
    }

    [Fact]
    public async Task SaveChangesReturnsFalseWithoutWriteAccessOrWorkspaceAndCancelInvalidatesGradeReview()
    {
        var context = new ContextProvider();
        var validator = new TimetableValidator();
        using var noWorkspaceVm = new TimetableRedistributionViewModel(
            new TimetableWorkspaceSession(validator, new UnusedSave(), new DelayedTimetableStore()),
            context, context, new UnusedSave(), validator, new RecordingErrorSink());

        Assert.False(await noWorkspaceVm.SaveChangesAsync());

        using var fixture = new Fixture();
        var viewerActor = new ViewerActorProvider();
        using var readOnlyVm = new TimetableRedistributionViewModel(
            fixture.Session, context, context, new UnusedSave(), validator, new RecordingErrorSink(),
            fixture.CandidateSource, viewerActor);
        await readOnlyVm.ActivateAsync();
        Assert.False(await readOnlyVm.SaveChangesAsync());

        await fixture.ViewModel.ActivateAsync();
        Assert.True(await fixture.ViewModel.SaveChangesAsync());

        fixture.ViewModel.SyncGrades = true;
        fixture.ViewModel.SemesterOne = true;
        Assert.Single(fixture.ViewModel.PagedRows).SelectedTargetTeacher = fixture.Candidates[0];
        await fixture.ViewModel.ReviewGradesCommand.ExecuteAsync(null);
        Assert.NotEmpty(fixture.ViewModel.GradeReviewItems);
        Assert.True(fixture.ViewModel.CanApplyBatch);

        fixture.ViewModel.CancelChanges();
        Assert.Empty(fixture.ViewModel.GradeReviewItems);
        Assert.False(fixture.ViewModel.CanApplyBatch);
    }

    private sealed class ViewerActorProvider : IActorProvider
    {
        public ActorContext Current { get; } = new(2, CycleCodes.Qualifiant, new HashSet<string> { Roles.Specialiste });
    }

    private sealed class FixedSave(TimetableSaveResult result) : ITimetableSaveService
    {
        public Task<TimetableSaveResult> SaveAsync(TimetableSaveRequest request, CancellationToken ct) =>
            Task.FromResult(result);
    }

    private sealed class FixedValidator(TimetableValidationResult result) : ITimetableValidator
    {
        public TimetableValidationResult Validate(
            TimetableDocument candidate,
            TimetableDocument? baseline = null,
            OtherCycleOccupancy? otherCycles = null,
            TimetableValidationPolicy? policy = null) => result;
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
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
    }

    private sealed class Fixture : IDisposable
    {
        public TimetableWorkspace Workspace { get; }
        public WorkspaceSession Session { get; }
        public TimetableRedistributionViewModel ViewModel { get; }
        public RecordingErrorSink Errors { get; } = new();
        public CapturingOutput Output { get; } = new();
        public PreviewGrades Grades { get; } = new();
        public CandidateProvider CandidateSource { get; }
        public RedistributionCandidateTeacher[] Candidates { get; } =
            [new(2, "T2", "New teacher", "Math", false), new(3, "T3", "Other teacher", "Math", false)];

        public Fixture(int rows = 1, ITimetableValidator? validator = null)
        {
            var teacher = new TeacherIdentity("T1", 1, "Old teacher", "Old teacher");
            var document = new TimetableDocument
            {
                Activities = Enumerable.Range(1, rows).Select(i => new TimetableActivity($"lesson-{i}", "T1",
                    new SubjectIdentity("MATH", "Math"), $"C{i}", RoomIdentity.Create($"R{i}"),
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1), teacher)).ToArray(),
            };
            validator ??= new TimetableValidator();
            Workspace = new TimetableWorkspace(validator, "2026/2027", CycleCodes.Qualifiant);
            Workspace.Initialize(document, 1, "initial");
            var actor = new ActorProvider();
            var context = new ContextProvider();
            Grades.EligibleTeacherIds.UnionWith([2, 3]);
            CandidateSource = new CandidateProvider(Candidates);
            var review = new GradeReassignmentReviewService(Grades,
                new AcademicWriteGuard(actor, () => PermissiveSchoolYearCalendarSnapshot.Instance));
            Session = new(Workspace);
            ViewModel = new TimetableRedistributionViewModel(Session, context, context,
                new UnusedSave(), validator, Errors, CandidateSource, actor, review, Output);
        }
        public void Dispose() => ViewModel.Dispose();
    }

    private sealed class ActorProvider : IActorProvider
    {
        public ActorContext Current { get; } = new(1, CycleCodes.Qualifiant, new HashSet<string> { Roles.Directeur });
    }

    private sealed class CandidateProvider(IReadOnlyList<RedistributionCandidateTeacher> initialCandidates) : ICandidateTeachersProvider
    {
        private IReadOnlyList<RedistributionCandidateTeacher> _candidates = initialCandidates;

        public void Replace(IReadOnlyList<RedistributionCandidateTeacher> candidates) => _candidates = candidates;

        public IReadOnlyList<RedistributionCandidateTeacher> GetAllCandidateTeachers(
            string schoolYear, string cycleCode, TimetableDocument document) => _candidates;

        public IReadOnlyList<RedistributionCandidateTeacher> GetCandidateTeachers(
            string schoolYear, string cycleCode, TimetableDocument document, string subjectCode, string subjectName) =>
            _candidates;
    }

    private sealed class ContextProvider : ISchoolYearProvider, ICycleProvider
    {
        public string SchoolYear { get; set; } = "2026/2027";
        public event Action<string>? ActiveYearChanged { add { } remove { } }
        Task<string?> ISchoolYearProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(SchoolYear);
        Task<string?> ICycleProvider.GetActiveAsync(CancellationToken ct) => Task.FromResult<string?>(CycleCodes.Qualifiant);
        Task<IReadOnlyList<string>> ISchoolYearProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        Task<IReadOnlyList<(string, string, bool, string)>> ICycleProvider.ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task SetActiveAsync(string value, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class WorkspaceSession(ITimetableWorkspace workspace) : ITimetableWorkspaceSession
    {
        public ITimetableWorkspace CurrentWorkspace { get; set; } = workspace;
        public string CurrentSchoolYear => CurrentWorkspace.SchoolYear;
        public string CurrentCycleCode => CurrentWorkspace.CycleCode;
        public Task<ITimetableWorkspace> GetOrLoadWorkspaceAsync(string year, string cycle, CancellationToken ct) => Task.FromResult(CurrentWorkspace);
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

    private sealed class DelayedTimetableStore : ITimetableDataStore
    {
        public TaskCompletionSource<TimetableDataRow?> EarlierLoad { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken EarlierToken { get; private set; }

        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            if (schoolYear == "2026/2027")
            {
                EarlierToken = ct;
                return EarlierLoad.Task;
            }

            return Task.FromResult<TimetableDataRow?>(null);
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class CapturingOutput : ITimetableOutputService
    {
        public TimetablePdfSnapshot? Snapshot { get; private set; }
        public Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct)
        {
            Snapshot = snapshot;
            return Task.FromResult(true);
        }

        public Task<bool> PrintPreparedAsync(
            Func<TimetablePdfSnapshot> captureSelection,
            ISchoolIdentityStore? identityStore = null,
            CancellationToken ct = default)
        {
            Snapshot = captureSelection();
            return Task.FromResult(true);
        }

        public Task<PreviewAdmission> PreviewPdfAsync(
            Func<TimetablePdfSnapshot> captureSelection,
            IDocumentOutputService documents,
            ISchoolIdentityStore? identityStore = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct) =>
            PrintAsync(TimetablePdfSnapshot.Capture(request, TimeProvider.System.GetLocalNow()), ct);

        public Task<bool> ExportTeachersXmlAsync(ITimetableWorkspace workspace, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ExportChangesAsync(ITimetableWorkspace workspace, TimetableChangeReportFormat format, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class PreviewGrades : IGradeStore
    {
        public HashSet<int> EligibleTeacherIds { get; } = [];
        public bool PreviewCalled { get; private set; }
        public Task<IReadOnlyList<GradeRecord>>? DelayedPreview { get; set; }
        public CancellationToken PreviewToken { get; private set; }

        public Task<bool> IsTeacherEligibleForCycleAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(EligibleTeacherIds.Contains(teacherId));

        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct)
        {
            PreviewCalled = true;
            PreviewToken = ct;
            return DelayedPreview ?? Task.FromResult<IReadOnlyList<GradeRecord>>([new GradeRecord { Id = 10, TeacherId = 1 }]);
        }
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct) => throw new NotSupportedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct) => throw new NotSupportedException();
    }
}
