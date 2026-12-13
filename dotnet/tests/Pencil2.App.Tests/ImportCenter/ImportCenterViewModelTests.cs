using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Infrastructure.Audit;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.App.Settings;
using Pencil2.App.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Serilog;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

public sealed class ImportCenterViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivationKeepsDispatcherResponsiveDuringSynchronousIdentityReadAndCancelsLateUpdates(bool failAfterRelease)
    {
        using TestHost host = new();
        using BlockingIdentityStore identity = new() { FailAfterRelease = failAfterRelease };
        using CancellationTokenSource cancellation = new();
        ImportCenterViewModel? vm = null;
        Task? activation = null;
        int uiThread = 0;
        List<int> notificationThreads = [];

        Task start = Task.Run(() => WpfTestApp.Run(() =>
        {
            uiThread = Environment.CurrentManagedThreadId;
            vm = new ImportCenterViewModel(
                host.Services.GetRequiredService<ImportPipeline>(),
                host.Services.GetRequiredService<IStudentRepository>(),
                host.Services.GetRequiredService<IStudentYearClear>(),
                identity,
                host.Services.GetRequiredService<IActorProvider>(),
                host.Services.GetRequiredService<IAuditReader>(),
                host.Services.GetRequiredService<IUserPrompts>(),
                host.Services.GetRequiredService<ILocalizer>(),
                host.Services.GetRequiredService<ISchoolYearProvider>(),
                new RecordingErrorSink());
            vm.PropertyChanged += (_, _) => notificationThreads.Add(Environment.CurrentManagedThreadId);
            activation = vm.ActivateAsync(cancellation.Token);
        }));

        try
        {
            await identity.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await start.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotEqual(uiThread, identity.ThreadId);
            Assert.False(activation!.IsCompleted);
            await Task.Run(() => WpfTestApp.Run(() => Assert.True(vm!.IsBusy)))
                .WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
        }
        finally
        {
            identity.Release();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activation!);
        WpfTestApp.Run(() =>
        {
            Assert.Equal(string.Empty, vm!.Context.SchoolYear);
            Assert.False(vm.IsBusy);
            Assert.All(notificationThreads, thread => Assert.Equal(uiThread, thread));
            vm.Dispose();
        });
    }

    private sealed class BlockingIdentityStore : ISchoolIdentityStore, IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int ThreadId { get; private set; }
        public bool FailAfterRelease { get; init; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            ThreadId = Environment.CurrentManagedThreadId;
            Started.TrySetResult();
            if (!_release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None))
            {
                throw new TimeoutException("Identity read was not released.");
            }

            if (FailAfterRelease)
            {
                throw new InvalidOperationException("The read failed after cancellation.");
            }

            return Task.FromResult(SchoolIdentity.Defaults);
        }

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
        public void Release() => _release.Set();
        public void Dispose() => _release.Dispose();
    }

    [Fact]
    public async Task IdentityReadFailureIsDisplayedAndDisablesImportCards()
    {
        using TestHost host = new();
        using var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            new FailingIdentityStore(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink());

        await vm.RefreshStateAsync();

        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.Equal(host.Services.GetRequiredService<ILocalizer>().GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE"),
            vm.FailureMessage);
        Assert.All(vm.Cards, card => Assert.False(card.IsEnabled));
    }

    private sealed class FailingIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            throw new InvalidOperationException("Identity read failed.");
        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public void GuardAppCompositionRegistersConfiguredImportPipeline()
    {
        using TestHost host = new();
        var pipeline = host.Services.GetRequiredService<ImportPipeline>();

        Assert.NotNull(pipeline);
        Assert.NotEmpty(pipeline.Readers);
        Assert.NotEmpty(pipeline.Validators);
        Assert.NotEmpty(pipeline.Committers);

        // Verify the spreadsheet, PPR and FET readers are present.
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.xlsx"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.xls"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.csv"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("teachers.xml"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("solved.fet"));

        // Verify the students, PPR and FET validators and committers are present.
        Assert.Contains(pipeline.Validators, v => v.Kind == ImportKind.MassarStudents);
        Assert.Contains(pipeline.Validators, v => v.Kind == ImportKind.PprTeachers);
        Assert.Contains(pipeline.Validators, v => v.Kind == ImportKind.FetTimetable);
        Assert.Contains(pipeline.Committers, c => c.Kind == ImportKind.MassarStudents);
        Assert.Contains(pipeline.Committers, c => c.Kind == ImportKind.PprTeachers);
        Assert.Contains(pipeline.Committers, c => c.Kind == ImportKind.FetTimetable);
    }

    [Fact]
    public void PageViewModelFactoryResolvesImportCenterViewModel()
    {
        using TestHost host = new();
        object vm = PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        Assert.NotNull(vm);
        var importVm = Assert.IsType<ImportCenterViewModel>(vm);
        Assert.Equal(10, importVm.Cards.Count);
    }

    [Theory]
    [InlineData(ImportKind.MassarStudents)]
    [InlineData(ImportKind.PprTeachers)]
    [InlineData(ImportKind.FetTimetable)]
    [InlineData(ImportKind.Grades)]
    [InlineData(ImportKind.Absences)]
    [InlineData(ImportKind.StudentStatus)]
    [InlineData(ImportKind.StudentArrivals)]
    [InlineData(ImportKind.StudentDepartures)]
    [InlineData(ImportKind.Orientation)]
    public void ContextualImportSelectsTheRequestedCardAndClearsWhenOpenedFromTheMenu(ImportKind kind)
    {
        using TestHost host = new();
        using var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        vm.SetNavigationParameter(kind);
        Assert.True(vm.IsContextualImport);
        Assert.Equal(kind, vm.SelectedCard?.Kind);
        Assert.False(vm.IsClearVisible);
        Assert.Equal(kind != ImportKind.Orientation, vm.PickFileCommand.CanExecute(null));

        vm.SetNavigationParameter(null);
        Assert.False(vm.IsContextualImport);
        Assert.Equal(ImportKind.MassarStudents, vm.SelectedCard?.Kind);
        Assert.True(vm.IsClearVisible);
    }

    [Fact]
    public async Task ContextualImportReturnsToTheListViaTheNavigationService()
    {
        using TestHost host = await CreateSignedInHostAsync();
        var navigation = host.Services.GetRequiredService<INavigationService>();
        navigation.RegisterFactory("teachers-list", () => new object());
        navigation.RegisterFactory("settings-imports",
            () => PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel)));

        Assert.True(await navigation.NavigateAsync("teachers-list"));
        Assert.True(await navigation.NavigateAsync("settings-imports", ImportKind.PprTeachers));
        var center = Assert.IsType<ImportCenterViewModel>(navigation.CurrentViewModel);
        await center.ActivateAsync();

        var back = Assert.IsAssignableFrom<IAsyncRelayCommand>(center.ReturnToSourceCommand);
        Assert.True(back.CanExecute(null));
        await back.ExecuteAsync(null);
        Assert.Equal("teachers-list", navigation.CurrentPageId);
    }

    [Fact]
    public void CardsCollectionHasExpectedOrderAndInitialStates()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        var studentsCard = vm.Cards.FirstOrDefault(c => c.Kind == ImportKind.MassarStudents);
        Assert.NotNull(studentsCard);
        Assert.Equal(1, studentsCard.Order);
        Assert.True(studentsCard.IsEnabled);

        var teachersCard = vm.Cards.FirstOrDefault(c => c.Kind == ImportKind.PprTeachers);
        Assert.NotNull(teachersCard);
        Assert.Equal(2, teachersCard.Order);
        Assert.True(teachersCard.IsEnabled);
        Assert.Null(teachersCard.DisabledReason);

        var fetCard = vm.Cards.Single(c => c.Kind == ImportKind.FetTimetable);
        Assert.True(fetCard.IsEnabled);
        Assert.Contains("*.fet", fetCard.FileFilter, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("ملف .fet المحلول، أو ملف مسار .fet مع _activities.xml، أو _teachers.xml", fetCard.Description);
        Assert.True(fetCard.HasDisplayText);
        Assert.Equal("جدول غير محمّل", fetCard.DisplayText);
    }

    [Fact]
    public void NotLoadedFetCardExposesDisplayTextWithoutLeadingZero()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        var fetCard = vm.Cards.Single(c => c.Kind == ImportKind.FetTimetable);
        Assert.True(fetCard.HasDisplayText);
        Assert.Equal("جدول غير محمّل", fetCard.DisplayText);
        Assert.DoesNotContain("0", fetCard.DisplayText);
    }

    [Fact]
    public void CardsWithoutACommitterAreDisabledWithAReason()
    {
        using TestHost host = new();
        var pipeline = host.Services.GetRequiredService<ImportPipeline>();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        foreach (var card in vm.Cards.Where(c => !pipeline.Committers.Any(x => x.Kind == c.Kind)))
        {
            Assert.False(card.IsEnabled);
            Assert.False(string.IsNullOrWhiteSpace(card.DisabledReason));
        }

        // Grades, PPR, FET and Absences have registered committers; Orientation remains unavailable.
        Assert.True(vm.Cards.Single(c => c.Kind == ImportKind.Grades).IsEnabled);
        Assert.True(vm.Cards.Single(c => c.Kind == ImportKind.PprTeachers).IsEnabled);
        Assert.True(vm.Cards.Single(c => c.Kind == ImportKind.FetTimetable).IsEnabled);
        Assert.True(vm.Cards.Single(c => c.Kind == ImportKind.Absences).IsEnabled);
        Assert.False(vm.Cards.Single(c => c.Kind == ImportKind.Orientation).IsEnabled);
    }

    [Fact]
    public void PprAndFetCardsAreDisabledWithUnavailableReasonWhenNoCommitterIsRegistered()
    {
        using TestHost host = new();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        var pipeline = new ImportPipeline(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            host.Services.GetRequiredService<IActorProvider>(),
            localize: localizer.GetString);
        var vm = new ImportCenterViewModel(
            pipeline,
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            localizer,
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink());

        foreach (ImportKind kind in new[] { ImportKind.PprTeachers, ImportKind.FetTimetable })
        {
            ImportTypeCardViewModel card = vm.Cards.Single(item => item.Kind == kind);

            Assert.False(card.IsEnabled);
            Assert.Equal(
                localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.ImportUnavailable)),
                card.DisabledReason);
        }
    }

    [Fact]
    public void RecentImportItemExposesKindFromImportRunAuditPayload()
    {
        var entry = new AuditLogEntry
        {
            EntityType = "ImportRun",
            EntityId = ImportKind.FetTimetable.ToString(),
            AfterJson = """{"kind":"FetTimetable","fileName":"solved.fet"}"""
        };

        var item = new RecentImportItem(entry, canUndo: false);

        Assert.Equal("FetTimetable", item.ImportKind);
        Assert.Equal("FetTimetable", item.ImportKindText);
    }

    [Fact]
    public void SelectionUpdatesCardIsSelectedFlag()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        var card1 = vm.Cards[0];
        var card2 = vm.Cards[1];

        vm.SelectedCard = card1;
        Assert.True(card1.IsSelected);
        Assert.False(card2.IsSelected);

        vm.SelectedCard = card2;
        Assert.False(card1.IsSelected);
        Assert.True(card2.IsSelected);
    }

    [Fact]
    public void SelectCardCommandSelectsAnEnabledCard()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        ImportTypeCardViewModel statusCard = vm.Cards.Single(c => c.Kind == ImportKind.StudentStatus);
        ImportTypeCardViewModel studentsCard = vm.Cards.Single(c => c.Kind == ImportKind.MassarStudents);
        Assert.True(statusCard.IsEnabled);
        Assert.Same(studentsCard, vm.SelectedCard);

        // H4: the XAML click binding had no command behind it.
        Assert.True(vm.SelectCardCommand.CanExecute(statusCard));
        vm.SelectCardCommand.Execute(statusCard);

        Assert.Same(statusCard, vm.SelectedCard);
        Assert.True(statusCard.IsSelected);
        Assert.False(studentsCard.IsSelected);
    }

    [Fact]
    public void FolderSelectionIsAvailableForAbsencesAndGrades()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        Assert.True(vm.CanChooseBatchFolder);
        Assert.True(vm.ChooseFolderCommand.CanExecute(null));

        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        Assert.True(vm.CanChooseBatchFolder);
        Assert.True(vm.ChooseFolderCommand.CanExecute(null));

        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.StudentStatus);
        Assert.False(vm.CanChooseBatchFolder);
        Assert.False(vm.ChooseFolderCommand.CanExecute(null));
    }

    [Fact]
    public void SelectCardCommandRejectsDisabledCards()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        ImportTypeCardViewModel orientationCard = vm.Cards.Single(c => c.Kind == ImportKind.Orientation);
        Assert.False(orientationCard.IsEnabled);
        Assert.False(vm.SelectCardCommand.CanExecute(orientationCard));

        vm.SelectCardCommand.Execute(orientationCard);

        Assert.NotSame(orientationCard, vm.SelectedCard);
    }

    [Fact]
    public void StaleFileWarningRequiresAcknowledgmentBeforeCommit()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        // Initially no review, so CanCommit must be false
        Assert.False(vm.CanCommit);

        // Simulate stale file warning state
        vm.IsStaleFileWarningVisible = true;
        vm.AcknowledgeStaleFile = false;
        Assert.False(vm.CanCommit);

        vm.AcknowledgeStaleFile = true;
        // Still false because Review is null
        Assert.False(vm.CanCommit);
    }

    [Fact]
    public async Task FetReplacementWarningRequiresAcknowledgmentBeforeCommit()
    {
        using TestHost host = await CreateSignedInHostAsync();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();

        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.FetTimetable);
        await vm.FetMappingsLoad!;
        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.FetTimetable,
            "solved.fet",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true)
        {
            Warnings = [new RowReject(0, "FET_REPLACES_EXISTING", "Existing timetable will be replaced.")]
        }, []);

        Assert.True(vm.IsSingleConfirmationVisible);
        Assert.False(vm.CanCommit);

        vm.ChangesConfirmed = true;

        Assert.True(vm.CanCommit);
    }

    [Fact]
    public async Task PprInstitutionMismatchWarningRequiresAcknowledgmentBeforeCommit()
    {
        using TestHost host = await CreateSignedInHostAsync();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();

        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.PprTeachers);
        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.PprTeachers,
            "teachers.xml",
            1,
            1,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true)
        {
            Warnings =
            [
                new RowReject(0, ImportErrorCodes.InstitutionCodeMismatch, "Institution does not match.")
            ]
        }, []);

        Assert.True(vm.IsSingleConfirmationVisible);
        Assert.False(vm.CanCommit);

        vm.ChangesConfirmed = true;

        Assert.True(vm.CanCommit);
    }

    [Fact]
    public async Task FetReviewSummaryIsExposedOnlyForFetReview()
    {
        using TestHost host = await CreateSignedInHostAsync();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.FetTimetable);
        await vm.FetMappingsLoad!;
        FetTimetableSummary summary = new()
        {
            TotalTeachers = 6,
            MatchedByCin = 1,
            MatchedByName = 2,
            Ambiguous = 1,
            Unmatched = 1,
            Placeholders = 1,
            KeptSlots = 20,
            SkippedOtherCycleSlots = 3,
            Subjects = ["الرياضيات"],
            Classes = ["1APIC-1"]
        };
        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.FetTimetable,
            "solved.fet",
            20,
            20,
            Array.Empty<RowReject>(),
            Array.Empty<string>(),
            CanCommit: true)
        {
            FetSummary = summary
        });

        Assert.Same(summary, vm.FetSummary);
        Assert.True(vm.HasFetSummary);
        Assert.Equal(
            "الأساتذة (6): 1 برقم التأجير/البطاقة، 2 بالاسم، 1 متعدد، 1 غير مطابق، 1 منصب شاغر",
            vm.FetSummaryTeachersText);
        Assert.Equal("الحصص: 20 محفوظة (3 تم تجاهلها لأسلاك أخرى)", vm.FetSummarySlotsText);
        Assert.Equal("المواد (1): الرياضيات", vm.FetSummarySubjectsText);
        Assert.Equal("الأقسام (1): 1APIC-1", vm.FetSummaryClassesText);

        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.PprTeachers);

        Assert.False(vm.HasFetSummary);
    }

    [Fact]
    public async Task FetMappingServicesReadTheSameSchoolYearAsImportCenter()
    {
        using TestHost host = await CreateSignedInHostAsync();
        string? sessionYear = await host.Services.GetRequiredService<ISchoolYearProvider>().GetActiveAsync();
        string? mappingYear = await host.Services.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>().GetActiveAsync();
        Assert.Equal(sessionYear, mappingYear);
    }

    [Fact]
    public async Task DeferredFetMappingsRemainDiscoverableAfterReopeningImportCenter()
    {
        // Regression: leaving Import Center hid pending mappings behind the default Students card.
        using TestHost host = await CreateSignedInHostAsync();
        string year = (await host.Services.GetRequiredService<ISchoolYearProvider>().GetActiveAsync())!;
        await host.Services.GetRequiredService<ITeacherImportStore>().AddAsync(new Teacher
        {
            SchoolYear = year, FullName = "مدرسة رياضيات", SpecialtySubject = "الرياضيات", Source = "agent_xml"
        });
        ImportRow[] rows = [new(1, new Dictionary<string, string?>
        {
            ["teacher_raw"] = "FET-A", ["day_ar"] = "الاثنين", ["period"] = "morning",
            ["slot_key"] = "H1", ["class_cycle"] = CycleCodes.Collegial,
            ["subject"] = "الرياضيات", ["subject_raw"] = "0019", ["students"] = "1APIC-1",
            ["class"] = "1APIC-1", ["room"] = "", ["activity_id"] = "1"
        })];
        var review = new ImportReviewReport(ImportKind.FetTimetable, "deferred.fet", 1, 1, [], [], CanCommit: true);
        var context = new ImportContext(year, "school", CycleCodes.Collegial,
            host.Services.GetRequiredService<IActorProvider>().Current.UserId);
        await host.Services.GetRequiredService<ImportPipeline>().Committers
            .OfType<FetTimetableCommitter>().Single().CommitAsync(rows, review, context);

        await WpfTestApp.Run(async () =>
        {
            var errors = new RecordingErrorSink();
            using (var first = ActivatorUtilities.CreateInstance<ImportCenterViewModel>(host.Services, errors))
            {
                await first.RefreshStateAsync();
                Assert.Null(first.FailureMessage);
                Assert.True(first.IsUnresolvedBannerVisible);
                first.SelectedCard = first.Cards.Single(card => card.Kind == ImportKind.FetTimetable);
                await first.FetMappingsLoad!.WaitAsync(TimeSpan.FromSeconds(30));
                Assert.True(errors.Reported.Count == 0, string.Join("\n", errors.Reported));
                Assert.Equal("FET-A", Assert.Single(first.FetMappings).SourceName);
                first.SkipMappingsCommand.Execute(null);
                Assert.False(first.IsMappingPanelVisible);
                Assert.True(first.IsUnresolvedBannerVisible);
            }

            using var reopened = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
            await reopened.RefreshStateAsync();
            Assert.Null(reopened.Review);
            Assert.True(reopened.IsUnresolvedBannerVisible);
            Assert.True(reopened.ReviewMappingsCommand.CanExecute(null));
            reopened.ReviewMappingsCommand.Execute(null);
            if (reopened.FetMappingsLoad is { } load)
            {
                await load.WaitAsync(TimeSpan.FromSeconds(30));
            }
            Assert.Equal("FET-A", Assert.Single(reopened.FetMappings).SourceName);
            Assert.True(reopened.IsMappingPanelVisible);

            // Year isolation: switching to another year hides the reminder; switching back restores it.
            ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
            await yearProvider.SetActiveAsync("2024/2025");
            await reopened.RefreshStateAsync();
            Assert.False(reopened.IsUnresolvedBannerVisible);
            Assert.False(reopened.ReviewMappingsCommand.CanExecute(null));

            await yearProvider.SetActiveAsync(year);
            await reopened.RefreshStateAsync();
            Assert.True(reopened.IsUnresolvedBannerVisible);
            Assert.True(reopened.ReviewMappingsCommand.CanExecute(null));

            ICycleProvider cycles = host.Services.GetRequiredService<ICycleProvider>();
            await cycles.SetActiveAsync(CycleCodes.Qualifiant);
            await reopened.RefreshStateAsync();
            Assert.False(reopened.IsUnresolvedBannerVisible);
            Assert.Empty(reopened.FetMappings);
            await cycles.SetActiveAsync(CycleCodes.Collegial);
            await reopened.RefreshStateAsync();
            Assert.True(reopened.IsUnresolvedBannerVisible);

            reopened.Context = new ImportContext(string.Empty, string.Empty, string.Empty, 0);
            Assert.False(reopened.IsUnresolvedBannerVisible);
            Assert.False(reopened.IsMappingPanelVisible);
            Assert.False(reopened.ReviewMappingsCommand.CanExecute(null));
            await reopened.RefreshStateAsync();
            Assert.True(reopened.IsUnresolvedBannerVisible);

            // Timetable clear removes the reminder
            await host.Services.GetRequiredService<ITimetableDataStore>()
                .DeleteAsync(year, CycleCodes.Collegial);
            await reopened.RefreshStateAsync();
            Assert.False(reopened.IsUnresolvedBannerVisible);
            Assert.False(reopened.ReviewMappingsCommand.CanExecute(null));
        });
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DeferredFetMappingsShowReviewableSubjectAndSectionRemindersWithoutUnresolvedTeachers(
        bool hasSubject, bool hasSection)
    {
        using TestHost host = await CreateSignedInHostAsync();
        string year = (await host.Services.GetRequiredService<ISchoolYearProvider>().GetActiveAsync())!;
        const string subjectName = "مادة غير معروفة";
        const string sectionName = "قسم غير معروف";
        var document = new TimetableDocument
        {
            SubjectMetaBySource = hasSubject
                ? new Dictionary<string, TimetableSubjectMeta>
                {
                    [subjectName] = new() { SourceName = subjectName }
                }
                : new Dictionary<string, TimetableSubjectMeta>(),
            SectionMetaBySource = hasSection
                ? new Dictionary<string, TimetableSectionMeta>
                {
                    [sectionName] = new() { SourceName = sectionName }
                }
                : new Dictionary<string, TimetableSectionMeta>(),
            UnresolvedSubjectSources = hasSubject ? [subjectName] : [],
            UnresolvedSectionSources = hasSection ? [sectionName] : []
        };
        await host.Services.GetRequiredService<ITimetableDataStore>()
            .UpsertAsync(year, CycleCodes.Collegial, TimetableDocumentCodec.Encode(document));

        await WpfTestApp.Run(async () =>
        {
            var errors = new RecordingErrorSink();
            using var vm = ActivatorUtilities.CreateInstance<ImportCenterViewModel>(host.Services, errors);
            await vm.RefreshStateAsync();
            Assert.True(vm.IsUnresolvedBannerVisible);
            Assert.Equal(0, vm.EffectiveUnresolvedTeacherCount);
            Assert.Equal(hasSubject ? 1 : 0, vm.EffectiveUnresolvedSubjectCount);
            Assert.Equal(hasSection ? 1 : 0, vm.EffectiveUnresolvedSectionCount);
            Assert.Empty(vm.FetSubjectMappings);
            Assert.Empty(vm.FetSectionMappings);
            Assert.True(vm.ReviewMappingsCommand.CanExecute(null));

            vm.ReviewMappingsCommand.Execute(null);
            await vm.FetMappingsLoad!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Empty(errors.Reported);
            Assert.Equal(ImportKind.FetTimetable, vm.SelectedCard?.Kind);
            Assert.Equal(hasSubject ? 1 : 0, vm.UnmatchedSubjectMappings.Count);
            Assert.Equal(hasSection ? 1 : 0, vm.UnresolvedSectionCount);
            Assert.Equal(hasSubject ? 1 : 3, vm.MappingStep);
            Assert.True(vm.IsMappingPanelVisible);
            Assert.True(vm.IsUnresolvedBannerVisible);
            if (hasSubject)
            {
                Assert.Equal(subjectName, Assert.Single(vm.UnmatchedSubjectMappings).SourceName);
                Assert.Contains(vm.Step1TabText, vm.UnresolvedTeacherCountText);
            }
            if (hasSection)
            {
                Assert.Equal(sectionName, Assert.Single(vm.FetSectionMappings).SourceName);
                Assert.Contains(vm.Step3TabText, vm.UnresolvedTeacherCountText);
            }
        });
    }

    [Fact]
    public async Task NoUnresolvedBannerWhenTimetableHasNoPendingMappings()
    {
        using TestHost host = await CreateSignedInHostAsync();
        string year = (await host.Services.GetRequiredService<ISchoolYearProvider>().GetActiveAsync())!;
        const string timetable = """
        {
          "version": 4,
          "teachers": [],
          "teacherMetaByKey": {},
          "timetables": {},
          "unresolvedTeacherKeys": [],
          "unresolvedSubjectSources": [],
          "unresolvedSectionSources": []
        }
        """;
        await host.Services.GetRequiredService<ITimetableDataStore>()
            .UpsertAsync(year, CycleCodes.Collegial, timetable);

        await WpfTestApp.Run(async () =>
        {
            using var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
            await vm.RefreshStateAsync();
            Assert.False(vm.IsUnresolvedBannerVisible);
            Assert.False(vm.ReviewMappingsCommand.CanExecute(null));
        });
    }

    [Fact]
    public async Task FetRowsAreCreatedOnSelectionAndSavedMappingsRefreshTheCard()
    {
        using TestHost host = await CreateSignedInHostAsync();
        host.Services.GetRequiredService<DatabaseLifecycle>().MarkOpen();
        string year = (await host.Services.GetRequiredService<ISchoolYearProvider>().GetActiveAsync())!;
        ITeacherImportStore teachers = host.Services.GetRequiredService<ITeacherImportStore>();
        int teacherId = await teachers.AddAsync(new Teacher
        {
            SchoolYear = year,
            FullName = "مدرسة رياضيات",
            SpecialtySubject = "الرياضيات",
            Source = "agent_xml"
        });
        const string timetable = """
        {
          "version": 2,
          "teachers": [
            { "key": "tafwij:FET-A", "name": "tafwij:FET-A", "displayName": "FET-A",
              "sourceName": "FET-A", "sourceDisplayName": "FET-A", "teacherId": null,
              "teacherName": null, "matchStatus": "unmatched", "candidateTeacherIds": [] }
          ],
          "teacherMetaByKey": {
            "tafwij:FET-A": {
              "key": "tafwij:FET-A", "name": "tafwij:FET-A", "displayName": "FET-A",
              "sourceName": "FET-A", "sourceDisplayName": "FET-A", "teacherId": null,
              "teacherName": null, "matchStatus": "unmatched", "candidateTeacherIds": []
            }
          },
          "timetables": {
            "tafwij:FET-A": { "Monday": { "morning": {
              "H1": { "subject": "الرياضيات", "students": "TC-1", "room": "" }
            } } }
          },
          "unresolvedTeacherKeys": ["tafwij:FET-A"]
        }
        """;
        await host.Services.GetRequiredService<ITimetableDataStore>()
            .UpsertAsync(year, CycleCodes.Collegial, timetable);
        ITimetableDataStore timetableStore = host.Services.GetRequiredService<ITimetableDataStore>();
        IActorProvider actor = host.Services.GetRequiredService<IActorProvider>();
        ISchoolYearProvider years = host.Services.GetRequiredService<ISchoolYearProvider>();
        Pencil2.Application.Staff.ISchoolYearProvider staffYears =
            host.Services.GetRequiredService<Pencil2.Application.Staff.ISchoolYearProvider>();
        IUnitOfWork unit = host.Services.GetRequiredService<IUnitOfWork>();
        IImportLifecycleAuditSink audit = host.Services.GetRequiredService<IImportLifecycleAuditSink>();
        CountingSubjectAliasStore aliases = new(host.Services.GetRequiredService<ISubjectAliasStore>());
        RecordingErrorSink errors = new();
        FetSubjectMappingService subjectMappings = new(aliases, teachers, timetableStore, staffYears, actor, unit, audit);
        FetTeacherMappingService teacherMappings = new(teachers, timetableStore, staffYears, actor, unit, audit, aliases);

        await WpfTestApp.Run(async () =>
        {
            using var vm = new ImportCenterViewModel(
                host.Services.GetRequiredService<ImportPipeline>(),
                host.Services.GetRequiredService<IStudentRepository>(),
                host.Services.GetRequiredService<IStudentYearClear>(),
                host.Services.GetRequiredService<ISchoolIdentityStore>(),
                actor,
                host.Services.GetRequiredService<IAuditReader>(),
                host.Services.GetRequiredService<IUserPrompts>(),
                host.Services.GetRequiredService<ILocalizer>(),
                years,
                errors,
                teacherImportStore: teachers,
                timetableDataStore: timetableStore,
                fetTeacherMappingService: teacherMappings,
                fetSubjectMappingService: subjectMappings,
                databaseLifecycle: host.Services.GetRequiredService<DatabaseLifecycle>());
            await vm.RefreshStateAsync();
            ImportTypeCardViewModel card = vm.Cards.Single(item => item.Kind == ImportKind.FetTimetable);
            Assert.Equal(1, card.RecordCount);
            Assert.Empty(vm.FetMappings);
            Assert.Empty(vm.FetSubjectMappings);
            Assert.Equal(0, aliases.ListCalls);

            vm.SelectedCard = card;
            Task supersededLoad = vm.FetMappingsLoad!;
            await aliases.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            vm.SelectedCard = vm.Cards.Single(item => item.Kind == ImportKind.PprTeachers);
            await vm.RefreshStateAsync().WaitAsync(TimeSpan.FromSeconds(30));
            aliases.FirstResult.SetException(new InvalidOperationException("Superseded mapping failure."));
            await supersededLoad.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(errors.Reported);
            Assert.Empty(vm.FetMappings);
            Assert.False(vm.IsMappingPanelVisible);

            vm.SelectedCard = card;
            await vm.FetMappingsLoad!.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(3, aliases.ListCalls);
            FetTeacherMappingItem row = Assert.Single(vm.FetMappings);
            Assert.True(vm.IsMappingPanelVisible);
            Assert.True(vm.IsUnresolvedBannerVisible);
            Assert.Contains(row.CandidateOptionsView.Cast<FetTeacherCandidateOption>(), item => item.TeacherId == teacherId);

            int commandChanges = 0;
            vm.SaveMappingsCommand.CanExecuteChanged += (_, _) => commandChanges++;
            row.SelectedTeacherId = teacherId;
            Assert.True(vm.SaveMappingsCommand.CanExecute(null));
            Assert.True(commandChanges > 0);
            await timetableStore.UpsertAsync(year, CycleCodes.Collegial, timetable);
            await ((IAsyncRelayCommand)vm.SaveMappingsCommand).ExecuteAsync(null);
            Assert.NotNull(vm.FailureMessage);
            Assert.True(vm.IsMappingPanelVisible);
            Assert.Empty(await teachers.ListAliasesAsync(year));

            await vm.RefreshStateAsync();
            row = Assert.Single(vm.FetMappings);
            Assert.Null(row.SelectedTeacherId);
            row.SelectedTeacherId = teacherId;
            await ((IAsyncRelayCommand)vm.SaveMappingsCommand).ExecuteAsync(null);

            Assert.Empty(vm.FetMappings);
            Assert.Equal(1, card.RecordCount);
            Assert.False(vm.SaveMappingsCommand.CanExecute(null));
            Assert.False(vm.IsUnresolvedBannerVisible);
            await vm.RefreshStateAsync();
            Assert.Empty(vm.FetMappings);
            vm.SelectedCard = vm.Cards.Single(item => item.Kind == ImportKind.MassarStudents);
            Assert.False(vm.IsUnresolvedBannerVisible);
        });
    }

    [Fact]
    public async Task SectionReviewRequiresSelectionAndRejectsChangedTimetableBeforeSaving()
    {
        using TestHost host = await CreateSignedInHostAsync();
        string year = (await host.Services.GetRequiredService<ISchoolYearProvider>().GetActiveAsync())!;
        var dbFactory = host.Services.GetRequiredService<IDbContextFactory<Pencil2.Infrastructure.Data.Pencil2DbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.EducationLevels.Add(new EducationLevel
            {
                LevelCode = "FET-TEST", CycleCode = CycleCodes.Collegial, LabelAr = "Test",
            });
            await db.SaveChangesAsync();
            db.Sections.Add(new Section
            {
                SectionCode = "CANONICAL", RawName = "Canonical", NormalizedName = "canonical",
                SchoolYear = year, CycleCode = CycleCodes.Collegial, LevelCode = "FET-TEST", IsActive = true,
            });
            await db.SaveChangesAsync();
        }

        ITimetableDataStore timetableStore = host.Services.GetRequiredService<ITimetableDataStore>();
        string timetable = TimetableDocumentCodec.Encode(new TimetableDocument
        {
            Activities =
            [
                new TimetableActivity("a1", "T1", new SubjectIdentity("MATH", "Math"),
                    "unmatched-source:G1", RoomIdentity.Unassigned,
                    TimetableSpan.Create(TimetableDays.Monday, DayPeriod.Morning, "H1", 1))
            ],
        });
        await timetableStore.UpsertAsync(year, CycleCodes.Collegial, timetable);
        RecordingPrompts prompts = new();

        await WpfTestApp.Run(async () =>
        {
            ImportCenterViewModel NewViewModel() => new(
                host.Services.GetRequiredService<ImportPipeline>(),
                host.Services.GetRequiredService<IStudentRepository>(),
                host.Services.GetRequiredService<IStudentYearClear>(),
                host.Services.GetRequiredService<ISchoolIdentityStore>(),
                host.Services.GetRequiredService<IActorProvider>(),
                host.Services.GetRequiredService<IAuditReader>(),
                prompts,
                host.Services.GetRequiredService<ILocalizer>(),
                host.Services.GetRequiredService<ISchoolYearProvider>(),
                new RecordingErrorSink(),
                timetableDataStore: timetableStore,
                fetSectionMappingService: host.Services.GetRequiredService<FetSectionMappingService>(),
                databaseLifecycle: host.Services.GetRequiredService<DatabaseLifecycle>());

            async Task OpenReviewAsync(ImportCenterViewModel vm)
            {
                await vm.RefreshStateAsync();
                vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.FetTimetable);
                await vm.FetMappingsLoad!.WaitAsync(TimeSpan.FromSeconds(30));
            }

            using (ImportCenterViewModel vm = NewViewModel())
            {
                await OpenReviewAsync(vm);
                FetSectionMappingItem item = Assert.Single(vm.FetSectionMappings);
                Assert.Null(item.SelectedSectionCode);
                Assert.False(vm.SaveSectionMappingsCommand.CanExecute(null));
                item.SelectedSectionCode = "CANONICAL";
                Assert.True(vm.SaveSectionMappingsCommand.CanExecute(null));
                item.SelectedSectionCode = null;
                Assert.False(vm.SaveSectionMappingsCommand.CanExecute(null));
                item.SelectedSectionCode = "CANONICAL";

                await timetableStore.UpsertAsync(year, CycleCodes.Collegial, timetable);
                await ((IAsyncRelayCommand)vm.SaveSectionMappingsCommand).ExecuteAsync(null);
                Assert.NotNull(vm.FailureMessage);
                Assert.True(vm.IsMappingPanelVisible);
                await using var check = await dbFactory.CreateDbContextAsync();
                Assert.Empty(await check.FetSectionMappings.ToListAsync());
            }

            using (ImportCenterViewModel vm = NewViewModel())
            {
                await OpenReviewAsync(vm);
                Assert.Single(vm.FetSectionMappings).SelectedSectionCode = "CANONICAL";
                await ((IAsyncRelayCommand)vm.SaveSectionMappingsCommand).ExecuteAsync(null);
                Assert.Null(vm.FailureMessage);
                await using var check = await dbFactory.CreateDbContextAsync();
                Assert.Equal("CANONICAL", (await check.FetSectionMappings.SingleAsync()).SectionCode);
            }
        });
    }

    private sealed class CountingSubjectAliasStore(ISubjectAliasStore inner) : ISubjectAliasStore
    {
        private int _listCalls;
        public int ListCalls => Volatile.Read(ref _listCalls);
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<SubjectAlias>> FirstResult { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<SubjectAlias>> ListByCycleAsync(string cycleCode, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _listCalls) == 1)
            {
                FirstStarted.TrySetResult();
                return FirstResult.Task;
            }

            return inner.ListByCycleAsync(cycleCode, ct);
        }

        public Task UpsertAsync(string cycleCode, string rawAlias, string subjectCode, string source = "manual:fet",
            CancellationToken ct = default) =>
            inner.UpsertAsync(cycleCode, rawAlias, subjectCode, source, ct);
    }

    private const string Password = "Adm1n-passw0rd!";

    private static async Task<TestHost> CreateSignedInHostAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        await host.Services.GetRequiredService<AppSession>().InitializeAfterLoginAsync();
        host.Services.GetRequiredService<DatabaseLifecycle>().MarkOpen();
        return host;
    }

    [Fact]
    public async Task ContextBuiltFromSchoolYearProviderAndReflectsActiveYear()
    {
        using TestHost host = await CreateSignedInHostAsync();

        ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
        await yearProvider.SetActiveAsync("2024/2025");

        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();

        Assert.Equal("2024/2025", vm.Context.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, vm.Context.CycleCode);
        Assert.Equal("Import_Idle", vm.StatusKey);
        Assert.Null(vm.FailureMessage);
    }

    [Fact]
    public async Task MissingYearMissingCycleAndBothMissingProduceDistinctMessages()
    {
        using TestHost host = await CreateSignedInHostAsync();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        string yearMissingMsg = localizer.GetString("Import_Error_DESTINATION_YEAR_MISSING");
        string cycleMissingMsg = localizer.GetString("Import_Error_NO_USABLE_CYCLE");
        string bothMissingMsg = localizer.GetString("Import_Error_DESTINATION_CONTEXT_UNAVAILABLE");

        // Assert all 3 messages are distinct
        Assert.NotEqual(yearMissingMsg, cycleMissingMsg);
        Assert.NotEqual(yearMissingMsg, bothMissingMsg);
        Assert.NotEqual(cycleMissingMsg, bothMissingMsg);

        TrackingYearProvider emptyYearProvider = new() { ActiveYear = null };
        TrackingYearProvider validYearProvider = new() { ActiveYear = "2024/2025" };

        // Case 1: missing cycle (actor has no cycle)
        TrackingActorProvider noCycleActor = new(new ActorContext(1, string.Empty, new HashSet<string> { "directeur" }));
        ImportCenterViewModel vmCycleMissing = new(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            noCycleActor,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            localizer,
            validYearProvider,
            new RecordingErrorSink());

        await vmCycleMissing.RefreshStateAsync();

        Assert.Equal("Import_Failed", vmCycleMissing.StatusKey);
        Assert.Equal(cycleMissingMsg, vmCycleMissing.FailureMessage);
        Assert.All(vmCycleMissing.Cards, c =>
        {
            Assert.False(c.IsEnabled);
            Assert.Equal(cycleMissingMsg, c.DisabledReason);
        });

        // Case 2: missing year
        TrackingActorProvider validActor = new(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { "directeur" }));
        ImportCenterViewModel vmYearMissing = new(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            validActor,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            localizer,
            emptyYearProvider,
            new RecordingErrorSink());

        await vmYearMissing.RefreshStateAsync();
        Assert.Equal("Import_Failed", vmYearMissing.StatusKey);
        Assert.Equal(yearMissingMsg, vmYearMissing.FailureMessage);
        Assert.All(vmYearMissing.Cards, c =>
        {
            Assert.False(c.IsEnabled);
            Assert.Equal(yearMissingMsg, c.DisabledReason);
        });

        // Case 3: both missing
        TrackingActorProvider emptyActorProvider = new(new ActorContext(1, string.Empty, new HashSet<string> { "directeur" }));
        ImportCenterViewModel vmBothMissing = new(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            emptyActorProvider,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            localizer,
            emptyYearProvider,
            new RecordingErrorSink());

        await vmBothMissing.RefreshStateAsync();
        Assert.Equal("Import_Failed", vmBothMissing.StatusKey);
        Assert.Equal(bothMissingMsg, vmBothMissing.FailureMessage);
        Assert.All(vmBothMissing.Cards, c =>
        {
            Assert.False(c.IsEnabled);
            Assert.Equal(bothMissingMsg, c.DisabledReason);
        });
    }

    [Fact]
    public async Task RecoveryFromDestinationFailureResetsStatusToIdle()
    {
        using TestHost host = await CreateSignedInHostAsync();
        TrackingYearProvider yearProvider = new() { ActiveYear = null };
        TrackingActorProvider actor = new(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { "directeur" }));

        ImportCenterViewModel vm = new(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            actor,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            yearProvider,
            new RecordingErrorSink());

        await vm.RefreshStateAsync();
        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.NotNull(vm.FailureMessage);

        // Recover: year becomes available
        yearProvider.ActiveYear = "2025/2026";
        await vm.RefreshStateAsync();

        Assert.Equal("Import_Idle", vm.StatusKey);
        Assert.Null(vm.FailureMessage);
    }

    [Fact]
    public async Task CommitPreservesCommittedStatusWithoutBeingOverwrittenByRefresh()
    {
        using TestHost host = await CreateSignedInHostAsync();
        ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
        await yearProvider.SetActiveAsync("2026/2027");

        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();

        vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.MassarStudents);
        vm.SetPreviewForTesting(
            new ImportReviewReport(
                ImportKind.MassarStudents, "test.xlsx", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), CanCommit: true),
            [new ImportRow(1, new Dictionary<string, string?>
            {
                ["code"] = "G155049847",
                ["full_name"] = "تلميذ اختبار",
                ["level"] = "الأولى إعدادي",
            })]);

        await vm.CommitAsync(default);

        Assert.Equal("Import_Committed", vm.StatusKey);
        Assert.Null(vm.FailureMessage);
    }

    [Fact]
    public async Task CommitAsyncClearsStageTokenAndDisablesCanCommit()
    {
        using TestHost host = await CreateSignedInHostAsync();
        ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
        await yearProvider.SetActiveAsync("2026/2027");

        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();

        vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.MassarStudents);
        vm.SetPreviewForTesting(
            new ImportReviewReport(
                ImportKind.MassarStudents, "test.xlsx", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), CanCommit: true),
            [new ImportRow(1, new Dictionary<string, string?>
            {
                ["code"] = "G155049847",
                ["full_name"] = "تلميذ اختبار",
                ["level"] = "الأولى إعدادي",
            })]);

        Assert.True(vm.CanCommit);
        Assert.True(vm.Review?.CanCommit);

        await vm.CommitAsync(default);

        Assert.Equal("Import_Committed", vm.StatusKey);
        Assert.Null(vm.StageTokenForTesting);
        Assert.False(vm.Review?.CanCommit);
        Assert.False(vm.CanCommit);
    }

    [Fact]
    public async Task RepeatedSingleFilePreviewDiscardsPreviousStageToken()
    {
        using TestHost host = new();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        var clock = new AcademicYear2025Clock();
        var stages = new ImportStageStore(clock);
        ImportPipeline pipeline = new(
            [new FixedImportReader(
            [
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" }),
            ])],
            [new PassingValidator()],
            [new SuccessfulCommitter(ImportKind.MassarStudents)],
            TestActorProvider.Admin(),
            localizer.GetString,
            stages: stages,
            clock: clock);
        ImportCenterViewModel vm = CreateImportVm(
            host, pipeline, localizer, new RecordingErrorSink(), clock);
        vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.MassarStudents);
        vm.FilePath = "students.xlsx";

        await vm.PreviewAsync(default);
        ImportStageToken firstToken = vm.StageTokenForTesting!;

        await vm.PreviewAsync(default);

        Assert.Equal(1, stages.GetUsage().LiveStages);
        var (_, failure) = await pipeline.CommitAsync(firstToken);
        Assert.Equal(ImportErrorCodes.StageExpired, failure?.Code);
        Assert.NotNull(vm.StageTokenForTesting);

        vm.FilePath = "replacement.xlsx";

        Assert.False(vm.CanCommit);
        Assert.False(vm.CommitCommand.CanExecute(null));
        Assert.Equal(default, stages.GetUsage());
    }

    [Fact]
    public async Task ChangingSingleFileDuringFailedCommitDiscardsReleasedStage()
    {
        using TestHost host = new();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        var clock = new AcademicYear2025Clock();
        var stages = new ImportStageStore(clock);
        var committer = new ThrowingCommitter(new OperationCanceledException());
        ImportPipeline pipeline = new(
            [new FixedImportReader(
            [
                new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" }),
            ])],
            [new PassingValidator()],
            [committer],
            TestActorProvider.Admin(),
            localizer.GetString,
            stages: stages,
            clock: clock);
        using ImportCenterViewModel vm = CreateImportVm(
            host, pipeline, localizer, new RecordingErrorSink(), clock);
        vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.MassarStudents);
        vm.FilePath = "students.xlsx";
        committer.BeforeThrow = () => vm.FilePath = "replacement.xlsx";

        await vm.PreviewAsync(default);
        ImportStageToken token = Assert.IsType<ImportStageToken>(vm.StageTokenForTesting);
        await vm.CommitAsync(default);

        Assert.Equal("replacement.xlsx", vm.FilePath);
        Assert.False(vm.CanCommit);
        Assert.Equal(default, stages.GetUsage());
        Assert.Null(stages.Claim(token, out string? errorCode));
        Assert.Equal(ImportErrorCodes.StageExpired, errorCode);
    }

    [Fact]
    public async Task MassarStudentsCommitDetectsDepartedStudentsFromTypedCoverageWithoutKeptRows()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        await host.Services.GetRequiredService<IStudentRepository>().InsertAsync(new Student
        {
            Code = "DEPARTED-001",
            FullName = "Departed Student",
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Collegial,
            Section = "1APIC-1",
        });

        IReadOnlyList<ImportRow> rows =
        [
            new ImportRow(1, new Dictionary<string, string?>(
                StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "PRESENT-001",
                ["section"] = "1APIC-1",
            }),
        ];
        StudentRosterCoverage coverage = DepartedStudentsDetector.ExtractCoverage(rows);
        ImportPipeline pipeline = new(
            [new FixedImportReader(rows)],
            [new PassingValidator()],
            [new SuccessfulCommitter(ImportKind.MassarStudents, coverage)],
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<ILocalizer>().GetString);
        ImportCenterViewModel vm = CreateImportVm(
            host,
            pipeline,
            host.Services.GetRequiredService<ILocalizer>(),
            new RecordingErrorSink());
        await vm.RefreshStateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.MassarStudents);
        vm.FilePath = "students.xlsx";

        await vm.PreviewAsync(default);
        await vm.CommitAsync(default);

        DepartedStudentItem departed = Assert.Single(vm.DepartedStudents);
        Assert.Equal("DEPARTED-001", departed.Code);
        Assert.Equal("1APIC-1", departed.Section);
    }

    [Fact]
    public async Task FetPreviewPopulatesCycleSwitchBannerFromTypedFetSummary()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        var stages = new ImportStageStore();
        FetTimetableSummary summary = new()
        {
            SkippedOtherCycleSlots = 1,
            SkippedOtherCycleCodes = [CycleCodes.Qualifiant],
        };
        ImportPipeline pipeline = new(
            [new FixedImportReader(
            [
                new ImportRow(
                    1,
                    new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["activity"] = "A1",
                    }),
            ])],
            [new FetSummaryValidator(summary)],
            [new SuccessfulCommitter(ImportKind.FetTimetable)],
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<ILocalizer>().GetString,
            stages: stages);
        ImportCenterViewModel vm = CreateGradesImportVm(
            host,
            pipeline,
            new FakeCycleProvider(
                (CycleCodes.Collegial, "الثانوي الإعدادي", true, "import"),
                (CycleCodes.Qualifiant, "الثانوي التأهيلي", true, "import")));
        await vm.RefreshStateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.FetTimetable);
        vm.FilePath = "other-cycle.fet";

        await vm.PreviewAsync(default);

        Assert.True(vm.IsSwitchBannerVisible);
        Assert.True(vm.CanSwitch);
        Assert.Contains("الثانوي التأهيلي", vm.SwitchTargetText);
        Assert.NotNull(vm.StageTokenForTesting);
    }

    [Fact]
    public async Task CommitCommandExecutesCommitAndPersistsStudentsWhenInvokedThroughGuardedCommand()
    {
        using TestHost host = await CreateSignedInHostAsync();
        ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
        await yearProvider.SetActiveAsync("2026/2027");

        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();

        vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.MassarStudents);
        var rows = new List<ImportRow>
        {
            new(1, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "G155049846",
                ["first_name"] = "يونس",
                ["family_name"] = "الرفاعي",
                ["gender"] = "ذكر",
                ["birth_date"] = "2009-06-03",
                ["section"] = "1APIC-1",
                ["level"] = "الأولى إعدادي مسار دولي",
                ["school_name"] = "الثانوية التأهيلية تالمست",
                ["schoolYear"] = "2026/2027",
            })
        };
        vm.SetPreviewForTesting(
            new ImportReviewReport(
                ImportKind.MassarStudents, "ListEleve_20261002.xlsx", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), CanCommit: true),
            rows);

        Assert.True(vm.CommitCommand.CanExecute(null));
        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

        Assert.Equal("Import_Committed", vm.StatusKey);
        Assert.Null(vm.FailureMessage);
        Assert.Equal(1, vm.SelectedCard.RecordCount);
    }

    [Fact]
    public async Task HasReviewReflectsPreviewAndNotifiesView()
    {
        using TestHost host = await CreateSignedInHostAsync();
        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.RefreshStateAsync();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.False(vm.HasReview);

        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.MassarStudents, "test.xlsx", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), CanCommit: true));

        Assert.True(vm.HasReview);
        Assert.Contains(nameof(vm.HasReview), changed);
    }

    [Fact]
    public async Task ActivateAsyncLoadsContextOnNavigation()
    {
        using TestHost host = await CreateSignedInHostAsync();

        ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
        await yearProvider.SetActiveAsync("2024/2025");

        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        Assert.Equal(string.Empty, vm.Context.SchoolYear);

        await vm.ActivateAsync();

        Assert.Equal("2024/2025", vm.Context.SchoolYear);
        Assert.Equal("Import_Idle", vm.StatusKey);
        Assert.Null(vm.FailureMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task YearSwitchChangesContextOnNextNavigation()
    {
        using TestHost host = await CreateSignedInHostAsync();

        ISchoolYearProvider yearProvider = host.Services.GetRequiredService<ISchoolYearProvider>();
        await yearProvider.SetActiveAsync("2024/2025");

        ImportCenterViewModel vm1 = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm1.RefreshStateAsync();
        Assert.Equal("2024/2025", vm1.Context.SchoolYear);

        await yearProvider.SetActiveAsync("2026/2027");

        ImportCenterViewModel vm2 = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm2.RefreshStateAsync();
        Assert.Equal("2026/2027", vm2.Context.SchoolYear);
    }

    [Fact]
    public void ExportReportFailureIsReportedViaErrorSinkAndNotRethrown()
    {
        using TestHost host = new();
        RecordingErrorSink sink = new();
        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            sink)
        {
            SaveFilePicker = () => throw new IOException("disk failure"),
        };

        var report = new ImportReviewReport(
            ImportKind.MassarStudents,
            "test.csv",
            TotalRows: 1,
            ValidRows: 0,
            Rejects: [new RowReject(1, "ERR", "Invalid row")],
            UnmappableCodes: [],
            CanCommit: false);
        vm.SetPreviewForTesting(report);

        Assert.True(vm.ExportReportCommand.CanExecute(null));
        var ex = Record.Exception(() => vm.ExportReportCommand.Execute(null));

        Assert.Null(ex);
        Assert.Single(sink.Reported);
    }

    [Fact]
    public async Task ClearStudentsCallsTheYearClearService()
    {
        using TestHost host = await CreateSignedInHostAsync();
        var yearClear = new RecordingYearClear(2);
        var prompts = new RecordingPrompts();
        ImportCenterViewModel vm = new(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            yearClear,
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            prompts,
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink());
        vm.Context = new ImportContext("2025/2026", CycleCodes.Collegial, "INST1", 1);
        ImportTypeCardViewModel card = vm.Cards.First(c => c.Kind == ImportKind.MassarStudents);
        card.RecordCount = 2;
        vm.SelectedCard = card;

        Assert.True(vm.ClearCommand.CanExecute(null));
        await ((IAsyncRelayCommand)vm.ClearCommand).ExecuteAsync(null);

        Assert.Equal(["2025/2026"], yearClear.Years);
        Assert.Contains(prompts.Toasts, toast => toast.Contains('2'));
    }

    [Fact]
    public async Task ClearDataAsyncDiscardsActiveSingleStageTokenEvenWhenContextIsUnchanged()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2025/2026");
        var clock = new AcademicYear2025Clock();
        var stages = new ImportStageStore(clock);
        var yearClear = new RecordingYearClear(3);
        var prompts = new RecordingPrompts();
        ImportPipeline pipeline = new(
            [new FixedImportReader([new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })])],
            [new PassingValidator()],
            [new SuccessfulCommitter(ImportKind.MassarStudents)],
            TestActorProvider.Admin(),
            host.Services.GetRequiredService<ILocalizer>().GetString,
            stages: stages,
            clock: clock);
        using ImportCenterViewModel vm = new(
            pipeline,
            host.Services.GetRequiredService<IStudentRepository>(),
            yearClear,
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            prompts,
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink());

        await vm.RefreshStateAsync();
        ImportTypeCardViewModel card = vm.Cards.Single(c => c.Kind == ImportKind.MassarStudents);
        card.RecordCount = 3;
        vm.SelectedCard = card;
        vm.FilePath = "students.xlsx";
        await vm.PreviewAsync(default);
        ImportStageToken token = Assert.IsType<ImportStageToken>(vm.StageTokenForTesting);
        Assert.Equal(1, stages.GetUsage().LiveStages);

        await ((IAsyncRelayCommand)vm.ClearCommand).ExecuteAsync(null);

        Assert.Null(vm.Review);
        Assert.Null(vm.StageTokenForTesting);
        Assert.Empty(vm.UnmappableCodes);
        Assert.Equal(default, stages.GetUsage());
        Assert.Null(stages.Claim(token, out string? claimError));
        Assert.Equal(ImportErrorCodes.StageExpired, claimError);
    }

    [Fact]
    public async Task CommitUserFacingFailureShowsTheLocalizedReferenceAndNotTheExceptionText()
    {
        using TestHost host = new();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        const string FixedId = "IMPORT01";
        var clock = new AcademicYear2025Clock();
        ImportPipeline pipeline = new(
            Array.Empty<IImportReader>(),
            [new PassingValidator()],
            [new ThrowingCommitter(new BusinessRuleException("internal import detail"))],
            TestActorProvider.Admin(),
            localizer.GetString,
            logFailure: _ => FixedId,
            stages: new ImportStageStore(clock),
            clock: clock);
        var vm = CreateImportVm(host, pipeline, localizer, CreateErrorSink(localizer, FixedId), clock);
        vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);
        vm.SetPreviewForTesting(GoodReview(), [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })]);

        await vm.CommitAsync(default);

        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.NotNull(vm.FailureMessage);
        Assert.Contains(localizer.GetString("Import_Error_IMPORT_ROLLBACK"), vm.FailureMessage);
        Assert.Contains(FixedId, vm.FailureMessage);
        Assert.DoesNotContain("internal import detail", vm.FailureMessage);
        Assert.Null(vm.StageTokenForTesting);
        Assert.False(vm.CommitCommand.CanExecute(null));
    }

    [Fact]
    public async Task CommitDatabaseFailureShowsTheLocalizedDatabaseMessageWithAReferenceId()
    {
        using TestHost host = new();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        const string FixedId = "DBERR001";
        var toasts = new List<string>();
        host.Services.GetRequiredService<IMessageService>().ToastRaised +=
            (_, toast) => toasts.Add(toast.Message);
        CommandErrorSink sink = CreateErrorSink(localizer, FixedId);
        var databaseError = new DbUpdateException(
            "db update failed", new SqliteException("UNIQUE constraint failed: t.col", 19, 2067));
        var clock = new AcademicYear2025Clock();
        ImportPipeline pipeline = new(
            Array.Empty<IImportReader>(),
            [new PassingValidator()],
            [new ThrowingCommitter(databaseError)],
            TestActorProvider.Admin(),
            localizer.GetString,
            stages: new ImportStageStore(clock),
            clock: clock);
        var vm = CreateImportVm(host, pipeline, localizer, sink, clock);
        vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);
        vm.SetPreviewForTesting(GoodReview(), [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })]);

        await vm.CommitAsync(default);

        string expected = localizer.GetString(KnownFailureKeys.DuplicateRecord)
            + " " + localizer.GetString(KnownFailureKeys.Reference, FixedId);
        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.Equal(expected, vm.FailureMessage);
        Assert.DoesNotContain("db update failed", vm.FailureMessage);
        Assert.Contains(expected, toasts);
    }

    [Fact]
    public async Task DestinationMismatchShowsHeaderGuidance()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2024/2025");
        var clock = new AcademicYear2024Clock();
        ImportCenterViewModel vm = CreateGradesImportVm(
            host,
            CreateGradesPipeline(host, NotesMetadata(year: "2025/2026"), clock),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            clock);
        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(c => c.Kind == ImportKind.Grades);
        string path = Path.Combine(host.DataDir, "NotesCC_20261002.xlsx");
        vm.FilePath = path;

        await vm.PreviewAsync(default);

        Assert.True(vm.IsSwitchBannerVisible);
        Assert.True(vm.CanSwitch);
        Assert.Equal(
            host.Services.GetRequiredService<ILocalizer>().GetString("Import_Switch_HeaderGuidance"),
            vm.HeaderGuidanceText);
    }

    [Fact]
    public async Task DestinationContextChangeInvalidatesPendingPreviewAndStageToken()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ImportCenterViewModel vm = CreateGradesImportVm(
            host,
            CreateGradesPipeline(host, NotesMetadata(year: "2026/2027")),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")));
        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(c => c.Kind == ImportKind.Grades);
        string path = Path.Combine(host.DataDir, "NotesCC_20261002.xlsx");
        vm.FilePath = path;

        await vm.PreviewAsync(default);

        Assert.NotNull(vm.Review);
        Assert.NotNull(vm.StageTokenForTesting);

        // Switch school year from the session
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2025/2026");
        await vm.RefreshStateAsync();

        Assert.Null(vm.Review);
        Assert.Null(vm.StageTokenForTesting);
        Assert.False(vm.CanCommit);
    }

    [Fact]
    public async Task SwitchBannerShowsWhenTheTargetCycleIsNotAllowed()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2024/2025");
        var clock = new AcademicYear2024Clock();
        ImportCenterViewModel vm = CreateGradesImportVm(
            host,
            CreateGradesPipeline(host, NotesMetadata(levelCode: "3AC"), clock),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            clock);
        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(c => c.Kind == ImportKind.Grades);
        vm.FilePath = Path.Combine(host.DataDir, "NotesCC_20261002.xlsx");

        await vm.PreviewAsync(default);

        Assert.True(vm.IsSwitchBannerVisible);
        Assert.False(vm.CanSwitch);
        Assert.True(vm.IsSwitchNotAllowed);
        Assert.Equal(
            host.Services.GetRequiredService<ILocalizer>().GetString("Import_Switch_CycleNotAllowed"),
            vm.SwitchNotAllowedText);

    }

    [Fact]
    public async Task SwitchBannerNotesWhenTheTargetDestinationHasNoStudents()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2024/2025");
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        var clock = new AcademicYear2024Clock();
        ImportCenterViewModel vm = CreateGradesImportVm(
            host,
            CreateGradesPipeline(host, NotesMetadata(year: "2025/2026"), clock),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            clock);
        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(c => c.Kind == ImportKind.Grades);
        vm.FilePath = Path.Combine(host.DataDir, "NotesCC_20261002.xlsx");

        await vm.PreviewAsync(default);

        Assert.True(vm.IsSwitchBannerVisible);
        Assert.True(vm.CanSwitch);
        Assert.True(vm.HasSwitchStudentsNote);
        Assert.Equal(
            localizer.GetString("Import_Switch_NoStudents", vm.SwitchTargetText),
            vm.SwitchStudentsNote);
        Assert.Contains("2025/2026", vm.SwitchTargetText);
    }

    [Fact]
    public async Task GradesCardRequiresStudentsAndThenShowsMarkCountAndStatus()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ImportCenterViewModel vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        await vm.ActivateAsync();
        Assert.Equal(ImportKind.MassarStudents, vm.RecommendedCard?.Kind);
        ImportTypeCardViewModel gradesCard = vm.Cards.Single(c => c.Kind == ImportKind.Grades);
        Assert.False(gradesCard.IsEnabled);
        Assert.Equal(
            host.Services.GetRequiredService<ILocalizer>().GetString("Import_Error_STUDENTS_REQUIRED"),
            gradesCard.DisabledReason);
        Assert.Equal(0, gradesCard.RecordCount);
        Assert.Equal(ImportCardStatus.NotImported, gradesCard.Status);

        await host.Services.GetRequiredService<IStudentRepository>().InsertAsync(new Student
        {
            Code = "SYN-001",
            FullName = "Synthetic Student",
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Collegial,
            Level = "1",
            SchoolName = "Synthetic School",
        });
        await host.Services.GetRequiredService<IGradeImportStore>()
            .EnsureSubjectsAsync(["الرياضيات (فرض 1)", "0019"]);
        await host.Services.GetRequiredService<IGradeStore>().SaveManyAsync(
        [
            new GradeRecord
            {
                SchoolYear = "2026/2027",
                CycleCode = CycleCodes.Collegial,
                StudentCode = "SYN-001",
                Section = "1APIC-1",
                Subject = "الرياضيات (فرض 1)",
                SubjectCode = "0019",
                Assessment = "EXAM_1",
                Grade = 15.5,
                Semester = "1",
                HasCellValue = true,
            },
        ], "1");

        await vm.RefreshStateAsync();

        Assert.Equal(ImportKind.PprTeachers, vm.RecommendedCard?.Kind);
        Assert.True(gradesCard.IsEnabled);
        Assert.Equal(1, gradesCard.RecordCount);
        Assert.Equal(ImportCardStatus.Imported, gradesCard.Status);
        Assert.Equal(
            host.Services.GetRequiredService<ILocalizer>().GetString("Import_Status_Imported"),
            gradesCard.StatusText);
    }

    [Fact]
    public async Task ImportHistoryShowsLedgerOutcomesAndDropsRowsWhenDestinationChanges()
    {
        using TestHost host = await CreateSignedInHostAsync();
        var years = host.Services.GetRequiredService<ISchoolYearProvider>();
        await years.SetActiveAsync("2024/2025");
        var actor = host.Services.GetRequiredService<IActorProvider>();
        var reader = new AttemptHistoryReader();
        var localizer = new ResxLocalizer { CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("fr") };
        using var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            actor, new FakeAuditReader([]), new RecordingPrompts(), localizer, years,
            new RecordingErrorSink(), gradeUndo: new FakeGradeImportUndo(),
            attemptHistory: new ImportBatchHistoryService(actor, years, reader));
        await vm.ActivateAsync();
        vm.IsRecentImportsExpanded = true;
        await vm.RecentImportsLoad!;

        Assert.Equal((actor.Current.UserId, "2024/2025", CycleCodes.Collegial), reader.RequestedScope);
        Assert.Equal(["Résultat incertain", "Interruption confirmée avant validation", "Importation réussie", "Échec de l’importation"],
            vm.ImportAttempts.Select(row => row.StatusText));
        ImportAttemptItem grade = vm.ImportAttempts[2];
        Assert.Equal(43, grade.Attempt.Id);
        Assert.True(vm.UndoGradeImportCommand.CanExecute(grade));
        Assert.False(vm.UndoGradeImportCommand.CanExecute(vm.ImportAttempts[0]));

        vm.Context = vm.Context with { CycleCode = CycleCodes.Qualifiant };
        Assert.Empty(vm.ImportAttempts);
        Assert.False(vm.UndoGradeImportCommand.CanExecute(grade));
    }

    private sealed class AttemptHistoryReader : IImportBatchHistoryReader
    {
        public (long Actor, string Year, string Cycle) RequestedScope { get; private set; }

        public Task<IReadOnlyList<ImportBatchSummary>> ListInScopeAsync(
            long actorUserId, string schoolYear, string cycleCode, int maxCount, CancellationToken ct = default)
        {
            RequestedScope = (actorUserId, schoolYear, cycleCode);
            ImportBatchSummary Make(long id, ImportBatchStatus status, int? gradeBatchId = null) =>
                new(id, status, DateTime.UnixEpoch, null, "Grades", schoolYear, cycleCode, "NotesCC.xlsx",
                    null, 0, 0, 0, null, gradeBatchId, "none");
            return Task.FromResult<IReadOnlyList<ImportBatchSummary>>([
                Make(45, ImportBatchStatus.Started), Make(44, ImportBatchStatus.Interrupted),
                Make(43, ImportBatchStatus.Succeeded, 7), Make(42, ImportBatchStatus.Failed),
            ]);
        }

        public Task<ImportBatchSummary?> FindOwnAsync(long batchId, long actorUserId, CancellationToken ct = default) =>
            Task.FromResult<ImportBatchSummary?>(null);
    }

    [Fact]
    public async Task RecentImportsIncludeGradesAndOfferUndoOnTheLatestBatch()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2024/2025");
        var audit = new FakeAuditReader(
        [
            new AuditLogEntry
            {
                Id = 2,
                UtcAt = new DateTime(2026, 10, 2, 8, 0, 0, DateTimeKind.Utc),
                Action = AuditAction.Imported,
                EntityType = "Grade",
                EntityId = "7",
                CycleCode = CycleCodes.Collegial,
                Reason = "NotesCC_1.xlsx",
            },
            new AuditLogEntry
            {
                Id = 1,
                UtcAt = new DateTime(2026, 10, 1, 8, 0, 0, DateTimeKind.Utc),
                Action = AuditAction.Imported,
                EntityType = "Student",
                EntityId = "MassarStudents",
            },
        ]);
        var undo = new FakeGradeImportUndo();
        RecordingPrompts prompts = new();
        var vm = new ImportCenterViewModel(
            pipeline: host.Services.GetRequiredService<ImportPipeline>(),
            studentRepo: host.Services.GetRequiredService<IStudentRepository>(),
            studentYearClear: host.Services.GetRequiredService<IStudentYearClear>(),
            schoolIdentityStore: host.Services.GetRequiredService<ISchoolIdentityStore>(),
            actorProvider: host.Services.GetRequiredService<IActorProvider>(),
            auditReader: audit,
            prompts: prompts,
            localizer: host.Services.GetRequiredService<ILocalizer>(),
            schoolYearProvider: host.Services.GetRequiredService<ISchoolYearProvider>(),
            errors: new RecordingErrorSink(),
            gradeService: host.Services.GetRequiredService<GradeService>(),
            gradeUndo: undo);

        await vm.RefreshStateAsync();

        Assert.Empty(audit.RequestedEntityTypes);
        vm.IsRecentImportsExpanded = true;
        await vm.RecentImportsLoad!;
        Assert.Equal(["Student", "Grade", "Absence", "ImportRun"], audit.RequestedEntityTypes);
        Assert.Equal(2, vm.RecentImports.Count);
        RecentImportItem grade = vm.RecentImports.First(item => item.IsGrade);
        Assert.True(grade.CanUndo);
        Assert.True(vm.UndoGradeImportCommand.CanExecute(grade));
        Assert.False(vm.RecentImports.Single(item => !item.IsGrade).CanUndo);

        await ((IAsyncRelayCommand)vm.UndoGradeImportCommand).ExecuteAsync(grade);

        Assert.Equal(("2024/2025", 7), Assert.Single(undo.Undone));
        Assert.Equal(2, audit.RequestedEntityTypes.Count / 4);
        Assert.False(vm.RecentImports.First(item => item.IsGrade).CanUndo);
        Assert.Equal("Import_UndoDone", vm.StatusKey);
        Assert.Contains(prompts.Toasts, toast => toast.Contains("تم التراجع"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewerHistoryRefreshWinsOverAnOlderInFlightLoad(bool olderLoadFails)
    {
        using TestHost host = await CreateSignedInHostAsync();
        GatedAuditReader audit = new();
        RecordingErrorSink errors = new();
        await WpfTestApp.Run(async () =>
        {
            using var vm = new ImportCenterViewModel(
                host.Services.GetRequiredService<ImportPipeline>(),
                host.Services.GetRequiredService<IStudentRepository>(),
                host.Services.GetRequiredService<IStudentYearClear>(),
                host.Services.GetRequiredService<ISchoolIdentityStore>(),
                host.Services.GetRequiredService<IActorProvider>(),
                audit,
                host.Services.GetRequiredService<IUserPrompts>(),
                host.Services.GetRequiredService<ILocalizer>(),
                host.Services.GetRequiredService<ISchoolYearProvider>(),
                errors);
            await vm.RefreshStateAsync();
            vm.IsRecentImportsExpanded = true;
            Task firstLoad = vm.RecentImportsLoad!;
            await audit.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await vm.RefreshStateAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(2, Assert.Single(vm.RecentImports).Entry.Id);
            if (olderLoadFails)
            {
                audit.FirstResult.SetException(new InvalidOperationException("Superseded history failure."));
            }
            else
            {
                audit.FirstResult.SetResult([new AuditLogEntry { Id = 1, EntityType = "Student" }]);
            }
            await firstLoad.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(2, Assert.Single(vm.RecentImports).Entry.Id);
            Assert.Empty(errors.Reported);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposingPageCancelsAnInFlightHistoryLoad(bool failAfterDispose)
    {
        using TestHost host = new();
        GatedAuditReader audit = new();
        RecordingErrorSink errors = new();
        await WpfTestApp.Run(async () =>
        {
            var vm = new ImportCenterViewModel(
                host.Services.GetRequiredService<ImportPipeline>(),
                host.Services.GetRequiredService<IStudentRepository>(),
                host.Services.GetRequiredService<IStudentYearClear>(),
                host.Services.GetRequiredService<ISchoolIdentityStore>(),
                host.Services.GetRequiredService<IActorProvider>(),
                audit,
                host.Services.GetRequiredService<IUserPrompts>(),
                host.Services.GetRequiredService<ILocalizer>(),
                host.Services.GetRequiredService<ISchoolYearProvider>(),
                errors);
            vm.IsRecentImportsExpanded = true;
            Task load = vm.RecentImportsLoad!;
            await audit.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            vm.Dispose();
            if (failAfterDispose)
            {
                audit.FirstResult.SetException(new InvalidOperationException("Late history failure."));
            }
            else
            {
                audit.FirstResult.SetResult([new AuditLogEntry { Id = 1, EntityType = "Student" }]);
            }
            await load.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(vm.RecentImports);
            Assert.Empty(errors.Reported);
        });
    }

    [Fact]
    public async Task UndoConflictListsTheDriftedGradeIds()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2024/2025");
        var audit = new FakeAuditReader(
        [
            new AuditLogEntry
            {
                Id = 1,
                UtcAt = new DateTime(2026, 10, 2, 8, 0, 0, DateTimeKind.Utc),
                Action = AuditAction.Imported,
                EntityType = "Grade",
                EntityId = "7",
                CycleCode = CycleCodes.Collegial,
            },
        ]);
        var undo = new FakeGradeImportUndo
        {
            Result = new GradeUndoResult(
                false, 7, 0, 0, ImportErrorCodes.GradeUndoConflict, [101, 102]),
        };
        var vm = new ImportCenterViewModel(
            pipeline: host.Services.GetRequiredService<ImportPipeline>(),
            studentRepo: host.Services.GetRequiredService<IStudentRepository>(),
            studentYearClear: host.Services.GetRequiredService<IStudentYearClear>(),
            schoolIdentityStore: host.Services.GetRequiredService<ISchoolIdentityStore>(),
            actorProvider: host.Services.GetRequiredService<IActorProvider>(),
            auditReader: audit,
            prompts: new RecordingPrompts(),
            localizer: host.Services.GetRequiredService<ILocalizer>(),
            schoolYearProvider: host.Services.GetRequiredService<ISchoolYearProvider>(),
            errors: new RecordingErrorSink(),
            gradeUndo: undo);

        await vm.RefreshStateAsync();
        vm.IsRecentImportsExpanded = true;
        await vm.RecentImportsLoad!;
        RecentImportItem grade = Assert.Single(vm.RecentImports);
        await ((IAsyncRelayCommand)vm.UndoGradeImportCommand).ExecuteAsync(grade);

        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.Contains("101, 102", vm.FailureMessage);
    }

    [Fact]
    public void ExportedRejectsUseExcelRowNumbersAndAnAssessmentColumn()
    {
        using TestHost host = new();
        string path = Path.Combine(host.DataDir, "rejects.csv");
        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink())
        {
            SaveFilePicker = () => path,
        };
        vm.SetPreviewForTesting(new ImportReviewReport(
            ImportKind.Grades,
            "NotesCC.xlsx",
            TotalRows: 2,
            ValidRows: 1,
            Rejects:
            [
                new RowReject(18, ImportErrorCodes.InvalidGrade, "النقطة خارج المجال.")
                {
                    Field = "EXAM_1",
                },
            ],
            UnmappableCodes: [],
            CanCommit: false));

        vm.ExportReportCommand.Execute(null);

        string csv = File.ReadAllText(path);
        Assert.Contains("رقم الصف في Excel", csv);
        Assert.Contains("التقييم", csv);
        Assert.Contains("الفرض الأول", csv);
        Assert.Contains("18,\"الفرض الأول\"", csv);
    }

    private static async Task<TestHost> CreateSignedInHostWithStudentAsync()
    {
        TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<IStudentRepository>().InsertAsync(new Student
        {
            Code = "SYN-001",
            FullName = "Synthetic Student",
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Collegial,
            Level = "1",
            SchoolName = "Synthetic School",
        });
        return host;
    }

    private static ImportPipeline CreateGradesPipeline(
        TestHost host,
        IReadOnlyDictionary<string, string?> metadata,
        TimeProvider? clock = null)
    {
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        return new ImportPipeline(
            [new FixedGradesReader(metadata)],
            [new FixedGradesValidator()],
            [new NoopGradesCommitter()],
            host.Services.GetRequiredService<IActorProvider>(),
            localizer.GetString,
            clock: clock,
            stages: clock is null ? null : new ImportStageStore(clock));
    }

    private static Dictionary<string, string?> NotesMetadata(
        string year = "2024/2025",
        string levelCode = "2AC")
    {
        return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [NotesCcMetadataKeys.LevelCode] = levelCode,
            [NotesCcMetadataKeys.YearLabel] = year,
            [NotesCcMetadataKeys.TeachingType] = "1",
            [NotesCcMetadataKeys.SubjectCode] = "0019",
            [NotesCcMetadataKeys.Session] = "الدورة الأولى",
            [NotesCcMetadataKeys.Markers] = "G:#1#",
            [NotesCcMetadataKeys.AssessmentHeaders] = "G:الفرض الأول",
        };
    }

    private static ImportCenterViewModel CreateGradesImportVm(
        TestHost host,
        ImportPipeline pipeline,
        ICycleProvider cycleProvider,
        TimeProvider? clock = null) =>
        new(
            pipeline,
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink(),
            cycleProvider,
            clock: clock);

    private static ImportCenterViewModel CreateImportVm(
        TestHost host, ImportPipeline pipeline, ILocalizer localizer, ICommandErrorSink sink,
        TimeProvider? clock = null) =>
        new(
            pipeline,
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            TestActorProvider.Admin(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            localizer,
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            sink,
            clock: clock);

    private static CommandErrorSink CreateErrorSink(ILocalizer localizer, string fixedId) =>
        new(new WpfMessageService(localizer), localizer, () => fixedId, new LoggerConfiguration().CreateLogger());

    private sealed class AcademicYear2024Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2024, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static ImportReviewReport GoodReview() =>
        new(ImportKind.MassarStudents, "f.csv", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), true);

    private sealed class FixedImportReader(IReadOnlyList<ImportRow> rows) : IImportReader
    {
        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult(rows);
    }

    private sealed class PassingValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                Kind, fileName, rows.Count, rows.Count, Array.Empty<RowReject>(), Array.Empty<string>(), true));
    }

    private sealed class FetSummaryValidator(FetTimetableSummary summary) : IImportValidator
    {
        public ImportKind Kind => ImportKind.FetTimetable;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                Kind,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true)
            {
                FetSummary = summary,
            });
    }

    private sealed class SuccessfulCommitter(
        ImportKind kind,
        StudentRosterCoverage? studentCoverage = null) : IImportCommitter
    {
        public ImportKind Kind => kind;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportCommitResult(
                Kind,
                review.FileName,
                validRows.Count,
                0,
                Array.Empty<RowReject>(),
                ImportSaveState.FullySaved)
            {
                StudentCoverage = studentCoverage,
            });
    }

    private sealed class ThrowingCommitter(Exception error) : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;
        public Action? BeforeThrow { get; set; }

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default)
        {
            BeforeThrow?.Invoke();
            return Task.FromException<ImportCommitResult>(error);
        }
    }

    private sealed class FixedGradesReader(IReadOnlyDictionary<string, string?> metadata) : IKindImportReader
    {
        private static readonly IReadOnlyList<ImportRow> Rows =
        [
            new(18, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "SYN-001",
                ["massar.studentId"] = "9001",
                ["mark.EXAM_1"] = "12",
                ["absence.EXAM_1"] = null,
            }),
        ];

        public ImportKind Kind => ImportKind.Grades;

        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult(Rows);

        public Task<ImportReadResult> ReadWithMetadataAsync(
            string path, CancellationToken ct = default) =>
            Task.FromResult(new ImportReadResult(Rows, metadata));
    }

    private sealed class FixedGradesValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                ImportKind.Grades,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true));
    }

    private sealed class NoopGradesCommitter : IImportCommitter
    {
        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportCommitResult(
                ImportKind.Grades, review.FileName, validRows.Count, 0,
                Array.Empty<RowReject>(), ImportSaveState.FullySaved));
    }

    private sealed class FakeCycleProvider : ICycleProvider
    {
        private readonly IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)> _cycles;

        public FakeCycleProvider(
            params (string CycleCode, string LabelAr, bool IsActive, string Capability)[] cycles) =>
            _cycles = cycles;

        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
            CancellationToken ct = default) => Task.FromResult(_cycles);

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(_cycles.FirstOrDefault(c => c.IsActive).CycleCode);

        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class RecordingYearClear(int deleted) : IStudentYearClear
    {
        public List<string> Years { get; } = [];

        public Task<int> DeleteByYearAsync(string schoolYear, CancellationToken ct = default)
        {
            Years.Add(schoolYear);
            return Task.FromResult(deleted);
        }
    }

    private sealed class RecordingPrompts : IUserPrompts
    {
        public List<string> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add(message);
    }

    private sealed class FakeAuditReader(IReadOnlyList<AuditLogEntry> entries) : IAuditReader
    {
        public List<string> RequestedEntityTypes { get; } = [];

        public Task<AuditLogEntry?> GetAsync(int id, CancellationToken cancellationToken = default) =>
            Task.FromResult(entries.FirstOrDefault(entry => entry.Id == id));

        public Task<IReadOnlyList<AuditLogEntry>> ListAsync(
            string? entityType = null,
            string? entityId = null,
            DateTime? fromUtc = null,
            DateTime? toUtc = null,
            int page = 1,
            int pageSize = 50,
            AuditAction? action = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuditLogEntry>>(
                [.. entries.Where(entry => entityType is null || entry.EntityType == entityType)]);

        public Task<IReadOnlyList<AuditLogEntry>> ListAsync(
            IReadOnlyCollection<string> entityTypes,
            string? entityId = null,
            DateTime? fromUtc = null,
            DateTime? toUtc = null,
            int page = 1,
            int pageSize = 50,
            AuditAction? action = null,
            CancellationToken cancellationToken = default)
        {
            RequestedEntityTypes.AddRange(entityTypes);
            return Task.FromResult<IReadOnlyList<AuditLogEntry>>(
                [.. entries.Where(entry => entityTypes.Contains(entry.EntityType))]);
        }

        public Task<bool> RestoreAsync(
            string entityType, string entityId, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class GatedAuditReader : IAuditReader
    {
        private int _calls;
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<IReadOnlyList<AuditLogEntry>> FirstResult { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AuditLogEntry?> GetAsync(int id, CancellationToken cancellationToken = default) =>
            Task.FromResult<AuditLogEntry?>(null);

        public Task<IReadOnlyList<AuditLogEntry>> ListAsync(
            string? entityType = null, string? entityId = null, DateTime? fromUtc = null,
            DateTime? toUtc = null, int page = 1, int pageSize = 50, AuditAction? action = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<AuditLogEntry>> ListAsync(
            IReadOnlyCollection<string> entityTypes, string? entityId = null, DateTime? fromUtc = null,
            DateTime? toUtc = null, int page = 1, int pageSize = 50, AuditAction? action = null,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                FirstStarted.TrySetResult();
                return FirstResult.Task;
            }

            return Task.FromResult<IReadOnlyList<AuditLogEntry>>(
                [new AuditLogEntry { Id = 2, EntityType = "Student" }]);
        }

        public Task<bool> RestoreAsync(
            string entityType, string entityId, string? reason, CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }

    private sealed class FakeGradeImportUndo : IGradeImportUndo
    {
        public GradeUndoResult Result { get; set; } = new(true, 7, 0, 0);

        public List<(string Year, int BatchId)> Undone { get; } = [];

        public Task<GradeUndoResult> UndoLatestAsync(
            string schoolYear, int batchId, CancellationToken ct = default)
        {
            Undone.Add((schoolYear, batchId));
            return Task.FromResult(Result);
        }

        public Task<IReadOnlySet<int>> ListUndoableAsync(
            string schoolYear, IReadOnlyCollection<int> batchIds, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<int>>(batchIds.Where(id =>
                !Undone.Contains((schoolYear, id)) || !Result.Undone).ToHashSet());
    }

    private sealed class TrackingYearProvider : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; }
        public event Action<string>? ActiveYearChanged;
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class TrackingActorProvider : IActorProvider
    {
        public ActorContext Current { get; }
        public TrackingActorProvider(ActorContext current) => Current = current;
    }

    [Fact]
    public void AbsencesCardConfigurationAndProperties()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        var localizer = host.Services.GetRequiredService<ILocalizer>();

        ImportTypeCardViewModel absencesCard = vm.Cards.Single(c => c.Kind == ImportKind.Absences);
        Assert.Equal("Massar (*.xlsx)|*.xlsx", absencesCard.FileFilter);
        Assert.Equal(localizer.GetString("Import_Card_Absences_CountUnit"), absencesCard.RecordCountLabel);
        Assert.True(absencesCard.ShowStatus);
        Assert.True(absencesCard.IsEnabled);
    }

    [Fact]
    public async Task AbsencesCardPrerequisitesAndCounterRefresh()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        var dbFactory = host.Services.GetRequiredService<IDbContextFactory<Pencil2.Infrastructure.Data.Pencil2DbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
        }

        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        var localizer = host.Services.GetRequiredService<ILocalizer>();

        // When no students exist, Absences card is disabled with STUDENTS_REQUIRED after state refresh
        await vm.ActivateAsync();
        ImportTypeCardViewModel absencesCard = vm.Cards.Single(c => c.Kind == ImportKind.Absences);
        Assert.False(absencesCard.IsEnabled);
        Assert.Equal(localizer.GetString("Import_Error_STUDENTS_REQUIRED"), absencesCard.DisabledReason);

        // Seed a student for active year
        var studentRepo = host.Services.GetRequiredService<IStudentRepository>();
        await studentRepo.InsertAsync(new Student
        {
            Code = "SYN-ABS-01",
            FullName = "Absence Student",
            SchoolYear = vm.Context.SchoolYear,
            CycleCode = vm.Context.CycleCode,
        });

        await vm.RefreshStateAsync();
        Assert.True(absencesCard.IsEnabled);
        Assert.Null(absencesCard.DisabledReason);
        Assert.Equal(ImportCardStatus.NotImported, absencesCard.Status);
    }

    [Fact]
    public async Task AbsencesBatchDeduplicationKeepsNewestFile()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        // Create temporary dummy .xlsx files
        string tempDir = Path.Combine(Path.GetTempPath(), "abs_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string olderFile = Path.Combine(tempDir, "export_abs_classe_c1_mois_10.xlsx");
            string newerFile = Path.Combine(tempDir, "export_abs_classe_c2_mois_10.xlsx");
            string otherFile = Path.Combine(tempDir, "export_abs_classe_c3_mois_11.xlsx");

            File.WriteAllText(olderFile, "dummy");
            File.SetLastWriteTimeUtc(olderFile, new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc));

            File.WriteAllText(newerFile, "dummy");
            File.SetLastWriteTimeUtc(newerFile, new DateTime(2026, 10, 2, 10, 0, 0, DateTimeKind.Utc));

            File.WriteAllText(otherFile, "dummy");
            File.SetLastWriteTimeUtc(otherFile, new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));

            var batchItems = new List<AbsenceBatchItem>
            {
                new(olderFile, File.GetLastWriteTimeUtc(olderFile), host.Services.GetRequiredService<ILocalizer>())
                {
                    ClassName = "1APIC-1",
                    Month = "10",
                    Status = AbsenceBatchStatus.Ready,
                    ValidCount = 20,
                },
                new(newerFile, File.GetLastWriteTimeUtc(newerFile), host.Services.GetRequiredService<ILocalizer>())
                {
                    ClassName = "1APIC-1",
                    Month = "10",
                    Status = AbsenceBatchStatus.Ready,
                    ValidCount = 25,
                },
                new(otherFile, File.GetLastWriteTimeUtc(otherFile), host.Services.GetRequiredService<ILocalizer>())
                {
                    ClassName = "1APIC-2",
                    Month = "11",
                    Status = AbsenceBatchStatus.Ready,
                    ValidCount = 30,
                }
            };

            foreach (var item in batchItems)
            {
                vm.AbsenceBatchFiles.Add(item);
            }

            // Trigger deduplication through selection/clear or batch deduction
            var method = typeof(ImportCenterViewModel).GetMethod("ApplyAbsencesDeduplication",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            method?.Invoke(vm, null);

            var older = vm.AbsenceBatchFiles.Single(f => f.Path == olderFile);
            var newer = vm.AbsenceBatchFiles.Single(f => f.Path == newerFile);
            var other = vm.AbsenceBatchFiles.Single(f => f.Path == otherFile);

            Assert.Equal(AbsenceBatchStatus.Skipped, older.Status);
            Assert.Equal("ملف قديم تم استبداله بالملف الأحدث", older.Note);
            Assert.Equal(AbsenceBatchStatus.Ready, newer.Status);
            Assert.Equal(AbsenceBatchStatus.Ready, other.Status);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AbsencesBatchCommandsReEnableAndCancelIsEnabledWhileBatchRuns()
    {
        using TestHost host = await CreateSignedInHostAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));
        await vm.ActivateAsync();

        var studentRepo = host.Services.GetRequiredService<IStudentRepository>();
        await studentRepo.InsertAsync(new Student
        {
            Code = "SYN-ABS-01",
            FullName = "Absence Student",
            SchoolYear = vm.Context.SchoolYear,
            CycleCode = vm.Context.CycleCode,
            Section = "1APIC-1",
        });

        string tempDir = Path.Combine(Path.GetTempPath(), "abs_cmd_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string file1 = CreateTestAbsenceFile(tempDir, "export_abs_classe_c1_mois_10.xlsx", "SYN-ABS-01", "1APIC-1", vm.Context.SchoolYear, vm.Context.InstitutionCode);
            string file2 = CreateTestAbsenceFile(tempDir, "export_abs_classe_c2_mois_11.xlsx", "SYN-ABS-01", "1APIC-1", vm.Context.SchoolYear, vm.Context.InstitutionCode);

            bool? cancelEnabledWhileRunning = null;
            vm.CancelAbsenceBatchCommand.CanExecuteChanged += (_, _) =>
            {
                if (vm.IsAbsenceBatchRunning)
                {
                    cancelEnabledWhileRunning = vm.CancelAbsenceBatchCommand.CanExecute(null);
                }
            };

            Assert.False(vm.CancelAbsenceBatchCommand.CanExecute(null));
            Assert.False(vm.CommitAllAbsencesCommand.CanExecute(null));

            vm.PendingAbsenceBatchPaths = [file1, file2];
            await vm.LoadAbsencesBatchCommand.ExecuteAsync(null);

            Assert.True(cancelEnabledWhileRunning, "Cancel should be enabled while batch is running");
            Assert.False(vm.CancelAbsenceBatchCommand.CanExecute(null));

            Assert.True(vm.AbsenceBatchFiles.Count > 0);
            Assert.Contains(vm.AbsenceBatchFiles, f => f.CanCommit);
            Assert.True(vm.CommitAllAbsencesCommand.CanExecute(null), "CommitAllAbsencesCommand should be enabled after loading batch through command");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTestAbsenceFile(
        string tempDir, string fileName, string studentCode, string section, string schoolYear, string schoolCode)
    {
        using var workbook = new ClosedXML.Excel.XLWorkbook();
        var sheet = workbook.AddWorksheet("Data");
        sheet.RightToLeft = true;

        sheet.Cell("C2").Value = schoolCode;
        sheet.Cell("E2").Value = Guid.NewGuid().ToString();
        sheet.Cell("F2").Value = 10;
        sheet.Cell("G2").Value = 19;
        sheet.Cell("H2").Value = "2A31101110";
        sheet.Cell("I2").Value = "1";

        sheet.Cell("C5").Value = "مؤسسة  :";
        sheet.Cell("D5").Value = "المدرسة";
        sheet.Cell("F5").Value = "السنة الدراسية";
        sheet.Cell("G5").Value = schoolYear;
        sheet.Cell("C6").Value = "المستوى :";
        sheet.Cell("D6").Value = "الأولى إعدادي عام";
        sheet.Cell("F6").Value = "القسم :";
        sheet.Cell("G6").Value = section;
        sheet.Cell("C7").Value = "الشهر:";
        sheet.Cell("D7").Value = "أكتوبر";
        sheet.Cell("F7").Value = "الدورة :";
        sheet.Cell("G7").Value = "الدورة الأولى";

        sheet.Cell("B9").Value = "ر.ت";
        sheet.Cell("C9").Value = "رقم التلميذ";
        sheet.Cell("D9").Value = "النسب بالعربية";
        sheet.Cell("E9").Value = "الإسم بالعربية";
        sheet.Cell("F9").Value = "غياب مبرر";
        sheet.Cell("H9").Value = "غياب غير مبرر";
        sheet.Cell("F10").Value = "عدد الأيام";
        sheet.Cell("G10").Value = "عدد الساعات";
        sheet.Cell("H10").Value = "عدد الأيام";
        sheet.Cell("I10").Value = "عدد الساعات";

        sheet.Cell(11, 1).Value = "1";
        sheet.Cell(11, 2).Value = 1;
        sheet.Cell(11, 3).Value = studentCode;
        sheet.Cell(11, 4).Value = "النسب";
        sheet.Cell(11, 5).Value = "الاسم";
        sheet.Cell(11, 8).Value = 1;
        sheet.Cell(11, 9).Value = 2;

        string path = Path.Combine(tempDir, fileName);
        workbook.SaveAs(path);
        return path;
    }
}
