using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentCardViewModelTests
{
    private const string Password = "C4rd-passw0rd!";

    private sealed class StubActor(ActorContext actor) : IActorProvider
    {
        public ActorContext Current => actor;
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public List<string> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add(message);
    }

    private sealed class StubGradeStore(IReadOnlyList<GradeRecord> rows) : IGradeStore
    {
        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(rows);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static async Task<(TestHost Host, string Year, string Cycle)> SignedInHostAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = host.Services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        await SeedSectionsAsync(host, session.ActiveSchoolYear!, session.ActiveCycle!);
        return (host, session.ActiveSchoolYear!, session.ActiveCycle!);
    }

    private static async Task SeedSectionsAsync(TestHost host, string year, string cycle)
    {
        // FK parents for the S1/S2 sections this fixture inserts students into.
        await using Pencil2DbContext db = await host.Services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        db.EducationLevels.AddRange(
            new EducationLevel { LevelCode = "L1", CycleCode = cycle, LabelAr = "L1" },
            new EducationLevel { LevelCode = "L2", CycleCode = cycle, LabelAr = "L2" });
        db.Sections.AddRange(
            new Section
            {
                SectionCode = "S1", RawName = "S1", NormalizedName = "s1",
                CycleCode = cycle, LevelCode = "L1", SchoolYear = year,
            },
            new Section
            {
                SectionCode = "S2", RawName = "S2", NormalizedName = "s2",
                CycleCode = cycle, LevelCode = "L2", SchoolYear = year,
            });
        await db.SaveChangesAsync();
    }

    private static StudentCardQuery Cards(string cycle, IGradeStore? grades = null) =>
        new(
            new StubActor(new ActorContext(1, cycle, new HashSet<string> { "directeur" })),
            grades: grades);

    private static StudentCardViewModel CreateVm(
        TestHost host,
        string cycle,
        IStudentCardQuery cards,
        StubPrompts prompts,
        RecordingErrorSink? errors = null,
        INavigationService? navigation = null) =>
        new(
            cards,
            host.Services.GetRequiredService<StudentQueryService>(),
            prompts,
            errors ?? new RecordingErrorSink(),
            navigation);

    [Fact]
    public async Task LoadUnknownCodeSetsNotFoundAndToasts()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var prompts = new StubPrompts();
            var vm = CreateVm(host, cycle, Cards(cycle), prompts);
            vm.StudentCode = "X404";
            vm.SchoolYear = year;

            await vm.LoadAsync();

            Assert.True(vm.NotFound);
            Assert.Null(vm.Card);
            Assert.Contains("التلميذ غير موجود", prompts.Toasts);
        }
    }

    [Fact]
    public async Task LoadExistingStudentShowsIdentityWithoutStores()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var repo = host.Services.GetRequiredService<IStudentRepository>();
            await repo.InsertAsync(new Student
            {
                Code = "G9",
                FullName = "كريم بنعلي",
                Gender = "M",
                Section = "S2",
                Level = "L2",
                SchoolName = "School",
                SchoolYear = year,
                CycleCode = cycle,
            });

            var prompts = new StubPrompts();
            var vm = CreateVm(host, cycle, Cards(cycle), prompts);
            vm.StudentCode = "G9";
            vm.SchoolYear = year;

            await vm.LoadAsync();

            Assert.False(vm.NotFound);
            Assert.NotNull(vm.Card);
            Assert.Equal("كريم بنعلي", vm.Card.Student.FullName);
            Assert.False(vm.Card.AbsencesAvailable);
            Assert.False(vm.Card.GradesAvailable);
            Assert.Empty(prompts.Toasts);
        }
    }

    [Fact]
    public async Task LoadWithGradesComputesKpisAndChips()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var repo = host.Services.GetRequiredService<IStudentRepository>();
            await repo.InsertAsync(new Student
            {
                Code = "G5",
                FullName = "نور الهدى",
                Section = "S1",
                Level = "L1",
                SchoolName = "School",
                SchoolYear = year,
                CycleCode = cycle,
            });

            var grades = new List<GradeRecord>
            {
                new() { StudentCode = "G5", SchoolYear = year, CycleCode = cycle, Subject = "الرياضيات", Grade = 8.0, Semester = "1" },
                new() { StudentCode = "G5", SchoolYear = year, CycleCode = cycle, Subject = "الرياضيات", Grade = 14.0, Semester = "1" },
                new() { StudentCode = "G5", SchoolYear = year, CycleCode = cycle, Subject = "اللغة العربية", Grade = 12.0, Semester = "2" },
            };
            var prompts = new StubPrompts();
            var vm = CreateVm(host, cycle, Cards(cycle, new StubGradeStore(grades)), prompts);
            vm.StudentCode = "G5";
            vm.SchoolYear = year;

            await vm.LoadAsync();

            Assert.NotNull(vm.Card);
            Assert.True(vm.Card.GradesAvailable);
            Assert.Equal(2, vm.Card.Kpis.SubjectCount);
            Assert.Equal(2, vm.Card.Kpis.GradeCount);
            Assert.Equal(14.0, vm.Card.Kpis.Max);
            Assert.Equal(12.0, vm.Card.Kpis.Min);
        }
    }

    [Fact]
    public async Task LoadAsyncWithInvalidYearToastsAndResetsBusy()
    {
        using TestHost host = new();
        var prompts = new StubPrompts();
        var sink = new RecordingErrorSink();
        var vm = CreateVm(host, "C", Cards("C"), prompts, sink);
        vm.StudentCode = "G9";
        vm.SchoolYear = "2025/2026";

        await vm.LoadAsync();

        Assert.Null(vm.Card);
        Assert.False(vm.IsBusy);
        Assert.Single(sink.Reported);
    }

    [Fact]
    public async Task FullProfileAndCloseEventsFire()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var repo = host.Services.GetRequiredService<IStudentRepository>();
            await repo.InsertAsync(new Student
            {
                Code = "G3",
                FullName = "يوسف",
                SchoolName = "School",
                SchoolYear = year,
                CycleCode = cycle,
            });

            var vm = CreateVm(host, cycle, Cards(cycle), new StubPrompts());
            vm.StudentCode = "G3";
            vm.SchoolYear = year;
            await vm.LoadAsync();

            string? profileCode = null;
            vm.FullProfileRequested += code => profileCode = code;
            Assert.True(vm.OpenFullProfileCommand.CanExecute(null));
            vm.OpenFullProfileCommand.Execute(null);
            Assert.Equal("G3", profileCode);

            bool closed = false;
            vm.CloseRequested += () => closed = true;
            vm.CloseCommand.Execute(null);
            Assert.True(closed);
        }
    }

    [Fact]
    public async Task OpenFullProfilePromptsDirtyPageOnceAndCancelsWithoutEvent()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var repo = host.Services.GetRequiredService<IStudentRepository>();
            await repo.InsertAsync(new Student
            {
                Code = "G11",
                FullName = "سلمى",
                SchoolName = "School",
                SchoolYear = year,
                CycleCode = cycle,
            });

            var messages = new RouterMessages { ConfirmAnswer = false };
            var navigation = new NavigationService(
                messages,
                new ResxLocalizer(),
                new PageRegistry(),
                FakeModuleAvailability.AllAvailable(),
                TestActorProvider.Admin());
            int profileFactoryCalls = 0;
            var vm = CreateVm(
                host,
                cycle,
                Cards(cycle),
                new StubPrompts(),
                navigation: navigation);
            vm.StudentCode = "G11";
            vm.SchoolYear = year;
            await vm.LoadAsync();
            navigation.RegisterFactory("students-list", () => new DirtyPage());
            navigation.RegisterFactory("student-profile-prototype", () =>
            {
                profileFactoryCalls++;
                return new object();
            });
            Assert.True(await navigation.NavigateAsync("students-list"));

            int eventCalls = 0;
            vm.FullProfileRequested += _ => eventCalls++;
            IAsyncRelayCommand command =
                Assert.IsAssignableFrom<IAsyncRelayCommand>(vm.OpenFullProfileCommand);

            await command.ExecuteAsync(null);

            Assert.Equal(1, messages.ConfirmCalls);
            Assert.Equal(0, profileFactoryCalls);
            Assert.Equal(0, eventCalls);
            Assert.Equal("students-list", navigation.CurrentPageId);

            messages.ConfirmAnswer = true;
            await command.ExecuteAsync(null);

            Assert.Equal(2, messages.ConfirmCalls);
            Assert.Equal(1, profileFactoryCalls);
            Assert.Equal(1, eventCalls);
            Assert.Equal("student-profile-prototype", navigation.CurrentPageId);
        }
    }

    private sealed class DirtyPage : IDirtyAware
    {
        public bool IsDirty => true;
        public string DirtyMessageKey => "Nav.UnsavedMessage";
    }

    private sealed class RouterMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public int ConfirmCalls { get; private set; }

        public void Toast(
            string message,
            MessageSeverity severity = MessageSeverity.Info)
        {
        }

        public ILoadingHandle Loading(string message) =>
            throw new NotImplementedException();

        public Task<ConfirmResult> ConfirmAsync(
            ConfirmRequest request,
            CancellationToken ct = default)
        {
            ConfirmCalls++;
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, false));
        }

        public Task<int> ActionAsync(
            ActionRequest request,
            CancellationToken ct = default) =>
            Task.FromResult(-1);

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }

        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }
}
