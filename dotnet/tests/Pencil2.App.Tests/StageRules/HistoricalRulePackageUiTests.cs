using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.StageRules;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.StageRules.Packages;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.Lookups;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class HistoricalRulePackageUiTests
{
    private const string HistoryYear = "2025/2026";
    private const string Password = "Ed1t-passw0rd!";

    [Fact]
    public async Task HistoricalPackagePublishesAsNewRevisionThroughConfirmedCorrection()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        RulePackagePanelViewModel panel = fixture.Panel;
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await panel.OpenAsync();
        Assert.True(panel.HasReview);
        Assert.True(panel.IsHistoricalYear);
        Assert.True(panel.CanStage);
        Assert.Contains("إصدارًا جديدًا", panel.Limitation);
        Assert.Contains("إصدارًا جديدًا", panel.Summary);
        Assert.NotEmpty(panel.Changes);
        await panel.PublishAsync();
        Assert.False(panel.HasReview);
        Assert.NotNull(fixture.Messages.Request);
        Assert.True(fixture.Messages.Request.RequireInput);
        Assert.Contains(HistoryYear, fixture.Messages.Request.Message);
        Assert.Contains("سنة سابقة", fixture.Messages.Request.Title);
        int restored = panel.SelectedRevision!.Id;
        await using Pencil2DbContext db = await fixture.Factory.CreateDbContextAsync();
        RuleSet active = await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active);
        Assert.Equal(restored, active.Id);
        Assert.Equal(1, await db.AuditLog.CountAsync(row => row.EntityType == "RulePackage"));
        RulePackageExport exported = await fixture.Service.ExportAsync(HistoryYear, fixture.Cycle, restored);
        Assert.False(exported.LegacyPolicyUnavailable);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("blank")]
    [InlineData("destination")]
    [InlineData("actor")]
    [InlineData("dispose")]
    public async Task HistoricalConfirmationFailureOrContextLossNeverPublishes(string scenario)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        Assert.True(fixture.Panel.HasReview);
        fixture.Messages.Confirmed = scenario != "cancel";
        fixture.Messages.Reason = scenario == "blank" ? " " : "approved";
        fixture.Messages.DuringConfirmation = scenario switch
        {
            "destination" => () => fixture.Session.SetActiveSchoolYearAsync("2026/2027"),
            "actor" => () =>
            {
                fixture.Services.GetRequiredService<SessionContext>().SignOut();
                return Task.CompletedTask;
            },
            "dispose" => () =>
            {
                fixture.Page.Dispose();
                return Task.CompletedTask;
            },
            _ => null,
        };
        await fixture.Panel.PublishAsync();
        Assert.False(fixture.Panel.HasReview);
        await using Pencil2DbContext db = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
        Assert.Single(await db.RuleSets.Where(row => row.SchoolYear == HistoryYear).ToListAsync());
    }

    [Fact]
    public async Task HistoricalPackagePublishesFromAllClosedPublishedHistory()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        int sourceId;
        await using (Pencil2DbContext db = await fixture.Factory.CreateDbContextAsync())
        {
            var source = await db.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear);
            sourceId = source.Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE stage_rule_sets SET status = 'closed' WHERE id = {sourceId} AND school_year = {HistoryYear}
                """);
        }

        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        Assert.True(fixture.Panel.HasReview);
        fixture.Messages.Confirmed = true;
        fixture.Messages.Reason = "approved";
        await fixture.Panel.PublishAsync();
        Assert.False(fixture.Panel.HasReview);
        await using Pencil2DbContext check = await fixture.Factory.CreateDbContextAsync();
        var preserved = await check.RuleSets.IgnoreQueryFilters().SingleAsync(row => row.Id == sourceId);
        Assert.Equal(RuleSetStatuses.Closed, preserved.Status);
        var active = await check.RuleSets.SingleAsync(row => row.SchoolYear == HistoryYear && row.Status == RuleSetStatuses.Active);
        Assert.All(await check.CycleProfileAssignments.Where(row => row.SchoolYear == HistoryYear).ToListAsync(),
            row => Assert.Equal(active.Id, row.RuleSetId));
        Assert.Single(await check.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task HistoricalRestoreCreatesNewRevisionWithoutEditingHistory()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        RulePackagePanelViewModel panel = fixture.Panel;
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await panel.OpenAsync();
        await panel.PublishAsync();
        int first = panel.SelectedRevision!.Id;
        fixture.Files.Input = Package(fixture.Cycle, 11);
        await panel.OpenAsync();
        await panel.PublishAsync();
        int second = panel.SelectedRevision!.Id;
        Assert.NotEqual(first, second);
        panel.SelectedRevision = panel.Revisions.Single(row => row.Id == first);
        await panel.RestoreAsync();
        Assert.True(panel.HasReview);
        Assert.Contains(panel.Changes, row => row.OldValue == "11" && row.NewValue == "10");
        await panel.PublishAsync();
        int restored = panel.SelectedRevision!.Id;
        Assert.NotEqual(first, restored);
        Assert.NotEqual(second, restored);
        await using Pencil2DbContext db = await fixture.Factory.CreateDbContextAsync();
        Assert.Equal(RuleSetStatuses.Closed, (await db.RuleSets.SingleAsync(row => row.Id == first)).Status);
        Assert.Equal(3, await db.AuditLog.CountAsync(row => row.EntityType == "RulePackage"));
        RulePackageExport oldExport = await fixture.Service.ExportAsync(HistoryYear, fixture.Cycle, first);
        RulePackageExport newExport = await fixture.Service.ExportAsync(HistoryYear, fixture.Cycle, restored);
        Assert.Equal(oldExport.CanonicalJson, newExport.CanonicalJson);
    }

    [Fact]
    public async Task ReadOnlyViewerCanExportHistoricalRevisionButCannotStage()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        await fixture.Panel.PublishAsync();
        fixture.Services.GetRequiredService<SessionContext>()
            .SignIn(new SessionUser(123, "viewer", null, Roles.Specialiste));
        await fixture.Panel.SetContextAsync(HistoryYear, fixture.Cycle);
        Assert.False(fixture.Panel.CanStage);
        Assert.NotEmpty(fixture.Panel.Revisions);
        await fixture.Panel.ExportAsync();
        Assert.NotNull(fixture.Files.Saved);
        using JsonDocument document = JsonDocument.Parse(fixture.Files.Saved);
        Assert.Equal(HistoryYear, document.RootElement.GetProperty("schoolYear").GetString());
        await fixture.Panel.RestoreAsync();
        await fixture.Panel.OpenAsync();
        Assert.False(fixture.Panel.HasReview);
    }

    [Fact]
    public async Task HistoricalEmptyCategoriesWarnBeforeConfirmation()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        Assert.True(fixture.Panel.HasReview);
        Assert.Contains("تنبيه: الفئات التالية فارغة", fixture.Panel.Summary);
        fixture.Messages.Confirmed = true;
        fixture.Messages.Reason = "approved";
        await fixture.Panel.PublishAsync();
        Assert.Contains("سنة سابقة", fixture.Messages.Request!.Title);
    }

    private static string Package(string cycle, int pass) => "{\"schemaVersion\":1,\"algorithm\":\"pencil2.stage-rules/current-v1\",\"schoolYear\":\""
        + HistoryYear + "\",\"cycleCode\":\"" + cycle + "\","
        + "\"applicability\":{\"effectiveFrom\":\"2025-08-01\",\"effectiveTo\":\"2026-07-31\"},"
        + "\"source\":{\"kind\":\"custom\",\"memoRef\":\"memo\"},\"grading\":{\"passMark\":"
        + pass.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"scaleMax\":20,"
        + "\"mentionBands\":[{\"key\":\"all\",\"label\":\"All\",\"min\":0,\"max\":20}],"
        + "\"commentBands\":[{\"key\":\"all\",\"label\":\"All\",\"min\":0,\"max\":20}]},"
        + "\"coefficients\":[],\"examCounts\":[],\"weights\":[]}";

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly TestHost host;

        public ServiceProvider Services { get; }
        public StageRulesViewModel Page { get; }
        public RulePackagePanelViewModel Panel => Page.PackagePanel!;
        public AppSession Session => Services.GetRequiredService<AppSession>();
        public IDbContextFactory<Pencil2DbContext> Factory => Services.GetRequiredService<IDbContextFactory<Pencil2DbContext>>();
        public IRulePackageService Service => Services.GetRequiredService<IRulePackageService>();
        public string Cycle => Session.ActiveCycle!;
        public StubFiles Files { get; }
        public StubMessages Messages { get; }
        public FixedClock Clock { get; }

        private Fixture(TestHost host, ServiceProvider services, StageRulesViewModel page, StubFiles files, StubMessages messages, FixedClock clock)
        {
            this.host = host;
            Services = services;
            Page = page;
            Files = files;
            Messages = messages;
            Clock = clock;
        }

        public static async Task<Fixture> CreateAsync()
        {
            var clock = new FixedClock();
            var host = new TestHost(encrypted: false, clock: clock);
            var files = new StubFiles();
            var messages = new StubMessages();
            host.Registrations.AddSingleton<IRulePackageFiles>(files);
            host.Registrations.AddSingleton<IMessageService>(messages);
            host.Registrations.AddSingleton<ICommandErrorSink>(new RecordingErrorSink());
            ServiceProvider services = host.Registrations.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
            await services.GetRequiredService<Pencil2.App.Settings.IFirstRunSetup>()
                .CreateInitialAdminAsync("admin", string.Empty, Password);
            Assert.True((await services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
            AppSession session = services.GetRequiredService<AppSession>();
            await session.InitializeAfterLoginAsync();
            var seedFactory = new Pencil2DbContextFactory(host.DbPath, () => null, false, clock);
            await using (Pencil2DbContext seed = seedFactory.CreateDbContext())
            {
                RuleProvisionResult provision = await RuleProvisioner.EnsureYearAsync(seed, HistoryYear);
                seed.CycleProfiles.AddRange(
                    new Pencil2.Domain.Lookups.CycleProfile { CycleCode = CycleCodes.Qualifiant, ProfileVersion = "v1" },
                    new Pencil2.Domain.Lookups.CycleProfile { CycleCode = CycleCodes.Collegial, ProfileVersion = "v1" });
                seed.CycleProfileAssignments.AddRange(
                    new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = HistoryYear, CycleCode = CycleCodes.Qualifiant, ProfileVersion = "v1", RuleSetId = provision.RuleSetId },
                    new Pencil2.Domain.Lookups.CycleProfileAssignment { SchoolYear = HistoryYear, CycleCode = CycleCodes.Collegial, ProfileVersion = "v1", RuleSetId = provision.RuleSetId });
                string grading = JsonSerializer.Serialize(new RulePackageGrading(10, 20,
                    [new RulePackageBand("all", "All", 0, 20)], [new RulePackageBand("all", "All", 0, 20)]));
                await seed.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO rule_cycle_policies
                    (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                    VALUES ({provision.RuleSetId}, {CycleCodes.Qualifiant}, {"pencil2.stage-rules/current-v1"}, {"2025-08-01"},
                        {"2026-07-31"}, {"custom"}, {"historical-memo"}, {grading}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                    """);
                await seed.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO rule_cycle_policies
                    (rule_set_id, cycle_code, algorithm, effective_from, effective_to, source_kind, memo_ref, grading_json, created_at, updated_at)
                    VALUES ({provision.RuleSetId}, {CycleCodes.Collegial}, {"pencil2.stage-rules/current-v1"}, {"2025-08-01"},
                        {"2026-07-31"}, {"custom"}, {"historical-memo"}, {grading}, {"2026-01-01T00:00:00.000Z"}, {"2026-01-01T00:00:00.000Z"})
                    """);
                await seed.SaveChangesAsync();
            }

            await session.SetActiveSchoolYearAsync(HistoryYear);
            var page = (StageRulesViewModel)PageViewModelFactory.Create(services, typeof(StageRulesViewModel));
            await page.LoadAsync();
            Assert.NotNull(page.PackagePanel);
            return new Fixture(host, services, page, files, messages, clock);
        }

        public ValueTask DisposeAsync()
        {
            Page.Dispose();
            Services.Dispose();
            host.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubFiles : IRulePackageFiles
    {
        public string? Input { get; set; }
        public string? Saved { get; private set; }
        public Task<string?> OpenAsync(CancellationToken ct = default) => Task.FromResult(Input);

        public Task<bool> SaveAsync(string json, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Saved = json;
            return Task.FromResult(true);
        }
    }

    private sealed class StubMessages : IMessageService
    {
        public bool Confirmed { get; set; } = true;
        public string? Reason { get; set; } = "approved";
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
            if (DuringConfirmation is not null)
            {
                await DuringConfirmation();
            }

            return new ConfirmResult(Confirmed, Reason, !Confirmed);
        }
    }
}
