using Xunit;
using System.IO;
using Pencil2.App.Common.Documents;

namespace Pencil2.App.Tests.Common.Documents;

public class DocumentStorageTests
{
    [Fact]
    public void SlicesSeekRelativeToTheirOwnStartAndRemainIndependent()
    {
        var pdf = new RetainedPdf(new byte[] { 0, 1, 2, 3, 4, 5 });
        using var first = pdf.Open(2, 3);
        using var second = pdf.Open(1, 3);
        Assert.Equal(1, first.Seek(1, SeekOrigin.Begin));
        Assert.Equal(1, first.Position);
        Assert.Equal(3, first.ReadByte());
        Assert.Equal(1, second.ReadByte());
        Assert.Equal(4, first.ReadByte());
        Assert.Equal(2, second.ReadByte());
        Assert.Equal(-1, first.ReadByte());
    }

    [Theory]
    [InlineData(null, 10, 200, 0, 10, null)]
    [InlineData("bytes=2-4", 10, 206, 2, 3, "bytes 2-4/10")]
    [InlineData("bytes=8-99", 10, 206, 8, 2, "bytes 8-9/10")]
    [InlineData("bytes=7-", 10, 206, 7, 3, "bytes 7-9/10")]
    [InlineData("bytes=-20", 10, 206, 0, 10, "bytes 0-9/10")]
    [InlineData("bytes=10-", 10, 416, 0, 0, "bytes */10")]
    [InlineData("bytes=4-2", 10, 416, 0, 0, "bytes */10")]
    [InlineData("bytes=-0", 10, 416, 0, 0, "bytes */10")]
    [InlineData("bytes=0-1,3-4", 10, 416, 0, 0, "bytes */10")]
    [InlineData("bytes=0-", 0, 416, 0, 0, "bytes */0")]
    public void RangeHeadersDescribeTheSelectedBytes(string? header, long length, int status, long offset, long count, string? range)
    {
        var response = PdfRangeResponse.Describe(header, length);
        Assert.Equal((status, offset, count, range), (response.StatusCode, response.Offset, response.Count, response.ContentRange));
    }

    [Fact]
    public void SaveHonorsRacesLocksAndCommitCancellation()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "target.pdf");
            byte[] bytes = [1, 2, 3, 4];
            var pdf = new RetainedPdf(bytes);
            var fresh = new SaveDestination(target, DestinationPolicy.NewTarget);
            var race = PdfSaveWriter.Save(pdf, fresh, default, new(BeforeCommit: () => File.WriteAllBytes(target, [9])));
            Assert.Equal(SaveStatus.Conflict, race.Status);
            Assert.Equal(new byte[] { 9 }, File.ReadAllBytes(target));
            var replace = new SaveDestination(target, DestinationPolicy.ConfirmedReplacement);
            using (var locked = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { Assert.Equal(SaveStatus.Error, PdfSaveWriter.Save(pdf, replace, default).Status); }
            Assert.Equal(SaveStatus.Committed, PdfSaveWriter.Save(pdf, replace, default).Status);
            Assert.Equal(bytes, File.ReadAllBytes(target));
            using var before = new CancellationTokenSource();
            Assert.Equal(SaveStatus.Cancelled, PdfSaveWriter.Save(pdf, replace, before.Token, new(BeforeCommit: before.Cancel)).Status);
            using var after = new CancellationTokenSource();
            Assert.Equal(SaveStatus.Committed, PdfSaveWriter.Save(pdf, replace, after.Token, new(AfterCommit: after.Cancel)).Status);
            Assert.True(after.IsCancellationRequested);
            Assert.Equal(bytes, File.ReadAllBytes(target));
        }
        finally { foreach (string file in Directory.GetFiles(dir)) { File.Delete(file); } Directory.Delete(dir); }
    }

    [Fact]
    public void LockedStageCleanupCanBeRetried()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            FileStream? locked = null;
            using var cancel = new CancellationTokenSource();
            var result = PdfSaveWriter.Save(new RetainedPdf([1]),
                new SaveDestination(Path.Combine(dir, "target.pdf"), DestinationPolicy.NewTarget), cancel.Token,
                new(BeforeCommit: () =>
                {
                    string stage = Directory.GetFiles(dir, ".pdf-stage-*").Single();
                    locked = new FileStream(stage, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    cancel.Cancel();
                }));
            try
            {
                Assert.Equal(SaveStatus.Cancelled, result.Status);
                Assert.NotNull(result.Cleanup);
                Assert.False(result.Cleanup.TryCleanup());
            }
            finally { locked?.Dispose(); }
            Assert.True(result.Cleanup!.TryCleanup());
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { foreach (string file in Directory.GetFiles(dir)) { File.Delete(file); } Directory.Delete(dir); }
    }
}



