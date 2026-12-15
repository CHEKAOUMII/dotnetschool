// Wave 11 (agent-1) REVIEW DRAFT — not yet in the tree, not run by the author.
// Merge destination: dotnet/tests/Pencil2.App.Tests/Pilot/Wave11DesktopUxReviewTests.cs
// Must land TOGETHER with patches 01 + 01b + 02 + 03 + 04 (same bundle).
// Before those patches the cases below are EXPECTED RED (that is the point:
// each red case documents one evidenced gap — transport failures shown as
// invalid invitation / missing progress, unnormalized Arabic-Indic digits,
// 38 missing fr keys, no busy/live/scroll in XAML, fabricated import id).
// After the bundle, the whole file plus the existing suites must be green:
//   ActivationWizardTests, Wave9WizardBindingTests,
//   FirstSetupProgressHttpStoreTests, LocalizationParityTests.
// Synthetic data only (DEMO-A/DEMO-B, staging.example.test). No server, no DB.
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Xml.Linq;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Startup;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Xunit;

namespace Pencil2.App.Tests.Pilot;

public sealed class Wave11DesktopUxReviewTests
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Uri ServerUri = new("https://staging.example.test/");

    private static FirstSetupWizardViewModel NewWizard(
        IFirstSetupGateway gateway, IFirstSetupProgressStore store) =>
        new(gateway, store, new RecordingErrorSink(),
            new FirstSetupWizardOptions(FirstSetupEnabled: true));

    private static async Task<FirstSetupWizardViewModel> ActivatedAsync(
        FakeGateway gateway, IFirstSetupProgressStore store)
    {
        FirstSetupWizardViewModel vm = NewWizard(gateway, store);
        vm.LoginCodeInput = "DEMO-A";
        Assert.True(await vm.PreviewAsync("token-synthetic"));
        Assert.True(await vm.ActivateAsync(
            new FirstSetupActivationInput("directeur", "Directeur-Secret-9f27!", "Directeur-Secret-9f27!")));
        return vm;
    }

    // S-resume-net: "cannot check" must never be worded as "nothing exists".
    [Fact]
    public async Task ResumeTransportFailureShowsUnavailableNotMissingProgress()
    {
        FirstSetupWizardViewModel vm = NewWizard(new FakeGateway(), new ThrowingStore());
        Assert.False(await vm.ResumeAsync(TenantA, "DEMO-A"));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Contains("تعذر الاتصال بالخادم لاستئناف", vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("لا يوجد تقدم", vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResumeByCodeTransportFailureShowsUnavailableNotMissingProgress()
    {
        FirstSetupWizardViewModel vm = NewWizard(new FakeGateway(), new ThrowingStore());
        Assert.False(await vm.ResumeByLoginCodeAsync("DEMO-A"));
        Assert.Contains("تعذر الاتصال بالخادم لاستئناف", vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    // S-preview-net: transport failure is not an invitation verdict.
    [Fact]
    public async Task PreviewTransportFailureShowsUnavailableAndPinsNothing()
    {
        var gateway = new FakeGateway { PreviewException = new HttpRequestException("synthetic transport failure") };
        FirstSetupWizardViewModel vm = NewWizard(gateway, new InMemoryFirstSetupProgressStore());
        vm.LoginCodeInput = "DEMO-A";
        Assert.False(await vm.PreviewAsync("token-synthetic"));
        Assert.Null(vm.PinnedLoginCode);
        Assert.Contains("تعذر الاتصال بالخادم للتحقق", vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("غير صالح أو منتهٍ", vm.ErrorMessage ?? string.Empty, StringComparison.Ordinal);
    }

    // S-preview-503 (gateway half of patch 01b) + S-preview-invalid regression.
    [Fact]
    public async Task Gateway503IsUnavailableBut401StaysUniformRejection()
    {
        var options = new ServerPilotOptions(Enabled: true) { TenantRoutingEnabled = true };
        using var unavailable = new PilotFirstSetupGateway(
            options, ServerUri,
            _ => new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))
            { BaseAddress = ServerUri });
        await Assert.ThrowsAsync<FirstSetupGatewayUnavailableException>(
            () => unavailable.PreviewAsync("token-synthetic", "DEMO-A"));

        using var rejected = new PilotFirstSetupGateway(
            options, ServerUri,
            _ => new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)))
            { BaseAddress = ServerUri });
        Assert.Null(await rejected.PreviewAsync("token-synthetic", "DEMO-A"));
    }

    // S-year-ar: validation normalizes digits; persistence must store the same form.
    [Fact]
    public async Task ArabicIndicSchoolYearIsStoredNormalized()
    {
        var store = new InMemoryFirstSetupProgressStore();
        FirstSetupWizardViewModel vm = await ActivatedAsync(new FakeGateway(), store);
        vm.DocumentAcademy = "الأكاديمية التجريبية";
        vm.DocumentDirectorate = "المديرية التجريبية";
        vm.DocumentSchoolName = "مؤسسة أ التجريبية";
        Assert.True(await vm.CompleteCurrentStepAsync("op-w11-documents"));

        vm.CurrentSchoolYear = "٢٠٢٦/٢٠٢٧"; // Arabic-Indic digits, synthetic.
        vm.IsCollegialCycleSelected = true;
        Assert.True(await vm.CompleteCurrentStepAsync("op-w11-calendar"));

        FirstSetupProgress? saved = await store.LoadAsync(TenantA, "DEMO-A");
        Assert.NotNull(saved);
        Assert.Equal("2026/2027", saved!.CurrentSchoolYear);
    }

    // S-expiry: the deadline the server sends must reach the screen/working label.
    [Fact]
    public async Task PreviewExpiryIsExposedAsLabel()
    {
        var gateway = new FakeGateway { PreviewExpires = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero) };
        FirstSetupWizardViewModel vm = NewWizard(gateway, new InMemoryFirstSetupProgressStore());
        vm.LoginCodeInput = "DEMO-A";
        Assert.True(await vm.PreviewAsync("token-synthetic"));
        Assert.Contains("تنتهي صلاحية رمز الدعوة", vm.PreviewExpiresLabel, StringComparison.Ordinal);
    }

    // S-parity: SaveConflict exists in both locales; every ar first-setup key has fr.
    [Fact]
    public void FirstSetupResourceKeysExistInBothLocales()
    {
        string resources = Path.Combine(SolutionPaths.Root, "src", "Pencil2.App", "Resources");
        Dictionary<string, string> ar = ReadResx(Path.Combine(resources, "Strings.resx"));
        Dictionary<string, string> fr = ReadResx(Path.Combine(resources, "Strings.fr.resx"));

        Assert.False(string.IsNullOrWhiteSpace(ar.GetValueOrDefault("Pilot.FirstSetup.SaveConflict")));
        Assert.False(string.IsNullOrWhiteSpace(fr.GetValueOrDefault("Pilot.FirstSetup.SaveConflict")));
        foreach (string key in ar.Keys.Where(k => k.StartsWith("Pilot.FirstSetup.", StringComparison.Ordinal)))
        {
            Assert.False(string.IsNullOrWhiteSpace(fr.GetValueOrDefault(key)), key);
        }

        Assert.False(string.IsNullOrWhiteSpace(fr.GetValueOrDefault("Pilot.ChangePasswordHeading")));
    }

    // S-xaml-busy: the startup windows join the app-wide busy/live pattern.
    [Fact]
    public void StartupWindowsBindBusyLiveSettingsAndWizardScrolls()
    {
        string startup = Path.Combine(SolutionPaths.Root, "src", "Pencil2.App", "Startup");
        string wizardXaml = File.ReadAllText(Path.Combine(startup, "FirstSetupWizardWindow.xaml"));
        string loginXaml = File.ReadAllText(Path.Combine(startup, "LoginWindow.xaml"));

        Assert.Contains("IsBusy", wizardXaml, StringComparison.Ordinal);
        Assert.Contains("LiveSetting", wizardXaml, StringComparison.Ordinal);
        Assert.Contains("ScrollViewer", wizardXaml, StringComparison.Ordinal);
        Assert.Contains("PreviewExpiresLabel", wizardXaml, StringComparison.Ordinal);
        Assert.Contains("HasProgressConflict", wizardXaml, StringComparison.Ordinal);
        Assert.Contains("ResumeProgress_Click", wizardXaml, StringComparison.Ordinal);

        Assert.Contains("IsBusy", loginXaml, StringComparison.Ordinal);
        Assert.Contains("LiveSetting", loginXaml, StringComparison.Ordinal);
    }

    // S-import-honest: recording an approved import must never fabricate its id.
    [Fact]
    public void RecordImportHandlerDoesNotFabricateOperationId()
    {
        string path = Path.Combine(
            SolutionPaths.Root, "src", "Pencil2.App", "Startup", "FirstSetupWizardWindow.xaml.cs");
        string code = File.ReadAllText(path);
        int start = code.IndexOf("RecordImport_Click", StringComparison.Ordinal);
        Assert.True(start >= 0, "RecordImport_Click not found");
        int end = code.IndexOf("\n    private", start + 1, StringComparison.Ordinal);
        string body = end > start ? code[start..end] : code[start..];
        Assert.DoesNotContain("Guid.NewGuid", body, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ReadResx(string path) =>
        XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(e => e.Attribute("name")!.Value, e => e.Element("value")?.Value ?? string.Empty);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class ThrowingStore : IFirstSetupProgressStore
    {
        public Task<FirstSetupProgress?> LoadAsync(Guid tenantId, string loginCode, CancellationToken ct = default) =>
            throw new FirstSetupProgressStoreUnavailableException();

        public Task<FirstSetupProgress?> LoadByLoginCodeAsync(string loginCode, CancellationToken ct = default) =>
            throw new FirstSetupProgressStoreUnavailableException();

        public Task<FirstSetupProgress> SaveAsync(FirstSetupProgress progress, CancellationToken ct = default) =>
            throw new FirstSetupProgressStoreUnavailableException();
    }

    private sealed class FakeGateway : IFirstSetupGateway
    {
        public Exception? PreviewException { get; init; }
        public DateTimeOffset? PreviewExpires { get; init; }

        public Task<FirstSetupPreview?> PreviewAsync(string invitationToken, string loginCode, CancellationToken ct = default)
        {
            if (PreviewException is not null)
            {
                throw PreviewException;
            }

            return Task.FromResult<FirstSetupPreview?>(
                new FirstSetupPreview(TenantA, loginCode, "مؤسسة أ التجريبية", PreviewExpires));
        }

        public Task<FirstSetupActivationResult> ActivateAsync(
            FirstSetupActivationRequest request, CancellationToken ct = default) =>
            Task.FromResult(new FirstSetupActivationResult(
                FirstSetupActivationOutcome.Activated, TenantA, request.LoginCode));
    }
}
