using System.Collections.Immutable;
using System.Text;
using System.Windows.Documents;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Orientation;
using Pencil2.App.Orientation.Documents;
using Pencil2.App.Orientation.Views;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Profile;
using Pencil2.Application.SettingsMin;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Profile;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Orientation;

public sealed class OrientationViewModelTests
{
    private const string Year = "2026/2027";
    private const string CurrentSchool = "إعدادية ابن خلدون";
    private static readonly DateTimeOffset Year2026Date = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FiltersAndEditorWorkflowUpdateKpisAndProtectionState()
    {
        var clock = new FixedClock(Year2026Date);
        var repo = new FakeOrientationRepo();
        var actor = new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }, "principal");
        var actorProvider = new StubActorProvider(actor);
        var service = new OrientationService(
            repo,
            actorProvider,
            new AcademicWriteGuard(actorProvider, new ClosedYearSnapshot(), clock),
            clock: clock);

        var vm = new OrientationViewModel(
            service,
            new FakeExcelExporter(),
            new FakeDocOutput(),
            new FakePrintService(),
            new FakeIdentityStore(),
            actorProvider,
            new StubSchoolYearProvider(Year),
            new StubPrompts(),
            new RecordingErrorSink(),
            clock);

        await vm.ActivateAsync();

        Assert.Equal(2, vm.TotalStudents);
        Assert.Equal(1, vm.NoRequestCount);
        Assert.Equal(1, vm.ApprovedCount);
        Assert.Equal(1, vm.TransferredCount);
        Assert.True(vm.CanEditChoices);
        Assert.True(vm.CanApproveDecision);

        // Filter by TransferredOnly -> KPIs reflect filtered scope!
        vm.TransferredOnly = true;
        Assert.Single(vm.Rows);
        Assert.Equal("S1", vm.Rows[0].StudentCode);
        Assert.Equal(1, vm.TotalStudents);
        Assert.Equal(0, vm.NoRequestCount);

        vm.ClearFiltersCommand.Execute(null);
        Assert.Equal(2, vm.TotalStudents);

        // Stream filter options show localized labels ("LabelAr (Code)").
        Assert.Contains(vm.StreamFilterOptions, o => o.Value == "TCS" && o.Label.Contains("الجذع المشترك العلمي"));

        // Open editor for S1 (Approved) -> both choices and final decision locked until Reopen!
        vm.OpenEditorCommand.Execute(vm.Rows.First(r => r.StudentCode == "S1"));
        Assert.True(vm.IsEditorOpen);
        Assert.True(vm.IsSelectedApproved);
        Assert.False(vm.IsChoicesEditorEditable);
        Assert.False(vm.IsDecisionEditorEditable);
        Assert.False(vm.SaveChoicesCommand.CanExecute(null));
        Assert.False(vm.ApproveDecisionCommand.CanExecute(null));
        Assert.True(vm.ReopenDecisionCommand.CanExecute(null));
    }

    [Fact]
    public async Task EmptyActiveYearResetsKpisAndStatsCollections()
    {
        var clock = new FixedClock(Year2026Date);
        var repo = new FakeOrientationRepo();
        var actor = new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }, "principal");
        var actorProvider = new StubActorProvider(actor);
        var service = new OrientationService(
            repo,
            actorProvider,
            new AcademicWriteGuard(actorProvider, new ClosedYearSnapshot(), clock),
            clock: clock);
        var yearProvider = new MutableSchoolYearProvider(Year);

        var vm = new OrientationViewModel(
            service,
            new FakeExcelExporter(),
            new FakeDocOutput(),
            new FakePrintService(),
            new FakeIdentityStore(),
            actorProvider,
            yearProvider,
            new StubPrompts(),
            new RecordingErrorSink(),
            clock);

        await vm.ActivateAsync();
        Assert.Equal(2, vm.TotalStudents);
        Assert.NotEmpty(vm.StreamStats);
        Assert.NotEmpty(vm.InstitutionStats);

        yearProvider.ActiveYear = null;
        await vm.ActivateAsync();
        Assert.Equal(0, vm.TotalStudents);
        Assert.Equal(0, vm.ApprovedCount);
        Assert.Empty(vm.StreamStats);
        Assert.Empty(vm.InstitutionStats);
    }

    [Fact]
    public async Task ClosedYearDisablesChoicesAndApproval()
    {
        var clock = new FixedClock(Year2026Date);
        var repo = new FakeOrientationRepo();
        var actor = new ActorContext(1, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur }, "principal");
        var actorProvider = new StubActorProvider(actor);
        var service = new OrientationService(
            repo,
            actorProvider,
            new AcademicWriteGuard(actorProvider, new ClosedYearSnapshot(Year), clock),
            clock: clock);

        var vm = new OrientationViewModel(
            service,
            new FakeExcelExporter(),
            new FakeDocOutput(),
            new FakePrintService(),
            new FakeIdentityStore(),
            actorProvider,
            new StubSchoolYearProvider(Year),
            new StubPrompts(),
            new RecordingErrorSink(),
            clock);

        await vm.ActivateAsync();

        Assert.False(vm.CanEditChoices);
        Assert.False(vm.CanApproveDecision);
        Assert.True(vm.IsReadOnlyMode);
    }

    [Fact]
    public void OrientationViewRendersAndPdfAndFlowDocumentBuildSuccessfully()
    {
        WpfTestApp.Run(() =>
        {
            var view = new OrientationView();
            Assert.NotNull(view);

            PdfFontRegistry.EnsureRegistered();
            var rows = new List<OrientationCaseDto>
            {
                new(
                    1, "D123456", "تلميذ نموذجي", "M", "3APIC-1", "3APIC", CurrentSchool,
                    1, Year, CycleCodes.Collegial, "3APIC",
                    [new OrientationChoiceEntry(1, "TCS", "ثانوية الفارابي")],
                    "TCS", "ثانوية الفارابي", null, null, null, null,
                    "TCS", "ثانوية الفارابي", OrientationDecisionStatus.Approved, null,
                    false, true, 15.0, 1, null, 1, "المدير",
                    new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc),
                    new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc)),
            };
            var summary = OrientationService.ComputeSummary(rows, CurrentSchool);
            var snapshot = OrientationDocumentSnapshot.Capture(
                Year,
                CycleCodes.Collegial,
                "الثانوي الإعدادي",
                CurrentSchool,
                OrientationExportGroupMode.FilteredList,
                "جميع التلاميذ",
                rows,
                summary,
                new Dictionary<string, string> { ["TCS"] = "الجذع المشترك العلمي" },
                DateTimeOffset.UtcNow,
                showSeal: true);

            var pdfDoc = new OrientationPdfDocument(snapshot);
            byte[] pdf = pdfDoc.GeneratePdf();
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdf, 0, 5));

            FlowDocument flow = FlowDocumentOrientationPrintService.BuildDocument(snapshot);
            DocumentPaginator paginator = ((IDocumentPaginatorSource)flow).DocumentPaginator;
            paginator.ComputePageCount();
            Assert.True(paginator.PageCount >= 1);
        });
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current => actor;
    }

    private sealed class StubSchoolYearProvider(string year) : ISchoolYearProvider
    {
        private string _active = year;
        public event Action<string>? ActiveYearChanged;
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>([_active]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(_active);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            _active = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class MutableSchoolYearProvider(string? year) : ISchoolYearProvider
    {
        public string? ActiveYear { get; set; } = year;
        public event Action<string>? ActiveYearChanged;
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(ActiveYear is null ? [] : [ActiveYear]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult(ActiveYear);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYear = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class ClosedYearSnapshot(params string[] closed) : ISchoolYearCalendarSnapshot
    {
        private readonly HashSet<string> _closed = new(closed, StringComparer.Ordinal);
        public bool IsClosed(string schoolYear) => _closed.Contains(schoolYear);
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class FakeExcelExporter : IOrientationExcelExporter
    {
        public Task ExportAsync(OrientationExportRequest request, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeDocOutput : IDocumentOutputService
    {
        public Task<PreviewAdmission> TryOpenPreviewAsync(PdfPreviewRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(PreviewAdmission.Accepted);
        public Task CloseAsync() => Task.CompletedTask;
    }

    private sealed class FakePrintService : IOrientationPrintService
    {
        public Task PrintAsync(OrientationDocumentSnapshot snapshot, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeIdentityStore : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(SchoolIdentity.Defaults with { SchoolName = CurrentSchool });

        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeOrientationRepo : IOrientationRepository
    {
        public IReadOnlyList<OrientationRecord> List(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public Task<OrientationImportResult> BulkUpsertAsync(string schoolYear, string cycleCode, IReadOnlyList<OrientationRecord> records, CancellationToken ct = default) =>
            Task.FromResult(new OrientationImportResult(true, null, 0, 0, 0, 0, []));
        public Task<int> ClearYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<bool> DeleteAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(false);

        public Task<OrientationRepositorySnapshot> LoadWorkspaceAsync(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            var c1 = new OrientationCaseDto(
                1, "S1", "تلميذ معتمد", "M", "3APIC-1", "3APIC", CurrentSchool,
                1, schoolYear, cycleCode, "3APIC",
                [new OrientationChoiceEntry(1, "TCS", "ثانوية خارجية")],
                "TCS", "ثانوية خارجية", null, null, null, null,
                "TCS", "ثانوية خارجية", OrientationDecisionStatus.Approved, null,
                false, true, 15.2, 1, null, 1, "المدير",
                new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc),
                new DateTime(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc));

            var c2 = new OrientationCaseDto(
                2, "S2", "تلميذ بلا طلب", "F", "3APIC-1", "3APIC", CurrentSchool,
                null, schoolYear, cycleCode, "3APIC",
                [], null, null, null, null, null, null,
                null, null, OrientationDecisionStatus.NoRequest, null,
                false, false, null, null, null, null, null, null, null);

            var index = new Dictionary<string, OrientationStudentIndexEntry>(StringComparer.OrdinalIgnoreCase)
            {
                ["S1"] = new(1, "S1", "تلميذ معتمد", "3APIC-1", "3APIC", cycleCode),
                ["S2"] = new(2, "S2", "تلميذ بلا طلب", "3APIC-1", "3APIC", cycleCode),
            };

            return Task.FromResult(new OrientationRepositorySnapshot(
                schoolYear,
                cycleCode,
                CurrentSchool,
                [c1, c2],
                [new OrientationStreamOption("TCS", "الجذع المشترك العلمي", CycleCodes.Qualifiant)],
                ["3APIC-1"],
                [CurrentSchool, "ثانوية خارجية"],
                index));
        }
    }
}
