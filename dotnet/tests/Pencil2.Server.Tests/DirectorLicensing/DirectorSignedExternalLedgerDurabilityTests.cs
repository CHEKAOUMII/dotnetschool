using System.Security.Cryptography;
using Pencil2.Server.DirectorLicensing;
using Xunit;

namespace Pencil2.Server.Tests.DirectorLicensing;

/// <summary>
/// Regression tests for durable publication, crash recovery, and concurrency
/// safety of <see cref="DirectorSignedExternalLedger"/> while preserving
/// OpenSSL-compatible detached signatures and existing verification behavior.
/// </summary>
public sealed class DirectorSignedExternalLedgerDurabilityTests : IDisposable
{
    private static readonly DateTimeOffset Cutoff = new(2027, 2, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly string _tempDir;

    public DirectorSignedExternalLedgerDurabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "nibras-srv-ledger-" + Guid.NewGuid().ToString("N"));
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
    public async Task ConcurrentAppendsPreserveAllEventsAndValidSignature()
    {
        string ledgerPath = Path.Combine(_tempDir, "srv-concurrent.jsonl");
        string privPath = Path.Combine(_tempDir, "priv.pem");
        string pubPath = Path.Combine(_tempDir, "pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        const int workerCount = 8;
        var requests = Enumerable.Range(0, workerCount)
            .Select(i => new DirectorSignedLedgerAppendRequest(
                EventId: Guid.NewGuid(),
                Kind: DirectorSignedLedgerEventKind.Revocation,
                TenantId: Guid.NewGuid(),
                Generation: i + 1,
                ArchiveId: null,
                OccurredAtUtc: Cutoff.AddMinutes(i),
                CutoffAtUtc: Cutoff.AddMinutes(i),
                PurgeAtUtc: Cutoff.AddMinutes(i).AddDays(90),
                ArchiveGeneration: i + 1,
                AccessGeneration: i + 1))
            .ToArray();

        using var barrier = new Barrier(workerCount);
        Task<int>[] tasks = requests.Select(req => Task.Run(() =>
        {
            barrier.SignalAndWait();
            return DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [req]);
        })).ToArray();

        int[] counts = await Task.WhenAll(tasks);
        Assert.Equal(workerCount, counts.Sum());

        Assert.True(DirectorSignedExternalLedger.TryLoadAndVerify(
            ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out string? error), error);
        Assert.Equal(workerCount, entries.Count);
        Assert.Equal(Enumerable.Range(1, workerCount).Select(i => (long)i), entries.Select(e => e.Seq));
        foreach (DirectorSignedLedgerAppendRequest req in requests)
        {
            Assert.Contains(entries, e => e.EventId == req.EventId);
        }
    }

    [Fact]
    public async Task ConcurrentReaderRemainsConsistentDuringActiveWriterPublications()
    {
        string ledgerPath = Path.Combine(_tempDir, "srv-read-write.jsonl");
        string privPath = Path.Combine(_tempDir, "rw-priv.pem");
        string pubPath = Path.Combine(_tempDir, "rw-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        var initial = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.Revocation, Guid.NewGuid(), 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1);
        DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [initial]);

        using var cts = new CancellationTokenSource();
        Task writer = Task.Run(() =>
        {
            for (int i = 0; i < 15; i++)
            {
                DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath,
                [
                    new DirectorSignedLedgerAppendRequest(
                        Guid.NewGuid(),
                        DirectorSignedLedgerEventKind.Revocation,
                        Guid.NewGuid(),
                        i + 2,
                        null,
                        Cutoff.AddMinutes(i + 1),
                        Cutoff.AddMinutes(i + 1),
                        Cutoff.AddMinutes(i + 1).AddDays(90),
                        i + 2,
                        i + 2),
                ]);
            }
        });

        Task reader = Task.Run(() =>
        {
            while (!writer.IsCompleted && !cts.IsCancellationRequested)
            {
                bool ok = DirectorSignedExternalLedger.TryLoadAndVerify(
                    ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out string? err);
                Assert.True(ok, $"Reader observed inconsistent state during publication: {err}");
                Assert.True(entries.Count >= 1);
            }
        });

        await Task.WhenAll(writer, reader);
    }

    [Fact]
    public void RecoversFromInterruptedPublicationAndStillRefusesRealTampering()
    {
        string ledgerPath = Path.Combine(_tempDir, "srv-crash.jsonl");
        string sigPath = ledgerPath + ".sig";
        string privPath = Path.Combine(_tempDir, "crash-priv.pem");
        string pubPath = Path.Combine(_tempDir, "crash-pub.pem");
        CreateRsaKeyPair(privPath, pubPath);

        Guid tenant = Guid.NewGuid();
        var ev1 = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.Revocation, tenant, 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1);
        var ev2 = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.PurgeDecision, tenant, 1, Guid.NewGuid(), Cutoff.AddDays(90), Cutoff, Cutoff.AddDays(90), 1, 2);
        var ev3 = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.OperationallyDeleted, tenant, 1, ev2.ArchiveId, Cutoff.AddDays(91), Cutoff, Cutoff.AddDays(90), 1, 2);

        DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [ev1]);
        byte[] ev1Ledger = File.ReadAllBytes(ledgerPath);
        byte[] ev1Sig = File.ReadAllBytes(sigPath);

        string stageLedger = Path.Combine(_tempDir, "stage.jsonl");
        File.Copy(ledgerPath, stageLedger);
        File.Copy(sigPath, stageLedger + ".sig");
        DirectorSignedExternalLedger.AppendAndSignAtomic(stageLedger, privPath, pubPath, [ev2]);
        byte[] ev2Ledger = File.ReadAllBytes(stageLedger);
        byte[] ev2Sig = File.ReadAllBytes(stageLedger + ".sig");

        // 1. Crash between moving ledger and moving signature: roll forward.
        File.WriteAllBytes(ledgerPath, ev2Ledger);
        File.WriteAllBytes(sigPath, ev1Sig);
        File.WriteAllBytes(ledgerPath + ".pending", ev2Ledger);
        File.WriteAllBytes(sigPath + ".pending", ev2Sig);
        File.WriteAllBytes(ledgerPath + ".bak", ev1Ledger);
        File.WriteAllBytes(sigPath + ".bak", ev1Sig);

        Assert.False(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out _, out _));

        int added = DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [ev3]);
        Assert.Equal(1, added);
        Assert.True(DirectorSignedExternalLedger.TryLoadAndVerify(
            ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> entries, out string? error), error);
        Assert.Equal([ev1.EventId, ev2.EventId, ev3.EventId], entries.Select(e => e.EventId));

        // 2. Crash with corrupted live ledger and incomplete pending, intact .bak: roll back.
        byte[] ev3Ledger = File.ReadAllBytes(ledgerPath);
        byte[] ev3Sig = File.ReadAllBytes(sigPath);
        File.WriteAllBytes(ledgerPath + ".bak", ev3Ledger);
        File.WriteAllBytes(sigPath + ".bak", ev3Sig);
        File.WriteAllBytes(ledgerPath + ".pending", ev3Ledger[..8]);
        File.WriteAllBytes(ledgerPath, ev3Ledger[..4]);

        var ev4 = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.Revocation, Guid.NewGuid(), 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1);
        Assert.Equal(1, DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [ev4]));
        Assert.True(DirectorSignedExternalLedger.TryLoadAndVerify(
            ledgerPath, pubPath, out IReadOnlyList<DirectorSignedLedgerEntry> rolled, out _));
        Assert.Equal(4, rolled.Count);

        // A valid older signature is insufficient evidence for replacing this generation.
        byte[] current = File.ReadAllBytes(ledgerPath);
        File.WriteAllBytes(ledgerPath + ".bak", ev1Ledger);
        File.WriteAllBytes(sigPath + ".bak", ev1Sig);
        File.WriteAllBytes(ledgerPath, current[..5]);
        Assert.Throws<InvalidDataException>(() =>
            DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, []));
        File.WriteAllBytes(ledgerPath, current);
        DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, []);

        // 3. No recovery artifacts remain after clean commit -> tampering is still rejected.
        Assert.False(File.Exists(ledgerPath + ".bak"));
        Assert.False(File.Exists(sigPath + ".bak"));
        Assert.False(File.Exists(ledgerPath + ".pending"));
        Assert.False(File.Exists(sigPath + ".pending"));

        File.AppendAllText(ledgerPath, "{\"tamper\":true}\n");
        Assert.Throws<InvalidDataException>(() =>
            DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, []));
    }

    [Fact]
    public void KeyMismatchBeforeWriteDoesNotCorruptExistingLedgerAndEmptySigReportsMissing()
    {
        string ledgerPath = Path.Combine(_tempDir, "srv-mismatch.jsonl");
        string sigPath = ledgerPath + ".sig";
        string privPath = Path.Combine(_tempDir, "m-priv.pem");
        string pubPath = Path.Combine(_tempDir, "m-pub.pem");
        string wrongPrivPath = Path.Combine(_tempDir, "m-wrong-priv.pem");
        CreateRsaKeyPair(privPath, pubPath);
        CreateRsaKeyPair(wrongPrivPath, Path.Combine(_tempDir, "m-wrong-pub.pem"));

        var ev1 = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.Revocation, Guid.NewGuid(), 1, null, Cutoff, Cutoff, Cutoff.AddDays(90), 1, 1);
        DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, privPath, pubPath, [ev1]);
        byte[] originalBytes = File.ReadAllBytes(ledgerPath);
        byte[] originalSig = File.ReadAllBytes(sigPath);

        var ev2 = new DirectorSignedLedgerAppendRequest(
            Guid.NewGuid(), DirectorSignedLedgerEventKind.Revocation, Guid.NewGuid(), 2, null, Cutoff.AddMinutes(1), Cutoff.AddMinutes(1), Cutoff.AddMinutes(1).AddDays(90), 2, 2);
        Assert.Throws<InvalidOperationException>(() =>
            DirectorSignedExternalLedger.AppendAndSignAtomic(ledgerPath, wrongPrivPath, pubPath, [ev2]));

        Assert.Equal(originalBytes, File.ReadAllBytes(ledgerPath));
        Assert.Equal(originalSig, File.ReadAllBytes(sigPath));
        Assert.True(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out var verified, out _));
        Assert.Single(verified);

        File.WriteAllBytes(sigPath, []);
        Assert.False(DirectorSignedExternalLedger.TryLoadAndVerify(ledgerPath, pubPath, out _, out string? err));
        Assert.Equal("external-ledger-signature-missing", err);
    }

    private static void CreateRsaKeyPair(string privPath, string pubPath)
    {
        using var rsa = RSA.Create(2048);
        File.WriteAllText(privPath, rsa.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(pubPath, rsa.ExportSubjectPublicKeyInfoPem());
    }
}
