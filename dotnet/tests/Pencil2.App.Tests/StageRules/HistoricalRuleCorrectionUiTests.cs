using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.StageRules;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class HistoricalRuleCorrectionUiTests
{
    private const string Year = "2025/2026";
    private const string Password = "Ed1t-passw0rd!";

    [Theory]
    [InlineData("confirm")]
    [InlineData("cancel")]
    [InlineData("blank")]
    [InlineData("destination")]
    [InlineData("stale")]
    public async Task ProductionEditorRequiresConfirmationAndUsesCapturedValues(string scenario)
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        var messages = new StubMessages { Confirmed = scenario != "cancel", Reason = scenario == "blank" ? " " : "UI reason" };
        host.Registrations.AddSingleton<IMessageService>(messages);
        host.Registrations.AddSingleton<ICommandErrorSink>(new RecordingErrorSink());
        using ServiceProvider services = host.Registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        await SeedRulesAsync(host.DbPath, clock);
        await session.SetActiveSchoolYearAsync(Year);
        Assert.Same(services.GetRequiredService<IReferenceDataService>(), services.GetRequiredService<IRuleCorrectionService>());
        Assert.IsType<EfRulePackageService>(services.GetRequiredService<IRulePackageService>());
        var page = (StageRulesViewModel)PageViewModelFactory.Create(services, typeof(StageRulesViewModel));
        await page.LoadAsync();
        CoefficientRowViewModel row = page.Coefficients.First(candidate => candidate.EffectiveCoefficient < 20);
        page.BeginEditCoefficient(row);
        RuleEditViewModel edit = page.ActiveEdit!;
        int requested = edit.Value + 1;
        edit.Value = requested;
        edit.Reason = "Initial reason";
        edit.MemoRef = "ui-memo";
        messages.DuringConfirmation = async () =>
        {
            edit.Value = 20;
            edit.MemoRef = "changed";
            if (scenario == "destination")
            {
                await session.SetActiveSchoolYearAsync("2026/2027");
            }
            if (scenario == "stale")
            {
                await using Pencil2DbContext concurrent = await services
                    .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
                RuleSet source = await concurrent.RuleSets.SingleAsync(set =>
                    set.SchoolYear == Year && set.Status == RuleSetStatuses.Active);
                var change = new RuleCorrectionChange(RuleCorrectionKind.Coefficient, false, Year,
                    row.CycleCode, row.LevelCode ?? "*", row.StreamCode ?? "*", row.SubjectCode,
                    requested == 20 ? 18 : requested + 1, 0, "Competing reason", "competing");
                var request = new RuleCorrectionRequest(change, source.Id, source.Revision);
                using PendingCorrection pending = services.GetRequiredService<CorrectionExecution>()
                    .Prepare(RuleCorrection.For(request));
                using ConfirmedCorrection confirmed = pending.Confirm(change.Reason);
                Assert.True((await confirmed.ExecuteAsync(token =>
                    services.GetRequiredService<IRuleCorrectionService>().CorrectAsync(request, token))).Ok);
            }
        };

        await page.SaveEditAsync();
        Assert.NotNull(messages.Request);
        Assert.Equal(ConfirmType.Warning, messages.Request.Type);
        Assert.True(messages.Request.RequireInput);
        Assert.Contains(Year, messages.Request.Message);
        Assert.Contains(requested.ToString(System.Globalization.CultureInfo.InvariantCulture), messages.Request.Detail);
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        List<RuleChangeLog> logs = await check.RuleChangeLogs.Where(log => log.Action == RuleChangeActions.UpsertCustom).ToListAsync();
        if (scenario == "confirm")
        {
            RuleChangeLog log = Assert.Single(logs);
            Assert.Equal("UI reason", log.Reason);
            Assert.Equal("ui-memo", log.MemoRef);
            Assert.Contains($"\"coefficient\":{requested}", log.NewValue);
            RuleSet active = await check.RuleSets.SingleAsync(set => set.SchoolYear == Year && set.Status == RuleSetStatuses.Active);
            CoefficientRule saved = await check.CoefficientRules.SingleAsync(rule =>
                rule.RuleSetId == active.Id && rule.CycleCode == row.CycleCode && rule.LevelCode == row.LevelCode
                && rule.StreamCode == row.StreamCode && rule.SubjectCode == row.SubjectCode && rule.Source == RuleSource.Custom);
            Assert.Equal(requested, saved.Coefficient);
        }
        else if (scenario == "stale")
        {
            RuleChangeLog competing = Assert.Single(logs);
            Assert.Equal("competing", competing.MemoRef);
        }
        else
        {
            Assert.Empty(logs);
        }
    }

    [Fact]
    public async Task ProductionEditorConfirmsAndPersistsHistoricalReset()
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        var messages = new StubMessages { Confirmed = true, Reason = "UI reason" };
        host.Registrations.AddSingleton<IMessageService>(messages);
        host.Registrations.AddSingleton<ICommandErrorSink>(new RecordingErrorSink());
        using ServiceProvider services = host.Registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        await SeedRulesAsync(host.DbPath, clock);
        await session.SetActiveSchoolYearAsync(Year);
        var page = (StageRulesViewModel)PageViewModelFactory.Create(services, typeof(StageRulesViewModel));
        await page.LoadAsync();
        CoefficientRowViewModel row = page.Coefficients.First(candidate => candidate.EffectiveCoefficient < 20);
        page.BeginEditCoefficient(row);
        page.ActiveEdit!.Value++;
        page.ActiveEdit.Reason = "Initial reason";
        page.ActiveEdit.MemoRef = "first";
        await page.SaveEditAsync();
        CoefficientRowViewModel updated = page.Coefficients.Single(candidate =>
            candidate.CycleCode == row.CycleCode && candidate.LevelCode == row.LevelCode
            && candidate.StreamCode == row.StreamCode && candidate.SubjectCode == row.SubjectCode);
        page.BeginEditCoefficient(updated);
        Assert.True(page.ActiveEdit!.CanReset);
        page.ActiveEdit.Reason = "Initial reset reason";
        page.ActiveEdit.MemoRef = "reset-memo";
        await page.ResetEditAsync();
        Assert.NotNull(messages.Request);
        Assert.Equal(ConfirmType.Warning, messages.Request.Type);
        Assert.Contains(Year, messages.Request.Message);
        Assert.True(messages.Request.RequireInput);
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        RuleChangeLog log = await check.RuleChangeLogs.SingleAsync(log => log.Action == RuleChangeActions.ResetOfficial);
        Assert.Equal("UI reason", log.Reason);
        Assert.Equal("reset-memo", log.MemoRef);
        RuleSet active = await check.RuleSets.SingleAsync(set => set.SchoolYear == Year && set.Status == RuleSetStatuses.Active);
        Assert.False(await check.CoefficientRules.AnyAsync(rule => rule.RuleSetId == active.Id
            && rule.CycleCode == row.CycleCode && rule.LevelCode == row.LevelCode
            && rule.StreamCode == row.StreamCode && rule.SubjectCode == row.SubjectCode && rule.Source == RuleSource.Custom));
    }

    [Fact]
    public async Task HistoricalPreviewDoesNotProvisionMissingRules()
    {
        var clock = new FixedClock();
        using TestHost host = new(encrypted: false, clock: clock);
        var messages = new StubMessages { Confirmed = true, Reason = "UI reason" };
        host.Registrations.AddSingleton<IMessageService>(messages);
        host.Registrations.AddSingleton<ICommandErrorSink>(new RecordingErrorSink());
        using ServiceProvider services = host.Registrations.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        AppSession session = services.GetRequiredService<AppSession>();
        await session.InitializeAfterLoginAsync();
        await session.SetActiveSchoolYearAsync(Year);
        string cycle = services.GetRequiredService<IActorProvider>().Current.CycleCode!;
        var change = new RuleCorrectionChange(RuleCorrectionKind.Coefficient, false, Year, cycle,
            "TC", "TCS", "MATH", 8, 0, "reason", null);
        RuleEditResult? result = await services.GetRequiredService<HistoricalRuleEditor>()
            .ApplyAsync(change, CancellationToken.None);
        Assert.NotNull(result);
        Assert.False(result.Ok);
        Assert.Equal(StageRuleErrorCodes.RulesUnavailable, result.ErrorCode);
        Assert.Null(messages.Request);
        await using Pencil2DbContext check = await services
            .GetRequiredService<IDbContextFactory<Pencil2DbContext>>().CreateDbContextAsync();
        Assert.False(await check.RuleSets.AnyAsync(set => set.SchoolYear == Year));
    }

    private static async Task SeedRulesAsync(string path, TimeProvider clock)
    {
        var factory = new Pencil2DbContextFactory(path, () => null, false, clock);
        await using Pencil2DbContext seed = factory.CreateDbContext();
        await RuleProvisioner.EnsureYearAsync(seed, Year);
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
