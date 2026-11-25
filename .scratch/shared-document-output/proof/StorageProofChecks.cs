using System.IO;
namespace PdfPreviewProof;

internal static class StorageProofChecks
{
    private static void Check(bool condition, string scenario) { if (!condition) throw new InvalidOperationException("Storage proof failed: " + scenario); Console.WriteLine("[OK] " + scenario); }
    private static void Throws<T>(Action action) where T : Exception { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    internal static void Run(RetainedPdf pdf)
    {
        using (var full = pdf.Open())
        using (var slice = pdf.Open(5, 10))
        {
            byte[] expected = new byte[15]; full.ReadExactly(expected);
            Check(slice.ReadByte() == expected[5] && full.Position == 15 && slice.Position == 1, "independent interleaved reads");
            Check(slice.Seek(2, SeekOrigin.Begin) == 2 && slice.Position == 2 && slice.ReadByte() == expected[7], "slice seek begin");
            Check(slice.Seek(2, SeekOrigin.Current) == 5 && slice.Position == 5, "slice seek current");
            Check(slice.Seek(-1, SeekOrigin.End) == 9 && slice.Position == 9 && slice.ReadByte() == expected[14] && slice.ReadByte() == -1, "slice seek end and EOF");
            Throws<ArgumentOutOfRangeException>(() => slice.Position = -1);
            Throws<NotSupportedException>(() => slice.WriteByte(1));
            slice.Dispose(); Throws<ObjectDisposedException>(() => slice.ReadByte());
            full.Position = 5; Check(full.ReadByte() == expected[5], "write rejection preserves retained bytes");
        }
        string root = Path.Combine(Path.GetTempPath(), "pdf-storage-proof-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string a = Path.Combine(root, "a.pdf"), b = Path.Combine(root, "b.pdf");
            byte[] expected; using (var input = pdf.Open()) { using var buffer = new MemoryStream(); input.CopyTo(buffer); expected = buffer.ToArray(); }
            SaveResult Save(string path, DestinationPolicy policy = DestinationPolicy.NewTarget, CancellationToken token = default, CommitBoundaryProbe? probe = null) => PdfSaveWriter.Save(pdf, new(path, policy), token, probe);
            Check(Save(a).Status == SaveStatus.Committed && Save(b).Status == SaveStatus.Committed && File.ReadAllBytes(a).SequenceEqual(expected) && File.ReadAllBytes(b).SequenceEqual(expected), "new save and second copy");
            File.WriteAllBytes(a, [7]);
            Check(Save(a, DestinationPolicy.ConfirmedReplacement).Status == SaveStatus.Committed && File.ReadAllBytes(a).SequenceEqual(expected), "confirmed replacement");
            string race = Path.Combine(root, "race.pdf");
            Check(Save(race, probe: new(BeforeCommit: () => File.WriteAllBytes(race, [9]))).Status == SaveStatus.Conflict && File.ReadAllBytes(race).SequenceEqual(new byte[] { 9 }), "new target race preserves competitor");
            Check(Save(a, DestinationPolicy.ConfirmedReplacement, probe: new(BeforeCommit: () => File.Delete(a))).Status == SaveStatus.Error && !File.Exists(a), "replacement destination disappears");
            File.WriteAllBytes(a, [8]);
            using (var locked = new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Check(Save(a, DestinationPolicy.ConfirmedReplacement).Status == SaveStatus.Error, "exclusive lock failure");
            Check(File.ReadAllBytes(a).SequenceEqual(new byte[] { 8 }) && Save(a, DestinationPolicy.ConfirmedReplacement).Status == SaveStatus.Committed && File.ReadAllBytes(a).SequenceEqual(expected), "retry retains reviewed bytes");
            Check(Save(Path.Combine(root, "missing", "x.pdf")).Status == SaveStatus.Error, "staging failure");
            using var cts = new CancellationTokenSource();
            string cancelled = Path.Combine(root, "cancelled.pdf");
            Check(Save(cancelled, token: cts.Token, probe: new(BeforeCommit: cts.Cancel)).Status == SaveStatus.Cancelled && !File.Exists(cancelled), "cancellation before commit");
            using var after = new CancellationTokenSource();
            string committed = Path.Combine(root, "committed.pdf");
            var result = Save(committed, token: after.Token, probe: new(AfterCommit: after.Cancel));
            Check(after.IsCancellationRequested && result.Status == SaveStatus.Committed && File.ReadAllBytes(committed).SequenceEqual(expected), "cancellation between commit and return preserves output");
            VerifyDeferredStageCleanup(pdf, root);
            Check(Directory.GetFiles(root, ".pdf-stage-*").Length == 0, "stages cleaned");
        }
        finally
        {
            string resolvedRoot = Path.GetFullPath(root);
            string expectedParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (!string.Equals(Path.GetDirectoryName(resolvedRoot), expectedParent, StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParseExact(Path.GetFileName(resolvedRoot)["pdf-storage-proof-".Length..], "N", out _)
                || (File.GetAttributes(resolvedRoot) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Disposable storage-test root ownership check failed.");
            foreach (string testFile in Directory.EnumerateFiles(resolvedRoot)) File.Delete(testFile);
            Directory.Delete(resolvedRoot);
        }
    }

    private static void VerifyDeferredStageCleanup(RetainedPdf pdf, string root)
    {
        using var cancellation = new CancellationTokenSource();
        FileStream? stageLock = null;
        SaveResult outcome;
        try
        {
            outcome = PdfSaveWriter.Save(pdf, new(Path.Combine(root, "deferred.pdf"), DestinationPolicy.NewTarget),
                cancellation.Token, new(BeforeCommit: () =>
                {
                    string stage = Directory.GetFiles(root, ".pdf-stage-*").Single();
                    stageLock = new FileStream(stage, FileMode.Open, FileAccess.Read, FileShare.None);
                    cancellation.Cancel();
                }));
            Check(outcome.Status == SaveStatus.Cancelled && outcome.StageCleanupFailed
                && !File.Exists(Path.Combine(root, "deferred.pdf")), "stage cleanup failure retains a retry record");
        }
        finally { stageLock?.Dispose(); }
        Check(outcome.Cleanup!.TryCleanup(), "deferred owned stage cleanup succeeds after lock release");
    }
}

