using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentCorrectionUiTests
{
    private const string HistoricalYear = "2025/2026";
    private const string Password = "Ed1t-passw0rd!";

    [Theory]
    [InlineData("confirm")]
    [InlineData("cancel")]
    [InlineData("relogin")]
    public async Task EditorConfirmationUsesCapturedInputsOrLeavesDataUnchanged(string scenario)
    {
        using TestHost host = new(clock: new FixedClock());
        await host.Services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = host.Services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        string cycle = session.ActiveCycle!;
        IStudentRepository repo = host.Services.GetRequiredService<IStudentRepository>();
        long id = await repo.InsertAsync(new Student
        {
            Code = "UI-1", FullName = "Original", SchoolYear = "2026/2027", CycleCode = cycle,
        });
        await using (Pencil2DbContext seed = await host.Services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync())
        {
            await seed.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE students SET school_year = {HistoricalYear} WHERE id = {id}");
        }

        await session.SetActiveSchoolYearAsync(HistoricalYear);
        var prompts = new StubPrompts();
        bool confirm = scenario == "confirm";
        var messages = new StubMessages { Confirmed = scenario != "cancel" };
        var errors = new RecordingErrorSink();
        var vm = new StudentEditorViewModel(
            host.Services.GetRequiredService<StudentQueryService>(),
            host.Services.GetRequiredService<StudentCommandService>(), prompts, errors,
            host.Services.GetRequiredService<Pencil2.App.Common.Session.ISchoolYearProvider>(),
            session, messages, new FixedClock(), host.Services.GetRequiredService<CorrectionExecution>());
        vm.SchoolYear = HistoricalYear;
        await vm.BeginEditAsync(id);
        Assert.True(vm.CanCorrect);
        vm.FullName = "Confirmed";
        messages.DuringConfirmation = () =>
        {
            vm.FullName = "Later edit";
            if (scenario == "relogin")
            {
                SessionContext login = host.Services.GetRequiredService<SessionContext>();
                SessionUser user = login.Current!;
                login.SignOut();
                login.SignIn(user);
            }
        };

        await ((IAsyncRelayCommand)vm.CorrectCommand).ExecuteAsync(null);

        Assert.NotNull(messages.Request);
        Assert.True(messages.Request.RequireInput);
        Assert.Equal(ConfirmType.Warning, messages.Request.Type);
        Assert.Contains(HistoricalYear, messages.Request.Message);
        if (scenario == "relogin")
        {
            Assert.Single(errors.Reported);
        }
        else
        {
            Assert.Empty(errors.Reported);
        }
        await using Pencil2DbContext check = await host.Services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        Student saved = (await check.Students.FindAsync((int)id))!;
        Assert.Equal(confirm ? "Confirmed" : "Original", saved.FullName);
        Assert.Equal("Later edit", vm.FullName);
        var audits = await check.AuditLog.Where(row => row.EntityType == nameof(Student)
            && row.Action == AuditAction.Updated).ToListAsync();
        if (confirm)
        {
            Assert.Contains(audits, row => row.Reason!.Contains("UI reason"));
        }
        else
        {
            Assert.Empty(audits);
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class StubMessages : IMessageService
    {
        public bool Confirmed { get; init; }
        public Action? DuringConfirmation { get; set; }
        public ConfirmRequest? Request { get; private set; }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Request = request;
            DuringConfirmation?.Invoke();
            return Task.FromResult(new ConfirmResult(Confirmed, "UI reason", !Confirmed));
        }
    }
}
