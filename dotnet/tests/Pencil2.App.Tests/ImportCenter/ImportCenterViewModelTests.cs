using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.App.Settings;
using Pencil2.App.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Serilog;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

public sealed class ImportCenterViewModelTests
{
    [Fact]
    public void GuardAppCompositionRegistersConfiguredImportPipeline()
    {
        using TestHost host = new();
        var pipeline = host.Services.GetRequiredService<ImportPipeline>();

        Assert.NotNull(pipeline);
        Assert.NotEmpty(pipeline.Readers);
        Assert.NotEmpty(pipeline.Validators);
        Assert.NotEmpty(pipeline.Committers);

        // Verify all 3 essential format readers are present
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.xlsx"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.xls"));
        Assert.Contains(pipeline.Readers, r => r.CanRead("file.csv"));

        // Verify students validator and committer are present
        Assert.Contains(pipeline.Validators, v => v.Kind == ImportKind.MassarStudents);
        Assert.Contains(pipeline.Committers, c => c.Kind == ImportKind.MassarStudents);
    }

    [Fact]
    public void PageViewModelFactoryResolvesImportCenterViewModel()
    {
        using TestHost host = new();
        object vm = PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        Assert.NotNull(vm);
        var importVm = Assert.IsType<ImportCenterViewModel>(vm);
        Assert.Equal(7, importVm.Cards.Count);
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
        Assert.False(teachersCard.IsEnabled);
        Assert.NotNull(teachersCard.DisabledReason);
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

        Assert.False(vm.Cards.Single(c => c.Kind == ImportKind.Grades).IsEnabled);
        Assert.False(vm.Cards.Single(c => c.Kind == ImportKind.Absences).IsEnabled);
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
    public void SelectCardCommandRejectsDisabledCards()
    {
        using TestHost host = new();
        var vm = (ImportCenterViewModel)PageViewModelFactory.Create(host.Services, typeof(ImportCenterViewModel));

        ImportTypeCardViewModel teachersCard = vm.Cards.Single(c => c.Kind == ImportKind.PprTeachers);
        Assert.False(teachersCard.IsEnabled);
        Assert.False(vm.SelectCardCommand.CanExecute(teachersCard));

        vm.SelectCardCommand.Execute(teachersCard);

        Assert.NotSame(teachersCard, vm.SelectedCard);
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

    private const string Password = "Adm1n-passw0rd!";

    private static async Task<TestHost> CreateSignedInHostAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        await host.Services.GetRequiredService<AppSession>().InitializeAfterLoginAsync();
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
        TrackingActorProvider noCycleActor = new(new ActorContext(1, string.Empty, new HashSet<string> { "admin" }));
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
        TrackingActorProvider validActor = new(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { "admin" }));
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
        TrackingActorProvider emptyActorProvider = new(new ActorContext(1, string.Empty, new HashSet<string> { "admin" }));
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
        TrackingActorProvider actor = new(new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { "admin" }));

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
        await yearProvider.SetActiveAsync("2024/2025");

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
    public async Task CommitUserFacingFailureShowsTheLocalizedReferenceAndNotTheExceptionText()
    {
        using TestHost host = new();
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        const string FixedId = "IMPORT01";
        ImportPipeline pipeline = new(
            Array.Empty<IImportReader>(),
            [new PassingValidator()],
            [new ThrowingCommitter(new BusinessRuleException("internal import detail"))],
            TestActorProvider.Admin(),
            localizer.GetString,
            logFailure: _ => FixedId);
        var vm = CreateImportVm(host, pipeline, localizer, CreateErrorSink(localizer, FixedId));
        vm.SetPreviewForTesting(GoodReview(), [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })]);
        vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);

        await vm.CommitAsync(default);

        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.NotNull(vm.FailureMessage);
        Assert.Contains(localizer.GetString("Import_Error_IMPORT_ROLLBACK"), vm.FailureMessage);
        Assert.Contains(FixedId, vm.FailureMessage);
        Assert.DoesNotContain("internal import detail", vm.FailureMessage);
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
        ImportPipeline pipeline = new(
            Array.Empty<IImportReader>(),
            [new PassingValidator()],
            [new ThrowingCommitter(databaseError)],
            TestActorProvider.Admin(),
            localizer.GetString);
        var vm = CreateImportVm(host, pipeline, localizer, sink);
        vm.SetPreviewForTesting(GoodReview(), [new ImportRow(1, new Dictionary<string, string?> { ["code"] = "S1" })]);
        vm.Context = new ImportContext("2025/2026", "INST1", CycleCodes.Collegial, 1);

        await vm.CommitAsync(default);

        string expected = localizer.GetString(KnownFailureKeys.DuplicateRecord)
            + " " + localizer.GetString(KnownFailureKeys.Reference, FixedId);
        Assert.Equal("Import_Failed", vm.StatusKey);
        Assert.Equal(expected, vm.FailureMessage);
        Assert.DoesNotContain("db update failed", vm.FailureMessage);
        Assert.Contains(expected, toasts);
    }

    private static ImportCenterViewModel CreateImportVm(
        TestHost host, ImportPipeline pipeline, ILocalizer localizer, ICommandErrorSink sink) =>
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
            sink);

    private static CommandErrorSink CreateErrorSink(ILocalizer localizer, string fixedId) =>
        new(new WpfMessageService(localizer), localizer, () => fixedId, new LoggerConfiguration().CreateLogger());

    private static ImportReviewReport GoodReview() =>
        new(ImportKind.MassarStudents, "f.csv", 1, 1, Array.Empty<RowReject>(), Array.Empty<string>(), true);

    private sealed class PassingValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                Kind, fileName, rows.Count, rows.Count, Array.Empty<RowReject>(), Array.Empty<string>(), true));
    }

    private sealed class ThrowingCommitter(Exception error) : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows, ImportReviewReport review, ImportContext context,
            CancellationToken ct = default) =>
            Task.FromException<ImportCommitResult>(error);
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
}
