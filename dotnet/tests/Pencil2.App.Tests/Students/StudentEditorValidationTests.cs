using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentEditorValidationTests
{
    private const string Password = "Ed1t-passw0rd!";

    private sealed class StubPrompts : IUserPrompts
    {
        public List<string> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false) => Toasts.Add(message);
    }

    private sealed class StubErrors : ICommandErrorSink
    {
        public void Report(Exception exception)
        {
        }
    }

    private static StudentEditorViewModel CreateVm(TestHost host, string cycle, StubPrompts prompts) =>
        new(
            host.Services.GetRequiredService<StudentQueryService>(),
            host.Services.GetRequiredService<StudentCommandService>(),
            prompts,
            new StubErrors());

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
        // FK parents for the S1 section this fixture inserts students into.
        await using Pencil2DbContext db = await host.Services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        db.EducationLevels.Add(
            new EducationLevel { LevelCode = "L1", CycleCode = cycle, LabelAr = "L1" });
        db.Sections.Add(
            new Section
            {
                SectionCode = "S1", RawName = "S1", NormalizedName = "s1",
                CycleCode = cycle, LevelCode = "L1", SchoolYear = year,
            });
        await db.SaveChangesAsync();
    }

    [Fact]
    public void EmptyFormFailsWithRequiredFieldsMessage()
    {
        using TestHost host = new();
        var vm = CreateVm(host, "C", new StubPrompts());

        Assert.False(vm.Validate());
        Assert.Contains("code", vm.ValidationError ?? string.Empty);
    }

    [Fact]
    public void MalformedSchoolYearFails()
    {
        using TestHost host = new();
        var vm = CreateVm(host, "C", new StubPrompts());
        vm.Code = "G1";
        vm.FullName = "Test";
        vm.SchoolYear = "2025";

        Assert.False(vm.Validate());
        Assert.Contains("YYYY/YYYY", vm.ValidationError ?? string.Empty);
    }

    [Fact]
    public void MalformedBirthDateFails()
    {
        using TestHost host = new();
        var vm = CreateVm(host, "C", new StubPrompts());
        vm.Code = "G1";
        vm.FullName = "Test";
        vm.SchoolYear = "2025/2026";
        vm.BirthDate = "not-a-date";

        Assert.False(vm.Validate());
        Assert.NotNull(vm.ValidationError);
    }

    [Theory]
    [InlineData("X", false)]
    [InlineData("M", true)]
    [InlineData("F", true)]
    [InlineData("ذكر", true)]
    public void GenderMustBeKnown(string gender, bool valid)
    {
        using TestHost host = new();
        var vm = CreateVm(host, "C", new StubPrompts());
        vm.Code = "G1";
        vm.FullName = "Test";
        vm.SchoolYear = "2025/2026";
        vm.Gender = gender;

        Assert.Equal(valid, vm.Validate());
    }

    [Theory]
    [InlineData("bogus", false)]
    [InlineData("active", true)]
    [InlineData("dropout", true)]
    public void StatusMustBeAValidCode(string status, bool valid)
    {
        using TestHost host = new();
        var vm = CreateVm(host, "C", new StubPrompts());
        vm.Code = "G1";
        vm.FullName = "Test";
        vm.SchoolYear = "2025/2026";
        vm.Status = status;

        Assert.Equal(valid, vm.Validate());
    }

    [Fact]
    public async Task BeginEditPopulatesFieldsAndNormalizesGender()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var repo = host.Services.GetRequiredService<IStudentRepository>();
            long id = await repo.InsertAsync(new Student
            {
                Code = "G7",
                FullName = "سلمى العلوي",
                Gender = "ذكر",
                Section = "S1",
                Level = "L1",
                SchoolName = "School",
                SchoolYear = year,
                CycleCode = cycle,
            });

            var prompts = new StubPrompts();
            var vm = CreateVm(host, cycle, prompts);
            vm.SchoolYear = year;
            await vm.BeginEditAsync(id);

            Assert.Equal("سلمى العلوي", vm.FullName);
            Assert.Equal("G7", vm.Code);
            Assert.Equal("M", vm.Gender);
            Assert.Equal("تعديل تلميذ", vm.Title);
            Assert.False(vm.IsNew);
            Assert.Empty(prompts.Toasts);
        }
    }

    [Fact]
    public async Task BeginEditAsyncWithInvalidYearToastsAndResetsBusy()
    {
        var signedIn = await SignedInHostAsync();
        using (signedIn.Host)
        {
            var prompts = new StubPrompts();
            var vm = CreateVm(signedIn.Host, signedIn.Cycle, prompts);
            vm.SchoolYear = "bogus";

            await vm.BeginEditAsync(1);

            Assert.True(vm.IsNew);
            Assert.False(vm.IsBusy);
            Assert.Single(prompts.Toasts);
        }
    }

    [Fact]
    public async Task BeginEditUnknownIdToastsError()
    {
        (TestHost host, string year, string cycle) = await SignedInHostAsync();
        using (host)
        {
            var prompts = new StubPrompts();
            var vm = CreateVm(host, cycle, prompts);
            vm.SchoolYear = year;
            await vm.BeginEditAsync(987654);

            Assert.True(vm.IsNew);
            Assert.Contains("التلميذ غير موجود", prompts.Toasts);
        }
    }
}
