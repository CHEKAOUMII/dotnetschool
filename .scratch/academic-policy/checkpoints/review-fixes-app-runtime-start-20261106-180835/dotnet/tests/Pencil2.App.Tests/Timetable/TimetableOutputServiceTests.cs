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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task DeclinedConfirmationOrCancelledPickerRetainsDraft(bool confirm, bool cancelPicker)
    {
        string path = NewPath();
        var workspace = CreateWorkspace();
        var service = CreateService(confirm, cancelPicker ? null : path);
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
            Assert.True(await CreateService(true, path).ExportTeachersXmlAsync(workspace));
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
    public async Task JsonExportIncludesContextAndPendingChangesAndRetainsDraft()
    {
        string path = NewPath();
        try
        {
            var workspace = CreateWorkspace();
            Assert.True(await CreateService(true, path).ExportChangesAsync(workspace, TimetableChangeReportFormat.Json));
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
    public async Task MissingDirectoryWriteFailureIsVisibleAndRetainsDraft()
    {
        string path = Path.Combine(NewPath(), "output.xml");
        var workspace = CreateWorkspace();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => CreateService(true, path).ExportTeachersXmlAsync(workspace));
        AssertDraft(workspace);
    }

    private static string NewPath() => Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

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

    private static TimetableOutputService CreateService(bool confirm, string? path) =>
        new(new Printer(), new Messages(confirm), new Actor(), new Picker(path));

    private sealed class Picker(string? path) : ITimetableSaveFilePicker
    {
        public string? ChooseFile(string fileName, string filter) => path;
    }

    private sealed class Actor : IActorProvider
    {
        public ActorContext Current => new(1, Cycle, new HashSet<string>(), "actor");
    }

    private sealed class Printer : ITimetablePrintService
    {
        public Task<bool> PrintAsync(TimetablePrintRequest request, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected print");
    }

    private sealed class Messages(bool confirm) : IMessageService
    {
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) => Task.FromResult(new ConfirmResult(confirm, null, !confirm));
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) => throw new InvalidOperationException();
        public ILoadingHandle Loading(string message) => throw new InvalidOperationException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new InvalidOperationException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) => throw new InvalidOperationException();
    }
}

