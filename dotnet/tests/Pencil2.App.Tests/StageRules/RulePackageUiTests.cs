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
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Data.StageRules;
using Xunit;

namespace Pencil2.App.Tests.StageRules;

public sealed class RulePackageUiTests
{
    private const string Year = "2026/2027";
    private const string Password = "Ed1t-passw0rd!";

    [Fact]
    public async Task PublishedPackageCanBeRestoredThroughFreshReviewWithoutOverwritingHistory()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        RulePackagePanelViewModel panel = fixture.Panel;
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await panel.OpenAsync();
        Assert.True(panel.HasReview);
        Assert.NotEmpty(panel.Changes);
        Assert.Contains("memo", panel.Summary);
        Assert.Contains(panel.Changes, row => row.Section == "المعاملات" && row.NewValue == "—");
        await panel.PublishAsync();
        Assert.False(panel.HasReview);
        Assert.NotNull(fixture.Messages.Request);
        Assert.True(fixture.Messages.Request.RequireInput);
        int first = panel.SelectedRevision!.Id;

        fixture.Files.Input = Package(fixture.Cycle, 11);
        await panel.OpenAsync();
        Assert.Contains(panel.Changes, row => row.OldValue == "10" && row.NewValue == "11");
        await panel.PublishAsync();
        int second = panel.SelectedRevision!.Id;
        Assert.NotEqual(first, second);

        panel.SelectedRevision = panel.Revisions.Single(row => row.Id == first);
        await panel.ExportAsync();
        Assert.NotNull(fixture.Files.Saved);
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
        RulePackageExport oldExport = await fixture.Service.ExportAsync(Year, fixture.Cycle, first);
        RulePackageExport newExport = await fixture.Service.ExportAsync(Year, fixture.Cycle, restored);
        Assert.Equal(oldExport.CanonicalJson, newExport.CanonicalJson);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("blank")]
    [InlineData("destination")]
    [InlineData("actor")]
    [InlineData("dispose")]
    public async Task ConfirmationFailureOrContextLossNeverPublishes(string scenario)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        Assert.True(fixture.Panel.HasReview);
        fixture.Messages.Confirmed = scenario != "cancel";
        fixture.Messages.Reason = scenario == "blank" ? " " : "approved";
        fixture.Messages.DuringConfirmation = scenario switch
        {
            "destination" => () => fixture.Session.SetActiveSchoolYearAsync("2025/2026"),
            "actor" => () => { fixture.Services.GetRequiredService<SessionContext>().SignOut(); return Task.CompletedTask; },
            "dispose" => () => { fixture.Page.Dispose(); return Task.CompletedTask; },
            _ => null,
        };
        await fixture.Panel.PublishAsync();
        Assert.False(fixture.Panel.HasReview);
        await using Pencil2DbContext db = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
        Assert.Single(await db.RuleSets.Where(row => row.SchoolYear == Year).ToListAsync());
    }

    [Fact]
    public async Task InvalidAndCancelledFilesNeverProduceReviewOrWrites()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = null;
        await fixture.Panel.OpenAsync();
        Assert.False(fixture.Panel.HasReview);
        fixture.Files.Input = "{";
        await fixture.Panel.OpenAsync();
        Assert.False(fixture.Panel.HasReview);
        Assert.NotEmpty(fixture.Panel.Diagnostics);
        Assert.DoesNotContain("PACKAGE_", fixture.Panel.Diagnostics[0], StringComparison.Ordinal);
        fixture.Files.Input = Package("wrong-cycle", 10);
        await fixture.Panel.OpenAsync();
        Assert.False(fixture.Panel.HasReview);
        Assert.NotEmpty(fixture.Panel.Diagnostics);
        await using Pencil2DbContext db = await fixture.Factory.CreateDbContextAsync();
        Assert.Empty(await db.AuditLog.Where(row => row.EntityType == "RulePackage").ToListAsync());
    }

    [Fact]
    public async Task ReadOnlyUserCanExportHistoricalRevisionButCannotStageOrRestore()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        await fixture.Panel.PublishAsync();
        fixture.Clock.Year = 2027;
        fixture.Services.GetRequiredService<SessionContext>()
            .SignIn(new SessionUser(123, "viewer", null, Roles.Specialiste));
        await fixture.Panel.SetContextAsync(Year, fixture.Cycle);
        Assert.False(fixture.Panel.CanStage);
        Assert.Single(fixture.Panel.Revisions, row => row.IsActive);
        await fixture.Panel.ExportAsync();
        Assert.NotNull(fixture.Files.Saved);
        using JsonDocument document = JsonDocument.Parse(fixture.Files.Saved);
        Assert.Equal(Year, document.RootElement.GetProperty("schoolYear").GetString());
        await fixture.Panel.RestoreAsync();
        await fixture.Panel.OpenAsync();
        Assert.False(fixture.Panel.HasReview);
    }

    [Fact]
    public async Task LegacyRevisionCannotBeExportedAsInventedPolicy()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        await fixture.Panel.ExportAsync();
        Assert.Null(fixture.Files.Saved);
        Assert.Contains("القديم", fixture.Panel.Status);
    }

    [Fact]
    public async Task UserExplicitlyCancellingReviewDiscardsTokenAndCleansUpView()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        RulePackagePanelViewModel panel = fixture.Panel;
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await panel.OpenAsync();
        Assert.True(panel.HasReview);
        Assert.NotEmpty(panel.Changes);
        Assert.NotEmpty(panel.Summary);

        panel.CancelCommand.Execute(null);

        Assert.False(panel.HasReview);
        Assert.Empty(panel.Changes);
        Assert.Empty(panel.Diagnostics);
        Assert.Empty(panel.Summary);
    }

    [Fact]
    public async Task SelectingDifferentRevisionCancelsActiveReview()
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

        // Stage a new preview
        fixture.Files.Input = Package(fixture.Cycle, 12);
        await panel.OpenAsync();
        Assert.True(panel.HasReview);

        // Change selection to first revision
        panel.SelectedRevision = panel.Revisions.First(r => r.Id == first);
        Assert.False(panel.HasReview);
        Assert.Empty(panel.Changes);
    }

    [Fact]
    public async Task FileTooLargeSetsExplicitStatusWithoutCreatingReview()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.OpenException = new RulePackageFileTooLargeException();

        await fixture.Panel.OpenAsync();

        Assert.False(fixture.Panel.HasReview);
        Assert.Contains("أكبر من الحجم المسموح", fixture.Panel.Status);
    }

    [Fact]
    public async Task UnsupportedAbsenceRiskPackageRejectsStagingWithArabicDiagnostic()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        string jsonWithAbsenceRisk = $$$"""
            {"schemaVersion":1,"algorithm":"pencil2.stage-rules/current-v1","schoolYear":"{{{Year}}}","cycleCode":"{{{fixture.Cycle}}}",
            "applicability":{"effectiveFrom":"2026-08-01","effectiveTo":"2027-07-31"},
            "source":{"kind":"custom","memoRef":"memo"},"grading":{"passMark":10,"scaleMax":20,
            "mentionBands":[{"key":"all","label":"All","min":0,"max":20}],
            "commentBands":[{"key":"all","label":"All","min":0,"max":20}]},
            "coefficients":[],"examCounts":[],"weights":[],
            "absenceRisk":{"riskHours":20,"criticalHours":40,"saturationHours":60,"rateGain":1.0,"absenceWeight":0.5,"disciplineWeight":0.5,"disciplineGain":1.0}}
            """;
        fixture.Files.Input = jsonWithAbsenceRisk;

        await fixture.Panel.OpenAsync();

        Assert.False(fixture.Panel.HasReview);
        Assert.NotEmpty(fixture.Panel.Diagnostics);
        Assert.Contains(fixture.Panel.Diagnostics, d => d.Contains("خطر الغياب") && !d.Contains("PACKAGE_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyRowCategoriesExplicitlyWarnsInReviewSummary()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);

        await fixture.Panel.OpenAsync();

        Assert.True(fixture.Panel.HasReview);
        Assert.Contains("تنبيه: الفئات التالية فارغة", fixture.Panel.Summary);
        Assert.Contains("المعاملات", fixture.Panel.Summary);
        Assert.Contains("أعداد الفروض", fixture.Panel.Summary);
        Assert.Contains("النسب", fixture.Panel.Summary);
    }

    [Fact]
    public async Task HistoricalYearEnablesStagingForAuthorizedUserWhileRetainingExport()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        await fixture.Panel.PublishAsync();

        // Advance clock to next year: 2026/2027 is now historical
        fixture.Clock.Year = 2027;
        await fixture.Panel.SetContextAsync(Year, fixture.Cycle);

        Assert.True(fixture.Panel.CanStage);
        Assert.True(fixture.Panel.IsHistoricalYear);
        Assert.Contains("إصدارًا جديدًا", fixture.Panel.Limitation);
        Assert.NotEmpty(fixture.Panel.Revisions);
        Assert.True(fixture.Panel.HasSelection);
        Assert.True(fixture.Panel.OpenCommand.CanExecute(null));
        Assert.True(fixture.Panel.RestoreCommand.CanExecute(null));
        Assert.False(fixture.Panel.PublishCommand.CanExecute(null));
        Assert.True(fixture.Panel.ExportCommand.CanExecute(null));

        await fixture.Panel.ExportAsync();
        Assert.NotNull(fixture.Files.Saved);
    }

    [Fact]
    public async Task SummaryShowsNormalizedSourceThatWillActuallyBePublished()
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10)
            .Replace("\"kind\":\"custom\"", "\"kind\":\" OFFICIAL \"", StringComparison.Ordinal);
        await fixture.Panel.OpenAsync();

        Assert.True(fixture.Panel.HasReview);
        Assert.Contains("المصدر رسمي", fixture.Panel.Summary);
        await fixture.Panel.PublishAsync();
        RulePackageExport exported = await fixture.Service.ExportAsync(Year, fixture.Cycle, null);
        using JsonDocument document = JsonDocument.Parse(exported.CanonicalJson!);
        Assert.Equal("official", document.RootElement.GetProperty("source").GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExportDoesNotWriteIfContextChangesWhileSaveDialogIsOpen(bool disposePage)
    {
        await using Fixture fixture = await Fixture.CreateAsync();
        fixture.Files.Input = Package(fixture.Cycle, 10);
        await fixture.Panel.OpenAsync();
        await fixture.Panel.PublishAsync();
        fixture.Files.DuringSave = disposePage
            ? () => { fixture.Page.Dispose(); return Task.CompletedTask; }
            : () => fixture.Session.SetActiveSchoolYearAsync("2025/2026");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Panel.ExportAsync());
        Assert.Null(fixture.Files.Saved);
        Assert.False(fixture.Panel.ExportCommand.CanExecute(null));
    }

    private static string Package(string cycle, int pass) => $$"""
        {"schemaVersion":1,"algorithm":"pencil2.stage-rules/current-v1","schoolYear":"{{Year}}","cycleCode":"{{cycle}}",
        "applicability":{"effectiveFrom":"2026-08-01","effectiveTo":"2027-07-31"},
        "source":{"kind":"custom","memoRef":"memo"},"grading":{"passMark":{{pass}},"scaleMax":20,
        "mentionBands":[{"key":"all","label":"All","min":0,"max":20}],
        "commentBands":[{"key":"all","label":"All","min":0,"max":20}]},
        "coefficients":[],"examCounts":[],"weights":[]}
        """;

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

        private Fixture(TestHost host, ServiceProvider services, StageRulesViewModel page,
            StubFiles files, StubMessages messages, FixedClock clock)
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
                await RuleProvisioner.EnsureYearAsync(seed, Year);
            }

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
        public int Year { get; set; } = 2026;
        public override DateTimeOffset GetUtcNow() => new(Year, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubFiles : IRulePackageFiles
    {
        public string? Input { get; set; }
        public string? Saved { get; private set; }
        public Exception? OpenException { get; set; }
        public Func<Task>? DuringSave { get; set; }
        public Task<string?> OpenAsync(CancellationToken ct = default)
        {
            if (OpenException is not null)
            {
                throw OpenException;
            }

            return Task.FromResult(Input);
        }

        public async Task<bool> SaveAsync(string json, CancellationToken ct = default)
        {
            if (DuringSave is not null) { await DuringSave(); }
            ct.ThrowIfCancellationRequested();
            Saved = json;
            return true;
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
            if (DuringConfirmation is not null) { await DuringConfirmation(); }
            return new ConfirmResult(Confirmed, Reason, !Confirmed);
        }
    }
}
