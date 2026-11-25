using System.Text.Json;
using System.Xml.Linq;
using Pencil2.App.Services;
using Pencil2.App.Timetable.Output;
using Pencil2.Application.Auth;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.App.Tests.Timetable;

public sealed class TimetableOutputServiceTests
{
    private const string Year = "2025/2026";
    private const string Cycle = CycleCodes.Qualifiant;
    private const string Subject = "الرياضيات & <علوم>";

    [Fact]
    public async Task CancelledPickerRetainsDraftWithoutModalConfirmation()
    {
        string path = NewPath();
        var workspace = CreateWorkspace();
        var service = CreateService(null);
        Assert.False(await service.ExportTeachersXmlAsync(workspace));
        Assert.False(File.Exists(path));
        AssertDraft(workspace);
    }

    [Fact]
    public async Task ConfirmedXmlExportWritesEscapedArabicAndRetainsDraft()
    {
        string path = NewPath();
        try
        {
            var workspace = CreateWorkspace();
            Assert.True(await CreateService(path).ExportTeachersXmlAsync(workspace));
            byte[] bytes = await File.ReadAllBytesAsync(path);
            using var stream = new MemoryStream(bytes);
            var xml = XDocument.Load(stream);
            Assert.Equal("true", (string?)xml.Root?.Attribute("hasUnsavedChanges"));
            Assert.Equal(Subject, (string?)Assert.Single(xml.Descendants("Subject")).Attribute("name"));
            AssertDraft(workspace);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task ConfirmedXmlExportReplacesExistingFileWithExactBytesAndRetainsDraft()
    {
        string path = NewPath();
        try
        {
            await File.WriteAllBytesAsync(path, [9, 9, 9]);
            var workspace = CreateWorkspace();
            byte[] expected = TimetableXmlExporter.ExportBytes(workspace.DraftDocument.Clone(), true);

            Assert.True(await CreateService(path).ExportTeachersXmlAsync(workspace));

            Assert.Equal(expected, await File.ReadAllBytesAsync(path));
            AssertDraft(workspace);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task LockedExistingDestinationFailsWithoutDamagingFileOrDraft()
    {
        string dir = NewDirectory();
        string path = Path.Combine(dir, "teachers-timetable.xml");
        try
        {
            byte[] original = [4, 5, 6];
            await File.WriteAllBytesAsync(path, original);
            var workspace = CreateWorkspace();

            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Assert.ThrowsAnyAsync<IOException>(() => CreateService(path).ExportTeachersXmlAsync(workspace));
            }

            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
            AssertDraft(workspace);
        }
        finally { DeleteDirectory(dir); }
    }

    [Fact]
    public async Task PickerCancellationAfterSelectionPreservesExistingDestinationAndRemovesStage()
    {
        string dir = NewDirectory();
        string path = Path.Combine(dir, "teachers-timetable.xml");
        try
        {
            byte[] original = [7, 8, 9];
            await File.WriteAllBytesAsync(path, original);
            var workspace = CreateWorkspace();
            using var cancellation = new CancellationTokenSource();
            var service = new TimetableOutputService(new Printer(), new Actor(),
                new CancellingPicker(path, cancellation));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                service.ExportTeachersXmlAsync(workspace, cancellation.Token));

            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(original, await File.ReadAllBytesAsync(path));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(dir)));
            AssertDraft(workspace);
        }
        finally { DeleteDirectory(dir); }
    }

    [Fact]
    public async Task JsonExportIncludesContextAndPendingChangesAndRetainsDraft()
    {
        string path = NewPath();
        try
        {
            var workspace = CreateWorkspace();
            Assert.True(await CreateService(path).ExportChangesAsync(workspace, TimetableChangeReportFormat.Json));
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
            var metadata = json.RootElement.GetProperty("metadata");
            Assert.Equal(Year, metadata.GetProperty("schoolYear").GetString());
            Assert.Equal(Cycle, metadata.GetProperty("cycleCode").GetString());
            Assert.Equal("actor", metadata.GetProperty("actor").GetString());
            Assert.True(metadata.GetProperty("hasUnsavedChanges").GetBoolean());
            Assert.Equal("lesson-1", json.RootElement.GetProperty("pendingOperations")[0].GetProperty("affectedActivityIds")[0].GetString());
            AssertDraft(workspace);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CsvExportWritesExactReportBytesAndRetainsDraft()
    {
        string path = NewPath();
        try
        {
            var workspace = CreateWorkspace();
            byte[] expected = TimetableCsvChangeReportExporter.ExportBytes(
                workspace.GetChangeReport().ToArray(), workspace.DraftDocument.Clone(),
                new TimetableCsvExportOptions(UseArabicHeaders: true, SchoolYear: workspace.SchoolYear,
                    CycleCode: workspace.CycleCode, Actor: "actor"));

            Assert.True(await CreateService(path).ExportChangesAsync(workspace, TimetableChangeReportFormat.Csv));

            Assert.Equal(expected, await File.ReadAllBytesAsync(path));
            AssertDraft(workspace);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task MissingDirectoryWriteFailureIsVisibleAndRetainsDraft()
    {
        string path = Path.Combine(NewPath(), "output.xml");
        var workspace = CreateWorkspace();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => CreateService(path).ExportTeachersXmlAsync(workspace));
        AssertDraft(workspace);
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

    private static string NewDirectory()
    {
        string dir = NewPath();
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

    private static TimetableWorkspace CreateWorkspace()
    {
        var workspace = new TimetableWorkspace(new TimetableValidator(), Year, Cycle);
        workspace.Initialize(new TimetableDocument { Version = TimetableDocument.CurrentVersion }, 1, "generation");
        var lesson = new TimetableActivity("lesson-1", "teacher-1", new SubjectIdentity("MATH", Subject), "2BAC-1", RoomIdentity.Create("R1"), TimetableSpan.Create("الاثنين", DayPeriod.Morning, "H1", 1));
        Assert.True(workspace.ApplyChangeSet(TimetableChangeSet.AddLesson(lesson)).Success);
        return workspace;
    }

    private static void AssertDraft(TimetableWorkspace workspace)
    {
        Assert.True(workspace.IsDirty);
        Assert.True(workspace.CanUndo);
        Assert.Equal("lesson-1", Assert.Single(workspace.DraftDocument.Activities).Id);
        Assert.Single(workspace.PendingOperations);
    }

    private static TimetableOutputService CreateService(string? path) =>
        new(new Printer(), new Actor(), new Picker(path));

    private sealed class Picker(string? path) : ITimetableSaveFilePicker
    {
        public string? ChooseFile(string fileName, string filter) => path;
    }

    private sealed class CancellingPicker(string path, CancellationTokenSource cancellation) : ITimetableSaveFilePicker
    {
        public string? ChooseFile(string fileName, string filter)
        {
            cancellation.Cancel();
            return path;
        }
    }

    private sealed class Actor : IActorProvider
    {
        public ActorContext Current => new(1, Cycle, new HashSet<string>(), "actor");
    }

    private sealed class Printer : ITimetablePrintService
    {
        public Task<bool> PrintAsync(TimetablePdfSnapshot snapshot, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected print");
        public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected print");
    }
}

