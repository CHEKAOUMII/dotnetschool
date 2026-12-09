using System.IO;
using System.Windows.Documents;
using Pencil2.App.Common.Documents;
using Pencil2.App.Students.Documents;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentAccessOutputAuditTests
{
    private const string SecretCode = "T000000001";
    private const string SecretName = "تلميذ تجريبي";
    private const string SecretPassword = "Secret-9";

    [Fact]
    public async Task PreviewCancelAndFailedWriteRecordNothing()
    {
        var audit = new RecordingAudit();
        var preview = new PreviewSink();
        StudentAccessOutput output = Output(audit, preview, enqueuePrint: (_, _) => false);
        StudentAccessReport report = Report();

        PreviewAdmission admission = await output.PreviewAsync(report, CancellationToken.None);
        bool cancelled = await WpfTestApp.Run(() => output.PrintAsync(report, CancellationToken.None));
        var broken = new ThrowingStream();
        await Assert.ThrowsAsync<IOException>(() =>
            output.CompleteExportAsync(report, StudentAccessExportFormat.Text, broken, CancellationToken.None));

        Assert.Equal(PreviewAdmission.Accepted, admission);
        Assert.Equal(1, preview.Calls);
        Assert.False(cancelled);
        Assert.Empty(audit.Events);
    }

    [Fact]
    public async Task AcceptedPrintAndCompletedExportRecordOneEventPerKnownScope()
    {
        var audit = new RecordingAudit();
        StudentAccessOutput output = Output(audit, new PreviewSink(), enqueuePrint: (_, _) => true);
        StudentAccessReport report = Report();

        bool printed = await WpfTestApp.Run(() => output.PrintAsync(report, CancellationToken.None));
        using var destination = new MemoryStream();
        bool exported = await output.CompleteExportAsync(
            report, StudentAccessExportFormat.Excel, destination, CancellationToken.None);

        Assert.True(printed);
        Assert.True(exported);
        Assert.True(destination.Length > 0);
        Assert.Equal(4, audit.Events.Count);
        Assert.Equal(2, audit.Events.Count(evt => evt.Format == StudentAccessOutputEvent.PrintFormat));
        Assert.Equal(2, audit.Events.Count(evt => evt.Format == StudentAccessOutputEvent.ExcelFormat));
        Assert.All(audit.Events, evt =>
        {
            string json = evt.ToAuditJson();
            Assert.DoesNotContain(SecretCode, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretName, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretPassword, json, StringComparison.Ordinal);
            Assert.DoesNotContain("codes.xlsx", json, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(7, evt.ActorUserId);
        });
    }

    [Fact]
    public async Task APrintQueueFailureRecordsNothing()
    {
        var audit = new RecordingAudit();
        StudentAccessOutput output = Output(
            audit,
            new PreviewSink(),
            enqueuePrint: (_, _) => throw new InvalidOperationException("queue rejected"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            WpfTestApp.Run(() => output.PrintAsync(Report(), CancellationToken.None)));

        Assert.Empty(audit.Events);
    }

    private static StudentAccessOutput Output(
        RecordingAudit audit,
        PreviewSink preview,
        Func<FlowDocument, string, bool>? enqueuePrint) =>
        new(preview, new IdentityStore(), audit, new FixedActor(), new FixedClock(), enqueuePrint);

    private static StudentAccessReport Report()
    {
        NumberedEntry[] rows =
        [
            new(1, new StudentAccessEntry(
                new StudentAccessScope("2026/2027", "الأولى إعدادي", "1APIC-1"),
                SecretCode, SecretName, "01/01/2013", "ذكر", "user", SecretPassword)),
            new(2, new StudentAccessEntry(
                new StudentAccessScope("2025/2026", "الأولى ابتدائي", "1AP-1"),
                "T000000002", "تلميذة تجريبية", "01/01/2014", "أنثى", "user2", "")),
        ];
        return new StudentAccessReport(rows, cards: false, includePasswords: false, printDate: false, pageNumbers: false);
    }

    private sealed class RecordingAudit : IStudentAccessOutputAudit
    {
        public List<StudentAccessOutputEvent> Events { get; } = [];

        public Task RecordAcceptedAsync(
            IReadOnlyList<StudentAccessOutputEvent> events, CancellationToken ct = default)
        {
            Events.AddRange(events);
            return Task.CompletedTask;
        }
    }

    private sealed class PreviewSink : IDocumentOutputService
    {
        public int Calls { get; private set; }

        public Task<PreviewAdmission> TryOpenPreviewAsync(
            PdfPreviewRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(PreviewAdmission.Accepted);
        }

        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class IdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(SchoolIdentity.Defaults);

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FixedActor : IActorProvider
    {
        public ActorContext Current { get; } = new(7, "secondary_collegial", new HashSet<string>());
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);
    }

    private sealed class ThrowingStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("disk");
    }
}
