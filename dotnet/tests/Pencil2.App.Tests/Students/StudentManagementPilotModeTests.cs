using System.Net;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Students;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.Students;

public sealed class StudentManagementPilotModeTests
{
    private const string CurrentYear = "2026/2027";
    private const string HistoricalYear = "2024/2025";
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task StudentEditorCrudConcurrencyArchiveAndHistoricalCorrectionWorkWithoutSqlite()
    {
        using PilotHarness harness = await PilotHarness.CreateAsync(CurrentYear);
        StudentEditorViewModel vm = harness.CreateEditorViewModel();
        vm.BeginNew(CurrentYear);

        // 1. Create
        vm.Code = "NEW-01";
        vm.FullName = "تلميذ جديد";
        vm.FamilyName = "الجديد";
        vm.BirthDate = "2012-03-04";
        vm.BirthPlace = "فاس";
        vm.Gender = "M";
        vm.Section = "1AC-1";
        vm.Status = StudentStatusCodes.Active;
        await vm.SaveAsync();

        Assert.Single(harness.Client.SavedStudents);
        long createdId = harness.Client.DetailsById.Values.First(s => s.Code == "NEW-01").Id;
        Assert.True(createdId > 0);

        // 2. Load detail in single round-trip and edit
        await vm.BeginEditAsync(createdId);
        Assert.Equal("NEW-01", vm.Code);
        Assert.Equal("الجديد", vm.FamilyName);
        Assert.Equal("2012-03-04", vm.BirthDate);
        Assert.Equal("فاس", vm.BirthPlace);
        Assert.Equal("M", vm.Gender);
        Assert.Equal("1AC-1", vm.Section);

        vm.FullName = "تلميذ معدل";
        await vm.SaveAsync();
        Assert.False(vm.HasConflict);
        Assert.Equal(2, harness.Client.SavedStudents.Count);

        // 3. CONCURRENT_CHANGE surfaces conflict banner
        harness.Client.NextSaveException = new Pencil2ApiException(
            HttpStatusCode.UnprocessableEntity,
            "CONCURRENT_CHANGE",
            "تم تعديل البيانات في جلسة أخرى");
        vm.FullName = "تعديل متعارض";
        await vm.SaveAsync();
        Assert.True(vm.HasConflict);

        // 4. ARCHIVED_IDENTITY surfaces RosterArchiveException + archive review state
        vm.BeginNew(CurrentYear);
        vm.Code = "ARCH-1";
        vm.FullName = "تلميذ مؤرشف";
        Pencil2ApiException archiveError = new(
            HttpStatusCode.UnprocessableEntity,
            RosterArchiveCodes.IdentityConflict,
            "رمز محجوز لأرشيف");
        archiveError.Data[StudentManagementClient.ArchiveMatchIdDataKey] = 99L;
        archiveError.Data[StudentManagementClient.ArchiveTimestampDataKey] = FixedNow.UtcDateTime;
        harness.Client.NextSaveException = archiveError;
        await vm.SaveAsync();
        Assert.True(vm.HasArchiveIdentityConflict);
        Assert.True(vm.HasConflict);

        // 5. Historical correction prepares token and sends ConfirmedCorrectionEnvelope
        await harness.SwitchYearAsync(HistoricalYear);
        vm.SchoolYear = HistoricalYear;
        await vm.BeginEditAsync(FakeStudentManagementClient.HistoricalStudentId);
        Assert.True(vm.CanCorrect);
        vm.FullName = "تلميذ تاريخي مصحح";
        harness.Messages.NextConfirm = new ConfirmResult(true, "سبب تصحيح مقبول", false);

        await ((IAsyncRelayCommand)vm.CorrectCommand).ExecuteAsync(null);

        Assert.Single(harness.Client.PreparedCorrections);
        StudentRegisterSaveRequest corrSave = harness.Client.SavedStudents[^1];
        Assert.NotNull(corrSave.ConfirmedCorrection);
        Assert.Equal("سبب تصحيح مقبول", corrSave.ConfirmedCorrection!.Reason);
        Assert.Equal("prepared-token-1", corrSave.ConfirmedCorrection.Token);
    }

    [Fact]
    public async Task StudentMovementsLoadRecordAtomicAndHistoricalCorrectionWorkInPilotMode()
    {
        using PilotHarness harness = await PilotHarness.CreateAsync(CurrentYear);
        StudentMovementsViewModel vm = harness.CreateMovementsViewModel();
        await vm.ActivateAsync();

        // Single-call load populated Rows and Stats
        Assert.Equal(1, harness.Client.GetMovementsCalls);
        Assert.NotEmpty(vm.Rows);
        Assert.NotNull(vm.Stats);

        // Atomic single-call movement record
        vm.StudentCode = "STU-1";
        vm.MovementType = MovementTypeCodes.Internal;
        vm.FromSection = "1AC-1";
        vm.ToSection = "1AC-2";
        vm.MovementDate = "10/12/2026";
        vm.Notes = "تغيير القسم في الوضع التجريبي";
        await vm.AddAsync();

        Assert.Single(harness.Client.RecordedMovements);
        Assert.Equal("STU-1", harness.Client.RecordedMovements[0].StudentCode);
        Assert.Equal("1AC-2", harness.Client.RecordedMovements[0].ToSection);
        Assert.Empty(harness.Errors.Reported);

        // Historical movement correction
        await harness.SwitchYearAsync(HistoricalYear);
        await vm.ActivateAsync();
        Assert.True(vm.IsHistoricalYear);
        vm.SelectedRow = vm.Rows.First(r => r.Id == FakeStudentManagementClient.HistoricalMovementId);
        Assert.True(vm.CanCorrectHistoricalMovement);

        await vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);
        Assert.True(vm.IsCorrecting);
        Assert.NotNull(vm.Editor);

        vm.Editor!.ProposedToSection = "1AC-2";
        vm.Editor.ProposedStudentSection = "1AC-2";
        vm.Editor.EnrollmentExplicitlyReviewed = true;
        harness.Messages.NextConfirm = new ConfirmResult(true, "سبب تصحيح الحركة", false);

        await ((IAsyncRelayCommand)vm.Editor.ConfirmCommand).ExecuteAsync(null);

        Assert.Single(harness.Client.PreparedCorrections);
        StudentMovementCorrectHttpRequest corrReq = Assert.Single(harness.Client.CorrectedMovements);
        Assert.Equal("1AC-2", corrReq.ProposedToSection);
        Assert.Equal("سبب تصحيح الحركة", corrReq.ConfirmedCorrection.Reason);
        Assert.False(vm.IsCorrecting);
    }

    [Fact]
    public async Task StudentsStatusQueryBulkUpdateAndUnavailableExportWorkInPilotMode()
    {
        using PilotHarness harness = await PilotHarness.CreateAsync(CurrentYear);
        StudentsStatusViewModel vm = harness.CreateStatusViewModel();

        // Keep Excel exporter unavailable (D-RF1)
        Assert.False(vm.CanExport);

        await vm.ActivateAsync();
        Assert.NotEmpty(vm.Rows);
        Assert.NotNull(vm.Summary);
        Assert.Equal(1, vm.Summary!.Dropouts);

        vm.SetSelectedRows(vm.Rows);
        vm.TargetStatus = StudentStatusCodes.Active;
        await vm.ApplyStatusAsync();

        StudentStatusBulkUpdateRequest bulkCall = Assert.Single(harness.Client.BulkStatusUpdates);
        Assert.Equal(CurrentYear, bulkCall.SchoolYear);
        Assert.Single(bulkCall.Items);
        Assert.Equal(StudentStatusCodes.Active, bulkCall.Items[0].Status);
        Assert.Empty(harness.Errors.Reported);
    }

    [Fact]
    public async Task StudentFilesListToggleBulkAndHistoricalCorrectionWorkInPilotMode()
    {
        using PilotHarness harness = await PilotHarness.CreateAsync(CurrentYear);
        StudentFilesViewModel vm = harness.CreateFilesViewModel();
        await vm.ActivateAsync();

        Assert.NotEmpty(vm.Rows);

        await vm.ToggleDocumentAsync("STU-1", "birth_cert", true);
        StudentFileToggleRequest toggle = Assert.Single(harness.Client.ToggledFiles);
        Assert.Equal("birth_cert", toggle.DocKey);
        Assert.True(toggle.IsPresent);

        await vm.SaveBulkAsync([new FileUpsertItem("STU-1", CurrentYear, "photos", true)]);
        StudentFileBulkUpsertRequest bulk = Assert.Single(harness.Client.BulkUpsertedFiles);
        Assert.Single(bulk.Items);

        // Historical file correction
        await harness.SwitchYearAsync(HistoricalYear);
        await vm.ActivateAsync();
        vm.SelectedStudentRow = vm.Rows.First(r => r.Student.Code == "HIST-1");
        vm.NewDocKeyInput = "cin_copy";
        Assert.True(vm.CanCorrectHistoricalFile);

        await vm.BeginHistoricalCorrectionCommand.ExecuteAsync(null);
        Assert.True(vm.HasCorrectionEditor);

        harness.Messages.NextConfirm = new ConfirmResult(true, "سبب تصحيح الوثيقة", false);
        await ((IAsyncRelayCommand)vm.CorrectionEditor!.ConfirmCommand).ExecuteAsync(null);

        Assert.Single(harness.Client.PreparedCorrections);
        StudentFileCorrectHttpRequest fileCorr = Assert.Single(harness.Client.CorrectedFiles);
        Assert.Equal("cin_copy", fileCorr.DocKey);
        Assert.Equal("سبب تصحيح الوثيقة", fileCorr.ConfirmedCorrection.Reason);
    }

    [Fact]
    public async Task PilotStudentRepositoryTeacherFallsBackToRosterSearchAndImportBulkFailsClosed()
    {
        using PilotHarness harness = await PilotHarness.CreateAsync(CurrentYear, role: Roles.Teacher, allowRegisterPage: false);

        Student? found = await harness.Repository.GetByCodeAsync("STU-1", CurrentYear, CycleCodes.Collegial);
        Assert.NotNull(found);
        Assert.Equal("STU-1", found!.Code);
        Assert.Equal(0, harness.Client.GetRegisterDetailCalls);
        Assert.True(harness.PilotClient.SearchCalls > 0);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            harness.Repository.UpsertBulkAsync([], CycleCodes.Collegial));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            harness.Repository.SoftDeleteByYearAsync(CurrentYear, CycleCodes.Collegial));
    }

    private sealed class PilotHarness : IDisposable
    {
        public FakeStudentManagementClient Client { get; }
        public StubPilotClient PilotClient { get; }
        public PilotSessionState SessionState { get; }
        public AppSession AppSession { get; }
        public PilotStudentManagementGateway Gateway { get; }
        public PilotStudentRepository Repository { get; }
        public PilotStudentMovementCorrectionStore MovementCorrectionStore { get; }
        public PilotStudentFileCorrectionStore FileCorrectionStore { get; }
        public StubPrompts Prompts { get; } = new();
        public StubMessages Messages { get; } = new();
        public RecordingErrorSink Errors { get; } = new();
        public FakeTimeProvider Clock { get; } = new(FixedNow);

        private readonly AcademicWriteGuard _guard;
        private readonly CorrectionExecution _corrections;
        private readonly StudentQueryService _queries;
        private readonly StudentCommandService _commands;
        private readonly StudentMovementCorrectionService _movementCorrectionService;

        private PilotHarness(
            FakeStudentManagementClient client,
            StubPilotClient pilotClient,
            PilotSessionState sessionState,
            AppSession appSession,
            PilotStudentManagementGateway gateway,
            PilotStudentRepository repository,
            PilotStudentMovementCorrectionStore movementStore,
            PilotStudentFileCorrectionStore fileStore,
            AcademicWriteGuard guard,
            CorrectionExecution corrections)
        {
            Client = client;
            PilotClient = pilotClient;
            SessionState = sessionState;
            AppSession = appSession;
            Gateway = gateway;
            Repository = repository;
            MovementCorrectionStore = movementStore;
            FileCorrectionStore = fileStore;
            _guard = guard;
            _corrections = corrections;
            _queries = new StudentQueryService(repository, appSession);
            _commands = new StudentCommandService(
                repository,
                appSession,
                new PilotPassThroughUnitOfWork(),
                guard,
                Clock,
                fileStore);
            _movementCorrectionService = new StudentMovementCorrectionService(
                movementStore,
                guard,
                appSession,
                Clock);
        }

        public static async Task<PilotHarness> CreateAsync(
            string initialYear,
            string role = Roles.Principal,
            bool allowRegisterPage = true)
        {
            StubPilotClient pilotClient = new(role, allowRegisterPage);
            Uri serverUri = new("https://pilot.example.test/");
            FakeTimeProvider clock = new(FixedNow);
            SessionContext sessionContext = new();
            PilotSessionState sessionState = new(
                new ServerPilotOptions(Enabled: true, BaseUrl: serverUri.AbsoluteUri),
                sessionContext,
                _ => pilotClient);

            await sessionState.LoginAsync(serverUri, role, "Pass123!");
            await sessionState.RefreshBootstrapAsync();
            sessionState.CalendarOverview = new CalendarYearsOverviewResponse(
                CycleCodes.Collegial,
                CurrentYear,
                1,
                [
                    new SchoolYearSummaryDto(CurrentYear, "active", true, new DateOnly(2026, 8, 1), new DateOnly(2027, 7, 31)),
                    new SchoolYearSummaryDto(HistoricalYear, "closed", false, new DateOnly(2024, 8, 1), new DateOnly(2025, 7, 31)),
                ],
                []);

            PilotHolidayProvider holidays = new();
            PilotSchoolCalendar calendar = new(sessionState, holidays, clock);
            await calendar.RefreshAsync();

            FakeStudentManagementClient mgmtClient = new();
            PilotIdempotentOperationRunner runner = new(maxTransientRetries: 0, retryDelay: TimeSpan.Zero, clock: clock);
            PilotStudentManagementGateway gateway = new(sessionState, runner, mgmtClient);
            PilotStudentRepository repository = new(sessionState, gateway);
            PilotStudentMovementCorrectionStore movementStore = new(sessionState, gateway);
            PilotStudentFileCorrectionStore fileStore = new(sessionState, gateway);

            AppSession appSession = new(
                sessionContext,
                _ => Task.FromResult<IReadOnlyList<string>>([CycleCodes.Collegial, CycleCodes.Qualifiant]),
                () => repository,
                clock,
                calendar,
                sessionState);
            await appSession.InitializeAfterLoginAsync();
            await appSession.SetActiveSchoolYearAsync(initialYear);

            AcademicWriteGuard guard = new(appSession, calendar, clock);
            CorrectionExecution corrections = new(appSession, clock);

            return new PilotHarness(
                mgmtClient,
                pilotClient,
                sessionState,
                appSession,
                gateway,
                repository,
                movementStore,
                fileStore,
                guard,
                corrections);
        }

        public Task SwitchYearAsync(string year) => AppSession.SetActiveSchoolYearAsync(year);

        public StudentEditorViewModel CreateEditorViewModel() =>
            new(
                _queries,
                _commands,
                Prompts,
                Errors,
                AppSession,
                AppSession,
                Messages,
                Clock,
                _corrections,
                pilotGateway: Gateway);

        public StudentMovementsViewModel CreateMovementsViewModel() =>
            new(
                _queries,
                _commands,
                Prompts,
                Errors,
                AppSession,
                _movementCorrectionService,
                AppSession,
                _corrections,
                Messages,
                Clock,
                pilotGateway: Gateway);

        public StudentsStatusViewModel CreateStatusViewModel() =>
            new(
                _queries,
                _commands,
                UnavailablePort.Create<IStudentStatusExcelExporter>(),
                Prompts,
                Errors,
                new StubAvailability(),
                AppSession,
                Clock,
                pilotGateway: Gateway);

        public StudentFilesViewModel CreateFilesViewModel() =>
            new(
                _queries,
                _commands,
                Prompts,
                Errors,
                AppSession,
                FileCorrectionStore,
                AppSession,
                _corrections,
                Messages,
                Clock);

        public void Dispose()
        {
            Gateway.Dispose();
            SessionState.Dispose();
        }
    }

    private sealed class FakeStudentManagementClient : IStudentManagementClient
    {
        private long _nextStudentId = 100;
        private int _prepSeq;

        public FakeStudentManagementClient()
        {
            DetailsById[1] = new StudentDto(
                1, "STU-1", "أحمد الأول", "الأول", "2012-01-01", "فاس", "M", "1AC-1", "1AC",
                "Test School", CurrentYear, StudentStatusCodes.Active, "new", CycleCodes.Collegial,
                FixedNow.UtcDateTime);
            DetailsById[2] = new StudentDto(
                2, "DROP-1", "كريم المنقطع", "المنقطع", "2012-02-02", "فاس", "M", "1AC-1", "1AC",
                "Test School", CurrentYear, StudentStatusCodes.Dropout, "new", CycleCodes.Collegial,
                FixedNow.UtcDateTime);
            DetailsById[50] = new StudentDto(
                50, "HIST-1", "يوسف التاريخي", "التاريخي", "2010-05-05", "فاس", "M", "1AC-1", "1AC",
                "Test School", HistoricalYear, StudentStatusCodes.Active, "new", CycleCodes.Collegial,
                FixedNow.UtcDateTime.AddYears(-1));
        }

        public const long HistoricalStudentId = 50;
        public const int HistoricalMovementId = 77;
        public long LastObservedConfigVersion => 1;
        public bool HasObservedConfigVersion => false;
        public int GetRegisterDetailCalls { get; private set; }
        public int GetMovementsCalls { get; private set; }

        public Dictionary<long, StudentDto> DetailsById { get; } = [];
        public List<StudentRegisterSaveRequest> SavedStudents { get; } = [];
        public List<StudentMovementRecordRequest> RecordedMovements { get; } = [];
        public List<StudentMovementCorrectHttpRequest> CorrectedMovements { get; } = [];
        public List<StudentStatusBulkUpdateRequest> BulkStatusUpdates { get; } = [];
        public List<StudentFileToggleRequest> ToggledFiles { get; } = [];
        public List<StudentFileBulkUpsertRequest> BulkUpsertedFiles { get; } = [];
        public List<StudentFileCorrectHttpRequest> CorrectedFiles { get; } = [];
        public List<CorrectionPrepareRequest> PreparedCorrections { get; } = [];
        public Exception? NextSaveException { get; set; }

        public Task<StudentRegisterDetailResponse> GetRegisterDetailAsync(
            string schoolYear, long? studentId, string? code, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            GetRegisterDetailCalls++;
            StudentDto? match = studentId.HasValue
                ? DetailsById.GetValueOrDefault(studentId.Value)
                : DetailsById.Values.FirstOrDefault(s =>
                    string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.SchoolYear, schoolYear, StringComparison.Ordinal));
            if (match is not null && !string.Equals(match.SchoolYear, schoolYear, StringComparison.Ordinal))
            {
                match = null;
            }

            return Task.FromResult(new StudentRegisterDetailResponse(
                match is not null,
                match,
                [new StudentSectionLevelDto("1AC-1", "1AC"), new StudentSectionLevelDto("1AC-2", "1AC")],
                match is not null));
        }

        public Task<StudentCodeIndexResponse> GetCodeIndexAsync(
            string schoolYear, string? studentCode, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            List<CodeIndexEntry> entries = DetailsById.Values
                .Where(s => s.SchoolYear == schoolYear)
                .Select(s => new CodeIndexEntry(s.Id, s.Code))
                .ToList();
            Dictionary<string, string> cycles = DetailsById.Values
                .Where(s => s.SchoolYear == schoolYear)
                .ToDictionary(s => s.Code, s => s.CycleCode, StringComparer.OrdinalIgnoreCase);
            bool exists = !string.IsNullOrWhiteSpace(studentCode) && cycles.ContainsKey(studentCode);
            return Task.FromResult(new StudentCodeIndexResponse(entries, exists));
        }

        public Task<StudentCodeCycleLookupResponse> GetCodeCycleLookupAsync(
            StudentCodeCycleLookupRequest request,
            StudentManagementCallScope scope,
            CancellationToken ct = default)
        {
            string[] foreignCodes = DetailsById.Values
                .Where(s => s.SchoolYear == request.SchoolYear && s.CycleCode != scope.CycleCode
                    && request.StudentCodes.Contains(s.Code, StringComparer.OrdinalIgnoreCase))
                .Select(s => s.Code).ToArray();
            return Task.FromResult(new StudentCodeCycleLookupResponse(foreignCodes));
        }

        public Task<StudentRegisterSaveResponse> SaveStudentAsync(
            StudentRegisterSaveRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            if (NextSaveException is { } ex)
            {
                NextSaveException = null;
                throw ex;
            }

            SavedStudents.Add(request);
            long id = request.StudentId ?? ++_nextStudentId;
            DateTime now = FixedNow.UtcDateTime;
            request.Fields.TryGetValue("code", out string? code);
            request.Fields.TryGetValue("full_name", out string? fullName);
            request.Fields.TryGetValue("family_name", out string? familyName);
            request.Fields.TryGetValue("birth_date", out string? birthDate);
            request.Fields.TryGetValue("birth_place", out string? birthPlace);
            request.Fields.TryGetValue("gender", out string? gender);
            request.Fields.TryGetValue("section", out string? section);
            request.Fields.TryGetValue("status", out string? status);

            DetailsById[id] = new StudentDto(
                id,
                code ?? $"STU-{id}",
                fullName ?? "Student",
                familyName,
                birthDate,
                birthPlace ?? string.Empty,
                gender,
                section,
                "1AC",
                "Test School",
                request.SchoolYear,
                status ?? StudentStatusCodes.Active,
                "new",
                scope.CycleCode ?? CycleCodes.Collegial,
                now);

            return Task.FromResult(new StudentRegisterSaveResponse(true, null, id, 1, now, 1));
        }

        public Task<StudentRegisterDeleteResponse> DeleteStudentAsync(
            StudentRegisterDeleteRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            bool removed = DetailsById.Remove(request.StudentId);
            return Task.FromResult(new StudentRegisterDeleteResponse(true, null, removed ? 1 : 0, 1));
        }

        public Task<StudentMovementsResponse> GetMovementsAsync(
            string schoolYear, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            GetMovementsCalls++;
            List<StudentMovementRow> rows = schoolYear == HistoricalYear
                ? [new StudentMovementRow(HistoricalMovementId, 50, "HIST-1", "يوسف التاريخي", MovementTypeCodes.Internal, "1AC-1", "1AC-1", "2025-02-10", "أولية", HistoricalYear) { CurrentSection = "1AC-1", Level = "1AC" }]
                : [new StudentMovementRow(10, 1, "STU-1", "أحمد الأول", MovementTypeCodes.Arrival, null, "1AC-1", "2026-09-01", null, CurrentYear) { CurrentSection = "1AC-1", Level = "1AC" }];
            return Task.FromResult(new StudentMovementsResponse(rows, new MovementStats(1, 0, RecordedMovements.Count, 0)));
        }

        public Task<IReadOnlyList<string>> GetMovementSectionsAsync(
            string schoolYear, StudentManagementCallScope scope, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["1AC-1", "1AC-2"]);

        public Task<StudentMovementRecordResponse> RecordMovementAsync(
            StudentMovementRecordRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            RecordedMovements.Add(request);
            return Task.FromResult(new StudentMovementRecordResponse(true, 1));
        }

        public Task<StudentMovementCorrectionSnapshotResponse> GetMovementCorrectionSnapshotAsync(
            long movementId, string schoolYear, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            StudentMovementCorrectionSnapshot snap = new(
                HistoricalMovementId,
                50,
                "HIST-1",
                "يوسف التاريخي",
                HistoricalYear,
                CycleCodes.Collegial,
                MovementType.Internal,
                "1AC-1",
                "1AC-1",
                new DateOnly(2025, 2, 10),
                "أولية",
                FixedNow.UtcDateTime.AddYears(-1),
                "1AC-1",
                StudentStatus.Active,
                FixedNow.UtcDateTime.AddYears(-1),
                IsLatestMovement: true,
                TimelineHash: "TL-HASH",
                MovementStateHash: "MOV-HASH",
                StudentStateHash: "STU-HASH");
            return Task.FromResult(new StudentMovementCorrectionSnapshotResponse(snap, ["1AC-1", "1AC-2"]));
        }

        public Task<StudentMovementCorrectResponse> CorrectMovementAsync(
            StudentMovementCorrectHttpRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            CorrectedMovements.Add(request);
            return Task.FromResult(new StudentMovementCorrectResponse(true, 1));
        }

        public Task<StudentsByStatusResult> QueryStatusAsync(
            StudentStatusQueryRequest request, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            StudentDto dropout = DetailsById[2];
            List<StudentWithStatus> rows = BulkStatusUpdates.Count == 0
                ? [new StudentWithStatus(dropout, "2026-10-01", "انقطاع")]
                : [];
            return Task.FromResult(new StudentsByStatusResult(
                rows,
                new StatusSummary(rows.Count, rows.Count, 0, 0, 0, 2)));
        }

        public Task<StudentStatusBulkUpdateResponse> BulkUpdateStatusAsync(
            StudentStatusBulkUpdateRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            BulkStatusUpdates.Add(request);
            return Task.FromResult(new StudentStatusBulkUpdateResponse(request.Items.Count, 1));
        }

        public Task<StudentFilesResponse> GetFilesAsync(
            string schoolYear, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            StudentDto student = schoolYear == HistoricalYear ? DetailsById[50] : DetailsById[1];
            Dictionary<string, bool> docs = new(StringComparer.Ordinal);
            return Task.FromResult(new StudentFilesResponse([new StudentFileRow(student, docs, 0)]));
        }

        public Task<StudentFileMutationResponse> ToggleFileAsync(
            StudentFileToggleRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            ToggledFiles.Add(request);
            return Task.FromResult(new StudentFileMutationResponse(true, 1));
        }

        public Task<FilesBulkResult> BulkUpsertFilesAsync(
            StudentFileBulkUpsertRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            BulkUpsertedFiles.Add(request);
            return Task.FromResult(new FilesBulkResult(request.Items.Count, []));
        }

        public Task<StudentFileCorrectionSnapshot> GetFileCorrectionSnapshotAsync(
            string schoolYear, string studentCode, string docKey, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            StudentDto hist = DetailsById[50];
            return Task.FromResult(new StudentFileCorrectionSnapshot(
                (int)hist.Id,
                hist.Code,
                hist.FullName,
                schoolYear,
                hist.CycleCode,
                docKey,
                Exists: false,
                Id: null,
                IsPresent: null,
                CreatedAt: null,
                UpdatedAt: null,
                StateHash: StudentFileCorrection.FingerprintAbsent((int)hist.Id, schoolYear, hist.CycleCode, docKey)));
        }

        public Task<StudentFileMutationResponse> CorrectFileAsync(
            StudentFileCorrectHttpRequest request, string operationId, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            CorrectedFiles.Add(request);
            return Task.FromResult(new StudentFileMutationResponse(true, 1));
        }

        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(
            CorrectionPrepareRequest request, StudentManagementCallScope scope, CancellationToken ct = default)
        {
            PreparedCorrections.Add(request);
            return Task.FromResult(new CorrectionPrepareResponse($"prepared-token-{++_prepSeq}", FixedNow.AddMinutes(10)));
        }
    }

    private sealed class StubPilotClient(string role, bool allowRegisterPage) : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; }
        public string? SelectedSchoolYear { get; set; }
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion => 1;
        public event Action<long>? ConfigVersionChanged { add { } remove { } }
        public int SearchCalls { get; private set; }

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new HealthStatusResponse("ok", "test", FixedNow, 1));

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "pilot-token";
            SessionInfoDto info = new(1, request.UserName, null, role, false, [CycleCodes.Collegial, CycleCodes.Qualifiant], CurrentYear, 1);
            return Task.FromResult(new LoginResponse(SessionToken, DateTimeOffset.UtcNow.AddHours(1), info));
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            Task.FromResult(new SessionInfoDto(1, role, null, role, false, [CycleCodes.Collegial, CycleCodes.Qualifiant], CurrentYear, 1));

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            Task.FromResult(new StudentListResponse(
                [new StudentListItemDto(1, "STU-1", "أحمد الأول", "1AC-1", "1AC", StudentStatusCodes.Active, CycleCodes.Collegial, request.SchoolYear)],
                1,
                1,
                50));

        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default)
        {
            SearchCalls++;
            return Task.FromResult(new StudentSearchResponse(
                [new StudentListItemDto(1, "STU-1", "أحمد الأول", "1AC-1", "1AC", StudentStatusCodes.Active, CycleCodes.Collegial, request.SchoolYear)]));
        }

        public Task<DailyAbsencesScreenResponse> GetDailyAbsencesScreenAsync(string schoolYear, string section, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SaveDailyAbsencesResponse> SaveDailyAbsencesAsync(SaveDailyAbsencesRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<HistoricalAbsenceSnapshotDto> GetHistoricalAbsenceSnapshotAsync(long studentId, string schoolYear, DateOnly absenceDate, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<HistoricalAbsenceCorrectResponse> CorrectHistoricalAbsenceAsync(HistoricalAbsenceCorrectRequest request, string? operationId = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<AbsenceAnalyticsResponse> GetAbsenceAnalyticsAsync(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            Task.FromResult(new CalendarYearsOverviewResponse(
                CycleCodes.Collegial,
                CurrentYear,
                1,
                [
                    new SchoolYearSummaryDto(CurrentYear, "active", true, new DateOnly(2026, 8, 1), new DateOnly(2027, 7, 31)),
                    new SchoolYearSummaryDto(HistoricalYear, "closed", false, new DateOnly(2024, 8, 1), new DateOnly(2025, 7, 31)),
                ],
                []));

        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default)
        {
            List<string> pages = ["students-list", "students-files"];
            if (allowRegisterPage)
            {
                pages.AddRange(["students-register", "students-movement", "students-status"]);
            }

            return Task.FromResult(new SettingsBootstrapResponse(
                CycleCodes.Collegial,
                role,
                1,
                "Test School",
                null,
                null,
                null,
                pages,
                [nameof(Capability.StudentsWrite), nameof(Capability.StudentFilesWrite), nameof(Capability.YearReopen)]));
        }
    }

    private sealed class StubPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) => Task.FromResult(true);
        public void Toast(string message, bool isError = false) { }
    }

    private sealed class StubMessages : IMessageService
    {
        public ConfirmResult NextConfirm { get; set; } = new(true, "سبب تصحيح", false);
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(NextConfirm);

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
    }

    private sealed class RecordingErrorSink : ICommandErrorSink
    {
        public List<Exception> Reported { get; } = [];
        public void Report(Exception exception) => Reported.Add(exception);
        public UserError Describe(Exception exception) =>
            new(ErrorKind.Unexpected, exception.Message, MessageSeverity.Error, null, string.Empty);
    }

    private sealed class StubAvailability : IModuleAvailability
    {
        public bool IsAvailable(Type portType) => portType != typeof(IStudentStatusExcelExporter);
    }
}
