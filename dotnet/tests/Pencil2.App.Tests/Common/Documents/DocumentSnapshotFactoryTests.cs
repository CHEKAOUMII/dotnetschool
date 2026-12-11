using System.Windows.Documents;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Services;
using Pencil2.App.Students;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.App.Tests.Common.Documents;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class DocumentSnapshotFactoryTests
{
    private sealed record StubSnapshot(
        string DocumentSchoolYear,
        bool ShowSeal,
        int RowCount,
        PdfInputSize InputSize,
        DocumentBrandingSnapshot? Branding = null) : IDocumentOutputSnapshot;

    private sealed class CountingIdentityStore : ISchoolIdentityStore
    {
        private readonly Func<CancellationToken, Task<SchoolIdentity>> _get;

        public CountingIdentityStore(Func<CancellationToken, Task<SchoolIdentity>> get) => _get = get;

        public int CallCount { get; private set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            CallCount++;
            return _get(ct);
        }

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class RecordingMessages : IMessageService
    {
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) =>
            Toasts.Add((message, severity));

        public ILoadingHandle Loading(string message) => throw new NotSupportedException();

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void ReportValidation(IEnumerable<FieldValidation> issues)
        {
        }

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised
        {
            add { }
            remove { }
        }

        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported
        {
            add { }
            remove { }
        }
    }

    private sealed class RecordingPrompts : IUserPrompts
    {
        public List<(string Message, bool IsError)> Toasts { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(false);

        public void Toast(string message, bool isError = false) =>
            Toasts.Add((message, isError));
    }

    [Theory]
    [InlineData(DocumentOutputTarget.Print)]
    [InlineData(DocumentOutputTarget.Pdf)]
    public async Task PrepareAsyncReturnsNullAndSkipsIdentityStoreWhenEmpty(DocumentOutputTarget target)
    {
        CountingIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        int emptyCallbacks = 0;

        StubSnapshot? result = await DocumentSnapshotFactory.PrepareAsync(
            target,
            new DocumentSnapshotPreparation<StubSnapshot>
            {
                ResolveSelectionAsync = ct => Task.CompletedTask,
                CaptureSelection = () => new StubSnapshot("2025/2026", ShowSeal: true, RowCount: 0, new PdfInputSize(0, 0)),
                IdentityStore = identityStore,
                AttachBranding = static (snap, branding) => snap with { Branding = branding },
                OnEmpty = () => emptyCallbacks++
            });

        Assert.Null(result);
        Assert.Equal(1, emptyCallbacks);
        Assert.Equal(0, identityStore.CallCount);
    }

    [Theory]
    [InlineData(DocumentOutputTarget.Print)]
    [InlineData(DocumentOutputTarget.Pdf)]
    public async Task PrepareAsyncAllowsEmptySnapshotWhenAllowEmptyIsTrue(DocumentOutputTarget target)
    {
        CountingIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        int emptyCallbacks = 0;

        StubSnapshot? result = await DocumentSnapshotFactory.PrepareAsync(
            target,
            new DocumentSnapshotPreparation<StubSnapshot>
            {
                CaptureSelection = () => new StubSnapshot(
                    "2025/2026",
                    ShowSeal: true,
                    RowCount: 0,
                    new PdfInputSize(0, 0)),
                IdentityStore = identityStore,
                AttachBranding = static (snap, branding) => snap with { Branding = branding },
                AllowEmpty = true,
                OnEmpty = () => emptyCallbacks++,
            });

        Assert.NotNull(result);
        Assert.Equal(0, emptyCallbacks);
        Assert.Equal(1, identityStore.CallCount);
        Assert.NotNull(result.Branding);
        Assert.Equal("2025/2026", result.Branding.DocumentSchoolYear);
    }

    [Fact]
    public async Task PrepareAsyncChecksPdfInputSizeBeforeIdentityStoreWithoutLimitingPrint()
    {
        CountingIdentityStore identityStore = new(_ => Task.FromResult(SchoolIdentity.Defaults));
        StubSnapshot oversizedByItems = new(
            "2025/2026",
            ShowSeal: false,
            RowCount: DocumentOutputService.MaxInputItems + 1,
            new PdfInputSize(DocumentOutputService.MaxInputItems + 1, 100));
        StubSnapshot oversizedByChars = new(
            "2025/2026",
            ShowSeal: false,
            RowCount: 5,
            new PdfInputSize(5, DocumentOutputService.MaxInputCharacters + 1));

        await Assert.ThrowsAsync<DocumentOutputLimitException>(() =>
            DocumentSnapshotFactory.PrepareAsync(
            DocumentOutputTarget.Pdf,
            new DocumentSnapshotPreparation<StubSnapshot>
            {
                ResolveSelectionAsync = null,
                CaptureSelection = () => oversizedByItems,
                IdentityStore = identityStore,
                AttachBranding = static (snap, branding) => snap with { Branding = branding }
            }));
        Assert.Equal(0, identityStore.CallCount);

        await Assert.ThrowsAsync<DocumentOutputLimitException>(() =>
            DocumentSnapshotFactory.PrepareAsync(
            DocumentOutputTarget.Pdf,
            new DocumentSnapshotPreparation<StubSnapshot>
            {
                ResolveSelectionAsync = null,
                CaptureSelection = () => oversizedByChars,
                IdentityStore = identityStore,
                AttachBranding = static (snap, branding) => snap with { Branding = branding }
            }));
        Assert.Equal(0, identityStore.CallCount);

        StubSnapshot? printResult = await DocumentSnapshotFactory.PrepareAsync(
            DocumentOutputTarget.Print,
            new DocumentSnapshotPreparation<StubSnapshot>
            {
                ResolveSelectionAsync = null,
                CaptureSelection = () => oversizedByItems,
                IdentityStore = identityStore,
                AttachBranding = static (snap, branding) => snap with { Branding = branding }
            });

        Assert.NotNull(printResult);
        Assert.NotNull(printResult.Branding);
        Assert.Equal(1, identityStore.CallCount);
    }

    [Fact]
    public async Task PrepareAsyncBuildsBrandingFromFrozenYearAndSeal()
    {
        TaskCompletionSource<SchoolIdentity> pending = new();
        CountingIdentityStore identityStore = new(_ => pending.Task);
        string liveYear = "2024/2025";
        bool liveSeal = true;

        Task<StubSnapshot?> task = DocumentSnapshotFactory.PrepareAsync(
            DocumentOutputTarget.Pdf,
            new DocumentSnapshotPreparation<StubSnapshot>
            {
                ResolveSelectionAsync = null,
                CaptureSelection = () => new StubSnapshot(liveYear, liveSeal, RowCount: 3, new PdfInputSize(3, 120)),
                IdentityStore = identityStore,
                AttachBranding = static (snap, branding) => snap with { Branding = branding }
            });

        Assert.Equal(1, identityStore.CallCount);
        liveYear = "2026/2027";
        liveSeal = false;

        pending.SetResult(SchoolIdentity.Defaults with
        {
            SchoolName = "ثانوية الفارابي",
            SchoolYear = "2026/2027",
        });

        StubSnapshot? result = await task;
        Assert.NotNull(result);
        Assert.Equal("2024/2025", result.DocumentSchoolYear);
        Assert.True(result.ShowSeal);
        Assert.NotNull(result.Branding);
        Assert.Equal("2024/2025", result.Branding.DocumentSchoolYear);
        Assert.True(result.Branding.ShowSeal);
        Assert.Equal("ثانوية الفارابي", result.Branding.SchoolName);
    }

    [Fact]
    public void DocumentPreviewFeedbackNotifyIfClosingEmitsWarningAndInlineStatusOnlyWhenClosing()
    {
        RecordingMessages messages = new();
        RecordingPrompts prompts = new();
        string? inlineStatus = null;

        foreach (PreviewAdmission admission in new[]
                 {
                     PreviewAdmission.Accepted,
                     PreviewAdmission.AlreadyOpen,
                     PreviewAdmission.Cancelled,
                 })
        {
            bool notified = DocumentPreviewFeedback.NotifyIfClosing(
                admission,
                messages,
                message => inlineStatus = message,
                prompts);

            Assert.False(notified);
        }

        Assert.Null(inlineStatus);
        Assert.Empty(messages.Toasts);
        Assert.Empty(prompts.Toasts);

        bool closingNotified = DocumentPreviewFeedback.NotifyIfClosing(
            PreviewAdmission.Closing,
            messages,
            message => inlineStatus = message,
            prompts);

        Assert.True(closingNotified);
        Assert.Equal(DocumentPreviewFeedback.ClosingMessage, inlineStatus);
        Assert.Empty(prompts.Toasts);
        (string Message, MessageSeverity Severity) toast = Assert.Single(messages.Toasts);
        Assert.Equal(DocumentPreviewFeedback.ClosingMessage, toast.Message);
        Assert.Equal(MessageSeverity.Warning, toast.Severity);

        RecordingPrompts fallbackPrompts = new();
        Assert.True(DocumentPreviewFeedback.NotifyIfClosing(
            PreviewAdmission.Closing,
            prompts: fallbackPrompts));
        (string Message, bool IsError) fallbackToast = Assert.Single(fallbackPrompts.Toasts);
        Assert.Equal(DocumentPreviewFeedback.ClosingMessage, fallbackToast.Message);
        Assert.False(fallbackToast.IsError);
    }

    [Fact]
    public async Task FlowDocumentPrintHelperResolveBrandingAsyncReusesExistingSnapshot()
    {
        DocumentBrandingSnapshot existing = DocumentBrandingSnapshot.FromIdentity(
            SchoolIdentity.Defaults with { SchoolName = "سلفية" },
            "2023/2024",
            showSeal: true);
        CountingIdentityStore store = new(_ => Task.FromResult(SchoolIdentity.Defaults with { SchoolName = "جديدة" }));

        DocumentBrandingSnapshot? reused = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            new PdfDocumentMetadata
            {
                Kind = "students",
                Title = "List",
                SchoolYear = "2025/2026",
                Context = "",
                CapturedAt = DateTimeOffset.UnixEpoch,
                SuggestedFileName = "students.pdf",
                Branding = existing,
            },
            store);
        Assert.Same(existing, reused);
        Assert.Equal(0, store.CallCount);

        DocumentBrandingSnapshot? loaded = await FlowDocumentPrintHelper.ResolveBrandingAsync(
            new PdfDocumentMetadata
            {
                Kind = "students",
                Title = "List",
                SchoolYear = "2024/2025",
                Context = "",
                CapturedAt = DateTimeOffset.UnixEpoch,
                SuggestedFileName = "students.pdf",
                ShowSeal = true,
            },
            store);
        Assert.NotNull(loaded);
        Assert.Equal(1, store.CallCount);
        Assert.Equal("جديدة", loaded.SchoolName);
        Assert.Equal("2024/2025", loaded.DocumentSchoolYear);
        Assert.True(loaded.ShowSeal);
    }

    [Fact]
    public void FlowDocumentPrintHelperApplyPrintableAreaAndPrintConfiguresDocumentForBothListServices()
    {
        WpfTestApp.Run(() =>
        {
            DocumentBrandingSnapshot branding = DocumentBrandingSnapshot.FromIdentity(
                SchoolIdentity.Defaults with { SchoolName = "مدرسة التجربة" },
                "2025/2026",
                showSeal: false);
            DateTimeOffset capturedAt = new(2026, 5, 1, 9, 30, 0, TimeSpan.Zero);

            StudentListDocumentSnapshot studentSnapshot = StudentListDocumentSnapshot.Capture(new StudentListDocumentSelection
            {
                Rows = [new StudentDto(1, "M1", "أحمد", null, "2010-01-01", "", "m", "1AS", "1", "", "2025/2026", "active", "new", "C")],
                DocumentSchoolYear = "2025/2026",
                SelectedClass = "1AS",
                SelectedLevel = "1",
                SelectedGender = "m",
                SearchText = string.Empty,
                SortColumn = null,
                SortDescending = false
            },
            capturedAt, false, branding);
            FlowDocument studentDoc = FlowDocumentStudentListPrintService.BuildDocument(studentSnapshot);

            AssertPrintDimensionsRestored(studentDoc, 793.7, 1122.5);

            TeacherListDocumentSnapshot teacherSnapshot = TeacherListDocumentSnapshot.Capture(new TeacherListDocumentSelection
            {
                Rows = [new TeacherListItem(1, "الأستاذ", "P1", "رياضيات", TeacherScopeType.TeachingAssignment, false)],
                DocumentSchoolYear = "2025/2026",
                Cycle = "C",
                SearchText = string.Empty,
                GenderFilter = string.Empty,
                SubjectFilter = string.Empty,
                CadreFilter = string.Empty,
                SourceFilter = string.Empty,
                FunctionFilter = string.Empty,
                SurplusOnly = false,
                ReviewOnly = false
            },
            capturedAt, false, branding);
            FlowDocument teacherDoc = FlowDocumentTeacherListPrintService.BuildDocument(teacherSnapshot);

            AssertPrintDimensionsRestored(teacherDoc, 842.0, 595.0);
        });

        static void AssertPrintDimensionsRestored(FlowDocument document, double width, double height)
        {
            double originalWidth = document.PageWidth;
            double originalHeight = document.PageHeight;
            int printCalls = 0;
            FlowDocumentPrintHelper.ApplyPrintableAreaAndPrint(document, width, height, paginator =>
            {
                printCalls++;
                Assert.Same(((IDocumentPaginatorSource)document).DocumentPaginator, paginator);
                Assert.Equal(width, document.PageWidth);
                Assert.Equal(height, document.PageHeight);
            });

            Assert.Equal(1, printCalls);
            Assert.Equal(originalWidth, document.PageWidth);
            Assert.Equal(originalHeight, document.PageHeight);
        }
    }

    [Fact]
    public void TeacherSnapshotPreservesPrintAndPdfRowParityAndTogglesSealImmutably()
    {
        TeacherListItem item = new(
            Id: 1,
            FullName: "أستاذ 1",
            Ppr: null,
            Subject: null,
            Scope: TeacherScopeType.TeachingAssignment,
            NeedsReview: false,
            Position: "Enseignant en surnombre",
            SurplusFlag: false);
        DocumentBrandingSnapshot brandingOff = DocumentBrandingSnapshot.FromIdentity(
            SchoolIdentity.Defaults with { SealBase64 = "SEAL" },
            "2024/2025",
            showSeal: false);

        TeacherListDocumentSnapshot snapshotOff = TeacherListDocumentSnapshot.Capture(new TeacherListDocumentSelection
        {
            Rows = [item],
            DocumentSchoolYear = "2024/2025",
            Cycle = "C",
            SearchText = string.Empty,
            GenderFilter = string.Empty,
            SubjectFilter = string.Empty,
            CadreFilter = string.Empty,
            SourceFilter = string.Empty,
            FunctionFilter = string.Empty,
            SurplusOnly = false,
            ReviewOnly = false
        },
            new DateTimeOffset(2026, 5, 2, 10, 0, 0, TimeSpan.Zero), false, brandingOff);

        TeacherPrintRow printRow = Assert.Single(snapshotOff.PrintRows);
        Assert.Null(printRow.Subject);
        Assert.False(printRow.IsSurplus);

        TeacherPdfRow pdfRow = Assert.Single(snapshotOff.PdfRows);
        Assert.Equal("غير محدد", pdfRow.Subject);
        Assert.Equal("—", pdfRow.Ppr);
        Assert.True(pdfRow.IsSurplus);

        var documentOn = Assert.IsType<TeacherListPdfDocument>(snapshotOff.ToPdfDocument().WithSeal(true));
        Assert.False(snapshotOff.ShowSeal);
        Assert.False(snapshotOff.Branding!.ShowSeal);
        Assert.True(documentOn.Metadata.ShowSeal);
        Assert.True(documentOn.Metadata.Branding!.ShowSeal);
    }
}
