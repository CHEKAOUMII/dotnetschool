using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Pencil2.App.Common;
using Pencil2.App.Common.Documents;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Staff;
using Pencil2.Application.StageRules;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Reporting;
using QuestPDF.Fluent;
using Xunit;

namespace Pencil2.App.Tests.Common.Documents;

/// <summary>
/// Wave-3 batch-08 desktop evidence for document/printing isolation
/// (spec T15/T16/T24/T28, client half): a preparation pinned to one school is
/// refused when the active session switches schools, late admission to the PDF
/// preview is refused for another school's capture, snapshots for two schools
/// stay independent, non-production marks stay visible, and a live office
/// subscription stops when the session's school changes underneath it.
/// </summary>
[Trait("Category", "MultiSchoolWave3")]
[Collection(WpfUiCollectionDefinition.Name)]
public sealed class TenantDocumentIsolationTests
{
    private static readonly SchoolSessionIdentity SchoolA = new(
        Guid.Parse("11111111-1111-1111-1111-111111111111"), "DEMO-A", 1);
    private static readonly SchoolSessionIdentity SchoolB = new(
        Guid.Parse("22222222-2222-2222-2222-222222222222"), "DEMO-B", 1);

    private static SchoolIdentity Identity(string schoolName) =>
        SchoolIdentity.Defaults with { SchoolName = schoolName, SchoolCode = "SCH-1" };

    private static DocumentBrandingSnapshot PinnedBranding(string schoolName, SchoolSessionIdentity school) =>
        DocumentBrandingSnapshot.FromIdentity(Identity(schoolName))
            .WithTenantPin(school.TenantId, school.LoginCode, school.AccessGeneration);

    [Theory]
    [InlineData(true, false, true)]   // pinned A, current A
    [InlineData(true, true, false)]   // pinned A, current B
    [InlineData(false, true, false)]  // unpinned data cannot enter a tenant session
    public void GuardMatchesPinnedSchoolOnly(bool pinned, bool currentIsOther, bool expected)
    {
        SchoolSessionIdentity? pin = pinned ? SchoolA : null;
        SchoolSessionIdentity? current = currentIsOther ? SchoolB : SchoolA;
        Assert.Equal(expected, DocumentTenantGuard.IsCurrent(pin, branding: null, current));
    }

    [Fact]
    public void GuardRefusesPinnedCaptureWhenSessionEnded()
    {
        Assert.True(DocumentTenantGuard.IsCurrent(null, null, null));
        Assert.False(DocumentTenantGuard.IsCurrent(SchoolB, PinnedBranding("أ", SchoolA), SchoolB));
        Assert.False(DocumentTenantGuard.IsCurrent(SchoolA, branding: null, current: null));
        Assert.False(DocumentTenantGuard.IsCurrent(
            pinned: null, PinnedBranding("أ", SchoolA), current: SchoolB));
        Assert.True(DocumentTenantGuard.IsCurrent(
            pinned: null, PinnedBranding("أ", SchoolA), current: SchoolA));
    }

    [Fact]
    public void T16SnapshotsForTwoSchoolsStayIndependent()
    {
        DocumentBrandingSnapshot snapshotA = PinnedBranding("مؤسسة أ", SchoolA);
        DocumentBrandingSnapshot snapshotB = PinnedBranding("مؤسسة ب", SchoolB);

        // A later identity update in school A produces a new snapshot; the
        // already-captured ones (and B's pin) do not move.
        DocumentBrandingSnapshot updatedA = PinnedBranding("مؤسسة أ المحدثة", SchoolA);
        Assert.Equal("مؤسسة أ", snapshotA.SchoolName);
        Assert.Equal("مؤسسة ب", snapshotB.SchoolName);
        Assert.Equal("مؤسسة أ المحدثة", updatedA.SchoolName);
        Assert.True(snapshotA.MatchesTenantPin(SchoolA.TenantId, SchoolA.LoginCode, SchoolA.AccessGeneration));
        Assert.False(snapshotA.MatchesTenantPin(SchoolB.TenantId, SchoolB.LoginCode, SchoolB.AccessGeneration));
        Assert.False(DocumentTenantGuard.IsCurrent(pinned: null, snapshotA, SchoolB));
        Assert.True(DocumentTenantGuard.IsCurrent(pinned: null, snapshotB, SchoolB));
    }

    [Fact]
    public async Task T15SchoolSwitchDuringPreparationAbortsSnapshot()
    {
        int providerCalls = 0;
        var preparation = new DocumentSnapshotPreparation<FakeSnapshot>
        {
            CurrentSchool = () => Interlocked.Increment(ref providerCalls) == 1 ? SchoolA : SchoolB,
            IdentityStore = new StubIdentityStore(Identity("مؤسسة أ")),
            CaptureSelection = () => new FakeSnapshot(),
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
        };

        BusinessRuleException denied = await Assert.ThrowsAsync<BusinessRuleException>(
            () => DocumentSnapshotFactory.PrepareAsync(DocumentOutputTarget.Pdf, preparation));

        Assert.Equal(DocumentTenantGuard.TenantChangedCode, denied.Code);
    }

    [Fact]
    public async Task T15PreparationStampsCapturingSchoolPinAndMark()
    {
        var preparation = new DocumentSnapshotPreparation<FakeSnapshot>
        {
            CurrentSchool = () => SchoolA,
            TenantMark = "Training",
            IdentityStore = new StubIdentityStore(Identity("مؤسسة أ")),
            CaptureSelection = () => new FakeSnapshot(),
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
        };

        FakeSnapshot? snapshot = await DocumentSnapshotFactory.PrepareAsync(DocumentOutputTarget.Pdf, preparation);

        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.Branding);
        Assert.True(snapshot.Branding!.HasTenantPin);
        Assert.True(snapshot.Branding.MatchesTenantPin(SchoolA.TenantId, SchoolA.LoginCode, SchoolA.AccessGeneration));
        Assert.Equal("Training", snapshot.Branding.TenantMark);
        Assert.Equal("مؤسسة أ", snapshot.Branding.SchoolName);
    }

    [Fact]
    public async Task SingleModePreparationWithoutSchoolProviderStillWorks()
    {
        var preparation = new DocumentSnapshotPreparation<FakeSnapshot>
        {
            IdentityStore = new StubIdentityStore(Identity("مؤسسة أ")),
            CaptureSelection = () => new FakeSnapshot(),
            AttachBranding = static (snapshot, branding) => snapshot with { Branding = branding },
        };

        FakeSnapshot? snapshot = await DocumentSnapshotFactory.PrepareAsync(DocumentOutputTarget.Pdf, preparation);

        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot.Branding);
        Assert.False(snapshot.Branding!.HasTenantPin);
    }

    [Fact]
    public void T15PreviewAdmissionRefusesCaptureFromOtherSchool()
    {
        WpfTestApp.Run(() =>
        {
            using var output = new DocumentOutputService(
                new SessionContext(),
                currentSchool: () => SchoolB);
            var metadata = new PdfDocumentMetadata
            {
                Kind = "test",
                Title = "Report",
                SchoolYear = "2026/2027",
                Context = "Report",
                CapturedAt = DateTimeOffset.UnixEpoch,
                SuggestedFileName = "report.pdf",
                School = SchoolA,
            };
            var request = new PdfPreviewRequest(metadata, Document.Create(_ => { }), new PdfInputSize());

            PreviewAdmission admission = output.TryOpenPreviewAsync(request).GetAwaiter().GetResult();

            Assert.Equal(PreviewAdmission.Cancelled, admission);
            Assert.Null(output.ActivePreview);
        });
    }

    [Fact]
    public void T28NonProductionMarkAppearsInLetterheadAndSurvivesSealToggle()
    {
        WpfTestApp.Run(() =>
        {
            DocumentBrandingSnapshot training = PinnedBranding("مؤسسة أ", SchoolA)
                .WithTenantPin(SchoolA.TenantId, SchoolA.LoginCode, SchoolA.AccessGeneration, "Training");
            var docTraining = new FlowDocument { FlowDirection = FlowDirection.RightToLeft };
            FlowDocumentBrandingBuilder.AddLetterhead(docTraining, training);
            Assert.Contains("Training", CollectText(docTraining), StringComparison.Ordinal);
            Assert.Equal("Training", training.WithSeal(true).TenantMark);
            Assert.True(training.WithSeal(true).HasTenantPin);

            DocumentBrandingSnapshot production = PinnedBranding("مؤسسة أ", SchoolA);
            var docProduction = new FlowDocument { FlowDirection = FlowDirection.RightToLeft };
            FlowDocumentBrandingBuilder.AddLetterhead(docProduction, production);
            Assert.DoesNotContain("Training", CollectText(docProduction), StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task T15PrintPreviewRefusedWhenSchoolSwitchesDuringIdentityFetch()
    {
        int providerCalls = 0;
        var renderer = new StubRenderer();
        var service = new PrintPreviewService(
            renderer,
            new StubIdentityStore(Identity("مؤسسة أ")),
            new RecordingErrorSink(),
            currentSchool: () => Interlocked.Increment(ref providerCalls) == 1 ? SchoolA : SchoolB);

        PrintPreviewOutcome outcome = await service.PreviewAsync(PrintRequest());

        Assert.False(outcome.Ok);
        Assert.Equal(DocumentTenantGuard.TenantChangedMessage, outcome.Error);
        Assert.Null(renderer.LastData);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task T15SwitchDuringRenderingDiscardsTheResult(bool export)
    {
        SchoolSessionIdentity active = SchoolA;
        var renderer = new StubRenderer { OnRender = () => active = SchoolB };
        var service = new PrintPreviewService(renderer, new StubIdentityStore(Identity("أ")),
            new RecordingErrorSink(), currentSchool: () => active);
        PrintPreviewOutcome outcome = export
            ? await service.ExportPdfAsync(PrintRequest())
            : await service.PreviewAsync(PrintRequest());
        Assert.False(outcome.Ok);
        Assert.Equal(DocumentTenantGuard.TenantChangedMessage, outcome.Error);
    }

    [Fact]
    public async Task T15PrintPreviewStampsSchoolPinWhenStable()
    {
        var renderer = new StubRenderer();
        var service = new PrintPreviewService(
            renderer,
            new StubIdentityStore(Identity("مؤسسة أ")),
            new RecordingErrorSink(),
            currentSchool: () => SchoolA);

        PrintPreviewOutcome outcome = await service.ExportPdfAsync(PrintRequest());

        Assert.True(outcome.Ok);
        Assert.NotNull(renderer.LastData);
        Assert.Equal(SchoolA.TenantId, renderer.LastData!.Fields["tenantId"]);
        Assert.Equal(SchoolA.LoginCode, renderer.LastData.Fields["loginCode"]);
        Assert.Equal(SchoolA.AccessGeneration, renderer.LastData.Fields["accessGeneration"]);
    }

    [Fact]
    public async Task T24LiveSubscriptionStopsWhenSessionSchoolSwitches()
    {
        var server = new Uri("https://127.0.0.1:9/");
        var stub = new StubPilotClient();
        stub.EnqueueLogin(LoginResponseFor("token-a", SchoolA));
        stub.EnqueueLogin(LoginResponseFor("token-a", SchoolB));
        var options = new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri)
        {
            OfficeRealtimeEnabled = true,
            TenantRoutingEnabled = true,
        };
        using var session = new PilotSessionState(options, new SessionContext(), _ => stub);
        await session.LoginAsync(server, "directeur", "Pass123!", "DEMO-A");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");

        using OfficeWatchSubscription? subscription = OfficeWatchSubscription.Start(
            session,
            new OfficeWatch(OfficeScreen.StudentMovements),
            "2026/2027",
            CycleCodes.Collegial,
            stillShowing: () => true,
            blocked: () => false,
            refresh: (_, _) => Task.FromResult(true),
            status: _ => { },
            pageToken: CancellationToken.None);
        Assert.NotNull(subscription);

        CancellationToken lifetime = LifetimeToken(subscription);
        TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration registration = lifetime.Register(() => stopped.TrySetResult());
        Assert.False(lifetime.IsCancellationRequested);

        // Same token, cycle and year: only the school identity changes, so the
        // stop can only come from the subscription's school pin (T24/T15).
        await session.LoginAsync(server, "directeur", "Pass123!", "DEMO-B");
        session.SyncDestination(CycleCodes.Collegial, "2026/2027");
        Assert.Equal(SchoolB, session.SessionInfo?.School);

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(6));

        Assert.True(lifetime.IsCancellationRequested,
            "The subscription following the previous school should have stopped after the switch.");
    }

    private static LoginResponse LoginResponseFor(string token, SchoolSessionIdentity school) => new(
        token,
        DateTimeOffset.UtcNow.AddHours(8),
        new SessionInfoDto(
            UserId: 1,
            UserName: "directeur",
            Email: null,
            Role: "directeur",
            MustChangePassword: false,
            AllowedCycles: [CycleCodes.Collegial],
            DefaultSchoolYear: "2026/2027",
            ConfigVersion: 1)
        {
            School = school,
        });

    private static CancellationToken LifetimeToken(OfficeWatchSubscription subscription)
    {
        FieldInfo field = typeof(OfficeWatchSubscription).GetField(
            "token", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return Assert.IsType<CancellationToken>(field.GetValue(subscription));
    }

    private static PrintPreviewRequest PrintRequest() => new(
        "students-list-print",
        "Print_StudentsList",
        [(IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { ["name"] = "n1" }],
        "2026/2027",
        new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc));

    private static string CollectText(DependencyObject root)
    {
        var builder = new StringBuilder();
        CollectTextCore(root, builder);
        return builder.ToString();
    }

    private static void CollectTextCore(DependencyObject node, StringBuilder builder)
    {
        if (node is TextBlock textBlock && !string.IsNullOrEmpty(textBlock.Text))
        {
            builder.AppendLine(textBlock.Text);
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject dependency)
            {
                CollectTextCore(dependency, builder);
            }
        }
    }

    private sealed record FakeSnapshot : IDocumentOutputSnapshot
    {
        public string DocumentSchoolYear => "2026/2027";
        public bool ShowSeal => false;
        public int RowCount => 1;
        public PdfInputSize InputSize => new(1, 10);
        public DocumentBrandingSnapshot? Branding { get; init; }
    }

    private sealed class StubIdentityStore(SchoolIdentity identity) : ISchoolIdentityStore
    {
        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default) => Task.FromResult(identity);
        public Task SaveAsync(SchoolIdentity value, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubRenderer : IReportRenderer
    {
        public Action? OnRender { get; init; }
        public ReportData? LastData { get; private set; }

        public Task<byte[]> RenderPdfAsync(ReportData data, CancellationToken ct = default)
        {
            OnRender?.Invoke();
            LastData = data;
            return Task.FromResult(new byte[] { 0x25, 0x50, 0x44, 0x46 });
        }

        public Task<byte[]> RenderPreviewAsync(ReportData data, int maxPages, CancellationToken ct = default)
        {
            OnRender?.Invoke();
            LastData = data;
            return Task.FromResult(new byte[] { 0x25, 0x50 });
        }
    }

    /// <summary>Minimal pilot client: only sign-in is exercised by these tests.</summary>
    private sealed class StubPilotClient : IPencil2PilotClient
    {
        private readonly Queue<LoginResponse> _logins = new();

        internal void EnqueueLogin(LoginResponse response) => _logins.Enqueue(response);

        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string? SchoolCode { get; set; }
        public string AppVersion { get; set; } = "0.3.0";
        public long LastObservedConfigVersion => 0;

        public event Action<long>? ConfigVersionChanged
        {
            add { }
            remove { }
        }

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            LoginResponse response = _logins.Dequeue();
            SessionToken = response.SessionToken;
            return Task.FromResult(response);
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) => throw Unsupported();
        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) => throw Unsupported();
        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) => throw Unsupported();
        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) => throw Unsupported();
        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<SchoolIdentityResponse> SaveSchoolIdentityAsync(SchoolIdentityUpdateRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<ContinuousAssessmentMarksCatalog> GetContinuousAssessmentCatalogAsync(string schoolYear, string? section, CancellationToken ct = default) => throw Unsupported();
        public Task<ContinuousAssessmentMarksSheet> GetContinuousAssessmentSheetAsync(ContinuousAssessmentMarksRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<PeriodicGradeSheetOptions> GetPeriodicGradeSheetOptionsAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<PeriodicGradeSheetDocumentData> BuildPeriodicGradeSheetAsync(PeriodicGradeSheetRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<ClassResultsScreenResponse> GetClassResultsAsync(ClassResultsQuery query, CancellationToken ct = default) => throw Unsupported();
        public Task<ExamPaperTrackingViewResult> GetExamPaperTrackingAsync(ExamPaperTrackingFilter filter, CancellationToken ct = default) => throw Unsupported();
        public Task<ExamPaperReceiptMutationResult> RecordExamPaperReceiptAsync(RecordExamPaperReceiptRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<ExamPaperReceiptMutationResult> CorrectExamPaperReceiptAsync(CorrectExamPaperReceiptRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<T> GetStageRulesSectionAsync<T>(string section, string schoolYear, string? level = null, string? stream = null, int? limit = null, CancellationToken ct = default) => throw Unsupported();
        public Task<AgeRiskCohortSnapshot> GetAgeRiskCohortAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<RosterArchivePage> ListArchivedStudentsAsync(string schoolYear, RosterListScope scope, CancellationToken ct = default) => throw Unsupported();
        public Task<RosterArchivePage> ListArchivedTeachersAsync(string schoolYear, int? limit = null, CancellationToken ct = default) => throw Unsupported();
        public Task<RosterArchiveCandidate?> FindArchivedStudentByCodeAsync(string code, string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<RosterArchiveResult> ArchiveStudentAsync(RosterArchiveRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<RosterArchiveResult> ArchiveTeacherAsync(RosterArchiveRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<AnnualAbsenceMutationResponse> SaveAnnualAbsenceAsync(Absence row, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<AnnualAbsenceMutationResponse> DeleteAnnualAbsenceAsync(long id, string schoolYear, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<AnnualAbsenceMutationResponse> DeleteAnnualAbsencesByYearAsync(string schoolYear, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<AdminCreateUserResponse> CreateUserAsync(CreateUserRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<UserAdminDto> UpdateUserProfileAsync(long userId, UpdateUserProfileRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<UserAdminDto> SetUserRoleAsync(long userId, ChangeUserRoleRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<UserAdminDto> SetUserDisabledAsync(long userId, SetUserDisabledRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<PasswordResetResult> ResetUserPasswordAsync(ResetUserPasswordRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<RevokeUserSessionsResponse> RevokeUserSessionsAsync(long userId, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<UserAdminDto>> GetUserDirectoryAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<UserAdminDto?> GetUserByIdAsync(long userId, CancellationToken ct = default) => throw Unsupported();
        public Task<UserAccountHistoryPage> GetUserHistoryAsync(long userId, int page = 1, int pageSize = UserAdminService.DefaultHistoryPageSize, CancellationToken ct = default) => throw Unsupported();
        public Task<StaffAttendancePage> QueryStaffAttendanceAsync(StaffAttendanceEntryFilter filter, CancellationToken ct = default) => throw Unsupported();
        public Task<StaffAttendanceMonthStats> GetStaffAttendanceStatsAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<StaffTeacherOption>> GetStaffAttendanceTeacherOptionsAsync(string? subject, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<string>> GetStaffAttendanceSubjectOptionsAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<bool> GetStaffAttendanceHasTimetableAsync(CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<string>> GetStaffAttendanceAffectedSectionsAsync(StaffAttendanceScheduleQueryRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<string>> GetStaffAttendanceScheduleAsync(StaffAttendanceScheduleQueryRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<DateOnly>> GetStaffAttendanceSchedulableDatesAsync(StaffAttendanceRangeQueryRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<StaffAbsenceImpact> PreviewStaffAbsenceImpactAsync(StaffAttendanceRangeQueryRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<StaffAttendanceSaveOutcome> SaveStaffAttendanceAsync(StaffAttendanceSaveRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> UpdateStaffAttendanceAsync(StaffAttendanceSaveRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> DeleteStaffAttendanceAsync(int id, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<Teacher>> ListTeachersRawAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<Teacher>> ListActiveTeachersForCycleAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<Teacher?> FindTeacherByIdAsync(int id, CancellationToken ct = default) => throw Unsupported();
        public Task<TeacherAddResponse> AddTeacherAsync(Teacher teacher, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> UpdateTeacherAsync(TeacherUpdateRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> SoftDeleteTeacherAsync(int id, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<TeacherDeleteYearResponse> SoftDeleteTeachersByYearAsync(string schoolYear, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<TeacherRosterSection>> ListTeacherRosterSectionsAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<TeacherProfileDetailsSnapshot?> GetTeacherProfileDetailsAsync(int teacherId, string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<TeacherProfileDetailsSnapshot> SaveTeacherProfileDetailsAsync(TeacherProfileSaveRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListTeacherAffiliationsAsync(int teacherId, string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<TeacherCycleAffiliation?> FindTeacherAffiliationAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw Unsupported();
        public Task<AffiliationCycleStatusResponse> GetAffiliationCycleStatusAsync(string cycleCode, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> UpsertTeacherAffiliationAsync(TeacherCycleAffiliation affiliation, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> DeleteManualTeacherAffiliationAsync(int teacherId, string schoolYear, string cycleCode, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> AuditTeacherAffiliationAsync(AffiliationAuditRequest request, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<AssignmentReviewRow>> ListTeacherAssignmentsAsync(int teacherId, string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<IReadOnlyList<AssignmentReviewRow>> ListAssignmentReviewQueueAsync(string schoolYear, CancellationToken ct = default) => throw Unsupported();
        public Task<AssignmentReviewRow?> FindAssignmentReviewAsync(int id, CancellationToken ct = default) => throw Unsupported();
        public Task<bool> UpdateAssignmentDecisionAsync(AssignmentUpdateDecisionRequest request, string operationId, CancellationToken ct = default) => throw Unsupported();
        public Task<AssignmentAddSuggestionsResponse> AddAssignmentSuggestionsAsync(IReadOnlyList<TeacherTeachingAssignment> suggestions, string operationId, CancellationToken ct = default) => throw Unsupported();

        private static NotSupportedException Unsupported() => new("Stub pilot client only exercises sign-in.");
    }
}
