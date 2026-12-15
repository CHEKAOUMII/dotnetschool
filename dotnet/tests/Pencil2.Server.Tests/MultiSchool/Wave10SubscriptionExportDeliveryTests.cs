using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Npgsql;
using NpgsqlTypes;
using Pencil2.Server.Tenancy.Subscriptions;
using Xunit;
using Xunit.Abstractions;

namespace Pencil2.Server.Tests.MultiSchool;

/// <summary>
/// Wave-10 safe-export delivery tests (track 6): the EXPERIMENT-ONLY local
/// writer (<see cref="SubscriptionLocalExportDeliveryWriter"/>) over
/// wave-9 subscription-ledger packages. Synthetic data only, on the
/// writer's own temporary folders (deleted with the test class) plus one
/// live PostgreSQL 19 case. Nothing here connects anywhere else: there is
/// no network, mail or upload path to assert because the writer has none.
/// No delivery destination, retention period or separation-of-duties scope
/// is asserted as decided — every bound is an explicit test parameter and
/// both the writer and retention default to disabled.
/// </summary>
public sealed class Wave10SubscriptionExportDeliveryTests(
    DisposableCluster cluster,
    ITestOutputHelper output) : IClassFixture<DisposableCluster>, IDisposable
{
    private static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UserId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid OperatorId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private static readonly DateTimeOffset PeriodStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset PeriodEnd = new(2026, 6, 30, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset GraceEnd = new(2026, 7, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset RetentionEnd = new(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MidPeriod = new(2026, 3, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly List<string> _tempRoots = [];

    public void Dispose()
    {
        foreach (string root in _tempRoots)
        {
            // Delete only folders this class created under the temp path
            // with its own distinctive prefix.
            string full = Path.GetFullPath(root);
            if (full.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(full).StartsWith("pencil2-wave10-a6-export-", StringComparison.Ordinal)
                && Directory.Exists(full))
            {
                Directory.Delete(full, recursive: true);
            }
        }
    }

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static ActorIdentityIsolated Operator() => ActorIdentityIsolated.FromPlatformOperator(OperatorId);

    private static ActorIdentityIsolated School(Guid tenantId, SchoolRole role) =>
        ActorIdentityIsolated.FromSchool(tenantId, UserId, role);

    private static RegistrySubscriptionRecord Record(Guid tenantId) =>
        new(tenantId, SubscriptionState.Active, PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, null, null, 1);

    private static SubscriptionLedgerEntry ChainEntry(
        Guid tenantId, long seq, Guid operationId, SubscriptionLedgerKind kind,
        SubscriptionState from, SubscriptionState to, long revisionAfter, string? prev)
    {
        string actor = "platform-operator:" + OperatorId.ToString("D", CultureInfo.InvariantCulture);
        string fingerprint = SubscriptionLedgerFingerprint.Compute(
            tenantId, operationId, kind, from, to,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            revisionAfter, actor, "synthetic", MidPeriod, prev);
        return new SubscriptionLedgerEntry(
            seq, tenantId, operationId, kind, from, to,
            PeriodStart, PeriodEnd, GraceEnd, RetentionEnd, revisionAfter,
            actor, "synthetic", MidPeriod, prev, fingerprint);
    }

    private static SubscriptionLedgerExportPackage Package(
        Guid tenantId, string operationId, DateTimeOffset exportedAtUtc)
    {
        SubscriptionLedgerEntry e1 = ChainEntry(
            tenantId, 1, Guid.NewGuid(), SubscriptionLedgerKind.ContractEstablished,
            SubscriptionState.Unknown, SubscriptionState.Active, 1, null);
        SubscriptionLedgerEntry e2 = ChainEntry(
            tenantId, 2, Guid.NewGuid(), SubscriptionLedgerKind.ContractExtended,
            SubscriptionState.Active, SubscriptionState.Active, 2, e1.EntryFingerprint);
        return SubscriptionLedgerExportService.BuildPackage(
            Operator(), Record(tenantId), [e1, e2], operationId, exportedAtUtc);
    }

    private sealed record Workspace(string BaseRoot, string AllowedRoot, string DestinationRoot);

    private Workspace CreateWorkspace()
    {
        string baseRoot = Path.Combine(
            Path.GetTempPath(),
            "pencil2-wave10-a6-export-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        _tempRoots.Add(baseRoot);
        Directory.CreateDirectory(baseRoot);
        string allowedRoot = Path.Combine(baseRoot, "allowed");
        string destinationRoot = Path.Combine(allowedRoot, "deliveries");
        return new Workspace(baseRoot, allowedRoot, destinationRoot);
    }

    private static SubscriptionLocalExportDeliveryWriter EnabledWriter(Workspace workspace, TimeProvider? clock = null) =>
        new(new SubscriptionExportDeliveryOptions(
            Enabled: true,
            AllowedRootPath: workspace.AllowedRoot,
            LocalDestinationRootPath: workspace.DestinationRoot), clock);

    private static string TenantDir(Workspace workspace, Guid tenantId) =>
        Path.Combine(workspace.DestinationRoot, tenantId.ToString("D", CultureInfo.InvariantCulture));

    private static string PackageDir(Workspace workspace, Guid tenantId, string packageDirectoryName) =>
        Path.Combine(TenantDir(workspace, tenantId), packageDirectoryName);

    private static async Task<SubscriptionExportDeliveryDeniedException> DeniedAsync(Func<Task> action)
    {
        SubscriptionExportDeliveryDeniedException ex =
            await Assert.ThrowsAsync<SubscriptionExportDeliveryDeniedException>(action);
        Assert.False(string.IsNullOrWhiteSpace(ex.ReasonCode));
        return ex;
    }

    private static void AssertNoStagingLeft(Workspace workspace, Guid tenantId)
    {
        string tenantDir = TenantDir(workspace, tenantId);
        if (!Directory.Exists(tenantDir))
        {
            return;
        }

        Assert.DoesNotContain(
            Directory.EnumerateDirectories(tenantDir),
            path => Path.GetFileName(path)!.StartsWith(".staging-", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------ delivery

    [Fact]
    public async Task DeliverAndReadBackVerifiesPackage()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionLedgerExportPackage package = Package(TenantA, "w10-export-1", MidPeriod);

        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), package, "synthetic local delivery check");
        Assert.Equal(TenantA, delivered.TenantId);
        Assert.Equal(package.Files.Count, delivered.FileCount);

        string packageDir = PackageDir(workspace, TenantA, delivered.PackageDirectoryName);
        Assert.True(Directory.Exists(packageDir));
        Assert.True(File.Exists(Path.Combine(packageDir, SubscriptionLedgerExportService.PayloadFileName)));
        Assert.True(File.Exists(Path.Combine(packageDir, SubscriptionLocalExportDeliveryWriter.ManifestFileName)));
        Assert.True(File.Exists(Path.Combine(packageDir, SubscriptionLocalExportDeliveryWriter.ManifestSidecarFileName)));
        AssertNoStagingLeft(workspace, TenantA);

        SubscriptionExportDeliveryReadResult read = await writer.ReadAndVerifyAsync(
            Operator(), TenantA, delivered.PackageDirectoryName);
        Assert.True(read.Package.Verify().IsValid);
        Assert.Equal(delivered.ManifestSha256Hex, read.ManifestSha256Hex);
        Assert.Equal(
            package.Files.Single().Content,
            read.Package.Files.Single().Content);
        Assert.Equal(package.ManifestFingerprintHex, read.Package.ManifestFingerprintHex);
    }

    [Fact]
    public async Task UnconfiguredAndDisabledDestinationsAreRejectedWithoutCreatingFolders()
    {
        Workspace workspace = CreateWorkspace();

        // Writer disabled by default (no options at all).
        var disabled = new SubscriptionLocalExportDeliveryWriter(new SubscriptionExportDeliveryOptions());
        SubscriptionExportDeliveryDeniedException disabledEx = await DeniedAsync(() =>
            disabled.DeliverAsync(Operator(), Package(TenantA, "w10-off", MidPeriod), "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.DisabledCode, disabledEx.ReasonCode);

        // Enabled but never configured: no hidden fallback folder.
        var unconfigured = new SubscriptionLocalExportDeliveryWriter(
            new SubscriptionExportDeliveryOptions(Enabled: true));
        SubscriptionExportDeliveryDeniedException unconfiguredEx = await DeniedAsync(() =>
            unconfigured.DeliverAsync(Operator(), Package(TenantA, "w10-off", MidPeriod), "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotConfiguredCode, unconfiguredEx.ReasonCode);

        // Only an allowed root, no destination: still unconfigured.
        var halfConfigured = new SubscriptionLocalExportDeliveryWriter(
            new SubscriptionExportDeliveryOptions(Enabled: true, AllowedRootPath: workspace.AllowedRoot));
        SubscriptionExportDeliveryDeniedException halfEx = await DeniedAsync(() =>
            halfConfigured.DeliverAsync(Operator(), Package(TenantA, "w10-off", MidPeriod), "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotConfiguredCode, halfEx.ReasonCode);

        Assert.False(Directory.Exists(workspace.AllowedRoot));
        Assert.False(Directory.Exists(workspace.DestinationRoot));
    }

    [Fact]
    public async Task DestinationOutsideAllowedRootOrRelativeIsRejected()
    {
        Workspace workspace = CreateWorkspace();
        string outside = Path.Combine(workspace.BaseRoot, "outside", "deliveries");

        var outsideWriter = new SubscriptionLocalExportDeliveryWriter(new SubscriptionExportDeliveryOptions(
            Enabled: true,
            AllowedRootPath: workspace.AllowedRoot,
            LocalDestinationRootPath: outside));
        SubscriptionExportDeliveryDeniedException outsideEx = await DeniedAsync(() =>
            outsideWriter.DeliverAsync(Operator(), Package(TenantA, "w10-out", MidPeriod), "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.OutsideAllowedRootCode, outsideEx.ReasonCode);
        Assert.False(Directory.Exists(outside));

        var relativeWriter = new SubscriptionLocalExportDeliveryWriter(new SubscriptionExportDeliveryOptions(
            Enabled: true,
            AllowedRootPath: workspace.AllowedRoot,
            LocalDestinationRootPath: "relative-deliveries"));
        SubscriptionExportDeliveryDeniedException relativeEx = await DeniedAsync(() =>
            relativeWriter.DeliverAsync(Operator(), Package(TenantA, "w10-rel", MidPeriod), "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.DestinationPathInvalidCode, relativeEx.ReasonCode);
        Assert.False(Directory.Exists(Path.Combine(Directory.GetCurrentDirectory(), "relative-deliveries")));
    }

    [Fact]
    public async Task TraversalSelectorsAreRejectedOnRead()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-trav", MidPeriod), "synthetic reason");

        string[] selectors =
        [
            "../" + TenantB.ToString("D", CultureInfo.InvariantCulture),
            "..\\" + TenantB.ToString("D", CultureInfo.InvariantCulture),
            "a/b",
            delivered.PackageDirectoryName + "/../" + delivered.PackageDirectoryName,
            ".hidden",
            "..",
            "C:\\outside",
        ];
        foreach (string selector in selectors)
        {
            SubscriptionExportDeliveryDeniedException ex = await DeniedAsync(() =>
                writer.ReadAndVerifyAsync(Operator(), TenantA, selector));
            Assert.Equal(SubscriptionLocalExportDeliveryWriter.InvalidPackageSelectorCode, ex.ReasonCode);
            Assert.DoesNotContain(workspace.BaseRoot, ex.Message, StringComparison.Ordinal);
        }

        // The real package is untouched by the rejected probes.
        SubscriptionExportDeliveryReadResult read = await writer.ReadAndVerifyAsync(
            Operator(), TenantA, delivered.PackageDirectoryName);
        Assert.True(read.Package.Verify().IsValid);
    }

    [Fact]
    public async Task CrossTenantAndUnauthorizedAccessIsRejectedForDeliverReadAndList()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult deliveredA = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-a1", MidPeriod), "synthetic reason");

        // Directeur of B reading/listing A's package: cross-tenant rejected.
        SubscriptionExportDeliveryDeniedException readEx = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(School(TenantB, SchoolRole.Directeur), TenantA, deliveredA.PackageDirectoryName));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotAuthorizedCode, readEx.ReasonCode);

        SubscriptionExportDeliveryDeniedException listEx = await DeniedAsync(() =>
            writer.ListPackageDirectoryNamesAsync(School(TenantB, SchoolRole.Directeur), TenantA));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotAuthorizedCode, listEx.ReasonCode);

        // Same-tenant non-Directeur role: the full-export gate still rejects.
        SubscriptionExportDeliveryDeniedException censeurEx = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(School(TenantA, SchoolRole.Censeur), TenantA, deliveredA.PackageDirectoryName));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotAuthorizedCode, censeurEx.ReasonCode);

        // Directeur of A cannot deliver B's package.
        SubscriptionExportDeliveryDeniedException deliverEx = await DeniedAsync(() =>
            writer.DeliverAsync(
                School(TenantA, SchoolRole.Directeur), Package(TenantB, "w10-b1", MidPeriod), "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotAuthorizedCode, deliverEx.ReasonCode);
        Assert.False(Directory.Exists(TenantDir(workspace, TenantB)));

        // Directeur of A CAN deliver and read A's own package (same gate).
        SubscriptionExportDeliveryResult deliveredByDirecteur = await writer.DeliverAsync(
            School(TenantA, SchoolRole.Directeur), Package(TenantA, "w10-a2", MidPeriod.AddDays(1)), "synthetic reason");
        SubscriptionExportDeliveryReadResult readBack = await writer.ReadAndVerifyAsync(
            School(TenantA, SchoolRole.Directeur), TenantA, deliveredByDirecteur.PackageDirectoryName);
        Assert.True(readBack.Package.Verify().IsValid);
    }

    [Fact]
    public async Task MissingOrSensitiveReasonIsRejectedBeforeWriting()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);

        SubscriptionExportDeliveryDeniedException missing = await DeniedAsync(() =>
            writer.DeliverAsync(Operator(), Package(TenantA, "w10-r1", MidPeriod), "   "));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.ReasonRequiredCode, missing.ReasonCode);

        SubscriptionExportDeliveryDeniedException sensitive = await DeniedAsync(() =>
            writer.DeliverAsync(Operator(), Package(TenantA, "w10-r1", MidPeriod), "synthetic password=hunter2"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.SensitiveContentCode, sensitive.ReasonCode);
        Assert.DoesNotContain("hunter2", sensitive.Message, StringComparison.Ordinal);

        Assert.False(Directory.Exists(TenantDir(workspace, TenantA)));
    }

    [Fact]
    public async Task UnsafeExportOperationIdIsRejectedAtDelivery()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);

        foreach (string operationId in new[] { "../escape", "a/b", ".hidden", "with space", "trailing." })
        {
            SubscriptionLedgerExportPackage package = Package(TenantA, operationId, MidPeriod);
            SubscriptionExportDeliveryDeniedException ex = await DeniedAsync(() =>
                writer.DeliverAsync(Operator(), package, "synthetic reason"));
            Assert.Equal(SubscriptionLocalExportDeliveryWriter.InvalidOperationIdCode, ex.ReasonCode);
        }

        Assert.False(Directory.Exists(TenantDir(workspace, TenantA)));
        Assert.False(Directory.Exists(Path.Combine(workspace.BaseRoot, "escape")));
    }

    [Fact]
    public async Task DuplicateDeliveryDoesNotOverwrite()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionLedgerExportPackage package = Package(TenantA, "w10-dup", MidPeriod);

        SubscriptionExportDeliveryResult first = await writer.DeliverAsync(
            Operator(), package, "synthetic reason");
        SubscriptionExportDeliveryDeniedException second = await DeniedAsync(() =>
            writer.DeliverAsync(Operator(), package, "synthetic reason"));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.PackageAlreadyExistsCode, second.ReasonCode);
        AssertNoStagingLeft(workspace, TenantA);

        SubscriptionExportDeliveryReadResult read = await writer.ReadAndVerifyAsync(
            Operator(), TenantA, first.PackageDirectoryName);
        Assert.True(read.Package.Verify().IsValid);
    }

    // ------------------------------------------------------------ integrity

    [Fact]
    public async Task TamperedPayloadByteIsRejectedOnRead()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-tamper-payload", MidPeriod), "synthetic reason");

        string payloadPath = Path.Combine(
            PackageDir(workspace, TenantA, delivered.PackageDirectoryName),
            SubscriptionLedgerExportService.PayloadFileName);
        byte[] bytes = await File.ReadAllBytesAsync(payloadPath);
        bytes[16] = (byte)(bytes[16] ^ 0xFF);
        await File.WriteAllBytesAsync(payloadPath, bytes);

        SubscriptionExportDeliveryDeniedException ex = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(Operator(), TenantA, delivered.PackageDirectoryName));
        Assert.Contains("PackageIntegrityFailed", ex.ReasonCode, StringComparison.Ordinal);
        Assert.Contains(nameof(ExportManifestVerificationStatus.FingerprintMismatch), ex.ReasonCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TamperedManifestByteIsRejectedOnRead()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-tamper-manifest", MidPeriod), "synthetic reason");

        string manifestPath = Path.Combine(
            PackageDir(workspace, TenantA, delivered.PackageDirectoryName),
            SubscriptionLocalExportDeliveryWriter.ManifestFileName);
        string text = await File.ReadAllTextAsync(manifestPath);
        string tampered = text.Replace("w10-tamper-manifest", "w10-tamper-manifestX", StringComparison.Ordinal);
        Assert.NotEqual(text, tampered);
        await File.WriteAllTextAsync(manifestPath, tampered);

        SubscriptionExportDeliveryDeniedException ex = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(Operator(), TenantA, delivered.PackageDirectoryName));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.ManifestFingerprintMismatchCode, ex.ReasonCode);
    }

    [Fact]
    public async Task TamperedSidecarIsRejectedOnRead()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-tamper-sidecar", MidPeriod), "synthetic reason");

        string sidecarPath = Path.Combine(
            PackageDir(workspace, TenantA, delivered.PackageDirectoryName),
            SubscriptionLocalExportDeliveryWriter.ManifestSidecarFileName);
        string sidecar = (await File.ReadAllTextAsync(sidecarPath)).Trim();
        char flipped = sidecar[0] == '0' ? '1' : '0';
        await File.WriteAllTextAsync(sidecarPath, flipped + sidecar[1..] + "\n");

        SubscriptionExportDeliveryDeniedException ex = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(Operator(), TenantA, delivered.PackageDirectoryName));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.ManifestFingerprintMismatchCode, ex.ReasonCode);
    }

    [Fact]
    public async Task UnexpectedExtraFileInPackageIsRejectedOnRead()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-extra", MidPeriod), "synthetic reason");

        await File.WriteAllTextAsync(
            Path.Combine(PackageDir(workspace, TenantA, delivered.PackageDirectoryName), "extra.txt"),
            "synthetic intruder");

        SubscriptionExportDeliveryDeniedException ex = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(Operator(), TenantA, delivered.PackageDirectoryName));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.UnexpectedPackageFileCode, ex.ReasonCode);
    }

    [Fact]
    public void CanonicalManifestRoundTripsAndRejectsNonCanonicalBytes()
    {
        SubscriptionLedgerExportPackage package = Package(TenantA, "w10-canon", MidPeriod);
        byte[] canonical = Encoding.UTF8.GetBytes(package.Manifest.ToCanonicalJson());

        ExportPackageManifestIsolated parsed = ExportPackageManifestIsolated.ParseCanonicalJson(canonical);
        Assert.Equal(package.Manifest.TenantId, parsed.TenantId);
        Assert.Equal(package.Manifest.ExportOperationId, parsed.ExportOperationId);
        Assert.Equal(package.Manifest.CreatedAtUtc, parsed.CreatedAtUtc);
        Assert.Equal(package.Manifest.Files, parsed.Files);
        Assert.Equal(
            ExportPackageManifestIsolated.ComputeManifestFingerprint(package.Manifest),
            ExportPackageManifestIsolated.ComputeManifestFingerprint(parsed));

        // One changed byte (operation id) breaks the canonical round-trip
        // when re-serialized against the same length-changing edit, and a
        // whitespace change breaks byte equality outright.
        string whitespaceTamper = Encoding.UTF8.GetString(canonical).Replace("  \"tenant_id\"", "   \"tenant_id\"", StringComparison.Ordinal);
        Assert.Throws<FormatException>(() =>
            ExportPackageManifestIsolated.ParseCanonicalJson(Encoding.UTF8.GetBytes(whitespaceTamper)));

        string prettyRemoved = Encoding.UTF8.GetString(canonical).Replace("\n", string.Empty, StringComparison.Ordinal);
        Assert.Throws<FormatException>(() =>
            ExportPackageManifestIsolated.ParseCanonicalJson(Encoding.UTF8.GetBytes(prettyRemoved)));
    }

    // ------------------------------------------------------------ retention

    [Fact]
    public async Task RetentionDisabledByDefaultDeletesNothing()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        SubscriptionExportDeliveryResult first = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-ret-1", MidPeriod), "synthetic reason");
        SubscriptionExportDeliveryResult second = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-ret-2", MidPeriod.AddDays(1)), "synthetic reason");

        SubscriptionExportRetentionResult result = await writer.ApplyRetentionAsync(
            Operator(), TenantA, "synthetic retention check", new SubscriptionExportRetentionPolicy());
        Assert.False(result.Enabled);
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.RetentionDisabledCode, result.ReasonCode);
        Assert.Equal(0, result.DeletedPackages);

        IReadOnlyList<string> listed = await writer.ListPackageDirectoryNamesAsync(Operator(), TenantA);
        Assert.Equal(2, listed.Count);
        Assert.Contains(first.PackageDirectoryName, listed);
        Assert.Contains(second.PackageDirectoryName, listed);
    }

    [Fact]
    public async Task RetentionByCountKeepsNewestAndTouchesOnlyOwnTenant()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);

        _ = await writer.DeliverAsync(Operator(), Package(TenantA, "w10-cnt-1", MidPeriod), "synthetic reason");
        _ = await writer.DeliverAsync(Operator(), Package(TenantA, "w10-cnt-2", MidPeriod.AddDays(1)), "synthetic reason");
        SubscriptionExportDeliveryResult newest = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-cnt-3", MidPeriod.AddDays(2)), "synthetic reason");
        SubscriptionExportDeliveryResult otherTenant = await writer.DeliverAsync(
            Operator(), Package(TenantB, "w10-cnt-b1", MidPeriod), "synthetic reason");

        SubscriptionExportRetentionResult result = await writer.ApplyRetentionAsync(
            Operator(), TenantA, "synthetic retention by count",
            new SubscriptionExportRetentionPolicy(Enabled: true, MaxPackagesPerTenant: 1));
        Assert.True(result.Enabled);
        Assert.Equal(3, result.CandidatePackages);
        Assert.Equal(2, result.DeletedPackages);
        Assert.Equal(1, result.KeptPackages);

        IReadOnlyList<string> listedA = await writer.ListPackageDirectoryNamesAsync(Operator(), TenantA);
        Assert.Equal(new[] { newest.PackageDirectoryName }, listedA);

        SubscriptionExportDeliveryReadResult readB = await writer.ReadAndVerifyAsync(
            Operator(), TenantB, otherTenant.PackageDirectoryName);
        Assert.True(readB.Package.Verify().IsValid);
    }

    [Fact]
    public async Task RetentionByAgeDeletesOldValidSkipsTamperedAndKeepsNew()
    {
        Workspace workspace = CreateWorkspace();
        var clock = new FakeClock(new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero));
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace, clock);

        SubscriptionExportDeliveryResult oldTampered = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-age-old", new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero)), "synthetic reason");
        SubscriptionExportDeliveryResult oldValid = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-age-mid", new DateTimeOffset(2026, 2, 10, 0, 0, 0, TimeSpan.Zero)), "synthetic reason");
        SubscriptionExportDeliveryResult fresh = await writer.DeliverAsync(
            Operator(), Package(TenantA, "w10-age-new", new DateTimeOffset(2026, 6, 20, 0, 0, 0, TimeSpan.Zero)), "synthetic reason");

        // Tamper the oldest package: retention must preserve it, not prune blind.
        string tamperedPayload = Path.Combine(
            PackageDir(workspace, TenantA, oldTampered.PackageDirectoryName),
            SubscriptionLedgerExportService.PayloadFileName);
        byte[] bytes = await File.ReadAllBytesAsync(tamperedPayload);
        bytes[20] = (byte)(bytes[20] ^ 0xFF);
        await File.WriteAllBytesAsync(tamperedPayload, bytes);

        SubscriptionExportRetentionResult result = await writer.ApplyRetentionAsync(
            Operator(), TenantA, "synthetic retention by age",
            new SubscriptionExportRetentionPolicy(Enabled: true, MaxAge: TimeSpan.FromDays(30)));
        Assert.Equal(1, result.DeletedPackages);
        Assert.Equal(1, result.SkippedInvalidPackages);
        Assert.False(Directory.Exists(PackageDir(workspace, TenantA, oldValid.PackageDirectoryName)));
        Assert.True(Directory.Exists(PackageDir(workspace, TenantA, oldTampered.PackageDirectoryName)));
        Assert.True(Directory.Exists(PackageDir(workspace, TenantA, fresh.PackageDirectoryName)));

        SubscriptionExportDeliveryReadResult readFresh = await writer.ReadAndVerifyAsync(
            Operator(), TenantA, fresh.PackageDirectoryName);
        Assert.True(readFresh.Package.Verify().IsValid);
    }

    [Fact]
    public async Task RetentionEnabledWithoutBoundsAndWithoutWriterEnablementFailClosed()
    {
        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace);
        _ = await writer.DeliverAsync(Operator(), Package(TenantA, "w10-bounds", MidPeriod), "synthetic reason");

        await Assert.ThrowsAsync<ArgumentException>(() => writer.ApplyRetentionAsync(
            Operator(), TenantA, "synthetic reason",
            new SubscriptionExportRetentionPolicy(Enabled: true)));

        SubscriptionExportDeliveryDeniedException crossTenant = await DeniedAsync(() =>
            writer.ApplyRetentionAsync(
                School(TenantB, SchoolRole.Directeur), TenantA, "synthetic reason",
                new SubscriptionExportRetentionPolicy(Enabled: true, MaxPackagesPerTenant: 1)));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotAuthorizedCode, crossTenant.ReasonCode);

        var disabledWriter = new SubscriptionLocalExportDeliveryWriter(new SubscriptionExportDeliveryOptions());
        SubscriptionExportDeliveryDeniedException disabledEx = await DeniedAsync(() =>
            disabledWriter.ApplyRetentionAsync(
                Operator(), TenantA, "synthetic reason",
                new SubscriptionExportRetentionPolicy(Enabled: true, MaxPackagesPerTenant: 1)));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.DisabledCode, disabledEx.ReasonCode);

        // The package survived every rejected retention attempt above.
        IReadOnlyList<string> listed = await writer.ListPackageDirectoryNamesAsync(Operator(), TenantA);
        Assert.Single(listed);
    }

    // ------------------------------------------------------------ live PG19

    [MultiSchoolPostgreSqlFact]
    public async Task LivePgPackageDeliversLocallyAndStaysIsolated()
    {
        MultiSchoolFixture db = await cluster.GetAsync();
        await ApplyWave7AndWave9MigrationsAsync(db);

        Guid tenantA = await InsertTenantAsync(db.RegistryAdmin, "W10A");
        Guid tenantB = await InsertTenantAsync(db.RegistryAdmin, "W10B");

        await using NpgsqlDataSource source = new NpgsqlDataSourceBuilder(db.RegistryAdmin).Build();
        RegistrySubscriptionStore store = new(source);
        var clock = new FakeClock(MidPeriod);
        var admin = new PlatformAdminService(store, ledgerEnabled: true, clock);
        await admin.RenewAsync(
            Operator(), tenantA, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic wave10 renewal");
        await admin.RenewAsync(
            Operator(), tenantB, Guid.NewGuid(), PeriodStart, PeriodEnd, GraceEnd, RetentionEnd,
            "synthetic wave10 renewal B");

        Workspace workspace = CreateWorkspace();
        SubscriptionLocalExportDeliveryWriter writer = EnabledWriter(workspace, clock);
        var exporter = new SubscriptionLedgerExportService(store, clock);

        SubscriptionLedgerExportPackage packageA = await exporter.BuildPackageAsync(
            Operator(), tenantA, "synthetic-wave10-export-a");
        SubscriptionExportDeliveryResult delivered = await writer.DeliverAsync(
            Operator(), packageA, "synthetic wave10 live delivery");
        Assert.True(Directory.Exists(PackageDir(workspace, tenantA, delivered.PackageDirectoryName)));
        Assert.False(Directory.Exists(TenantDir(workspace, tenantB)));

        SubscriptionExportDeliveryReadResult read = await writer.ReadAndVerifyAsync(
            Operator(), tenantA, delivered.PackageDirectoryName);
        Assert.True(read.Package.Verify().IsValid);
        string payload = Encoding.UTF8.GetString(read.Package.Files.Single().Content);
        Assert.Contains(tenantA.ToString("D", CultureInfo.InvariantCulture), payload, StringComparison.Ordinal);
        Assert.DoesNotContain(tenantB.ToString("D", CultureInfo.InvariantCulture), payload, StringComparison.Ordinal);

        SubscriptionExportDeliveryDeniedException cross = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(School(tenantB, SchoolRole.Directeur), tenantA, delivered.PackageDirectoryName));
        Assert.Equal(SubscriptionLocalExportDeliveryWriter.NotAuthorizedCode, cross.ReasonCode);

        // Live-built package, same tamper-evidence rule as the pure cases.
        string payloadPath = Path.Combine(
            PackageDir(workspace, tenantA, delivered.PackageDirectoryName),
            SubscriptionLedgerExportService.PayloadFileName);
        byte[] bytes = await File.ReadAllBytesAsync(payloadPath);
        bytes[24] = (byte)(bytes[24] ^ 0xFF);
        await File.WriteAllBytesAsync(payloadPath, bytes);
        SubscriptionExportDeliveryDeniedException tampered = await DeniedAsync(() =>
            writer.ReadAndVerifyAsync(Operator(), tenantA, delivered.PackageDirectoryName));
        Assert.Contains("PackageIntegrityFailed", tampered.ReasonCode, StringComparison.Ordinal);

        output.WriteLine("Live wave10 export delivered locally, read back verified, tamper rejected.");
    }

    // ------------------------------------------------------------ PG helpers

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test-only migration application; SQL text is the owned migration file and values are parameterized.")]
    private static async Task ApplyWave7AndWave9MigrationsAsync(MultiSchoolFixture db)
    {
        string wave7 = await ReadMigrationSqlAsync("subscription-registry-migration.sql.txt");
        string wave9 = await ReadMigrationSqlAsync("wave9-subscription-ledger-migration.sql.txt");
        await using var connection = new NpgsqlConnection(db.RegistryAdmin);
        await connection.OpenAsync();
        foreach (string sql in new[] { wave7, wave9 })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static async Task<string> ReadMigrationSqlAsync(
        string fileName,
        [CallerFilePath] string callerFilePath = "")
    {
        string[] roots =
        [
            Path.GetDirectoryName(callerFilePath) ?? string.Empty,
            AppContext.BaseDirectory,
            Directory.GetCurrentDirectory(),
            Path.GetDirectoryName(typeof(Wave10SubscriptionExportDeliveryTests).Assembly.Location) ?? string.Empty,
        ];
        string? overridePath = Environment.GetEnvironmentVariable(
            fileName.StartsWith("wave9-", StringComparison.Ordinal)
                ? "PENCIL2_WAVE9_LEDGER_MIGRATION_PATH"
                : "PENCIL2_SUBSCRIPTION_MIGRATION_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return await File.ReadAllTextAsync(overridePath.Trim());
        }

        foreach (string root in roots)
        {
            DirectoryInfo? directory = string.IsNullOrEmpty(root) ? null : new DirectoryInfo(root);
            for (int depth = 0; depth < 16 && directory is not null; depth++)
            {
                string candidate = Path.Combine(
                    directory.FullName,
                    "dotnet", "src", "Pencil2.Server", "Tenancy", "Subscriptions",
                    fileName);
                if (File.Exists(candidate))
                {
                    return await File.ReadAllTextAsync(candidate);
                }

                directory = directory.Parent;
            }
        }

        throw new FileNotFoundException(
            $"Could not locate {fileName} within the repository tree from the test base directory.", fileName);
    }

    private static async Task<Guid> InsertTenantAsync(string connectionString, string loginCodePrefix)
    {
        Guid tenantId = Guid.NewGuid();
        string suffix = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8].ToUpperInvariant();
        await ExecuteAsync(
            connectionString,
            """
            INSERT INTO registry.tenants
                (tenant_id, login_code_normalized, tenant_kind, display_name, status,
                 cluster_id, database_name, credential_ref)
            VALUES (@tenant_id, @login_code, 'Trial', 'Synthetic wave10 school', 'Active',
                    @cluster_id, @database_name, 'vault://synthetic-wave10')
            """,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("login_code", NpgsqlDbType.Text) { Value = loginCodePrefix + "-" + suffix },
            new NpgsqlParameter("cluster_id", NpgsqlDbType.Text) { Value = "w10-" + suffix.ToLowerInvariant() },
            new NpgsqlParameter("database_name", NpgsqlDbType.Text) { Value = "w10_school_" + suffix.ToLowerInvariant() });
        return tenantId;
    }

    private static async Task ExecuteAsync(string connectionString, string sql, params NpgsqlParameter[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        await command.ExecuteNonQueryAsync();
    }
}
