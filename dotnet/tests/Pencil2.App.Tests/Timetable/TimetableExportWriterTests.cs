using Pencil2.App.Timetable.Output;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableExportWriterTests
{
    [Theory]
    [InlineData(false, "teachers-timetable.xml", new byte[] { 0xEF, 0xBB, 0xBF, 1, 2, 3 })]
    [InlineData(true, "timetable-changes.json", new byte[] { 0xEF, 0xBB, 0xBF, 4, 5, 6 })]
    public async Task WriteAsyncWritesExactBytesAndLeavesNoStage(bool destinationExists, string fileName, byte[] bytes)
    {
        string dir = NewDirectory();
        try
        {
            string path = Path.Combine(dir, fileName);
            if (destinationExists)
            {
                File.WriteAllBytes(path, [9, 9, 9, 9]);
            }

            await TimetableExportWriter.WriteAsync(path, bytes, default);

            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
        }
        finally { DeleteDirectory(dir); }
    }

    [Fact]
    public async Task LockedDestinationSurvivesCommitFailureAndStageIsRemoved()
    {
        string dir = NewDirectory();
        try
        {
            string path = Path.Combine(dir, "timetable-changes.csv");
            byte[] original = [1, 2, 3, 4];
            File.WriteAllBytes(path, original);

            FileStream? locked = null;
            try
            {
                locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                await Assert.ThrowsAnyAsync<IOException>(() =>
                    TimetableExportWriter.WriteAsync(path, [5, 6, 7, 8], default));
            }
            finally { locked?.Dispose(); }

            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
        }
        finally { DeleteDirectory(dir); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationBeforeCommitPreservesDestinationAndRemovesStage(bool destinationExists)
    {
        string dir = NewDirectory();
        try
        {
            string path = Path.Combine(dir, "teachers-timetable.xml");
            byte[] original = [7, 7, 7];
            if (destinationExists)
            {
                File.WriteAllBytes(path, original);
            }
            using var cancellation = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                TimetableExportWriter.WriteAsync(path, [8, 8, 8], cancellation.Token,
                    new(BeforeCommit: cancellation.Cancel)));

            Assert.True(cancellation.IsCancellationRequested);
            if (destinationExists)
            {
                Assert.Equal(original, File.ReadAllBytes(path));
                Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
            }
            else
            {
                Assert.False(File.Exists(path));
                Assert.Empty(Directory.GetFiles(dir));
            }
        }
        finally { DeleteDirectory(dir); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAfterCommitDoesNotUndoOrReportFailure(bool destinationExists)
    {
        string dir = NewDirectory();
        try
        {
            string path = Path.Combine(dir, "teachers-timetable.xml");
            if (destinationExists)
            {
                File.WriteAllBytes(path, [1, 1, 1]);
            }
            byte[] bytes = [2, 2, 2];
            using var cancellation = new CancellationTokenSource();

            await TimetableExportWriter.WriteAsync(path, bytes, cancellation.Token,
                new(AfterCommit: cancellation.Cancel));

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
        }
        finally { DeleteDirectory(dir); }
    }

    [Fact]
    public async Task RacedInDestinationIsNotSilentlyOverwritten()
    {
        string dir = NewDirectory();
        try
        {
            string path = Path.Combine(dir, "timetable-changes.json");
            byte[] raced = [9, 9, 9];

            await Assert.ThrowsAnyAsync<IOException>(() =>
                TimetableExportWriter.WriteAsync(path, [1, 2, 3], default,
                    new(BeforeCommit: () => File.WriteAllBytes(path, raced))));

            Assert.Equal(raced, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
        }
        finally { DeleteDirectory(dir); }
    }

    [Fact]
    public async Task LockedStageCleanupFailurePreservesOriginalExceptionAndDestination()
    {
        string dir = NewDirectory();
        try
        {
            string path = Path.Combine(dir, "teachers-timetable.xml");
            byte[] original = [1, 2, 3];
            File.WriteAllBytes(path, original);
            using var cancellation = new CancellationTokenSource();
            FileStream? lockedStage = null;

            try
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    TimetableExportWriter.WriteAsync(path, [4, 5, 6], cancellation.Token,
                        new(BeforeCommit: () =>
                        {
                            string stage = Directory.GetFiles(dir, ".timetable-export-stage-*").Single();
                            lockedStage = new FileStream(stage, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                            cancellation.Cancel();
                        })));
            }
            finally { lockedStage?.Dispose(); }

            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { DeleteDirectory(dir); }
    }

    private static string NewDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void DeleteDirectory(string dir)
    {
        foreach (string file in Directory.GetFiles(dir))
        {
            File.Delete(file);
        }
        Directory.Delete(dir);
    }
}
