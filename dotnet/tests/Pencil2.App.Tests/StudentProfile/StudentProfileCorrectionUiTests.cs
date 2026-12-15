using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
using Pencil2.App.StudentProfile.Tabs;
using Pencil2.App.StudentProfile.Views;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Profile;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class StudentProfileCorrectionUiTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "qualifiant";

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession, ICorrectionSessionEvents
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Directeur });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
        public event Action? ContextChanged;

        public void ChangeActor(ActorContext actor)
        {
            Current = actor;
            ContextChanged?.Invoke();
        }

        public void ChangeStamp(CorrectionSessionStamp stamp)
        {
            CorrectionStamp = stamp;
            ContextChanged?.Invoke();
        }
    }

    private sealed class MockStore : IProfileRepository, IProfileCorrectionStore
    {
        public Dictionary<string, string> TabData { get; } = new(StringComparer.Ordinal)
        {
            ["economic"] = "{\"family_size\":4,\"eco_status\":\"avg\"}",
            ["social"] = "{\"family_status\":\"complete\",\"housing\":\"good\"}",
            ["health"] = "{\"health_gen\":\"good\",\"mood\":3}",
            ["followup"] = "{\"guardian_name\":\"Ahmed\",\"calls_count\":2}",
            ["guidance"] = "{\"current_stream\":\"tc_sci\",\"lit_arabic\":14.5}",
        };

        public List<ProfileCorrectionRequest> Corrections { get; } = [];

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            var rows = TabData.Select(pair => new ProfileTabRow(
                pair.Key, pair.Value, "seed_user", new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc))).ToList();
            return Task.FromResult<IReadOnlyList<ProfileTabRow>>(rows);
        }

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
        {
            throw new InvalidOperationException("Ordinary saves are forbidden during historical correction tests.");
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore,
            string? riskLevel, string? updatedBy, CancellationToken ct = default)
        {
            throw new InvalidOperationException("Risk snapshot writes are forbidden in single-tab correction.");
        }

        public Task<ProfileCorrectionSnapshot?> ReadSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey, CancellationToken ct = default)
        {
            string json = TabData.GetValueOrDefault(tabKey, "{}");
            var row = new StudentProfileData
            {
                Id = 10,
                StudentId = 42,
                StudentCode = studentCode,
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                TabKey = tabKey,
                DataJson = json,
                UpdatedBy = "seed_user",
                CreatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2025, 9, 1, 8, 0, 0, DateTimeKind.Utc),
            };

            return Task.FromResult<ProfileCorrectionSnapshot?>(new ProfileCorrectionSnapshot(
                42,
                studentCode,
                "Fatima Zahra",
                schoolYear,
                cycleCode,
                tabKey,
                Exists: true,
                row.Id,
                json,
                row.UpdatedBy,
                row.CreatedAt,
                row.UpdatedAt,
                ProfileCorrection.Fingerprint(row)));
        }

        public Task CorrectAsync(ProfileCorrectionRequest request, CancellationToken ct = default)
        {
            Assert.NotNull(ConfirmedCorrection.Current);
            Assert.True(ConfirmedCorrection.Current.Matches(ProfileCorrection.For(request, Cycle)));
            Corrections.Add(request);
            TabData[request.TabKey] = request.ProposedDataJson;
            return Task.CompletedTask;
        }
    }

    private sealed class MockProfileQuery : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(
            string studentCode, string schoolYear, CancellationToken ct = default) =>
            BuildAsync(studentCode, schoolYear, null, ct);

        public Task<StudentProfileDto> BuildAsync(
            string studentCode, string schoolYear, DateOnly? referenceDate, CancellationToken ct = default)
        {
            var student = new StudentDto(
                42,
                studentCode,
                "Fatima Zahra",
                null,
                "2010-01-01",
                "Rabat",
                "f",
                "3APIC-1",
                "3APIC",
                "Ecole",
                schoolYear,
                "active",
                "new",
                Cycle);

            return Task.FromResult(new StudentProfileDto(
                student,
                IdentityAvailable: true,
                Averages: null,
                Subjects: [],
                SubjectAverages: new Dictionary<string, double>(),
                GradesAvailable: false,
                RulesAvailable: true,
                Preliminary: false,
                JustifiedHours: 0,
                UnjustifiedHours: 0,
                AbsenceMonths: [],
                AbsencesAvailable: true,
                History: [],
                HistoryAvailable: true));
        }
    }

    private sealed class Messages : IMessageService
    {
        public ConfirmRequest? Request { get; private set; }
        public ConfirmResult Answer { get; set; } = new(true, "Administrative justification", false);
        public Action? DuringDialog { get; set; }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Request = request;
            DuringDialog?.Invoke();
            return Task.FromResult(Answer);
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class Harness : IDisposable
    {
        public Harness(string year = Year, string role = Roles.Directeur)
        {
            Session = new Session { Current = new ActorContext(7, Cycle, new HashSet<string> { role }) };
            Session.CorrectionStamp = new CorrectionSessionStamp(1, 1, year);
            Store = new MockStore();
            var guard = new AcademicWriteGuard(Session, PermissiveSchoolYearCalendarSnapshot.Instance, new Clock());
            Service = new ProfileTabService(Store, Session, guard, Store, null, new Clock());
            Vm = new StudentProfileViewModel(
                Service,
                Session,
                new RecordingErrorSink(),
                profileQuery: new MockProfileQuery(),
                writeGuard: guard,
                messages: Messages,
                correctionSession: Session,
                corrections: new CorrectionExecution(Session, new Clock()),
                clock: new Clock());

            Vm.SchoolYear = year;
            Vm.StudentCode = "S123";
        }

        public Session Session { get; }
        public MockStore Store { get; }
        public Messages Messages { get; } = new();
        public ProfileTabService Service { get; }
        public StudentProfileViewModel Vm { get; }

        public async Task OpenAndSelectTabAsync(string tabKey = "economic")
        {
            await Vm.LoadAsync();
            await Vm.BeginHistoricalCorrectionCommand.ExecuteAsync(tabKey);
        }

        public void Dispose() => Vm.Dispose();
    }

    [Theory]
    [InlineData("economic", typeof(EconomicTabViewModel))]
    [InlineData("social", typeof(SocialTabViewModel))]
    [InlineData("health", typeof(HealthTabViewModel))]
    [InlineData("followup", typeof(FollowupTabViewModel))]
    [InlineData("guidance", typeof(GuidanceTabViewModel))]
    public async Task AllFiveTabsCanBeSelectedAndOpenTypedEditor(string tabKey, Type expectedVmType)
    {
        using var h = new Harness();
        await h.OpenAndSelectTabAsync(tabKey);

        Assert.NotNull(h.Vm.CorrectionEditor);
        Assert.Equal(tabKey, h.Vm.CorrectionEditor.TabKey);
        Assert.IsType(expectedVmType, h.Vm.CorrectionEditor.ProposedTab);
        Assert.Equal(tabKey, h.Vm.SelectedCorrectionTabKey);
    }

    [Fact]
    public void AllFiveTabsRenderTypedWpfControlsViaDataTemplates()
    {
        WpfTestApp.Run(() =>
        {
            // Verify that ProfileTabCorrectionEditorView contains implicit DataTemplates for all 5 tab ViewModels
            var view = new ProfileTabCorrectionEditorView();
            ResourceDictionary resources = view.Resources;

            var economicTemplate = Assert.IsType<DataTemplate>(resources[new DataTemplateKey(typeof(EconomicTabViewModel))]);
            var socialTemplate = Assert.IsType<DataTemplate>(resources[new DataTemplateKey(typeof(SocialTabViewModel))]);
            var healthTemplate = Assert.IsType<DataTemplate>(resources[new DataTemplateKey(typeof(HealthTabViewModel))]);
            var followupTemplate = Assert.IsType<DataTemplate>(resources[new DataTemplateKey(typeof(FollowupTabViewModel))]);
            var guidanceTemplate = Assert.IsType<DataTemplate>(resources[new DataTemplateKey(typeof(GuidanceTabViewModel))]);

            // Load content of each template and verify typed controls are present
            var economicContent = Assert.IsType<StackPanel>(economicTemplate.LoadContent());
            Assert.Contains(economicContent.Children.OfType<FrameworkElement>(), e => e is ItemsControl or Panel or Pencil2.UI.Controls.FormField { Content: FrameworkElement });

            var socialContent = Assert.IsType<StackPanel>(socialTemplate.LoadContent());
            Assert.Contains(socialContent.Children.OfType<FrameworkElement>(), e => e is ItemsControl or Panel or Pencil2.UI.Controls.FormField { Content: FrameworkElement });

            var healthContent = Assert.IsType<StackPanel>(healthTemplate.LoadContent());
            Assert.Contains(healthContent.Children.OfType<FrameworkElement>(), e => e is ItemsControl or Panel or Pencil2.UI.Controls.FormField { Content: FrameworkElement });

            var followupContent = Assert.IsType<StackPanel>(followupTemplate.LoadContent());
            Assert.Contains(followupContent.Children.OfType<FrameworkElement>(), e => e is ItemsControl or Panel or Pencil2.UI.Controls.FormField { Content: FrameworkElement });

            var guidanceContent = Assert.IsType<StackPanel>(guidanceTemplate.LoadContent());
            Assert.Contains(guidanceContent.Children.OfType<FrameworkElement>(), e => e is ItemsControl or Panel or Pencil2.UI.Controls.FormField { Content: FrameworkElement });
        });
    }

    [Fact]
    public void DescribeChangesFormatsOldAndProposedValuesWithArabicLabels()
    {
        var snapshot = new ProfileCorrectionSnapshot(
            42, "S123", "Fatima Zahra", Year, Cycle, "economic", Exists: true, 10,
            "{\"family_size\":4,\"eco_status\":\"avg\"}", "seed", null, null, "HASH");

        var editor = new ProfileTabCorrectionEditorViewModel(new RecordingErrorSink(), snapshot, () => Task.CompletedTask, () => { });
        var economicVm = (EconomicTabViewModel)editor.ProposedTab;
        economicVm.FamilySize = 6;
        economicVm.EcoStatus = "good";

        string description = editor.DescribeChanges();

        Assert.Contains("عدد أفراد الأسرة", description);
        Assert.Contains("من [4] إلى [6]", description);
        Assert.Contains("الوضع الاقتصادي العام", description);
        Assert.Contains("متوسط", description);
        Assert.Contains("ميسور", description);
    }

    [Fact]
    public async Task SelectedHistoricalTabExecutesCorrectionAndReloadsTabOnSuccess()
    {
        using var h = new Harness();
        await h.OpenAndSelectTabAsync("economic");

        Assert.True(h.Vm.CanCorrectHistoricalTab);
        Assert.NotNull(h.Vm.CorrectionEditor);
        Assert.True(h.Vm.HasCorrectionEditor);

        ProfileTabCorrectionEditorViewModel editor = h.Vm.CorrectionEditor!;
        Assert.Equal("economic", editor.TabKey);
        Assert.Equal("Fatima Zahra", editor.StudentName);
        Assert.Equal(42, editor.StudentId);

        // Edit a proposed field in the typed editor
        var economicVm = Assert.IsType<EconomicTabViewModel>(editor.ProposedTab);
        economicVm.FamilySize = 6;

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(editor.ConfirmCommand).ExecuteAsync(null);

        // Verify request was captured and verified
        ProfileCorrectionRequest saved = Assert.Single(h.Store.Corrections);
        Assert.Equal(42, saved.StudentId);
        Assert.Equal("S123", saved.StudentCode);
        Assert.Equal("economic", saved.TabKey);
        Assert.Equal("Administrative justification", saved.Reason);
        Assert.Contains("\"family_size\":6", saved.ProposedDataJson);

        // Verify confirmation dialog request properties
        Assert.NotNull(h.Messages.Request);
        Assert.True(h.Messages.Request.RequireInput);
        Assert.Contains(Year, h.Messages.Request.Message);
        Assert.Contains("لا يتغير سوى هذا التبويب", h.Messages.Request.Detail);
        Assert.Contains("عدد أفراد الأسرة", h.Messages.Request.Detail);

        // Verify editor is closed and tab state reloaded
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.False(h.Vm.HasCorrectionEditor);
        Assert.Equal("تم تصحيح التبويب وحفظ سبب التصحيح.", h.Vm.StatusMessage);
        Assert.False(h.Vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task UserCancellationDoesNotWriteDataOrAudit()
    {
        using var h = new Harness();
        h.Messages.Answer = new ConfirmResult(false, null, false);
        await h.OpenAndSelectTabAsync("economic");

        var economicVm = Assert.IsType<EconomicTabViewModel>(h.Vm.CorrectionEditor!.ProposedTab);
        economicVm.FamilySize = 8;

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

        Assert.Empty(h.Store.Corrections);
        Assert.Null(h.Vm.CorrectionEditor);
    }

    [Fact]
    public async Task BlankReasonRefusesConfirmationWithoutWriting()
    {
        using var h = new Harness();
        h.Messages.Answer = new ConfirmResult(true, "   ", false);
        await h.OpenAndSelectTabAsync("economic");

        var economicVm = Assert.IsType<EconomicTabViewModel>(h.Vm.CorrectionEditor!.ProposedTab);
        economicVm.FamilySize = 8;

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

        Assert.Empty(h.Store.Corrections);
        Assert.Equal("سبب التصحيح مطلوب.", h.Vm.StatusMessage);
    }

    [Fact]
    public async Task ContextDriftDuringConfirmationAbortsSafely()
    {
        using var h = new Harness();
        h.Messages.DuringDialog = () =>
        {
            // Simulate logout or session change while dialog is open
            h.Session.ChangeStamp(new CorrectionSessionStamp(2, 2, Year));
        };

        await h.OpenAndSelectTabAsync("economic");
        var economicVm = Assert.IsType<EconomicTabViewModel>(h.Vm.CorrectionEditor!.ProposedTab);
        economicVm.FamilySize = 8;

        await Assert.IsAssignableFrom<IAsyncRelayCommand>(h.Vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

        Assert.Empty(h.Store.Corrections);
        Assert.Null(h.Vm.CorrectionEditor);
    }

    [Theory]
    [InlineData("2025/2026", Roles.Specialiste)]
    [InlineData("2025/2026", Roles.Censeur)]
    [InlineData("2026/2027", Roles.Directeur)] // Current year: ordinary save enabled, correction disabled
    [InlineData("2027/2028", Roles.Directeur)] // Future year
    public async Task UnauthorizedRoleOrNonHistoricalYearCannotOpenCorrection(string year, string role)
    {
        using var h = new Harness(year, role);
        await h.Vm.LoadAsync();

        Assert.False(h.Vm.CanCorrectHistoricalTab);
        Assert.Null(h.Vm.CorrectionEditor);
        Assert.Empty(h.Store.Corrections);
    }

    [Fact]
    public async Task PageDisposalAbortsAnyOpenCorrectionEditorSafely()
    {
        var h = new Harness();
        await h.OpenAndSelectTabAsync("economic");
        Assert.NotNull(h.Vm.CorrectionEditor);

        h.Dispose();

        Assert.Null(h.Vm.CorrectionEditor);
        Assert.False(h.Vm.CanCorrectHistoricalTab);
    }

    [Fact]
    public void CompositionRegistersProfileCorrectionStore()
    {
        var services = new ServiceCollection();
        services.AddTransient<AmbientDbScope>(_ => null!);
        services.AddTransient<IUnitOfWork>(_ => null!);
        services.AddProfileCorrections();

        ServiceDescriptor? descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(IProfileCorrectionStore));
        Assert.NotNull(descriptor);
        Assert.Equal(typeof(EfProfileCorrectionStore), descriptor.ImplementationType);
    }
}
