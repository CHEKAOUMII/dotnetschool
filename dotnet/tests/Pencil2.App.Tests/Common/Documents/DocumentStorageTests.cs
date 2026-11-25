using System.IO;
using System.Windows;
using System.Windows.Controls;
using Pencil2.App.Common.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Domain.Common;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Common.Documents;

[Collection(WpfUiCollectionDefinition.Name)]
public class DocumentStorageTests
{
    [Fact]
    public async Task DestinationPreparationRefusesNewPdfPreviewAdmission()
    {
        using var output = new DocumentOutputService(new SessionContext(), new PreparingDestination());
        var metadata = new PdfDocumentMetadata
        {
            Kind = "test",
            Title = "Report",
            SchoolYear = "2025/2026",
            Context = "Report",
            CapturedAt = DateTimeOffset.UnixEpoch,
            SuggestedFileName = "report.pdf",
        };
        var request = new PdfPreviewRequest(metadata, Document.Create(_ => { }), new PdfInputSize());

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => output.TryOpenPreviewAsync(request));

        Assert.Equal(AcademicWriteGuardErrorCodes.DestinationSwitching, denied.Code);
        Assert.Null(output.ActivePreview);
    }

    private sealed class PreparingDestination : ISessionSwitchGate
    {
        public bool IsPreparing => true;
    }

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

    [Fact]
    public void SaveFailureClassificationDistinguishesFileInUseDiskFullAndAccessDeniedWithErrorId()
    {
        Assert.Equal(
            SaveFailure.FileInUse,
            PdfSaveWriter.ClassifyFailure(new IOException("sharing", unchecked((int)0x80070020))));
        Assert.Equal(
            SaveFailure.FileInUse,
            PdfSaveWriter.ClassifyFailure(new IOException("lock", unchecked((int)0x80070021))));
        Assert.Equal(
            SaveFailure.DiskFull,
            PdfSaveWriter.ClassifyFailure(new IOException("disk full", unchecked((int)0x80070070))));
        Assert.Equal(
            SaveFailure.DiskFull,
            PdfSaveWriter.ClassifyFailure(new IOException("handle disk full", unchecked((int)0x80070027))));
        Assert.Equal(
            SaveFailure.FileAccessDenied,
            PdfSaveWriter.ClassifyFailure(new UnauthorizedAccessException("denied")));
        Assert.Equal(
            SaveFailure.Storage,
            PdfSaveWriter.ClassifyFailure(new IOException("generic", unchecked((int)0x80070015))));

        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string target = Path.Combine(dir, "locked.pdf");
            File.WriteAllBytes(target, [9]);
            using var locked = new FileStream(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            SaveResult result = PdfSaveWriter.Save(
                new RetainedPdf([1, 2, 3]),
                new SaveDestination(target, DestinationPolicy.ConfirmedReplacement),
                default);
            Assert.Equal(SaveStatus.Error, result.Status);
            Assert.Equal(SaveFailure.FileInUse, result.Failure);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorId));
        }
        finally
        {
            foreach (string file in Directory.GetFiles(dir))
            {
                File.Delete(file);
            }

            Directory.Delete(dir);
        }
    }

    [Fact]
    public void PdfPreviewShowFailureDistinguishesLimitAndProfileErrorsAndCloseReleases()
    {
        WpfTestApp.Run(() =>
        {
            var metadata = new PdfDocumentMetadata
            {
                Kind = "test",
                Title = "وثيقة",
                SchoolYear = "2025/2026",
                Context = "سياق",
                CapturedAt = DateTimeOffset.UnixEpoch,
                SuggestedFileName = "doc.pdf",
            };
            var window = new Window { ShowInTaskbar = false };
            try
            {
                bool released = false;
                using var view = new PdfPreviewView(
                    new PdfPreviewRequest(metadata, Document.Create(_ => { }), new PdfInputSize()),
                    window,
                    _ => { });
                view.Released += () => released = true;
                var status = Assert.IsType<TextBlock>(view.FindName("StatusText"));

                // 1. DocumentOutputLimitException renders expected Arabic limit message without fake reference ID
                view.ShowFailure("generation", new DocumentOutputLimitException());
                Assert.False(string.IsNullOrWhiteSpace(status.Text));
                Assert.DoesNotContain("PDF output exceeded", status.Text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("تعذر تجهيز المعاينة", status.Text, StringComparison.Ordinal);
                Assert.DoesNotContain("رقم المرجع", status.Text, StringComparison.Ordinal);

                // 2. Profile IO/Access failure does NOT blame WebView2 Runtime installation and includes Reference ID
                view.ShowFailure("profile", new UnauthorizedAccessException("denied"));
                Assert.DoesNotContain("WebView2 Runtime", status.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("رقم المرجع", status.Text, StringComparison.Ordinal);

                // 3. Close always fires Released once
                view.RequestCloseAsync().GetAwaiter().GetResult();
                Assert.True(released);
            }
            finally
            {
                window.Close();
            }
        });
    }
}



