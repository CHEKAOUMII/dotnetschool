using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Students.Documents;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Infrastructure.Audit;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>
/// The student access codes card in the Import Center: local Massar workbook
/// loading, both-pages access gate, and the one-time hand-off to the access
/// codes page. All workbook content here is synthetic.
/// </summary>
public sealed class StudentAccessCodesImportCenterTests
{
    private static readonly StudentAccessScope Scope = new("2026/2027", "الأولى إعدادي", "1APIC-1");

    private static ActorContext Actor(long userId, params string[] roles) =>
        new(userId, CycleCodes.Collegial, new HashSet<string>(roles));

    private static StudentAccessEntry Entry(string code) =>
        new(Scope, code, "تلميذ تجريبي", "01/01/2013", "ذكر", $"{code}@taalim.ma", "synthetic-pin");

    private static StudentAccessCodesContextStamp Stamp(long userId = 7) =>
        new(userId, CycleCodes.Collegial, "2026/2027");

    [Theory]
    [InlineData(Roles.Directeur, true)]
    [InlineData(Roles.Specialiste, false)]
    [InlineData("developer", false)]
    [InlineData(Roles.Censeur, false)]
    [InlineData(Roles.Surveillant, false)]
    [InlineData("viewer", false)]
    [InlineData("teacher", false)]
    public void AccessGateRequiresBothPages(string role, bool expected)
    {
        // Censeur and Surveillant can open the Import Center (and hold
        // ImportWrite) but not the access codes page, so the local card stays
        // closed to them: page access to both pages is the whole gate.
        Assert.Equal(expected, StudentAccessCodesAccess.CanUse(Actor(1, role)));
    }

    [Fact]
    public void AccessGateFailsClosedWithoutActor()
    {
        Assert.False(StudentAccessCodesAccess.CanUse((ActorContext?)null));
        Assert.False(StudentAccessCodesAccess.CanUse((IActorProvider?)null));
        Assert.False(StudentAccessCodesAccess.CanUse(Actor(1)));
    }

    [Fact]
    public async Task CatalogContainsLocalCardEnabledOnlyForAuthorizedActor()
    {
        using TestHost host = new();

        using var principalVm = CreateImportCenterVm(host, Actor(7, Roles.Directeur),
            new StubWorkbook(_ => []), new StudentAccessCodesHandoffStore(), new StubNavigationService());
        ImportTypeCardViewModel principalCard = Assert.Single(
            principalVm.Cards, card => card.IsStudentAccessCodes);
        Assert.Null(principalCard.Kind);
        await principalVm.RefreshStateAsync();
        Assert.True(principalCard.IsEnabled);
        Assert.True(principalCard.IsVisible);
        Assert.Null(principalCard.DisabledReason);

        using var supervisorVm = CreateImportCenterVm(host, Actor(8, Roles.Censeur),
            new StubWorkbook(_ => []), new StudentAccessCodesHandoffStore(), new StubNavigationService());
        ImportTypeCardViewModel supervisorCard = Assert.Single(
            supervisorVm.Cards, card => card.IsStudentAccessCodes);
        await supervisorVm.RefreshStateAsync();
        Assert.False(supervisorCard.IsEnabled);
        Assert.False(supervisorCard.IsVisible);
        Assert.False(string.IsNullOrWhiteSpace(supervisorCard.DisabledReason));
    }

    [Fact]
    public void ContextualRequestSelectsLocalCardAndCarriesOnlyToken()
    {
        using TestHost host = new();
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur),
            new StubWorkbook(_ => []), new StudentAccessCodesHandoffStore(), new StubNavigationService());

        Guid handoffId = Guid.NewGuid();
        vm.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));

        Assert.True(vm.IsContextualImport);
        Assert.True(vm.IsStudentAccessCodesCard);
        StudentAccessCodesNavigationRequest request =
            Assert.IsType<StudentAccessCodesNavigationRequest>(vm.NavigationParameter);
        Assert.Equal(handoffId, request.HandoffId);

        // The request type carries the opaque id only: no entries or passwords.
        Assert.Equal(
            [nameof(StudentAccessCodesNavigationRequest.HandoffId)],
            typeof(StudentAccessCodesNavigationRequest).GetProperties().Select(p => p.Name).ToArray());

        // Peer contextual imports keep routing by ImportKind.
        vm.SetNavigationParameter(ImportKind.Grades);
        Assert.True(vm.IsContextualImport);
        Assert.False(vm.IsStudentAccessCodesCard);
        Assert.Equal(ImportKind.Grades, Assert.IsType<ImportKind>(vm.NavigationParameter));
    }

    [Fact]
    public async Task LocalLoadStoresPayloadAndViewNavigatesWithTokenOnly()
    {
        using TestHost host = new();
        var store = new StudentAccessCodesHandoffStore();
        var navigation = new StubNavigationService();
        var workbook = new StubWorkbook(path => path switch
        {
            "a.xlsx" => [Entry("T000000001"), Entry("T000000002")],
            "b.xlsx" => [Entry("T000000003")],
            _ => [],
        });
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur), workbook, store, navigation);
        vm.SelectedCard = Assert.IsType<ImportTypeCardViewModel>(vm.StudentAccessCodesCard);

        bool loaded = await vm.LoadStudentAccessFilesAsync(["a.xlsx", "b.xlsx"], CancellationToken.None);

        Assert.True(loaded);
        Assert.True(vm.HasStudentAccessResult);
        Assert.True(vm.IsImportComplete);
        Assert.Equal(vm.StudentAccessResultText, vm.ImportResultText);
        Assert.True(vm.ViewStudentAccessCodesCommand.CanExecute(null));
        Assert.Equal(3, vm.StudentAccessCodesCard!.RecordCount);

        await ((IAsyncRelayCommand)vm.ViewStudentAccessCodesCommand).ExecuteAsync(null);

        (string pageId, object? parameter) = Assert.Single(navigation.Navigations);
        Assert.Equal("students-access-codes", pageId);
        var request = Assert.IsType<StudentAccessCodesNavigationRequest>(parameter);
        Assert.DoesNotContain("T000000001", request.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Scope.Section, request.ToString(), StringComparison.Ordinal);

        // The payload is taken exactly once, under the producing stamp.
        Assert.True(store.TryTake(request.HandoffId, Stamp(), out StudentAccessCodesPayload? payload));
        Assert.Equal(3, payload!.Entries.Count);
        Assert.Equal("ملفات Excel المستوردة: 2", payload.FileLabel);
        Assert.False(store.TryTake(request.HandoffId, Stamp(), out _));
    }

    [Fact]
    public async Task LocalLoadFailureReportsErrorAndKeepsNoResult()
    {
        using TestHost host = new();
        var workbook = new StubWorkbook(_ => throw new InvalidDataException("synthetic bad workbook"));
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur), workbook,
            new StudentAccessCodesHandoffStore(), new StubNavigationService());
        vm.SelectedCard = Assert.IsType<ImportTypeCardViewModel>(vm.StudentAccessCodesCard);

        bool loaded = await vm.LoadStudentAccessFilesAsync(["bad.xlsx"], CancellationToken.None);

        Assert.False(loaded);
        Assert.False(vm.HasStudentAccessResult);
        Assert.False(string.IsNullOrWhiteSpace(vm.StudentAccessError));
        Assert.False(vm.ViewStudentAccessCodesCommand.CanExecute(null));
    }

    [Fact]
    public async Task LocalLoadCancellationClearsPreviousResult()
    {
        using TestHost host = new();
        var workbook = new StubWorkbook(_ => [Entry("T000000001")]);
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur), workbook,
            new StudentAccessCodesHandoffStore(), new StubNavigationService());
        vm.SelectedCard = Assert.IsType<ImportTypeCardViewModel>(vm.StudentAccessCodesCard);
        Assert.True(await vm.LoadStudentAccessFilesAsync(["a.xlsx"], CancellationToken.None));
        Assert.True(vm.HasStudentAccessResult);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => vm.LoadStudentAccessFilesAsync(["a.xlsx"], cancelled.Token));

        Assert.False(vm.HasStudentAccessResult);
        Assert.Contains("أُلغي", vm.StudentAccessError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ViewNavigationFailureClearsHandoff()
    {
        using TestHost host = new();
        var navigation = new StubNavigationService { NavigateResult = false };
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur),
            new StubWorkbook(_ => [Entry("T000000001")]), new StudentAccessCodesHandoffStore(), navigation);
        vm.SelectedCard = Assert.IsType<ImportTypeCardViewModel>(vm.StudentAccessCodesCard);
        Assert.True(await vm.LoadStudentAccessFilesAsync(["a.xlsx"], CancellationToken.None));

        await ((IAsyncRelayCommand)vm.ViewStudentAccessCodesCommand).ExecuteAsync(null);

        Assert.False(vm.HasStudentAccessResult);
        Assert.False(string.IsNullOrWhiteSpace(vm.StudentAccessError));
    }

    [Fact]
    public async Task ReturnToSourceWithoutViewingClearsPendingHandoff()
    {
        using TestHost host = new();
        var store = new StudentAccessCodesHandoffStore();
        var navigation = new StubNavigationService { CanGoBack = true };
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur),
            new StubWorkbook(_ => [Entry("T000000001")]), store, navigation);
        Guid handoffId = Guid.NewGuid();
        vm.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));
        Assert.True(await vm.LoadStudentAccessFilesAsync(["a.xlsx"], CancellationToken.None));
        navigation.CurrentViewModel = vm;

        await ((IAsyncRelayCommand)vm.ReturnToSourceCommand).ExecuteAsync(null);

        Assert.Equal(1, navigation.GoBackCalls);
        Assert.False(store.TryTake(handoffId, Stamp(), out _));
    }

    [Fact]
    public async Task ContextualViewUsesGoBackToSourcePage()
    {
        using TestHost host = new();
        var store = new StudentAccessCodesHandoffStore();
        var navigation = new StubNavigationService { CanGoBack = true };
        using var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur),
            new StubWorkbook(_ => [Entry("T000000001")]), store, navigation);
        Guid handoffId = Guid.NewGuid();
        vm.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));
        Assert.True(await vm.LoadStudentAccessFilesAsync(["a.xlsx"], CancellationToken.None));

        await ((IAsyncRelayCommand)vm.ViewStudentAccessCodesCommand).ExecuteAsync(null);

        Assert.Equal(1, navigation.GoBackCalls);
        Assert.Empty(navigation.Navigations);
        Assert.True(store.TryTake(handoffId, Stamp(), out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LoadedWorkbookReachesNewAccessPageThroughRealNavigation(bool fromAccessPage)
    {
        using TestHost host = new();
        using AppSession session = await CreateSignedInSessionAsync();
        var actor = Actor(7, Roles.Directeur);
        var store = new StudentAccessCodesHandoffStore();
        var navigation = new NavigationService(
            host.Services.GetRequiredService<IMessageService>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<PageRegistry>(),
            host.Services.GetRequiredService<IModuleAvailability>(),
            new StubActorProvider(actor));
        navigation.RegisterFactory("students-access-codes", () => CreateAccessVm(session, store, actor, navigation));
        navigation.RegisterFactory("settings-imports", () => CreateImportCenterVm(host, actor,
            new StubWorkbook(_ => [Entry("T000000001")]), store, navigation));

        if (fromAccessPage)
        {
            Assert.True(await navigation.NavigateAsync("students-access-codes"));
            var source = Assert.IsType<StudentAccessCodesViewModel>(navigation.CurrentViewModel);
            await source.OpenImportCenterAsync();
        }
        else
        {
            Assert.True(await navigation.NavigateAsync("settings-imports"));
        }

        var center = Assert.IsType<ImportCenterViewModel>(navigation.CurrentViewModel);
        if (!fromAccessPage)
        {
            center.SelectedCard = center.StudentAccessCodesCard;
        }

        Assert.True(center.IsStudentAccessCodesCard);
        Assert.True(await center.LoadStudentAccessFilesAsync(["fixture.xlsx"], CancellationToken.None));
        await ((IAsyncRelayCommand)center.ViewStudentAccessCodesCommand).ExecuteAsync(null);

        var target = Assert.IsType<StudentAccessCodesViewModel>(navigation.CurrentViewModel);
        Assert.True(target.HasWorkbook);
        Assert.Equal("fixture.xlsx", target.FileName);
        Assert.Equal(1, target.TotalCount);
        Assert.Null(target.NavigationParameter);
        navigation.ResetSession();
    }

    [Fact]
    public async Task DisposeClearsPendingHandoff()
    {
        using TestHost host = new();
        var store = new StudentAccessCodesHandoffStore();
        var vm = CreateImportCenterVm(host, Actor(7, Roles.Directeur),
            new StubWorkbook(_ => [Entry("T000000001")]), store, new StubNavigationService());
        Guid handoffId = Guid.NewGuid();
        vm.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));
        Assert.True(await vm.LoadStudentAccessFilesAsync(["a.xlsx"], CancellationToken.None));

        vm.Dispose();

        Assert.False(store.TryTake(handoffId, Stamp(), out _));
    }

    [Fact]
    public async Task AccessPageConsumesHandoffExactlyOnce()
    {
        var store = new StudentAccessCodesHandoffStore();
        Guid handoffId = Guid.NewGuid();
        store.Put(handoffId, new StudentAccessCodesPayload(
            [Entry("T000000001"), Entry("T000000002")], "massar.xlsx", Stamp()));

        using AppSession session = await CreateSignedInSessionAsync();
        using var first = CreateAccessVm(session, store, Actor(7, Roles.Directeur), new StubNavigationService());
        first.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));

        Assert.True(first.HasWorkbook);
        Assert.Equal(2, first.TotalCount);
        Assert.All(first.Rows, row => Assert.Equal(StudentAccessReport.MaskedPassword, row.Password));
        Assert.Null(first.NavigationParameter);

        using var second = CreateAccessVm(session, store, Actor(7, Roles.Directeur), new StubNavigationService());
        second.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));

        Assert.False(second.HasWorkbook);
        Assert.Empty(second.Error);
    }

    [Fact]
    public async Task AccessPageRejectsHandoffFromAnotherUserSession()
    {
        var store = new StudentAccessCodesHandoffStore();
        Guid handoffId = Guid.NewGuid();
        store.Put(handoffId, new StudentAccessCodesPayload([Entry("T000000001")], "massar.xlsx", Stamp(userId: 99)));

        using AppSession session = await CreateSignedInSessionAsync();
        using var vm = CreateAccessVm(session, store, Actor(7, Roles.Directeur), new StubNavigationService());
        vm.SetNavigationParameter(new StudentAccessCodesNavigationRequest(handoffId));

        Assert.False(vm.HasWorkbook);
        Assert.False(string.IsNullOrWhiteSpace(vm.Error));

        // Even the rightful stamp cannot recover a mismatched take.
        Assert.False(store.TryTake(handoffId, Stamp(userId: 99), out _));
    }

    [Fact]
    public void HandoffCannotCrossLoginOrContextGenerationsForTheSameUser()
    {
        var store = new StudentAccessCodesHandoffStore();
        var original = Stamp() with { SessionStamp = new CorrectionSessionStamp(1, 2, "2026/2027") };
        Guid handoffId = Guid.NewGuid();
        store.Put(handoffId, new StudentAccessCodesPayload([Entry("T000000001")], "fixture.xlsx", original));

        var refreshed = original with { SessionStamp = new CorrectionSessionStamp(2, 3, "2026/2027") };
        Assert.False(store.TryTake(handoffId, refreshed, out _));
        Assert.False(store.TryTake(handoffId, original, out _));
    }

    [Theory]
    [InlineData(Roles.Directeur, true)]
    [InlineData(Roles.Censeur, false)]
    [InlineData("viewer", false)]
    public async Task AccessPageHeaderGateMatchesActor(string role, bool expected)
    {
        using AppSession session = await CreateSignedInSessionAsync();
        using var vm = CreateAccessVm(session, new StudentAccessCodesHandoffStore(),
            Actor(7, role), new StubNavigationService());

        Assert.Equal(expected, vm.CanOpenImportCenter);
        Assert.Equal(expected, vm.OpenImportCenterCommand.CanExecute(null));
    }

    [Fact]
    public async Task AccessPageOpenImportNavigatesContextuallyAndClearsPendingOnFailure()
    {
        using AppSession session = await CreateSignedInSessionAsync();
        var navigation = new StubNavigationService();
        using var vm = CreateAccessVm(session, new StudentAccessCodesHandoffStore(),
            Actor(7, Roles.Directeur), navigation);

        await vm.OpenImportCenterAsync();

        (string pageId, object? parameter) = Assert.Single(navigation.Navigations);
        Assert.Equal("settings-imports", pageId);
        Assert.IsType<StudentAccessCodesNavigationRequest>(parameter);
        Assert.IsType<StudentAccessCodesNavigationRequest>(vm.NavigationParameter);

        var failingNavigation = new StubNavigationService { NavigateResult = false };
        using var failingVm = CreateAccessVm(session, new StudentAccessCodesHandoffStore(),
            Actor(7, Roles.Directeur), failingNavigation);
        await failingVm.OpenImportCenterAsync();

        Assert.Null(failingVm.NavigationParameter);
    }

    [Fact]
    public void FolderEnumerationKeepsOnlyExcelWorkbooks()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"pencil2-access-folder-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (string name in new[] { "a.xlsx", "b.xls", "~$hidden.xlsx", "notes.txt" })
            {
                File.WriteAllText(Path.Combine(folder, name), "synthetic");
            }

            string[] files = StudentAccessCodesViewModel.EnumerateWorkbookFiles(folder);

            string[] names = files
                .Select(Path.GetFileName)
                .Cast<string>()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(["a.xlsx", "b.xls"], names);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static ImportCenterViewModel CreateImportCenterVm(
        TestHost host, ActorContext actor, StubWorkbook workbook,
        StudentAccessCodesHandoffStore store, INavigationService navigation) =>
        new(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            new StubActorProvider(actor),
            host.Services.GetRequiredService<IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            new StubYearProvider("2026/2027"),
            new RecordingErrorSink(),
            navigation: navigation,
            studentAccessWorkbook: workbook,
            studentAccessHandoffStore: store);

    private static StudentAccessCodesViewModel CreateAccessVm(
        AppSession session, StudentAccessCodesHandoffStore store,
        ActorContext actor, INavigationService navigation) =>
        new(
            new StubWorkbook(_ => []), null!, null!, new RecordingErrorSink(),
            navigation: navigation,
            handoffStore: store,
            actorProvider: new StubActorProvider(actor),
            session: session);

    private static async Task<AppSession> CreateSignedInSessionAsync()
    {
        var context = new SessionContext();
        context.SignIn(new SessionUser(7, "directeur", null, Roles.Directeur));
        var session = new AppSession(context);
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync("2026/2027");
        return session;
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current => actor;
    }

    private sealed class StubYearProvider(string activeYear) : Pencil2.App.Common.Session.ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(activeYear);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([activeYear]);

        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default) => Task.CompletedTask;

        public event Action<string>? ActiveYearChanged
        {
            add { }
            remove { }
        }
    }

    private sealed class StubWorkbook(Func<string, IReadOnlyList<StudentAccessEntry>> handler) : IStudentAccessWorkbook
    {
        public Task<IReadOnlyList<StudentAccessEntry>> ReadAsync(string path, CancellationToken ct = default) =>
            Task.FromResult(handler(path));
    }

    private sealed class StubNavigationService : INavigationService
    {
        public string? CurrentPageId { get; set; }
        public object? CurrentViewModel { get; set; }
        public bool CanGoBack { get; set; }
        public bool NavigateResult { get; set; } = true;
        public List<(string PageId, object? Parameter)> Navigations { get; } = [];
        public int GoBackCalls { get; private set; }

        public IReadOnlyCollection<string> RegisteredPageIds => [];

        public event EventHandler<string>? Navigated
        {
            add { }
            remove { }
        }

        public void RegisterFactory(string pageId, Func<object> viewModelFactory)
        {
        }

        public Task<bool> CanLeaveAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> NavigateAsync(string pageId, CancellationToken ct = default) =>
            NavigateAsync(pageId, null, ct);

        public Task<bool> NavigateAsync(string pageId, object? parameter, CancellationToken ct = default)
        {
            Navigations.Add((pageId, parameter));
            return Task.FromResult(NavigateResult);
        }

        public Task<bool> GoBackAsync(CancellationToken ct = default)
        {
            GoBackCalls++;
            return Task.FromResult(NavigateResult);
        }
    }
}
