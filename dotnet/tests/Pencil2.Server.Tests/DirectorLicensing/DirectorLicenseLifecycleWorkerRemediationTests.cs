using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Synthetic (PostgreSQL-free) remediation tests for the lifecycle worker
/// and OpenSSL-compatible detached signed external ledger (A1, A2, A3).
/// </summary>
public sealed class DirectorLicenseLifecycleWorkerRemediationTests : IDisposable
{
    private static readonly DateTimeOffset Cutoff = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] ExpectedRunnerSequence =
        ["transfers", "ledger-sync", "seal", "sweep", "existing-handover", "first-activation", "ledger-sync"];
    private readonly string _tempDir;

    public DirectorLicenseLifecycleWorkerRemediationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "nibras-worker-rem-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task RunnerExecutesFullPipelineInOrderAndPropagatesCounts()
    {
        var sequence = new List<string>();
        var runner = new DirectorLifecycleRunner(
            runDueTransfers: _ =>
            {
                sequence.Add("transfers");
                return Task.FromResult<IReadOnlyList<DirectorTransferRecord>>([]);
            },
            sweepDueArchives: _ =>
            {
                sequence.Add("sweep");
                return Task.FromResult(new DirectorArchiveSweepResult(1, 1, BecameReserved: 2, BecameHold: 1));
            },
            sealPendingArchives: _ =>
            {
                sequence.Add("seal");
                return Task.FromResult(new DirectorArchiveSealPassResult(3, 1, 0, []));
            },
            handoverExistingSchools: _ =>
            {
                sequence.Add("existing-handover");
                return Task.FromResult(2);
            },
            activateFirstSchools: _ =>
            {
                sequence.Add("first-activation");
                return Task.FromResult(1);
            },
            syncExternalLedger: _ =>
            {
                sequence.Add("ledger-sync");
                return Task.FromResult(1);
            });

        DirectorLifecycleRunResult result = await runner.RunOnceAsync(CancellationToken.None);

        Assert.Equal(DirectorLifecycleRunner.ExitOk, result.ExitCode);
        Assert.Equal(ExpectedRunnerSequence, sequence);
        Assert.Equal(3, result.ArchivesSealed);
        Assert.Equal(2, result.ArchivesReserved);
        Assert.Equal(2, result.ArchivesHeld);
        Assert.Equal(2, result.ExistingSchoolsActivated);
        Assert.Equal(2, result.ExternalLedgerEntriesWritten);
    }

    [Fact]
    public void OptionsRejectRelativeExternalLedgerOrMissingPublicKey()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [DirectorLifecycleOptions.EnabledConfigurationKey] = "true",
                [DirectorLifecycleOptions.ExternalLedgerConfigurationKey] = "relative/ledger.jsonl",
            })
            .Build();

        bool ok = DirectorLifecycleOptions.TryCreate(
            config,
            name => name == DirectorLifecycleOptions.LifecycleConnectionEnvironmentVariable ? "Host=127.0.0.1;Database=x" : null,
            out _,
            out string? error);

        Assert.False(ok);
        Assert.Equal(DirectorLifecycleOptions.ErrorCodes.ExternalLedgerInvalid, error);
    }

    [Theory]
    [InlineData("RSA")]
    [InlineData("ECDSA")]
    public async Task SignedExternalLedgerDetachedSignatureVerifiesAndFailsClosedOnTamperOrMissingSig(string keyType)
    {
        string ledgerPath = Path.Combine(_tempDir, $"ledger-{keyType}.jsonl");
        string privPath = Path.Combine(_tempDir, $"priv-{keyType}.pem");
        string pubPath = Path.Combine(_tempDir, $"pub-{keyType}.pem");
        string wrongPubPath = Path.Combine(_tempDir, $"wrong-{keyType}.pem");

        if (keyType == "RSA")
        {
            using var rsa = RSA.Create(2048);
            File.WriteAllText(privPath, rsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(pubPath, rsa.ExportSubjectPublicKeyInfoPem());
            using var other = RSA.Create(2048);
            File.WriteAllText(wrongPubPath, other.ExportSubjectPublicKeyInfoPem());
        }
        else
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(privPath, ecdsa.ExportPkcs8PrivateKeyPem());
            File.WriteAllText(pubPath, ecdsa.ExportSubjectPublicKeyInfoPem());
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(wrongPubPath, other.ExportSubjectPublicKeyInfoPem());
        }

        Guid tenantId = Guid.NewGuid();
        Guid eventId = Guid.NewGuid();
        int added = DirectorSignedExternalLedger.AppendAndSignAtomic(
            ledgerPath,
            privPath,
            pubPath,
            [
                new DirectorSignedLedgerAppendRequest(
                    eventId,
                    DirectorSignedLedgerEventKind.Revocation,
                    tenantId,
                    Generation: 2,
                    ArchiveId: null,
                    OccurredAtUtc: Cutoff,
                    CutoffAtUtc: Cutoff,
                    PurgeAtUtc: Cutoff.AddDays(90),
                    ArchiveGeneration: 1,
                    AccessGeneration: 2),
            ]);

        Assert.Equal(1, added);
        Assert.True(File.Exists(ledgerPath + ".sig"));

        // Idempotent replay adds 0 and keeps valid signature.
        int replay = DirectorSignedExternalLedger.AppendAndSignAtomic(
            ledgerPath,
            privPath,
            pubPath,
            [
                new DirectorSignedLedgerAppendRequest(
                    eventId,
                    DirectorSignedLedgerEventKind.Revocation,
                    tenantId,
                    Generation: 2,
                    ArchiveId: null,
                    OccurredAtUtc: Cutoff,
                    CutoffAtUtc: Cutoff,
                    PurgeAtUtc: Cutoff.AddDays(90),
                    ArchiveGeneration: 1,
                    AccessGeneration: 2),
            ]);
        Assert.Equal(0, replay);

        Assert.True(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out string? error));
        Assert.Null(error);
        DirectorSignedLedgerEntry entry = Assert.Single(entries);
        Assert.Equal(1, entry.ArchiveGeneration);
        Assert.Equal(2, entry.AccessGeneration);

        var proof = new DirectorExternalLedgerArchiveProof(ledgerPath, pubPath);
        string checkpointRef = DirectorExternalLedgerArchiveProof.BuildCheckpointRef(entry);
        Assert.True(await proof.VerifyRevocationCheckpointAsync(tenantId, 1, checkpointRef, default));

        // Wrong public key fails closed.
        Assert.False(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, wrongPubPath, out _, out string? wrongKeyErr));
        Assert.Equal("external-ledger-signature-invalid", wrongKeyErr);

        // Tampered JSONL content fails signature check.
        string originalText = File.ReadAllText(ledgerPath);
        File.WriteAllText(ledgerPath, originalText.Replace("\"generation\":2", "\"generation\":9", StringComparison.Ordinal));
        Assert.False(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out _, out string? tamperErr));
        Assert.Equal("external-ledger-signature-invalid", tamperErr);
        Assert.False(await proof.VerifyRevocationCheckpointAsync(tenantId, 1, checkpointRef, default));

        // Missing detached signature fails closed.
        File.WriteAllText(ledgerPath, originalText);
        File.Delete(ledgerPath + ".sig");
        Assert.False(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out _, out string? missingSigErr));
        Assert.Equal("external-ledger-signature-missing", missingSigErr);
    }
}
