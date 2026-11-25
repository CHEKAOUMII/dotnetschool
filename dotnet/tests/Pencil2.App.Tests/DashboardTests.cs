using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Dashboard;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class DashboardTests
{
    private const string Password = "Adm1n-passw0rd!";

    private sealed class ThrowingQuery : IDashboardQuery
    {
        public Task<DashboardSnapshot> GetSnapshotAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new InvalidOperationException("boom");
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
        // FK parents for the 1A/2B sections this fixture inserts students into.
        await using Pencil2DbContext db = await host.Services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        db.EducationLevels.AddRange(
            new EducationLevel { LevelCode = "1", CycleCode = cycle, LabelAr = "1" },
            new EducationLevel { LevelCode = "2", CycleCode = cycle, LabelAr = "2" });
        db.Sections.AddRange(
            new Section
            {
                SectionCode = "1A", RawName = "1A", NormalizedName = "1a",
                CycleCode = cycle, LevelCode = "1", SchoolYear = year,
            },
            new Section
            {
                SectionCode = "2B", RawName = "2B", NormalizedName = "2b",
                CycleCode = cycle, LevelCode = "2", SchoolYear = year,
            });
        await db.SaveChangesAsync();
    }

    private static Student NewStudent(string code, string year, string cycle, string gender, int birthYear,
        string section, StudentStatus status = StudentStatus.Active) => new()
    {
        Code = code,
        FullName = "Student " + code,
        Gender = gender,
        BirthDate = new DateOnly(birthYear, 1, 1),
        Section = section,
        Level = section.Substring(0, 1),
        SchoolName = "School",
        SchoolYear = year,
        CycleCode = cycle,
        Status = status,
    };

    [Fact]
    public async Task HomePageAggregatesAgesSummaryAndRiskCohortsFromStudents()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            IStudentRepository repo = host.Services.GetRequiredService<IStudentRepository>();
            int now = DateTime.UtcNow.Year;
            await repo.InsertAsync(NewStudent("A1", year, cycle, "ذكر", now - 15, "1A"));
            await repo.InsertAsync(NewStudent("A2", year, cycle, "أنثى", now - 15, "1A"));
            await repo.InsertAsync(NewStudent("A3", year, cycle, "ذكر", now - 16, "2B", StudentStatus.Dropout));
            await repo.InsertAsync(NewStudent("A4", year, cycle, "أنثى", now - 16, "2B", StudentStatus.NotEnrolled));

            DashboardSnapshot snapshot = await host.Services.GetRequiredService<IDashboardQuery>()
                .GetSnapshotAsync(year, cycle);

            Assert.Equal(new JourneySummary(4, 2, 2, 2, 2), snapshot.Summary);
            Assert.Equal([new AgeBucket(15, 1, 1), new AgeBucket(16, 1, 1)], snapshot.Ages);
            Assert.Empty(snapshot.Ratios);
            Assert.Equal(
                [RiskLevel.Critical, RiskLevel.Warning, RiskLevel.Monitor, RiskLevel.Stable],
                snapshot.Risks.Select(r => r.Level));
            Assert.Equal(1, snapshot.Risks[0].Value);
            Assert.Equal(25, snapshot.Risks[0].WidthPercent);
            Assert.Equal(1, snapshot.Risks[1].Value);
            Assert.Equal(3, snapshot.Milestones.Count);
        }
    }

    [Fact]
    public async Task ViewModelLoadsActiveYearAndCycleAndBuildsBarGeometry()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            IStudentRepository repo = host.Services.GetRequiredService<IStudentRepository>();
            int now = DateTime.UtcNow.Year;
            await repo.InsertAsync(NewStudent("B1", year, cycle, "ذكر", now - 15, "1A"));
            await repo.InsertAsync(NewStudent("B2", year, cycle, "ذكر", now - 15, "1A"));
            await repo.InsertAsync(NewStudent("B3", year, cycle, "أنثى", now - 15, "1A"));

            var vm = (DashboardViewModel)PageViewModelFactory.Create(host.Services, typeof(DashboardViewModel));
            Assert.False(vm.IsLoaded);
            Assert.Equal("بانتظار البيانات", vm.GenderBalanceStatusText);
            // Task 22: awaiting the command's own task replaces the loaded-poll.
            await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

            Assert.Equal(year, vm.SchoolYear);
            Assert.Equal(cycle, vm.CycleCode);
            Assert.False(vm.HasError);
            Assert.Equal("3", vm.TotalText);
            Assert.True(vm.HasGenderData);
            BarPair bar = Assert.Single(vm.AgeBars);
            Assert.Equal(DashboardViewModel.MaxBarHeight, bar.FirstHeight);
            Assert.Equal(DashboardViewModel.MaxBarHeight / 2, bar.SecondHeight);
            Assert.True(vm.HasAgeData);
            Assert.False(vm.HasRatioData);
            Assert.Equal(4, vm.Risks.Count);
        }
    }

    [Fact]
    public async Task ViewModelSurfacesQueryFailureInsteadOfThrowing()
    {
        (TestHost host, _, _) = await SignedInHostAsync();
        using (host)
        {
            RecordingErrorSink sink = new();
            DashboardViewModel vm = new(
                new ThrowingQuery(),
                host.Services.GetRequiredService<AppSession>(),
                host.Services.GetRequiredService<AppSession>(),
                sink);
            // Task 22: awaiting the command's own task replaces the loaded-poll.
            await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

            Assert.True(vm.HasError);
            Assert.Single(sink.Described);
            Assert.Equal("تعذر تحميل بيانات مسار الطالب. حاول مرة أخرى.", vm.ErrorMessage);
            Assert.False(vm.IsBusy);
            Assert.Empty(vm.AgeBars);
        }
    }

    [Fact]
    public async Task LoadFailureLogsThroughDescribeAndKeepsLoadErrorMessageAsPrefixWithReferenceSuffix()
    {
        (TestHost host, _, _) = await SignedInHostAsync();
        using (host)
        {
            var sink = new SuffixErrorSink(" (رقم المرجع: TEST8888)");
            DashboardViewModel vm = new(
                new ThrowingQuery(),
                host.Services.GetRequiredService<AppSession>(),
                host.Services.GetRequiredService<AppSession>(),
                sink);
            // Task 22: awaiting the command's own task replaces the loaded-poll.
            await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

            Assert.True(vm.HasError);
            Assert.Single(sink.Described);
            Assert.Equal("تعذر تحميل بيانات مسار الطالب. حاول مرة أخرى. (رقم المرجع: TEST8888)", vm.ErrorMessage);
            Assert.False(vm.IsBusy);
        }
    }

    [Fact]
    public async Task ViewModelComputesGenderBalanceLevelBreakdownAndCalmZeroRisks()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            IStudentRepository repo = host.Services.GetRequiredService<IStudentRepository>();
            int now = DateTime.UtcNow.Year;
            // Level 1 students (1 male, 1 female in section 1A)
            await repo.InsertAsync(NewStudent("C1", year, cycle, "ذكر", now - 13, "1A"));
            await repo.InsertAsync(NewStudent("C2", year, cycle, "أنثى", now - 13, "1A"));
            // Level 2 students (1 dropout male, 1 active female in section 2B)
            await repo.InsertAsync(NewStudent("C3", year, cycle, "ذكر", now - 14, "2B", StudentStatus.Dropout));
            await repo.InsertAsync(NewStudent("C4", year, cycle, "أنثى", now - 14, "2B"));

            var vm = (DashboardViewModel)PageViewModelFactory.Create(host.Services, typeof(DashboardViewModel));
            await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

            // 1. FemalePercentage and MalePercentage sum to 100 when students exist.
            Assert.Equal(100, vm.FemalePercentage + vm.MalePercentage);
            Assert.Equal(50, vm.FemalePercentage);
            Assert.Equal(50, vm.MalePercentage);

            // 2. Levels collection is populated with the 2 seeded levels ("1" and "2").
            Assert.Equal(2, vm.Levels.Count);
            Assert.Contains(vm.Levels, l => l.LevelCode == "1");
            Assert.Contains(vm.Levels, l => l.LevelCode == "2");

            // Executing vm.SelectLevelCommand.Execute("1") filters TotalText to level "1" students.
            Assert.Equal("4", vm.TotalText);
            vm.SelectLevelCommand.Execute("1");
            Assert.True(vm.IsLevelFiltered);
            Assert.Equal("2", vm.TotalText);

            // Executing vm.ResetLevelFilterCommand.Execute(null) restores all students.
            vm.ResetLevelFilterCommand.Execute(null);
            Assert.False(vm.IsLevelFiltered);
            Assert.Equal("4", vm.TotalText);

            // 3. SetAgeGenderFilterCommand and ToggleAgePercentagesCommand update AgeBars.
            Assert.True(vm.IsAgeFilterAll);
            vm.SetAgeGenderFilterCommand.Execute("males");
            Assert.True(vm.IsAgeFilterMales);
            Assert.All(vm.AgeBars, b =>
            {
                Assert.True(b.ShowFirst);
                Assert.False(b.ShowSecond);
            });

            vm.ToggleAgePercentagesCommand.Execute(null);
            Assert.True(vm.ShowAgePercentages);
            Assert.All(vm.AgeBars, b => Assert.EndsWith("%", b.ValueText, StringComparison.Ordinal));

            // 4. When a RiskCohort has Value == 0, its EffectiveLevel is RiskLevel.Monitor (calm zero-state),
            // and when Value > 0, its EffectiveLevel preserves RiskLevel.Critical.
            RiskCohort dropoutRisk = vm.Risks.First(r => r.Level == RiskLevel.Critical);
            Assert.Equal(1, dropoutRisk.Value);
            Assert.Equal(RiskLevel.Critical, dropoutRisk.EffectiveLevel);

            RiskCohort unjoinedRisk = vm.Risks.First(r => r.Level == RiskLevel.Warning);
            Assert.Equal(0, unjoinedRisk.Value);
            Assert.Equal(RiskLevel.Monitor, unjoinedRisk.EffectiveLevel);
        }
    }

    [Fact]
    public async Task HomePageComputesSubjectRatiosFromTimetableAndCrossFiltersByLevel()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            IStudentRepository repo = host.Services.GetRequiredService<IStudentRepository>();
            int now = DateTime.UtcNow.Year;
            await repo.InsertAsync(NewStudent("S1", year, cycle, "ذكر", now - 13, "1A"));
            await repo.InsertAsync(NewStudent("S2", year, cycle, "أنثى", now - 13, "1A"));
            await repo.InsertAsync(NewStudent("S3", year, cycle, "ذكر", now - 14, "2B"));
            await repo.InsertAsync(NewStudent("S4", year, cycle, "أنثى", now - 18, "2B"));

            Pencil2.Application.ImportCenter.ITimetableDataStore timetableStore =
                host.Services.GetRequiredService<Pencil2.Application.ImportCenter.ITimetableDataStore>();

            const string timetableJson = """
            {
              "version": 4,
              "activities": [
                {
                  "id": "act-1",
                  "teacherKey": "tafwij:أستاذ الرياضيات",
                  "subject": "الرياضيات",
                  "subjectCode": "MATH",
                  "students": "1A",
                  "classes": ["1A"],
                  "day": "الاثنين",
                  "period": "morning",
                  "startSlot": "H1",
                  "duration": 1
                },
                {
                  "id": "act-2",
                  "teacherKey": "tafwij:أستاذ الرياضيات",
                  "subject": "الرياضيات",
                  "subjectCode": "MATH",
                  "students": "2B",
                  "classes": ["2B"],
                  "day": "الثلاثاء",
                  "period": "morning",
                  "startSlot": "H1",
                  "duration": 1
                },
                {
                  "id": "act-3",
                  "teacherKey": "tafwij:أستاذ الفيزياء",
                  "subject": "فيزياء",
                  "students": "2B G1",
                  "classes": ["2B"],
                  "day": "الأربعاء",
                  "period": "morning",
                  "startSlot": "H1",
                  "duration": 1
                }
              ]
            }
            """;

            await timetableStore.UpsertAsync(year, cycle, timetableJson);

            var vm = (DashboardViewModel)PageViewModelFactory.Create(host.Services, typeof(DashboardViewModel));
            await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

            Assert.True(vm.HasRatioData);
            Assert.Equal(2, vm.SubjectRatios.Count);
            Assert.Equal("نسبة الطلاب حسب المادة", vm.SubjectCardTitle);

            SubjectRatioItem math = Assert.Single(vm.SubjectRatios, r => r.Subject == "الرياضيات");
            Assert.Equal("100% (4 تلميذ)", math.PrimaryMetricText);
            Assert.Equal("4 تلميذ/أستاذ", math.SecondaryMetricText);

            SubjectRatioItem physics = Assert.Single(vm.SubjectRatios, r => r.Subject == "الفيزياء والكيمياء");
            Assert.Equal("50% (2 تلميذ)", physics.PrimaryMetricText);

            // Switch to per-teacher view mode
            vm.SetSubjectViewModeCommand.Execute("teachers");
            Assert.Equal("نسبة الطلاب لكل معلم حسب المادة", vm.SubjectCardTitle);
            Assert.Equal("4 تلميذ/أستاذ", vm.SubjectRatios.First(r => r.Subject == "الرياضيات").PrimaryMetricText);

            // Cross-filter by Level 1 ("1A" only has Math, not Physics)
            vm.SelectLevelCommand.Execute("1");
            Assert.Single(vm.SubjectRatios);
            Assert.Equal("الرياضيات", vm.SubjectRatios[0].Subject);

            // Compact zero-risk bar is active when all risks are 0
            Assert.True(vm.AreAllRisksZero);
            Assert.True(vm.ShowCompactZeroRisksBar);
            vm.ToggleExpandZeroRiskCardsCommand.Execute(null);
            Assert.False(vm.ShowCompactZeroRisksBar);
            Assert.True(vm.ShowFullRiskCards);
        }
    }

    [Fact]
    public async Task GuardedCommandsAllowNullParameterAndPreserveFallbackBehavior()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            await host.Services.GetRequiredService<IStudentRepository>()
                .InsertAsync(NewStudent("COMMANDS-1", year, cycle, "ذكر", 2010, "1A"));
            var vm = (DashboardViewModel)PageViewModelFactory.Create(host.Services, typeof(DashboardViewModel));
            await ((IAsyncRelayCommand)vm.RefreshCommand).ExecuteAsync(null);

            Assert.True(vm.SetAgeGenderFilterCommand.CanExecute(null));
            Assert.True(vm.ToggleAgePercentagesCommand.CanExecute(null));
            Assert.True(vm.SelectAgeBarCommand.CanExecute(null));
            Assert.True(vm.ClearSelectedAgeBarCommand.CanExecute(null));
            Assert.True(vm.SelectLevelCommand.CanExecute(null));
            Assert.True(vm.ResetLevelFilterCommand.CanExecute(null));
            Assert.True(vm.SetSubjectViewModeCommand.CanExecute(null));
            Assert.True(vm.ToggleExpandZeroRiskCardsCommand.CanExecute(null));

            vm.SetAgeGenderFilterCommand.Execute("males");
            Assert.True(vm.IsAgeFilterMales);
            vm.SetAgeGenderFilterCommand.Execute(null);
            Assert.True(vm.IsAgeFilterAll);

            var sampleBar = new BarPair("15", "1", 10, 10, "m", "f", "desc") { Age = 15 };
            vm.SelectAgeBarCommand.Execute(sampleBar);
            Assert.Same(sampleBar, vm.SelectedAgeBar);
            Assert.True(vm.HasSelectedAgeBar);
            vm.SelectAgeBarCommand.Execute(null);
            Assert.False(vm.HasSelectedAgeBar);

            vm.SelectAgeBarCommand.Execute(sampleBar);
            Assert.True(vm.HasSelectedAgeBar);
            vm.ClearSelectedAgeBarCommand.Execute(null);
            Assert.False(vm.HasSelectedAgeBar);

            vm.SelectLevelCommand.Execute("1");
            Assert.True(vm.IsLevelFiltered);
            vm.SelectLevelCommand.Execute(null);
            Assert.False(vm.IsLevelFiltered);

            vm.SelectLevelCommand.Execute("1");
            Assert.True(vm.IsLevelFiltered);
            vm.ResetLevelFilterCommand.Execute(null);
            Assert.False(vm.IsLevelFiltered);

            vm.SetSubjectViewModeCommand.Execute("teachers");
            Assert.Equal("نسبة الطلاب لكل معلم حسب المادة", vm.SubjectCardTitle);
            vm.SetSubjectViewModeCommand.Execute(null);
            Assert.Equal("نسبة الطلاب حسب المادة", vm.SubjectCardTitle);

            bool initialExpanded = vm.ExpandZeroRiskCards;
            vm.ToggleExpandZeroRiskCardsCommand.Execute(null);
            Assert.NotEqual(initialExpanded, vm.ExpandZeroRiskCards);

            bool initialPercentages = vm.ShowAgePercentages;
            vm.ToggleAgePercentagesCommand.Execute(null);
            Assert.NotEqual(initialPercentages, vm.ShowAgePercentages);
        }
    }

    private sealed class SuffixErrorSink(string suffix) : ICommandErrorSink
    {
        public List<Exception> Described { get; } = [];

        public void Report(Exception exception) => throw new NotSupportedException();

        public Pencil2.App.Common.Errors.UserError Describe(Exception exception)
        {
            Described.Add(exception);
            return new Pencil2.App.Common.Errors.UserError(
                Pencil2.App.Common.Errors.ErrorKind.Unexpected,
                "حدث خطأ غير متوقع",
                Pencil2.App.Services.MessageSeverity.Error,
                "TEST8888",
                suffix);
        }
    }
}
