using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

public sealed class TeacherCorrectionUiTests
{
    private const string HistoricalYear = "2025/2026";
    private const string Password = "Ed1t-passw0rd!";

    [Theory]
    [InlineData("confirm")]
    [InlineData("cancel")]
    [InlineData("blank-reason")]
    [InlineData("relogin")]
    [InlineData("destination")]
    public async Task EditorRequiresExplicitConfirmationAndPreservesCapturedValues(string scenario)
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        var messages = new StubMessages { Confirmed = scenario != "cancel", Reason = scenario == "blank-reason" ? " " : "UI reason" };
        var errors = new RecordingErrorSink();
        host.Registrations.AddTeacherCorrections();
        host.Registrations.AddSingleton<IMessageService>(messages);
        host.Registrations.AddSingleton<ICommandErrorSink>(errors);
        using ServiceProvider services = host.Registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        string cycle = session.ActiveCycle!;
        int id = await SeedHistoricalTeacherAsync(host.DbPath, clock, cycle);
        await session.SetActiveSchoolYearAsync(HistoricalYear);
        TeacherEditorViewModel editor = services.GetRequiredService<TeacherEditorViewModel>();
        Assert.True(await editor.BeginEditAsync(id));
        Assert.False(editor.CanEditFields);
        Assert.True(editor.CanCorrect);
        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.False(await editor.SaveAsync());
        editor.BeginCorrectionCommand.Execute(null);
        Assert.True(editor.CanEditFields);
        editor.FullName = "Confirmed";
        editor.FunctionCode = "E003";
        messages.DuringConfirmation = async () =>
        {
            editor.FullName = "Later edit";
            if (scenario == "relogin")
            {
                SessionContext login = services.GetRequiredService<SessionContext>();
                SessionUser user = login.Current!;
                login.SignOut();
                login.SignIn(user);
            }
            else if (scenario == "destination")
            {
                await session.SetActiveSchoolYearAsync("2026/2027");
            }
        };

        await ((IAsyncRelayCommand)editor.CorrectCommand).ExecuteAsync(null);

        Assert.NotNull(messages.Request);
        Assert.True(messages.Request.RequireInput);
        Assert.Equal(ConfirmType.Warning, messages.Request.Type);
        Assert.Contains(HistoricalYear, messages.Request.Message);
        Assert.Contains(cycle, messages.Request.Message);
        Assert.Contains("Confirmed", messages.Request.Detail);
        Assert.Contains("سنوية", messages.Request.Detail);
        Assert.Contains("عنوان المهمة: إدارة", messages.Request.Detail);
        Assert.Contains("النطاق: مشترك على مستوى المؤسسة", messages.Request.Detail);
        Assert.False(editor.IsCorrectionMode);
        if (scenario == "relogin")
        {
            Assert.Single(errors.Reported);
        }
        else
        {
            Assert.Empty(errors.Reported);
        }
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        Teacher saved = (await check.Teachers.FindAsync(id))!;
        Assert.Equal(scenario == "confirm" ? "Confirmed" : "Original", saved.FullName);
        Assert.Equal(scenario == "confirm" ? "إدارة" : null, saved.FunctionTitle);
        List<AuditLogEntry> audits = await check.AuditLog.Where(row =>
            row.EntityType == nameof(Teacher) && row.Action == AuditAction.Updated).ToListAsync();
        if (scenario == "confirm")
        {
            AuditLogEntry audit = Assert.Single(audits);
            Assert.Contains("UI reason", audit.Reason);
            Assert.Contains("Original", audit.BeforeJson);
            Assert.Contains("Confirmed", audit.AfterJson);
        }
        else
        {
            Assert.Empty(audits);
        }
    }

    [Fact]
    public async Task HistoricalDuplicatePprIsShownOnTheFieldBeforeConfirmation()
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        var messages = new StubMessages { Confirmed = true, Reason = "Reason" };
        var errors = new RecordingErrorSink();
        host.Registrations.AddTeacherCorrections();
        host.Registrations.AddSingleton<IMessageService>(messages);
        host.Registrations.AddSingleton<ICommandErrorSink>(errors);
        using ServiceProvider services = host.Registrations.BuildServiceProvider();
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        int id = await SeedHistoricalTeacherAsync(host.DbPath, clock, session.ActiveCycle!);
        await SeedHistoricalTeacherAsync(host.DbPath, clock, session.ActiveCycle!, ppr: "UI-2");
        await session.SetActiveSchoolYearAsync(HistoricalYear);
        TeacherEditorViewModel editor = services.GetRequiredService<TeacherEditorViewModel>();
        Assert.True(await editor.BeginEditAsync(id));
        editor.BeginCorrectionCommand.Execute(null);
        editor.Ppr = "ui-٢";

        await ((IAsyncRelayCommand)editor.CorrectCommand).ExecuteAsync(null);

        Assert.NotNull(editor.PprError);
        Assert.True(editor.CanEditFields);
        Assert.Null(messages.Request);
        Assert.Empty(errors.Reported);
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        Assert.Equal("UI-1", (await check.Teachers.FindAsync(id))!.Ppr);
    }

    [Fact]
    public async Task InvalidTeacherFieldsAreRejectedBeforeConfirmation()
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        var messages = new StubMessages { Confirmed = true, Reason = "Reason" };
        host.Registrations.AddTeacherCorrections();
        host.Registrations.AddSingleton<IMessageService>(messages);
        using ServiceProvider services = host.Registrations.BuildServiceProvider();
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        int id = await SeedHistoricalTeacherAsync(host.DbPath, clock, session.ActiveCycle!);
        await session.SetActiveSchoolYearAsync(HistoricalYear);
        TeacherEditorViewModel editor = services.GetRequiredService<TeacherEditorViewModel>();
        Assert.True(await editor.BeginEditAsync(id));
        editor.BeginCorrectionCommand.Execute(null);
        editor.Email = "invalid";
        await ((IAsyncRelayCommand)editor.CorrectCommand).ExecuteAsync(null);
        Assert.NotNull(editor.EmailError);
        Assert.Null(messages.Request);
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        Assert.Equal("Original", (await check.Teachers.FindAsync(id))!.FullName);
    }

    [Fact]
    public async Task ViewerSeesHistoricalEditorReadOnlyWithoutCorrectionAction()
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        host.Registrations.AddTeacherCorrections();
        host.Registrations.AddSingleton<IMessageService>(new StubMessages());
        using ServiceProvider services = host.Registrations.BuildServiceProvider();
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        int id = await SeedHistoricalTeacherAsync(host.DbPath, clock, session.ActiveCycle!);
        await session.SetActiveSchoolYearAsync(HistoricalYear);
        SessionContext login = services.GetRequiredService<SessionContext>();
        SessionUser user = login.Current!;
        login.SignIn(user with { Role = Roles.Specialiste });

        TeacherEditorViewModel editor = services.GetRequiredService<TeacherEditorViewModel>();
        Assert.True(await editor.BeginEditAsync(id));
        Assert.True(editor.IsReadOnlyYear);
        Assert.False(editor.CanEditFields);
        Assert.False(editor.CanCorrect);
        Assert.False(editor.BeginCorrectionCommand.CanExecute(null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => editor.CorrectAsync());
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        Assert.Equal("Original", (await check.Teachers.FindAsync(id))!.FullName);
    }

    [Fact]
    public async Task SessionContextChangeExitsCorrectionModeAndRefreshesCanCorrect()
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        host.Registrations.AddTeacherCorrections();
        host.Registrations.AddSingleton<IMessageService>(new StubMessages());
        using ServiceProvider services = host.Registrations.BuildServiceProvider();
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        int id = await SeedHistoricalTeacherAsync(host.DbPath, clock, session.ActiveCycle!);
        await session.SetActiveSchoolYearAsync(HistoricalYear);

        TeacherEditorViewModel editor = services.GetRequiredService<TeacherEditorViewModel>();
        Assert.True(await editor.BeginEditAsync(id));
        editor.BeginCorrectionCommand.Execute(null);
        Assert.True(editor.IsCorrectionMode);

        // Role switch triggers ICorrectionSessionEvents.ContextChanged while editor is open.
        SessionContext login = services.GetRequiredService<SessionContext>();
        login.SignIn(login.Current! with { Role = Roles.Specialiste });

        Assert.False(editor.IsCorrectionMode);
        Assert.False(editor.CanCorrect);
        Assert.False(editor.CanEditFields);
    }

    private static async Task<int> SeedHistoricalTeacherAsync(string path, TimeProvider clock, string cycle, string ppr = "UI-1")
    {
        var factory = new Pencil2DbContextFactory(path, () => null, false, clock);
        await using Pencil2DbContext seed = factory.CreateDbContext();
        var teacher = new Teacher { SchoolYear = HistoricalYear, FullName = "Original", Ppr = ppr };
        seed.Teachers.Add(teacher);
        await seed.SaveChangesAsync();
        seed.TeacherCycleAffiliations.Add(new TeacherCycleAffiliation
        {
            TeacherId = teacher.Id, SchoolYear = HistoricalYear, CycleCode = cycle, IsActive = true,
        });
        await seed.SaveChangesAsync();
        return teacher.Id;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubMessages : IMessageService
    {
        public bool Confirmed { get; init; }
        public string? Reason { get; init; }
        public Func<Task>? DuringConfirmation { get; set; }
        public ConfirmRequest? Request { get; private set; }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }

        public async Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Request = request;
            if (DuringConfirmation is not null) { await DuringConfirmation(); }
            return new ConfirmResult(Confirmed, Reason, !Confirmed);
        }
    }
}
