using System.Net;
using System.Windows.Documents;
using Microsoft.Extensions.Configuration;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Infrastructure.Reporting;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Common.Documents;

/// <summary>
/// Desktop evidence for director-licensing document delivery (plan P11/P15,
/// verification V15/V30): a previously prepared document may be displayed,
/// printed or exported only after a fresh connected session check confirms
/// the capture pin. The gate is opt-in (<c>ServerPilot:DirectorLicensingEnabled</c>,
/// default false); while disabled every path preserves the previous
/// local-pin behavior and never calls the verifier. While enabled, a missing
/// verifier, a missing pin, a transport failure or a server refusal all fail
/// closed, and temp browser profiles are scoped per school/user/generation.
/// </summary>
[Trait("Category", "DirectorLicense")]
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DirectorLicenseDocumentGateTests
{
    private static readonly SchoolSessionIdentity SchoolA = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), "DEMO-A", 1);
    private static readonly SchoolSessionIdentity SchoolB = new(
        Guid.Parse("22222222-2222-2222-2222-222222222222"), "DEMO-B", 1);

    private static PdfDocumentMetadata PinnedMetadata(SchoolSessionIdentity? school = null) => new()
    {
        Kind = "test",
        Title = "Report",
        SchoolYear = "2026/2027",
        Context = "Report",
        CapturedAt = DateTimeOffset.UnixEpoch,
        SuggestedFileName = "report.pdf",
        School = school ?? SchoolA,
    };

    private static DirectorLicenseDocumentGate EnabledGate(
        IDirectorLicenseDocumentVerifier? verifier,
        Func<SchoolSessionIdentity?>? currentSchool = null) =>
        new(enabled: true, verifier, currentSchool ?? (() => SchoolA));

    // --- opt-in surface -------------------------------------------------

    [Fact]
    public void ReadEnabledDefaultsToFalseAndReadsTheServerPilotKey()
    {
        Assert.False(DirectorLicenseDocumentGate.ReadEnabled(null));

        IConfiguration absent = new ConfigurationBuilder().Build();
        Assert.False(DirectorLicenseDocumentGate.ReadEnabled(absent));

        IConfiguration disabled = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ServerPilot:DirectorLicensingEnabled"] = "false" })
            .Build();
        Assert.False(DirectorLicenseDocumentGate.ReadEnabled(disabled));

        IConfiguration enabled = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ServerPilot:DirectorLicensingEnabled"] = "true" })
            .Build();
        Assert.True(DirectorLicenseDocumentGate.ReadEnabled(enabled));
    }

    // --- disabled: old semantics preserved ------------------------------

    [Fact]
    public async Task DisabledGateNeverCallsTheVerifier()
    {
        var verifier = StubVerifier.Returning(SchoolB);
        var gate = new DirectorLicenseDocumentGate(enabled: false, verifier);

        await gate.RequireFreshAsync(PinnedMetadata());

        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task DisabledGateAllowsUnpinnedMetadataAndMissingVerifier()
    {
        var gate = new DirectorLicenseDocumentGate(enabled: false, verifier: null);
        var metadata = PinnedMetadata() with { School = null };

        await gate.RequireFreshAsync(metadata);
        await gate.RequireFreshAsync((SchoolSessionIdentity?)null);
    }

    // --- enabled: fail closed -------------------------------------------

    [Fact]
    public async Task EnabledGateWithoutVerifierFailsClosed()
    {
        DirectorLicenseDocumentGate gate = EnabledGate(verifier: null);

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(PinnedMetadata()));

        Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
    }

    [Fact]
    public async Task EnabledGateRequiresACapturePin()
    {
        var verifier = StubVerifier.Returning(SchoolA);
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);
        var metadata = PinnedMetadata() with { School = null };

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(metadata));

        Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task EnabledGateAcceptsFreshIdentityMatchingThePin()
    {
        // Login code casing differs: SameSchool compares it case-insensitively.
        var fresh = new SchoolSessionIdentity(SchoolA.TenantId, "demo-a", SchoolA.AccessGeneration);
        var verifier = StubVerifier.Returning(fresh);
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);

        await gate.RequireFreshAsync(PinnedMetadata());

        Assert.Equal(1, verifier.Calls);
    }

    [Theory]
    [InlineData("other-school")]
    [InlineData("bumped-generation")]
    public async Task EnabledGateRejectsFreshIdentityThatDiffersFromThePin(string drift)
    {
        SchoolSessionIdentity fresh = drift == "other-school"
            ? SchoolB
            : SchoolA with { AccessGeneration = SchoolA.AccessGeneration + 1 };
        var verifier = StubVerifier.Returning(fresh);
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(PinnedMetadata()));

        Assert.Equal(DocumentTenantGuard.TenantChangedCode, denied.Code);
    }

    [Fact]
    public async Task EnabledGateRejectsNullFreshIdentityAsUnavailable()
    {
        var verifier = new StubVerifier(_ => Task.FromResult<SchoolSessionIdentity?>(null));
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(PinnedMetadata()));

        Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
    }

    [Fact]
    public async Task EnabledGateMapsServerRefusalToTenantChanged()
    {
        var verifier = StubVerifier.Throwing(new Pencil2ApiException(
            HttpStatusCode.Forbidden, "SCHOOL_MISMATCH", "The server session does not match the active school."));
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(PinnedMetadata()));

        Assert.Equal(DocumentTenantGuard.TenantChangedCode, denied.Code);
    }

    [Fact]
    public async Task EnabledGateRefusesWhenRegistryIsUnreachableWithoutCachedAllow()
    {
        // V30: a first successful check must not authorize a later delivery
        // when the registry connection drops; every delivery re-verifies.
        var verifier = new StubVerifier(
            StubVerifier.Returns(SchoolA),
            StubVerifier.ThrowingHandler(new HttpRequestException("registry unreachable")));
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);

        await gate.RequireFreshAsync(PinnedMetadata());
        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(PinnedMetadata()));

        Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
        Assert.Equal(2, verifier.Calls);
    }

    [Fact]
    public async Task EnabledGateRefusesLocalSchoolSwitchBeforeCallingTheServer()
    {
        var verifier = StubVerifier.Returning(SchoolA);
        DirectorLicenseDocumentGate gate = EnabledGate(verifier, currentSchool: () => SchoolB);

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => gate.RequireFreshAsync(PinnedMetadata()));

        Assert.Equal(DocumentTenantGuard.TenantChangedCode, denied.Code);
        Assert.Equal(0, verifier.Calls);
    }

    [Fact]
    public async Task EnabledGatePropagatesCallerCancellation()
    {
        var verifier = StubVerifier.Returning(SchoolA);
        DirectorLicenseDocumentGate gate = EnabledGate(verifier);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => gate.RequireFreshAsync(PinnedMetadata(), cancelled.Token));
    }

    // --- temp isolation ---------------------------------------------------

    [Fact]
    public void TempScopeHashIsStableScopedAndOpaque()
    {
        string hash = DirectorLicenseDocumentGate.ComputeTempScopeHash(SchoolA, userId: 7);

        Assert.Equal(hash, DirectorLicenseDocumentGate.ComputeTempScopeHash(
            new SchoolSessionIdentity(SchoolA.TenantId, "demo-a", SchoolA.AccessGeneration), userId: 7));
        Assert.NotEqual(hash, DirectorLicenseDocumentGate.ComputeTempScopeHash(SchoolB, userId: 7));
        Assert.NotEqual(hash, DirectorLicenseDocumentGate.ComputeTempScopeHash(SchoolA, userId: 8));
        Assert.NotEqual(hash, DirectorLicenseDocumentGate.ComputeTempScopeHash(
            SchoolA with { AccessGeneration = SchoolA.AccessGeneration + 1 }, userId: 7));
        Assert.Equal(64, hash.Length);
        Assert.DoesNotContain("DEMO-A", hash, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DisabledGateProducesNoTempScope()
    {
        var gate = new DirectorLicenseDocumentGate(enabled: false);

        Assert.Null(gate.GetTempScopeHash(PinnedMetadata(), userId: 7));
    }

    [Fact]
    public void ScopedLeaseLivesUnderItsScopeAndIsCleanedByTheScopedScan()
    {
        string root = Path.Combine(BrowserProfileLease.LocalRoot, "tests-" + Guid.NewGuid().ToString("N"));
        string hashA = DirectorLicenseDocumentGate.ComputeTempScopeHash(SchoolA, userId: 7);
        string hashB = DirectorLicenseDocumentGate.ComputeTempScopeHash(SchoolB, userId: 7);
        BrowserProfileLease? leaseA = null;
        BrowserProfileLease? leaseB = null;
        try
        {
            leaseA = BrowserProfileLease.CreateScopedIn(root, hashA);
            leaseB = BrowserProfileLease.CreateScopedIn(root, hashB);

            Assert.Equal(hashA, Path.GetFileName(Path.GetDirectoryName(leaseA.SessionPath)));
            Assert.Equal(hashB, Path.GetFileName(Path.GetDirectoryName(leaseB.SessionPath)));
            Assert.NotEqual(leaseA.SessionPath, leaseB.SessionPath);

            Assert.Equal(0, BrowserProfileLease.CleanupInactive(root));

            Assert.True(leaseA.ReleaseAfterBrowserExit());
            Assert.Equal(1, BrowserProfileLease.CleanupInactive(root));
            Assert.False(Directory.Exists(leaseA.SessionPath));
            Assert.True(Directory.Exists(leaseB.SessionPath));
        }
        finally
        {
            leaseA?.ReleaseAfterBrowserExit();
            leaseB?.ReleaseAfterBrowserExit();
            leaseA?.CleanupReleased();
            leaseB?.CleanupReleased();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ScopedLeaseRejectsMalformedScopeHashes()
    {
        string root = Path.Combine(BrowserProfileLease.LocalRoot, "tests-" + Guid.NewGuid().ToString("N"));

        Assert.Throws<ArgumentException>(() => BrowserProfileLease.CreateScopedIn(root, "../escape"));
        Assert.Throws<ArgumentException>(() => BrowserProfileLease.CreateScopedIn(root, "short"));
    }

    // --- byte-returning document service ----------------------------------

    private static PrintPreviewRequest PrintRequest() => new(
        "students-list-print",
        "Print_StudentsList",
        [(IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["name"] = "n1" }],
        "2026/2027",
        new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc));

    private static PrintPreviewService PrintService(DirectorLicenseDocumentGate gate) =>
        new(
            new StubRenderer(),
            new StubIdentityStore(SchoolIdentity.Defaults with { SchoolName = "مؤسسة أ", SchoolCode = "SCH-1" }),
            new RecordingErrorSink(),
            currentSchool: () => SchoolA,
            directorLicenseGate: gate);

    [Fact]
    public async Task PrintPreviewReturnsPdfOnlyAfterFreshVerification()
    {
        var verifier = StubVerifier.Returning(SchoolA);
        PrintPreviewService service = PrintService(EnabledGate(verifier));

        PrintPreviewOutcome outcome = await service.ExportPdfAsync(PrintRequest());

        Assert.True(outcome.Ok);
        Assert.NotNull(outcome.Pdf);
        Assert.Equal(1, verifier.Calls);
    }

    [Fact]
    public async Task PrintPreviewDiscardsPdfWhenRegistryIsUnreachable()
    {
        var verifier = StubVerifier.Throwing(new HttpRequestException("registry unreachable"));
        PrintPreviewService service = PrintService(EnabledGate(verifier));

        PrintPreviewOutcome outcome = await service.ExportPdfAsync(PrintRequest());

        Assert.False(outcome.Ok);
        Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableMessage, outcome.Error);
        Assert.Null(outcome.Pdf);
    }

    [Fact]
    public async Task PrintPreviewDiscardsPdfWhenFreshGenerationDiffers()
    {
        var verifier = StubVerifier.Returning(SchoolA with { AccessGeneration = SchoolA.AccessGeneration + 1 });
        PrintPreviewService service = PrintService(EnabledGate(verifier));

        PrintPreviewOutcome outcome = await service.PreviewAsync(PrintRequest());

        Assert.False(outcome.Ok);
        Assert.Equal(DocumentTenantGuard.TenantChangedMessage, outcome.Error);
        Assert.Null(outcome.Pdf);
    }

    [Fact]
    public async Task PrintPreviewWithoutVerifierFailsClosedWhenEnabled()
    {
        PrintPreviewService service = PrintService(EnabledGate(verifier: null));

        PrintPreviewOutcome outcome = await service.ExportPdfAsync(PrintRequest());

        Assert.False(outcome.Ok);
        Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableMessage, outcome.Error);
        Assert.Null(outcome.Pdf);
    }

    [Fact]
    public async Task PrintPreviewPreservesOldBehaviorWhenGateDisabled()
    {
        var verifier = StubVerifier.Throwing(new HttpRequestException("registry unreachable"));
        PrintPreviewService service = PrintService(new DirectorLicenseDocumentGate(enabled: false, verifier));

        PrintPreviewOutcome outcome = await service.ExportPdfAsync(PrintRequest());

        Assert.True(outcome.Ok);
        Assert.NotNull(outcome.Pdf);
        Assert.Equal(0, verifier.Calls);
    }

    // --- preview admission (display delivery) -----------------------------

    [Fact]
    public void AdmissionRefusesPreviewWhenFreshIdentityDiffers()
    {
        WpfTestApp.Run(() =>
        {
            var verifier = StubVerifier.Returning(SchoolB);
            using var output = new DocumentOutputService(
                new SessionContext(),
                currentSchool: () => SchoolA,
                directorLicenseGate: EnabledGate(verifier));
            var request = new PdfPreviewRequest(
                PinnedMetadata(), Document.Create(_ => { }), new PdfInputSize());

            BusinessRuleException denied = Assert.Throws<BusinessRuleException>(
                () => output.TryOpenPreviewAsync(request).GetAwaiter().GetResult());

            Assert.Equal(DocumentTenantGuard.TenantChangedCode, denied.Code);
            Assert.Null(output.ActivePreview);
        });
    }

    [Fact]
    public void AdmissionRefusesPreviewWhenRegistryIsUnreachable()
    {
        WpfTestApp.Run(() =>
        {
            var verifier = StubVerifier.Throwing(new HttpRequestException("registry unreachable"));
            using var output = new DocumentOutputService(
                new SessionContext(),
                currentSchool: () => SchoolA,
                directorLicenseGate: EnabledGate(verifier));
            var request = new PdfPreviewRequest(
                PinnedMetadata(), Document.Create(_ => { }), new PdfInputSize());

            BusinessRuleException denied = Assert.Throws<BusinessRuleException>(
                () => output.TryOpenPreviewAsync(request).GetAwaiter().GetResult());

            Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
            Assert.Null(output.ActivePreview);
        });
    }

    // --- FlowDocument printing --------------------------------------------

    [Fact]
    public void SynchronousPrintDialogFailsClosedWhenGateEnabled()
    {
        WpfTestApp.Run(() =>
        {
            DirectorLicenseDocumentGate gate = EnabledGate(StubVerifier.Returning(SchoolA));

            BusinessRuleException denied = Assert.Throws<BusinessRuleException>(
                () => FlowDocumentPrintHelper.PrintWithDialog(
                    new FlowDocument(), "job", directorLicenseGate: gate));

            Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
        });
    }

    [Fact]
    public void AsyncPrintWithoutCapturePinFailsClosedBeforeAnyDialog()
    {
        WpfTestApp.Run(() =>
        {
            var verifier = StubVerifier.Returning(SchoolA);
            DirectorLicenseDocumentGate gate = EnabledGate(verifier);
            var metadata = PinnedMetadata() with { School = null };

            BusinessRuleException denied = Assert.ThrowsAsync<BusinessRuleException>(
                () => FlowDocumentPrintHelper.PrintWithDialogAsync(new FlowDocument(), "job", metadata, gate))
                .GetAwaiter().GetResult();

            Assert.Equal(DirectorLicenseDocumentGate.VerificationUnavailableCode, denied.Code);
            Assert.Equal(0, verifier.Calls);
        });
    }

    private sealed class StubVerifier : IDirectorLicenseDocumentVerifier
    {
        private readonly Queue<Func<CancellationToken, Task<SchoolSessionIdentity?>>> _handlers;

        internal StubVerifier(params Func<CancellationToken, Task<SchoolSessionIdentity?>>[] handlers)
        {
            _handlers = new Queue<Func<CancellationToken, Task<SchoolSessionIdentity?>>>(handlers);
        }

        internal int Calls { get; private set; }

        internal static StubVerifier Returning(SchoolSessionIdentity identity) => new(_ => Task.FromResult<SchoolSessionIdentity?>(identity));

        internal static StubVerifier Throwing(Exception error) => new(_ => Task.FromException<SchoolSessionIdentity?>(error));

        internal static Func<CancellationToken, Task<SchoolSessionIdentity?>> Returns(SchoolSessionIdentity identity) =>
            _ => Task.FromResult<SchoolSessionIdentity?>(identity);

        internal static Func<CancellationToken, Task<SchoolSessionIdentity?>> ThrowingHandler(Exception error) =>
            _ => Task.FromException<SchoolSessionIdentity?>(error);

        public Task<SchoolSessionIdentity?> RefreshSessionAsync(CancellationToken ct = default)
        {
            Calls++;
            Func<CancellationToken, Task<SchoolSessionIdentity?>> handler = _handlers.Count > 1
                ? _handlers.Dequeue()
                : _handlers.Peek();
            return handler(ct);
        }
    }

    private sealed class StubIdentityStore(SchoolIdentity identity) : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(identity);
        public Task SaveAsync(SchoolIdentity value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubRenderer : IReportRenderer
    {
        public Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default) =>
            Task.FromResult(new byte[] { 0x25, 0x50, 0x44, 0x46 });

        public Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default) =>
            Task.FromResult(new byte[] { 0x25, 0x50 });
    }
}
