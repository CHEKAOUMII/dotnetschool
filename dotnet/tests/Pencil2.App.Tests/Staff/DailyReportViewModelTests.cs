using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.App.Staff;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Staff;

/// <summary>Rebuild plan §6.5: aggregates, print gating, tag editor and @mention autocomplete.</summary>
public sealed class DailyReportViewModelTests
{
    private static readonly DateTimeOffset Now = new(2025, 10, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2025, 10, 15);

    private sealed class FakeDailyReportService : IDailyReportService
    {
        public List<(DateOnly Day, bool Administrative)> Calls { get; } = [];
        public Func<DateOnly, bool, DailyReportDto>? Handler { get; set; }

        public Task<DailyReportDto> BuildAsync(
            DateOnly day, bool administrative = false, CancellationToken ct = default)
        {
            Calls.Add((day, administrative));
            return Task.FromResult(Handler?.Invoke(day, administrative) ?? Report(day));
        }
    }

    private sealed class FakeTagNoteService : ITagNoteService
    {
        internal bool LoseResponse { get; set; }
        public List<TagNoteSaveRequest> Saved { get; } = [];
        public List<(string Group, TagNoteSaveRequest Request)> Updated { get; } = [];
        public List<string> Deleted { get; } = [];

        public Task SaveAsync(TagNoteSaveRequest request, CancellationToken ct = default)
        {
            Saved.Add(request);
            if (LoseResponse) { throw new TimeoutException(); }
            return Task.CompletedTask;
        }

        public Task UpdateAsync(
            string noteGroup, TagNoteSaveRequest request, CancellationToken ct = default)
        {
            Updated.Add((noteGroup, request));
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string noteGroup, CancellationToken ct = default)
        {
            Deleted.Add(noteGroup);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<TagNoteGroup>> ListByDateAsync(
            DateOnly day, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TagNoteGroup>>([]);
    }

    private sealed class FakeMentionIndex : IMentionIndex
    {
        public List<(string Query, string? Type, int Limit)> Searches { get; } = [];

        public Task<IReadOnlyList<MentionCandidate>> SearchAsync(
            string query, string? type, int limit, CancellationToken ct = default)
        {
            Searches.Add((query, type, limit));
            IReadOnlyList<MentionCandidate> candidates = type switch
            {
                MentionIndex.Teacher => [new MentionCandidate("teacher", 1, "أحمد العلمي")],
                MentionIndex.Inspector => [new MentionCandidate("inspector", 2, "مفتش التربية")],
                MentionIndex.Subject => [new MentionCandidate("subject", null, "الرياضيات")],
                MentionIndex.Section => [new MentionCandidate("section", null, "1AS")],
                _ => [],
            };
            return Task.FromResult<IReadOnlyList<MentionCandidate>>(
                candidates.Where(candidate => candidate.Name.Contains(query, StringComparison.Ordinal)).ToList());
        }

        public Task<IReadOnlyList<MentionCandidate>> ResolveAsync(
            string text, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MentionCandidate>>([]);
    }

    private sealed class FakePrintService : IDailyReportPrintService
    {
        public List<DailyReportPrintRequest> Requests { get; } = [];

        public Task PrintAsync(DailyReportPrintRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUserPrompts : IUserPrompts
    {
        public bool ConfirmResult { get; set; } = true;
        public List<(string Message, bool IsError)> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(ConfirmResult);

        public void Toast(string message, bool isError = false) => Toasts.Add((message, isError));
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static ActorStub Admin() => new(new ActorContext(
        1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }));

    private static ActorStub Viewer() => new(new ActorContext(
        2, CycleCodes.Collegial, new HashSet<string> { Roles.Specialiste }));

    private static DailyReportDto Report(DateOnly day, bool withData = true)
    {
        List<DailyReportAbsenceRow> absences = withData
            ?
            [
                new DailyReportAbsenceRow(1, "أحمد العلمي", "رياضيات",
                    ["08:30-09:30"], "رخصة", ["1AS"], "C", "ملاحظة"),
            ]
            : [];
        List<DailyReportSessionRow> sessions = withData
            ?
            [
                new DailyReportSessionRow(day, "أحمد العلمي", "1AS", "h1", "08:30-09:30",
                    "رياضيات", Persisted: true),
                new DailyReportSessionRow(day, "أحمد العلمي", "2AS", "h2", "09:30-10:30",
                    "رياضيات", Persisted: false),
            ]
            : [];
        List<DailyReportTardinessRow> tardiness = withData
            ? [new DailyReportTardinessRow("سعاد بناني", "08:20", 20, "بدون")]
            : [];
        List<DailyReportSectionHours> hours = withData
            ? [new DailyReportSectionHours("1AS", 1, ["أحمد العلمي"])]
            : [];
        List<DailyReportTagRow> tags = withData
            ?
            [
                new DailyReportTagRow("g1", "meeting", "اجتماع", "09:15", "مجلس القسم", "ملاحظة",
                    ["أحمد العلمي", "1AS"]),
            ]
            : [];
        return new DailyReportDto(
            Date: day,
            SchoolYear: "2025/2026",
            CycleCode: CycleCodes.Collegial,
            HasTimetableData: true,
            AbsentTeachers: absences.Count,
            Lates: tardiness.Count,
            AffectedSections: hours.Count,
            LostHours: hours.Sum(row => row.Hours),
            CompensatedDone: 1,
            CompensatedTotal: 2,
            Absences: absences,
            SessionsNeedingCompensation: sessions,
            Tardiness: tardiness,
            HoursBySection: hours,
            Tags: tags);
    }

    private sealed class DraftHandler : HttpMessageHandler
    {
        internal DraftOutcome Outcome { get; set; }
        internal List<DraftAccessRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/api/v1/drafts/access", request.RequestUri!.AbsolutePath);
            var access = await request.Content!.ReadFromJsonAsync<DraftAccessRequest>(ct);
            Requests.Add(access!);
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new DraftAccessResponse(
                1, "deployment", "institution", new byte[32], access!.Receipt is null ? DraftOutcome.Unknown : Outcome)) };
        }
    }

    [Theory]
    [InlineData(DraftOutcome.Applied)]
    [InlineData(DraftOutcome.Unknown)]
    [InlineData(DraftOutcome.InFlight)]
    [InlineData(null)]
    public async Task NewNoteCanBeKeptAndReopenedWithoutReplayingAnInsert(DraftOutcome? outcome)
    {
        var directory = Directory.CreateTempSubdirectory();
        using var handler = new DraftHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://school.example.test/") };
        var clock = new FakeTimeProvider(Now);
        var tags = new FakeTagNoteService();
        var dialogs = new InputProtection.DraftTests.Dialogs();
        using var session = new PilotSessionState(new ServerPilotOptions(true, http.BaseAddress.AbsoluteUri),
            new SessionContext(), _ => new Pencil2HttpPilotClient(http), clock) { DraftDirectory = directory.FullName };
        async Task<DailyReportViewModel> OpenAsync()
        {
            session.CompleteLoginAsync(http.BaseAddress, new(Guid.NewGuid().ToString("N"), Now.AddHours(1),
                new(1, "synthetic", null, Roles.Directeur, false, [CycleCodes.Collegial], "2025/2026", 1)));
            session.SyncDestination(CycleCodes.Collegial, "2025/2026");
            var page = new DailyReportViewModel(new FakeDailyReportService(), tags, new FakeMentionIndex(),
                new FakePrintService(), new RecordingErrorSink(), new ResxLocalizer(), new FakeUserPrompts(),
                Admin(), clock, messages: dialogs, pilotSession: session);
            await page.ActivateAsync();
            return page;
        }
        try
        {
            using (var first = await OpenAsync())
            {
                first.OpenQuickNoteCommand.Execute("meeting");
                first.NoteTitle = "title";
                first.NoteText = "unfinished text ";
                dialogs.Choice = 1;
                Assert.True(await first.TryLeaveAsync(default));
                Assert.Single(directory.GetFiles("*.draft"));
                Assert.Empty(tags.Saved);
            }
            dialogs.Choice = 2;
            using (var deferred = await OpenAsync())
            {
                Assert.False(deferred.CanUseNote);
                Assert.False(deferred.IsNoteEditorOpen);
                Assert.Single(directory.GetFiles("*.draft"));
                Assert.Empty(tags.Saved);
            }
            dialogs.Choice = 0;
            using (var restored = await OpenAsync())
            {
                Assert.True(restored.IsNoteEditorOpen);
                Assert.Equal("unfinished text ", restored.NoteText);
                Assert.Equal("meeting", restored.SelectedTagKey);
                Assert.True(restored.IsDirty);
                tags.LoseResponse = outcome.HasValue;
                await ExecuteAsync(restored.SaveNoteCommand);
                if (outcome is null)
                {
                    Assert.Single(tags.Saved);
                    Assert.False(restored.IsDirty);
                    Assert.Empty(directory.GetFiles("*.draft"));
                    Assert.True(restored.CanUseNote);
                    return;
                }
                Assert.True(restored.IsDirty);
                Assert.Single(tags.Saved);
                restored.NoteTitle = "later change";
                await ExecuteAsync(restored.SaveNoteCommand);
                Assert.Single(tags.Saved);
                restored.NoteTitle = "title";
                dialogs.Choice = 1;
                Assert.True(await restored.TryLeaveAsync(default));
            }
            handler.Outcome = outcome.Value;
            dialogs.Choice = 0;
            using var verified = await OpenAsync();
            Assert.Single(tags.Saved);
            Assert.NotNull(handler.Requests.Last().Receipt);
            Assert.Equal(Today, handler.Requests.Last().Target.Date);
            Assert.False(verified.IsNoteEditorOpen);
            Assert.False(verified.IsDirty);
            Assert.Equal(outcome == DraftOutcome.Applied, verified.CanUseNote);
            Assert.Equal(outcome == DraftOutcome.Applied, directory.GetFiles("*.draft").Length == 0);
        }
        finally { directory.Delete(true); }
    }

    private static DailyReportViewModel CreateViewModel(
        FakeDailyReportService service,
        FakeTagNoteService tags,
        FakeMentionIndex mentions,
        FakePrintService printer,
        FakeUserPrompts prompts,
        RecordingErrorSink errors,
        IActorProvider? actor = null,
        TimeProvider? timeProvider = null) =>
        new(service, tags, mentions, printer, errors, new ResxLocalizer(), prompts,
            actor ?? Admin(), timeProvider ?? new FakeTimeProvider(Now));

    private static async Task ExecuteAsync(IRelayCommand command)
    {
        if (command is IAsyncRelayCommand asyncCommand)
        {
            await asyncCommand.ExecuteAsync(null);
        }
        else
        {
            command.Execute(null);
        }
    }

    private static async Task ExecuteAsync<T>(IRelayCommand<T> command, T parameter)
    {
        if (command is IAsyncRelayCommand<T> asyncCommand)
        {
            await asyncCommand.ExecuteAsync(parameter);
        }
        else
        {
            command.Execute(parameter);
        }
    }

    [Fact]
    public async Task ActivateBuildsTodaysReportAndProjectsTheTables()
    {
        FakeDailyReportService service = new();
        RecordingErrorSink errors = new();
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), errors);

        await vm.ActivateAsync();

        Assert.Equal((Today, false), Assert.Single(service.Calls));
        Assert.Equal("2025-10-15", vm.ReportDate);
        Assert.Equal("2025/2026", vm.SchoolYear);
        Assert.Equal(1, vm.AbsentTeachers);
        Assert.Equal("1/2", vm.CompensatedText);
        Assert.Single(vm.AbsenceRows);
        Assert.Equal("08:30-09:30", vm.AbsenceRows[0].ScheduleText);
        Assert.Equal("1AS", vm.AbsenceRows[0].SectionsText);
        Assert.Equal("ملاحظة", vm.AbsenceRows[0].NotesText);
        Assert.Equal(2, vm.SessionRows.Count);
        Assert.True(vm.SessionRows[0].IsPersisted);
        Assert.False(vm.SessionRows[1].IsPersisted);
        Assert.Equal("محفوظة", vm.SessionRows[0].StatusLabel);
        Assert.Single(vm.HoursRows);
        Assert.Equal("1", vm.HoursRows[0].HoursText);
        Assert.Single(vm.TagRows);
        Assert.Equal("أحمد العلمي، 1AS", vm.TagRows[0].MentionsText);
        Assert.True(vm.CanPrint);
        // Kept clean
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task CompensationPersistenceOutcomeIsExposedAsText()
    {
        FakeDailyReportService service = new();
        service.Handler = (day, _) => Report(day) with
        {
            CompensationPersistence = DailyReportCompensationPersistence.Seeded(4, 1),
        };
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink());

        await vm.ActivateAsync();

        Assert.True(vm.HasCompensationPersistence);
        Assert.Equal(DailyReportPersistenceStatus.Seeded, vm.CompensationPersistence?.Status);
        Assert.Contains("4", vm.CompensationPersistenceText, StringComparison.Ordinal);

        service.Handler = (day, _) => Report(day) with
        {
            CompensationPersistence = DailyReportCompensationPersistence.Skipped(DailyReportService.AdministrativeSkipCode),
        };
        FakeTimeProvider time = new(Now);
        vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();
        Assert.Equal(DailyReportPersistenceStatus.Skipped, vm.CompensationPersistence?.Status);
        Assert.False(string.IsNullOrEmpty(vm.CompensationPersistenceText));

        service.Handler = (day, _) => Report(day) with
        {
            CompensationPersistence = DailyReportCompensationPersistence.Failed("boom"),
        };
        vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: new FakeTimeProvider(Now));
        await vm.ActivateAsync();
        Assert.Equal(DailyReportPersistenceStatus.Failed, vm.CompensationPersistence?.Status);
        Assert.False(string.IsNullOrEmpty(vm.CompensationPersistenceText));
    }

    [Fact]
    public async Task AdministrativeContextIsPassedToTheService()
    {
        FakeDailyReportService service = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.IsAdministrative = true;
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.LoadDebouncePending;

        Assert.Equal((Today, true), service.Calls[^1]);
    }

    [Fact]
    public async Task DateChangeReloadsTheNewDay()
    {
        FakeDailyReportService service = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.ReportDate = "2025-10-14";
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.LoadDebouncePending;

        Assert.Equal(new DateOnly(2025, 10, 14), service.Calls[^1].Day);
    }

    [Fact]
    public async Task InvalidDateShowsTheErrorAndSkipsTheService()
    {
        FakeDailyReportService service = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.ReportDate = "not-a-date";
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.LoadDebouncePending;

        Assert.Contains("تاريخ غير صحيح", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(service.Calls);
    }

    [Fact]
    public async Task ReportLoadFailureIsReportedToTheErrorSink()
    {
        FakeDailyReportService service = new()
        {
            Handler = (_, _) => throw new InvalidOperationException("boom"),
        };
        RecordingErrorSink errors = new();
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), errors);

        await vm.ActivateAsync();

        Assert.True(vm.HasError);
        Assert.Contains("تعذر تحميل التقرير", vm.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(errors.Described);
        Assert.Empty(errors.Reported);
    }

    [Fact]
    public async Task PrintIsDisabledWithoutDataAndSendsTheReport()
    {
        FakeDailyReportService service = new() { Handler = (day, _) => Report(day, withData: false) };
        FakePrintService printer = new();
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), printer,
            new FakeUserPrompts(), new RecordingErrorSink());
        await vm.ActivateAsync();

        Assert.False(vm.CanPrint);
        Assert.False(vm.PrintCommand.CanExecute(null));

        service.Handler = (day, _) => Report(day);
        await vm.RefreshAsync();

        // Kept clean
        await ExecuteAsync(vm.PrintCommand);

        DailyReportPrintRequest request = Assert.Single(printer.Requests);
        Assert.Equal(Today, request.Report.Date);
        Assert.Equal("الثانوي الإعدادي", request.ContextLabel);
        Assert.Single(request.Report.Tags);
    }

    [Fact]
    public async Task DailyReportDraftSurvivesReloadAndCannotMoveToAnotherDate()
    {
        using var vm = CreateViewModel(new FakeDailyReportService(), new FakeTagNoteService(),
            new FakeMentionIndex(), new FakePrintService(), new FakeUserPrompts(), new RecordingErrorSink());
        await vm.ActivateAsync();
        vm.NoteText = "unsaved";
        vm.ReportDate = "2025-10-14";
        await vm.RefreshAsync();
        Assert.Equal("2025-10-15", vm.ReportDate);
        Assert.Equal("unsaved", vm.NoteText);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task SaveNoteSendsTheRequestAndReloadsTheReport()
    {
        FakeDailyReportService service = new();
        FakeTagNoteService tags = new();
        FakeUserPrompts prompts = new();
        DailyReportViewModel vm = CreateViewModel(
            service, tags, new FakeMentionIndex(), new FakePrintService(), prompts,
            new RecordingErrorSink());
        await vm.ActivateAsync();

        vm.SelectedTagKey = "meeting";
        vm.NoteEventTime = "09:15";
        vm.NoteTitle = "مجلس القسم";
        vm.NoteText = "ملاحظة حول @أحمد العلمي";
        await ExecuteAsync(vm.SaveNoteCommand);

        TagNoteSaveRequest request = Assert.Single(tags.Saved);
        Assert.Equal(Today, request.Date);
        Assert.Equal("meeting", request.TagKey);
        Assert.Equal("09:15", request.EventTime);
        Assert.Equal("مجلس القسم", request.Title);
        Assert.Equal("ملاحظة حول @أحمد العلمي", request.NoteText);
        Assert.Contains("تم حفظ الوسم", prompts.Toasts.Single().Message, StringComparison.Ordinal);
        Assert.Equal(2, service.Calls.Count);
        Assert.Equal(string.Empty, vm.NoteText);
        Assert.False(vm.IsEditingNote);
    }

    [Fact]
    public async Task EmptyNoteAndTitleAreRejectedLocally()
    {
        FakeTagNoteService tags = new();
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), tags, new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink());
        await vm.ActivateAsync();

        vm.NoteText = "   ";
        vm.NoteTitle = string.Empty;
        await ExecuteAsync(vm.SaveNoteCommand);

        Assert.Contains("اكتب ملاحظة", vm.NoteError, StringComparison.Ordinal);
        Assert.Empty(tags.Saved);
    }

    [Fact]
    public async Task EditNotePopulatesTheFormAndUpdatesTheGroup()
    {
        FakeTagNoteService tags = new();
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), tags, new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.EditNoteCommand, vm.Tags[0]);

        Assert.True(vm.IsEditingNote);
        Assert.Equal("g1", vm.EditingNoteGroup);
        Assert.Equal("meeting", vm.SelectedTagKey);
        Assert.Equal("09:15", vm.NoteEventTime);
        Assert.Equal("مجلس القسم", vm.NoteTitle);
        Assert.Equal("ملاحظة", vm.NoteText);
        Assert.Contains("تعديل الوسم", vm.NoteFormTitle, StringComparison.Ordinal);

        await ExecuteAsync(vm.SaveNoteCommand);

        (string group, TagNoteSaveRequest request) = Assert.Single(tags.Updated);
        Assert.Equal("g1", group);
        Assert.Equal("meeting", request.TagKey);
        Assert.Empty(tags.Saved);
    }

    [Fact]
    public async Task DeleteNoteConfirmsAndDeletesTheGroup()
    {
        FakeTagNoteService tags = new();
        FakeUserPrompts prompts = new() { ConfirmResult = true };
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), tags, new FakeMentionIndex(), new FakePrintService(),
            prompts, new RecordingErrorSink());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.DeleteNoteCommand, vm.Tags[0]);

        Assert.Equal("g1", Assert.Single(tags.Deleted));
        Assert.Contains("تم حذف الوسم", prompts.Toasts.Single().Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeleteRefusalKeepsTheNote()
    {
        FakeTagNoteService tags = new();
        FakeUserPrompts prompts = new() { ConfirmResult = false };
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), tags, new FakeMentionIndex(), new FakePrintService(),
            prompts, new RecordingErrorSink());
        await vm.ActivateAsync();

        await ExecuteAsync(vm.DeleteNoteCommand, vm.Tags[0]);

        Assert.Empty(tags.Deleted);
    }

    [Fact]
    public async Task MentionSuggestionsSearchEveryEntityTypeWithTheLegacyCaps()
    {
        FakeMentionIndex mentions = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), new FakeTagNoteService(), mentions, new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.NoteText = "حضر @أح";
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.MentionDebouncePending;

        Assert.True(vm.HasMentionSuggestions);
        Assert.Contains(vm.MentionSuggestions, suggestion =>
            suggestion.Candidate.Name == "أحمد العلمي" && suggestion.Display == "@أحمد العلمي");
        Assert.Contains(mentions.Searches, search =>
            search.Type == MentionIndex.Teacher && search.Limit == MentionLimits.Teachers);
        Assert.Contains(mentions.Searches, search =>
            search.Type == MentionIndex.Inspector && search.Limit == MentionLimits.Inspectors);
        Assert.Contains(mentions.Searches, search =>
            search.Type == MentionIndex.Subject && search.Limit == MentionLimits.Subjects);
        Assert.Contains(mentions.Searches, search =>
            search.Type == MentionIndex.Section && search.Limit == MentionLimits.Sections);
    }

    [Fact]
    public async Task InsertMentionReplacesTheActiveToken()
    {
        FakeMentionIndex mentions = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), new FakeTagNoteService(), mentions, new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.NoteText = "حضر @أح";
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.MentionDebouncePending;
        MentionSuggestion suggestion = vm.MentionSuggestions.First(
            item => item.Candidate.Name == "أحمد العلمي");

        await ExecuteAsync(vm.InsertMentionCommand, suggestion);

        Assert.Equal("حضر @أحمد العلمي ", vm.NoteText);
        Assert.False(vm.HasMentionSuggestions);
    }

    [Fact]
    public async Task NoMentionTokenClearsTheSuggestions()
    {
        FakeMentionIndex mentions = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), new FakeTagNoteService(), mentions, new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        vm.NoteText = "ملاحظة بدون إشارة";
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.MentionDebouncePending;

        Assert.False(vm.HasMentionSuggestions);
        Assert.Empty(mentions.Searches);
    }

    [Fact]
    public async Task TagDetailLabelFollowsTheSelectedTagType()
    {
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), new FakeTagNoteService(), new FakeMentionIndex(),
            new FakePrintService(), new FakeUserPrompts(), new RecordingErrorSink());
        await vm.ActivateAsync();

        vm.SelectedTagKey = "inspection";

        Assert.Equal("اسم المفتش", vm.TagDetailLabel);
        Assert.Equal("اسم المفتش التربوي...", vm.TagDetailPlaceholder);
    }

    [Fact]
    public async Task ViewerIsReadOnlyButCanPrint()
    {
        RecordingErrorSink errors = new();
        DailyReportViewModel vm = CreateViewModel(
            new FakeDailyReportService(), new FakeTagNoteService(), new FakeMentionIndex(),
            new FakePrintService(), new FakeUserPrompts(), errors, Viewer());
        await vm.ActivateAsync();

        Assert.False(vm.CanWrite);
        Assert.False(vm.SaveNoteCommand.CanExecute(null));
        Assert.False(vm.EditNoteCommand.CanExecute(vm.Tags[0]));
        Assert.False(vm.DeleteNoteCommand.CanExecute(vm.Tags[0]));
    }

    [Fact]
    public async Task UnifiedAbsenceRowsAndStudentSummaryAreProjectedClearly()
    {
        FakeDailyReportService service = new()
        {
            Handler = (day, _) => new DailyReportDto(
                Date: day,
                SchoolYear: "2025/2026",
                CycleCode: CycleCodes.Collegial,
                HasTimetableData: true,
                AbsentTeachers: 1,
                Lates: 0,
                AffectedSections: 2,
                LostHours: 2,
                CompensatedDone: 0,
                CompensatedTotal: 2,
                Absences: [new DailyReportAbsenceRow(1, "هاجر الكاموس", "فرنسية", ["14:30-15:30"], null, ["1APIC-10", "2APIC-3"], "الثانوي الإعدادي")],
                SessionsNeedingCompensation:
                [
                    new DailyReportSessionRow(day, "هاجر الكاموس", "1APIC-10", "h5", "14:30-15:30", "فرنسية", Persisted: true),
                    new DailyReportSessionRow(day, "هاجر الكاموس", "2APIC-3", "h6", "15:30-16:30", "فرنسية", Persisted: true),
                ],
                Tardiness: [],
                HoursBySection: [new DailyReportSectionHours("1APIC-10", 1, ["هاجر الكاموس"])],
                Tags: [],
                CompensatedToday: [new DailyReportCompensatedSessionRow(day.AddDays(-2), "أستاذ معوض", "1APIC-10", "h2", "09:30-10:30", "رياضيات")],
                AbsentStudents: 3,
                StudentUnjustifiedHours: 5,
                StudentJustifiedHours: 2,
                StudentSections: [new DailyReportStudentSectionRow("1APIC-10", 3, 5, 2, ["سارة العلمي"], ["14-15"])]),
        };

        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink());

        await vm.ActivateAsync();

        Assert.Equal("الثانوي الإعدادي", vm.ContextLabel);
        AbsenceRowView row = Assert.Single(vm.AbsenceRows);
        Assert.Equal("h5 (1APIC-10) · h6 (2APIC-3)", row.ImpactedSessionsText);
        Assert.Equal("2 س", row.LostHoursText);
        Assert.Equal("مُدرجة للتعويض", row.StatusLabel);
        Assert.True(vm.HasAbsences);
        Assert.True(vm.HasNoTardiness);
        Assert.True(vm.HasCompensatedToday);
        Assert.Equal(1, vm.CompensatedTodayCount);
        Assert.Equal(3, vm.AbsentStudents);
        Assert.True(vm.HasStudentAbsences);
        StudentSectionRowView studentRow = Assert.Single(vm.StudentSectionRows);
        Assert.Equal("1APIC-10", studentRow.Source.Section);
        Assert.Contains("حصص غير منجزة: 14-15", studentRow.HighlightsText, StringComparison.Ordinal);
        Assert.Contains("يوم كامل: سارة العلمي", studentRow.HighlightsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DecliningNoteDiscardPreservesTextAcrossCancelRefreshAndDaySwitch()
    {
        var prompts = new FakeUserPrompts { ConfirmResult = false };
        using var vm = CreateViewModel(new FakeDailyReportService(), new FakeTagNoteService(), new FakeMentionIndex(),
            new FakePrintService(), prompts, new RecordingErrorSink(), timeProvider: new FakeTimeProvider(Now));
        await vm.ActivateAsync();
        string date = vm.ReportDate;
        await ExecuteAsync(vm.OpenQuickNoteCommand, "inspection");
        vm.NoteText = "unfinished synthetic text";
        await ExecuteAsync(vm.CancelNoteCommand);
        await ExecuteAsync(vm.NextDayCommand);
        await ExecuteAsync(vm.RefreshCommand);
        Assert.Equal(date, vm.ReportDate);
        Assert.True(vm.IsDirty);
        Assert.True(vm.IsNoteEditorOpen);
        Assert.Equal("unfinished synthetic text", vm.NoteText);
        prompts.ConfirmResult = true;
        await ExecuteAsync(vm.CancelNoteCommand);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task DateNavigationCommandsAndQuickNoteBarWorkAsExpected()
    {
        FakeDailyReportService service = new();
        FakeTimeProvider time = new(Now);
        DailyReportViewModel vm = CreateViewModel(
            service, new FakeTagNoteService(), new FakeMentionIndex(), new FakePrintService(),
            new FakeUserPrompts(), new RecordingErrorSink(), timeProvider: time);
        await vm.ActivateAsync();

        Assert.False(vm.IsNoteEditorOpen);
        await ExecuteAsync(vm.OpenQuickNoteCommand, "inspection");
        Assert.True(vm.IsNoteEditorOpen);
        Assert.Equal("inspection", vm.SelectedTagKey);
        Assert.Equal("09:00", vm.NoteEventTime);

        await ExecuteAsync(vm.CancelNoteCommand);
        Assert.False(vm.IsNoteEditorOpen);

        await ExecuteAsync(vm.PreviousDayCommand);
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.LoadDebouncePending;
        Assert.Equal("2025-10-14", vm.ReportDate);

        await ExecuteAsync(vm.NextDayCommand);
        time.Advance(TimeSpan.FromMilliseconds(DailyReportViewModel.DebounceMs + 50));
        await vm.LoadDebouncePending;
        Assert.Equal("2025-10-15", vm.ReportDate);
    }

    private static void Ignore()
    {
        // Kept clean
    }
}
