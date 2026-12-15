using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Time.Testing;
using Pencil2.App.Common;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Common.Session;
using Pencil2.App.ImportCenter;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Services.Pilot;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Contracts;
using Pencil2.Contracts.Client;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Importing;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

public sealed class ImportCenterPilotModeTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PilotMassarRosterPreviewCommitsViaGatewayAndReusesOperationIdOnRetry()
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        MassarRosterStagedPreviewResponse previewResponse = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            "upload-1",
            "massar-roster.xlsx",
            "sha-1",
            CycleCodes.Collegial,
            "2026/2027",
            ImportTargetKinds.MassarRoster,
            "stage-token-1",
            TotalRows: 3,
            AcceptedRows: 2,
            RejectedRows: 1,
            WarningCount: 0,
            RejectsTruncated: false,
            WarningsTruncated: false,
            Rejects: [],
            Warnings: [],
            Scope: new MassarRosterPreviewScope(2, ["1AC-1"], []));

        FakePilotPreviewClient previewClient = new(previewResponse);
        int commitAttemptCount = 0;
        FakeImportCenterPilotGateway gateway = new()
        {
            MassarCommitBehavior = (request, operationId) =>
            {
                if (commitAttemptCount++ == 0)
                {
                    throw new HttpRequestException("transient server timeout");
                }

                return new ImportCenterCommitOutcome(
                    new ImportCenterCommitResponse(
                        ImportCenterCommitResponse.CommittedOutcome,
                        new ImportCommitResult(
                            ImportKind.MassarStudents,
                            "massar-roster.xlsx",
                            CommittedRows: 2,
                            SkippedRows: 1,
                            Rejects: [],
                            ImportSaveState.FullySaved)
                        {
                            ImportBatchId = 99,
                        },
                        DepartedStudents: []),
                    Failure: null);
            },
        };

        using PilotMassarRosterPreviewViewModel vm = new(
            previewClient,
            pilot,
            new RecordingErrorSink(),
            localizer: new ResxLocalizer(),
            filePicker: () => "massar-roster.xlsx",
            openRead: _ => new MemoryStream([1, 2, 3]),
            importGateway: gateway);

        vm.ChooseFileCommand.Execute(null);
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
        Assert.NotNull(vm.Review);
        Assert.True(vm.CanCommit);

        // First commit attempt fails transiently: OperationId must be captured and reused on retry.
        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.False(vm.IsCommitted);
        Assert.NotNull(vm.FailureMessage);
        Assert.Single(gateway.RecordedMassarCommits);
        string firstOperationId = gateway.RecordedMassarCommits[0].OperationId;
        Assert.False(string.IsNullOrWhiteSpace(firstOperationId));

        // Second attempt succeeds reusing the exact same OperationId.
        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.True(vm.IsCommitted);
        Assert.False(vm.CanCommit);
        Assert.Null(vm.FailureMessage);
        Assert.NotNull(vm.CommitSuccessMessage);
        Assert.Equal(2, gateway.RecordedMassarCommits.Count);
        Assert.Equal(firstOperationId, gateway.RecordedMassarCommits[1].OperationId);
        Assert.Equal("stage-token-1", gateway.RecordedMassarCommits[1].Request.StageToken);
        Assert.Equal("upload-1", gateway.RecordedMassarCommits[1].Request.UploadId);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PilotMassarRosterPreviewRequiresConfirmationOnInstitutionMismatchWarning(bool tenant, bool mismatch)
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        MassarRosterStagedPreviewResponse warningPreview = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            "upload-warn",
            "massar-roster.xlsx",
            "sha-warn",
            CycleCodes.Collegial,
            "2026/2027",
            ImportTargetKinds.MassarRoster,
            "stage-token-warn",
            TotalRows: 2,
            AcceptedRows: 2,
            RejectedRows: 0,
            WarningCount: 1,
            RejectsTruncated: false,
            WarningsTruncated: false,
            Rejects: [],
            Warnings: [new MassarRosterPreviewIssue(0, ImportErrorCodes.InstitutionCodeMismatch, "OTHER != 12345X")],
            Scope: new MassarRosterPreviewScope(2, ["1AC-1"], []));

        if (tenant)
        {
            warningPreview = warningPreview with
            {
                DestinationSchoolName = "مدرسة ب",
                DestinationSchoolCode = "DEMO-B",
                Warnings = mismatch ? warningPreview.Warnings : [],
                WarningCount = mismatch ? 1 : 0,
            };
        }
        FakeImportCenterPilotGateway gateway = new();
        using PilotMassarRosterPreviewViewModel vm = new(
            new FakePilotPreviewClient(warningPreview),
            pilot,
            new RecordingErrorSink(),
            localizer: new ResxLocalizer(),
            filePicker: () => "massar-roster.xlsx",
            openRead: _ => new MemoryStream([1, 2, 3]),
            importGateway: gateway);

        vm.ChooseFileCommand.Execute(null);
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);

        Assert.True(vm.IsConfirmationRequired);
        Assert.False(vm.CanCommit);

        vm.ChangesConfirmed = true;
        if (tenant)
        {
            Assert.Contains("DEMO-B", vm.ConfirmationText, StringComparison.Ordinal);
            if (mismatch)
            {
                Assert.False(vm.CanCommit);
                Assert.Empty(gateway.RecordedMassarCommits);
                return;
            }
        }
        Assert.True(vm.CanCommit);

        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.True(vm.IsCommitted);
        Assert.Single(gateway.RecordedMassarCommits);
        Assert.True(gateway.RecordedMassarCommits[0].Request.ChangesConfirmed);
    }

    [Fact]
    public async Task PilotMassarRosterPreviewReusesOperationIdAcrossTimeoutInFlightAndReplay()
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        MassarRosterStagedPreviewResponse previewResponse = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            "upload-1",
            "massar-roster.xlsx",
            "sha-1",
            CycleCodes.Collegial,
            "2026/2027",
            ImportTargetKinds.MassarRoster,
            "stage-token-1",
            TotalRows: 3,
            AcceptedRows: 2,
            RejectedRows: 1,
            WarningCount: 0,
            RejectsTruncated: false,
            WarningsTruncated: false,
            Rejects: [],
            Warnings: [],
            Scope: new MassarRosterPreviewScope(2, ["1AC-1"], []));

        FakeImportCenterPilotGateway gateway = new();
        int attempt = 0;
        gateway.MassarCommitBehavior = (request, operationId) =>
        {
            attempt++;
            return attempt switch
            {
                1 => throw new HttpRequestException("transient server timeout"),
                2 => throw new Pencil2ApiException(
                    HttpStatusCode.Conflict, "OPERATION_IN_FLIGHT", "Operation is still running."),
                _ => new ImportCenterCommitOutcome(
                    new ImportCenterCommitResponse(
                        ImportCenterCommitResponse.CommittedOutcome,
                        new ImportCommitResult(
                            ImportKind.MassarStudents,
                            "massar-roster.xlsx",
                            CommittedRows: 2,
                            SkippedRows: 1,
                            Rejects: [],
                            ImportSaveState.FullySaved),
                        DepartedStudents: []),
                    Failure: null),
            };
        };

        using PilotMassarRosterPreviewViewModel vm = new(
            new FakePilotPreviewClient(previewResponse),
            pilot,
            new RecordingErrorSink(),
            localizer: new ResxLocalizer(),
            filePicker: () => "massar-roster.xlsx",
            openRead: _ => new MemoryStream([1, 2, 3]),
            importGateway: gateway);

        vm.ChooseFileCommand.Execute(null);
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
        Assert.True(vm.CanCommit);

        // Timeout: exactly one gateway call (no automatic second import),
        // outcome uncertain, identity retained for a manual replay.
        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.Single(gateway.RecordedMassarCommits);
        Assert.True(vm.IsCommitOutcomeUncertain);
        Assert.False(vm.IsCommitted);
        Assert.True(vm.CanCommit);

        // 409 OPERATION_IN_FLIGHT: still retained and uncertain.
        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.Equal(2, gateway.RecordedMassarCommits.Count);
        Assert.True(vm.IsCommitOutcomeUncertain);
        Assert.True(vm.CanCommit);

        // Replay succeeds with the same operation identity on every request.
        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.Equal(3, gateway.RecordedMassarCommits.Count);
        Assert.True(vm.IsCommitted);
        Assert.Equal(2, vm.CommitResult!.CommittedRows);
        Assert.Equal(1, vm.CommitResult.SkippedRows);
        Assert.Empty(vm.CommitResult.Rejects);
        Assert.Equal(1, vm.Review!.RejectedRows);
        Assert.False(vm.IsCommitOutcomeUncertain);
        Assert.Null(vm.FailureMessage);

        string operationId = gateway.RecordedMassarCommits[0].OperationId;
        Assert.False(string.IsNullOrWhiteSpace(operationId));
        foreach ((MassarRosterStagedCommitRequest request, string recordedId) in gateway.RecordedMassarCommits)
        {
            Assert.Equal(operationId, recordedId);
            Assert.Equal("stage-token-1", request.StageToken);
            Assert.Equal("upload-1", request.UploadId);
            Assert.False(request.ChangesConfirmed);
            Assert.Equal("2026/2027", request.SchoolYear);
            Assert.Equal(CycleCodes.Collegial, request.CycleCode);
        }
    }

    [Fact]
    public async Task PilotMassarRosterPreviewClearsOperationIdOnPayloadMismatchButKeepsStage()
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        MassarRosterStagedPreviewResponse previewResponse = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            "upload-mismatch",
            "massar-roster.xlsx",
            "sha-mismatch",
            CycleCodes.Collegial,
            "2026/2027",
            ImportTargetKinds.MassarRoster,
            "stage-token-mismatch",
            TotalRows: 2,
            AcceptedRows: 2,
            RejectedRows: 0,
            WarningCount: 0,
            RejectsTruncated: false,
            WarningsTruncated: false,
            Rejects: [],
            Warnings: [],
            Scope: new MassarRosterPreviewScope(2, ["1AC-1"], []));

        FakeImportCenterPilotGateway gateway = new();
        int attempt = 0;
        gateway.MassarCommitBehavior = (request, operationId) =>
        {
            attempt++;
            if (attempt == 1)
            {
                throw new Pencil2ApiException(
                    HttpStatusCode.Conflict,
                    "OPERATION_ID_PAYLOAD_MISMATCH",
                    "Operation id was used with a different payload.");
            }

            return new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(
                        ImportKind.MassarStudents,
                        "massar-roster.xlsx",
                        CommittedRows: 2,
                        SkippedRows: 0,
                        Rejects: [],
                        ImportSaveState.FullySaved),
                    DepartedStudents: []),
                Failure: null);
        };

        using PilotMassarRosterPreviewViewModel vm = new(
            new FakePilotPreviewClient(previewResponse),
            pilot,
            new RecordingErrorSink(),
            localizer: new ResxLocalizer(),
            filePicker: () => "massar-roster.xlsx",
            openRead: _ => new MemoryStream([1, 2, 3]),
            importGateway: gateway);

        vm.ChooseFileCommand.Execute(null);
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);

        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        // Mismatch is definitive for that id: cleared, not uncertain, and the
        // staged preview survives for a replay under a fresh id.
        Assert.False(vm.IsCommitOutcomeUncertain);
        Assert.False(vm.IsCommitted);
        Assert.True(vm.CanCommit);

        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.True(vm.IsCommitted);
        Assert.Equal(2, gateway.RecordedMassarCommits.Count);
        Assert.NotEqual(
            gateway.RecordedMassarCommits[0].OperationId,
            gateway.RecordedMassarCommits[1].OperationId);
        Assert.Equal("stage-token-mismatch", gateway.RecordedMassarCommits[1].Request.StageToken);
    }

    [Fact]
    public async Task PilotMassarRosterPreviewRotatesOperationIdWhenConfirmationChangesAfterTimeout()
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        MassarRosterStagedPreviewResponse warningPreview = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            "upload-warn",
            "massar-roster.xlsx",
            "sha-warn",
            CycleCodes.Collegial,
            "2026/2027",
            ImportTargetKinds.MassarRoster,
            "stage-token-warn",
            TotalRows: 2,
            AcceptedRows: 2,
            RejectedRows: 0,
            WarningCount: 1,
            RejectsTruncated: false,
            WarningsTruncated: false,
            Rejects: [],
            Warnings: [new MassarRosterPreviewIssue(0, ImportErrorCodes.InstitutionCodeMismatch, "OTHER != 12345X")],
            Scope: new MassarRosterPreviewScope(2, ["1AC-1"], []));

        FakeImportCenterPilotGateway gateway = new();
        int attempt = 0;
        gateway.MassarCommitBehavior = (request, operationId) =>
        {
            attempt++;
            if (attempt == 1)
            {
                throw new HttpRequestException("transient server timeout");
            }

            return new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(
                        ImportKind.MassarStudents,
                        "massar-roster.xlsx",
                        CommittedRows: 2,
                        SkippedRows: 0,
                        Rejects: [],
                        ImportSaveState.FullySaved),
                    DepartedStudents: []),
                Failure: null);
        };

        using PilotMassarRosterPreviewViewModel vm = new(
            new FakePilotPreviewClient(warningPreview),
            pilot,
            new RecordingErrorSink(),
            localizer: new ResxLocalizer(),
            filePicker: () => "massar-roster.xlsx",
            openRead: _ => new MemoryStream([1, 2, 3]),
            importGateway: gateway);

        vm.ChooseFileCommand.Execute(null);
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
        vm.ChangesConfirmed = true;

        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.True(vm.IsCommitOutcomeUncertain);
        Assert.True(gateway.RecordedMassarCommits[0].Request.ChangesConfirmed);

        // Changed confirmation input must not replay the old operation id.
        vm.ChangesConfirmed = false;
        vm.ChangesConfirmed = true;
        Assert.False(vm.IsCommitOutcomeUncertain);

        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.True(vm.IsCommitted);
        Assert.Equal(2, gateway.RecordedMassarCommits.Count);
        Assert.NotEqual(
            gateway.RecordedMassarCommits[0].OperationId,
            gateway.RecordedMassarCommits[1].OperationId);
        Assert.True(gateway.RecordedMassarCommits[1].Request.ChangesConfirmed);
    }

    [Fact]
    public async Task ImportCenterPilotModeActivatesAndCommitsThroughServerWithoutTouchingSqlite()
    {
        (ImportCenterViewModel vm, FakeImportCenterPilotGateway gateway, PilotSessionState _) = await CreatePilotViewModelAsync(
            schoolYear: "2026/2027",
            initialState: new ImportCenterStateResponse(
                CycleCodes.Collegial,
                "2026/2027",
                "12345X",
                "ثانوية الأمل",
                "active",
                ReopenUntilUtc: null,
                StudentsCount: 25,
                MinistryTeachersCount: 6,
                IsFetTimetableLoaded: true,
                FetTeacherCount: 6,
                FetUnresolvedTeacherCount: 0,
                FetUnresolvedSubjectCount: 0,
                FetUnresolvedSectionCount: 0,
                GradesCount: 40,
                AbsencesCount: 5,
                AvailableKinds:
                [
                    ImportKind.MassarStudents,
                    ImportKind.PprTeachers,
                    ImportKind.FetTimetable,
                    ImportKind.Grades,
                    ImportKind.Absences,
                    ImportKind.StudentStatus,
                    ImportKind.StudentArrivals,
                    ImportKind.StudentDepartures,
                ],
                Attempts:
                [
                    new ImportBatchSummary(
                        Id: 101,
                        Status: ImportBatchStatus.Succeeded,
                        StartedAtUtc: FixedNow.UtcDateTime.AddHours(-1),
                        FinishedAtUtc: FixedNow.UtcDateTime.AddMinutes(-59),
                        Kind: nameof(ImportKind.Grades),
                        SchoolYear: "2026/2027",
                        CycleCode: CycleCodes.Collegial,
                        SourceFileName: "grades-cc1.xlsx",
                        ErrorCode: null,
                        CommittedCount: 40,
                        SkippedCount: 0,
                        RejectedCount: 0,
                        CountUnit: "rows",
                        GradeBatchId: 44,
                        RawCoverage: "none"),
                ],
                AuditLogs:
                [
                    new ImportAuditEntryDto(
                        Id: 501,
                        UtcAt: FixedNow.UtcDateTime.AddMinutes(-59),
                        ActorUserId: 1,
                        Action: AuditAction.Imported,
                        EntityType: "GradeImport",
                        EntityId: "44",
                        CycleCode: CycleCodes.Collegial,
                        AfterJson: null,
                        Reason: null),
                ],
                UndoableGradeBatchIds: [44]));

        try
        {
            await vm.ActivateAsync();

            Assert.Equal("2026/2027", vm.Context.SchoolYear);
            Assert.Equal(CycleCodes.Collegial, vm.Context.CycleCode);
            Assert.Equal("12345X", vm.Context.InstitutionCode);
            Assert.Equal(25, vm.Cards.First(c => c.Kind == ImportKind.MassarStudents).RecordCount);
            Assert.Equal(6, vm.Cards.First(c => c.Kind == ImportKind.PprTeachers).RecordCount);
            Assert.True(vm.IsFetTimetableLoaded);
            Assert.Equal(40, vm.Cards.First(c => c.Kind == ImportKind.Grades).RecordCount);
            Assert.Equal(5, vm.Cards.First(c => c.Kind == ImportKind.Absences).RecordCount);
            Assert.False(vm.CanBatchGrades);
            Assert.False(vm.CanBatchAbsences);
            Assert.False(vm.CanChooseBatchFolder);
            Assert.False(vm.IsClearVisible);

            // Recent imports expand loads from server gateway without hitting local IAuditReader or IGradeImportUndo.
            vm.IsRecentImportsExpanded = true;
            if (vm.RecentImportsLoad is { } loadTask)
            {
                await loadTask;
            }
            Assert.Single(vm.ImportAttempts);
            Assert.True(vm.ImportAttempts[0].CanUndo);
            Assert.Single(vm.RecentImports);

            // Preview and Commit Grades through server gateway with change confirmation + stale file warning.
            vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.Grades);
            vm.FilePath = @"C:\fake\notes.xlsx";
            vm.OpenFileStream = _ => new MemoryStream([10, 20, 30]);

            gateway.NextPreviewOutcome = new ImportCenterPreviewOutcome(
                new ImportCenterStagedPreviewResponse(
                    ImportCenterStagedPreviewResponse.PreviewOutcome,
                    "upload-grades-1",
                    ImportKind.Grades,
                    "notes.xlsx",
                    "sha-grades",
                    CycleCodes.Collegial,
                    "2026/2027",
                    ImportTargetKinds.Grades,
                    "stage-grades-token",
                    new ImportReviewReport(
                        ImportKind.Grades,
                        "notes.xlsx",
                        TotalRows: 10,
                        ValidRows: 10,
                        Rejects: [],
                        UnmappableCodes: [],
                        CanCommit: true)
                    {
                        Warnings = [new RowReject(0, "STALE_FILE", "Older than previous import")],
                        Diff = new GradeDiff("1AC-1", ["الفرض الأول"], New: 2, Changed: 3, Unchanged: 5, Kept: 0, RejectedCells: 0, Changes: []),
                    }),
                Failure: null);

            await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
            Assert.NotNull(vm.Review);
            Assert.True(vm.IsStaleFileWarningVisible);
            Assert.True(vm.RequiresChangeConfirmation);
            Assert.False(vm.CanCommit);

            vm.AcknowledgeStaleFile = true;
            vm.ChangesConfirmed = true;
            Assert.True(vm.CanCommit);

            gateway.NextCommitOutcome = new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(
                        ImportKind.Grades,
                        "notes.xlsx",
                        CommittedRows: 5,
                        SkippedRows: 5,
                        Rejects: [],
                        ImportSaveState.FullySaved)
                    {
                        BatchId = 55,
                        ImportBatchId = 102,
                    },
                    DepartedStudents: []),
                Failure: null);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
            Assert.Single(gateway.RecordedCommits);
            Assert.Equal("stage-grades-token", gateway.RecordedCommits[0].Request.StageToken);
            Assert.Equal(ImportKind.Grades, gateway.RecordedCommits[0].Request.Kind);
            Assert.True(gateway.RecordedCommits[0].Request.ChangesConfirmed);
            Assert.Null(vm.FailureMessage);

            // Undo grade batch routes through server gateway.
            ImportAttemptItem undoableAttempt = Assert.Single(vm.ImportAttempts);
            await ((IAsyncRelayCommand)vm.UndoGradeImportCommand).ExecuteAsync(undoableAttempt);
            Assert.Single(gateway.RecordedUndos);
            Assert.Equal(44, gateway.RecordedUndos[0].BatchId);

            // Unsupported Pilot sub-operations fail closed with PILOT_WRITE_NOT_SUPPORTED without touching SQLite.
            await ((IAsyncRelayCommand)vm.ClearCommand).ExecuteAsync(null);
            Assert.Contains("PILOT_WRITE_NOT_SUPPORTED", vm.FailureMessage);

            await ((IAsyncRelayCommand)vm.LoadFilesCommand).ExecuteAsync(null);
            Assert.Contains("PILOT_WRITE_NOT_SUPPORTED", vm.FailureMessage);

            await ((IAsyncRelayCommand)vm.LoadAbsencesBatchCommand).ExecuteAsync(null);
            Assert.Contains("PILOT_WRITE_NOT_SUPPORTED", vm.FailureMessage);

            vm.ReviewMappingsCommand.Execute(null);
            Assert.Contains("PILOT_WRITE_NOT_SUPPORTED", vm.FailureMessage);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ImportCenterPilotCommitReusesOperationIdAcrossTimeoutInFlightAndReportsActualRejects()
    {
        (ImportCenterViewModel vm, FakeImportCenterPilotGateway gateway) =
            await CreatePilotGradesVmWithCleanPreviewAsync();
        try
        {
            Assert.NotNull(vm.Review);
            Assert.Empty(vm.Review!.Rejects);
            Assert.False(vm.ExportReportCommand.CanExecute(null));

            int attempt = 0;
            gateway.CommitBehavior = (request, operationId) =>
            {
                attempt++;
                return attempt switch
                {
                    1 => throw new HttpRequestException("transient server timeout"),
                    2 => throw new Pencil2ApiException(
                        HttpStatusCode.Conflict, "OPERATION_IN_FLIGHT", "Operation is still running."),
                    _ => new ImportCenterCommitOutcome(
                        new ImportCenterCommitResponse(
                            ImportCenterCommitResponse.CommittedOutcome,
                            new ImportCommitResult(
                                ImportKind.Grades,
                                "notes.xlsx",
                                CommittedRows: 1,
                                SkippedRows: 1,
                                Rejects: [new RowReject(9, "CYCLE_MISMATCH", "persisted reject")],
                                ImportSaveState.PartiallySaved),
                            DepartedStudents: []),
                        Failure: null),
                };
            };

            // Timeout: one gateway call only, outcome uncertain, stage retained.
            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
            Assert.Single(gateway.RecordedCommits);
            Assert.True(vm.IsCommitOutcomeUncertain);
            Assert.True(vm.CanCommit);

            // 409 OPERATION_IN_FLIGHT: distinct from a payload mismatch, retained.
            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
            Assert.Equal(2, gateway.RecordedCommits.Count);
            Assert.True(vm.IsCommitOutcomeUncertain);
            Assert.True(vm.CanCommit);

            // Replay succeeds; the clean preview gains a persistence-time
            // reject that the dialog list and report commands must reflect.
            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
            Assert.Equal(3, gateway.RecordedCommits.Count);
            Assert.False(vm.IsCommitOutcomeUncertain);
            Assert.Null(vm.FailureMessage);

            string operationId = gateway.RecordedCommits[0].OperationId;
            Assert.False(string.IsNullOrWhiteSpace(operationId));
            foreach ((ImportCenterCommitRequest request, string recordedId) in gateway.RecordedCommits)
            {
                Assert.Equal(operationId, recordedId);
                Assert.Equal("stage-grades-token", request.StageToken);
                Assert.Equal("upload-grades-1", request.UploadId);
                Assert.Equal(ImportKind.Grades, request.Kind);
                Assert.False(request.ChangesConfirmed);
                Assert.Equal("2026/2027", request.SchoolYear);
                Assert.Equal(CycleCodes.Collegial, request.CycleCode);
            }

            Assert.Empty(vm.Review!.Rejects);
            Assert.Equal(1, vm.ReportRejectCount);
            RowReject reject = Assert.Single(vm.Rejects);
            Assert.Equal("CYCLE_MISMATCH", reject.Code);
            Assert.Equal(9, reject.RowNumber);
            Assert.True(vm.ExportReportCommand.CanExecute(null));
            Assert.True(vm.CopyReportCommand.CanExecute(null));

            // Reset to a new file clears the committed report entirely.
            vm.ResetImportCommand.Execute(null);
            Assert.Null(vm.ImportResult);
            Assert.Null(vm.Review);
            Assert.Equal(0, vm.ReportRejectCount);
            Assert.False(vm.ExportReportCommand.CanExecute(null));
            Assert.False(vm.CopyReportCommand.CanExecute(null));
            Assert.False(vm.IsCommitOutcomeUncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ImportCenterPilotCommitWithZeroSavedRowsReportsActualRejects()
    {
        (ImportCenterViewModel vm, FakeImportCenterPilotGateway gateway) =
            await CreatePilotGradesVmWithCleanPreviewAsync();
        try
        {
            gateway.NextCommitOutcome = new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(
                        ImportKind.Grades,
                        "notes.xlsx",
                        CommittedRows: 0,
                        SkippedRows: 0,
                        Rejects: [new RowReject(4, "CYCLE_MISMATCH", "persisted reject")],
                        ImportSaveState.NoneSaved),
                    DepartedStudents: []),
                Failure: null);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(1, vm.ReportRejectCount);
            Assert.True(vm.ExportReportCommand.CanExecute(null));
            Assert.False(vm.IsImportSaved);
            Assert.False(vm.IsCommitOutcomeUncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task ImportCenterPilotCommitFullySavedWithoutRejectsDisablesExport()
    {
        (ImportCenterViewModel vm, FakeImportCenterPilotGateway gateway) =
            await CreatePilotGradesVmWithCleanPreviewAsync();
        try
        {
            gateway.NextCommitOutcome = new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(
                        ImportKind.Grades,
                        "notes.xlsx",
                        CommittedRows: 10,
                        SkippedRows: 0,
                        Rejects: [],
                        ImportSaveState.FullySaved),
                    DepartedStudents: []),
                Failure: null);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(0, vm.ReportRejectCount);
            Assert.False(vm.ExportReportCommand.CanExecute(null));
            Assert.True(vm.CopyReportCommand.CanExecute(null));
            Assert.False(vm.IsCommitOutcomeUncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    private static async Task<(ImportCenterViewModel ViewModel, FakeImportCenterPilotGateway Gateway)>
        CreatePilotGradesVmWithCleanPreviewAsync()
    {
        (ImportCenterViewModel vm, FakeImportCenterPilotGateway gateway, PilotSessionState _) =
            await CreatePilotViewModelAsync(
                schoolYear: "2026/2027",
                initialState: new ImportCenterStateResponse(
                    CycleCodes.Collegial,
                    "2026/2027",
                    "12345X",
                    "ثانوية الأمل",
                    "active",
                    ReopenUntilUtc: null,
                    StudentsCount: 0,
                    MinistryTeachersCount: 0,
                    IsFetTimetableLoaded: false,
                    FetTeacherCount: null,
                    FetUnresolvedTeacherCount: 0,
                    FetUnresolvedSubjectCount: 0,
                    FetUnresolvedSectionCount: 0,
                    GradesCount: 0,
                    AbsencesCount: 0,
                    AvailableKinds: [ImportKind.Grades],
                    Attempts: [],
                    AuditLogs: [],
                    UndoableGradeBatchIds: []));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.Grades);
        vm.FilePath = @"C:\fake\notes.xlsx";
        vm.OpenFileStream = _ => new MemoryStream([10, 20, 30]);

        gateway.NextPreviewOutcome = new ImportCenterPreviewOutcome(
            new ImportCenterStagedPreviewResponse(
                ImportCenterStagedPreviewResponse.PreviewOutcome,
                "upload-grades-1",
                ImportKind.Grades,
                "notes.xlsx",
                "sha-grades",
                CycleCodes.Collegial,
                "2026/2027",
                ImportTargetKinds.Grades,
                "stage-grades-token",
                new ImportReviewReport(
                    ImportKind.Grades,
                    "notes.xlsx",
                    TotalRows: 10,
                    ValidRows: 10,
                    Rejects: [],
                    UnmappableCodes: [],
                    CanCommit: true)),
            Failure: null);

        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
        Assert.NotNull(vm.Review);
        Assert.True(vm.CanCommit);
        return (vm, gateway);
    }

    [Fact]
    public async Task ImportCenterPilotModeCommitsMassarStudentsPopulatesDepartedStudentsAndTransitionsHistoricalYear()
    {
        (ImportCenterViewModel vm, FakeImportCenterPilotGateway gateway, PilotSessionState _) = await CreatePilotViewModelAsync(
            schoolYear: "2024/2025",
            initialState: new ImportCenterStateResponse(
                CycleCodes.Collegial,
                "2024/2025",
                "12345X",
                "ثانوية الأمل",
                "closed",
                ReopenUntilUtc: null,
                StudentsCount: 10,
                MinistryTeachersCount: 0,
                IsFetTimetableLoaded: false,
                FetTeacherCount: null,
                FetUnresolvedTeacherCount: 0,
                FetUnresolvedSubjectCount: 0,
                FetUnresolvedSectionCount: 0,
                GradesCount: 0,
                AbsencesCount: 0,
                AvailableKinds: [ImportKind.MassarStudents],
                Attempts: [],
                AuditLogs: [],
                UndoableGradeBatchIds: []));

        try
        {
            await vm.ActivateAsync();

            Assert.True(vm.ShowHistoricalYearState);
            Assert.True(vm.CanReopenSchoolYear);
            Assert.False(vm.CanCloseSchoolYear);

            // Reopen historical year via server gateway instead of local SchoolCalendarService.
            await vm.ReopenSchoolYearCommand.ExecuteAsync(null);
            Assert.Single(gateway.RecordedYearTransitions);
            Assert.True(gateway.RecordedYearTransitions[0].Reopen);
            Assert.True(vm.CanCloseSchoolYear);

            // MassarStudents commit returns departed students from server and bulk update routes to server.
            vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.MassarStudents);
            vm.SetNavigationParameter(ImportKind.MassarStudents);
            Assert.True(vm.IsImportDialogOpen);
            vm.FilePath = @"C:\fake\massar.xlsx";
            vm.OpenFileStream = _ => new MemoryStream([1, 2, 3, 4]);

            gateway.NextPreviewOutcome = new ImportCenterPreviewOutcome(
                new ImportCenterStagedPreviewResponse(
                    ImportCenterStagedPreviewResponse.PreviewOutcome,
                    "upload-massar-1",
                    ImportKind.MassarStudents,
                    "massar.xlsx",
                    "sha-massar",
                    CycleCodes.Collegial,
                    "2024/2025",
                    ImportTargetKinds.MassarRoster,
                    "stage-massar-token",
                    new ImportReviewReport(
                        ImportKind.MassarStudents,
                        "massar.xlsx",
                        TotalRows: 2,
                        ValidRows: 2,
                        Rejects: [],
                        UnmappableCodes: [],
                        CanCommit: true)),
                Failure: null);

            await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);

            gateway.NextCommitOutcome = new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(
                        ImportKind.MassarStudents,
                        "massar.xlsx",
                        CommittedRows: 2,
                        SkippedRows: 0,
                        Rejects: [],
                        ImportSaveState.FullySaved),
                    DepartedStudents:
                    [
                        new ImportDepartedStudentDto(77, "STU-77", "تلميذ مغادر", "1AC-1"),
                    ]),
                Failure: null);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.True(vm.IsImportComplete);
            Assert.Equal(2, vm.ImportResult?.CommittedRows);
            Assert.True(vm.HasDepartedStudents);
            Assert.False(vm.OpenStudentListCommand.CanExecute(null));
            DepartedStudentItem item = Assert.Single(vm.DepartedStudents);
            Assert.Equal("STU-77", item.Code);

            await ((IAsyncRelayCommand)vm.ApplyDepartedStatusCommand).ExecuteAsync(null);
            Assert.Single(gateway.RecordedDepartedUpdates);
            Assert.Equal(77, gateway.RecordedDepartedUpdates[0].Request.Items[0].StudentId);
            Assert.False(vm.HasDepartedStudents);
        }
        finally
        {
            vm.Dispose();
        }
    }

    private static async Task<(ImportCenterViewModel ViewModel, FakeImportCenterPilotGateway Gateway, PilotSessionState Session)>
        CreatePilotViewModelAsync(string schoolYear, ImportCenterStateResponse initialState)
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        SessionContext actor = new();
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            actor,
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, schoolYear);

        FakeImportCenterPilotGateway gateway = new()
        {
            CurrentState = initialState,
        };

        StaticActorProvider actorProvider = new(new ActorContext(
            1,
            CycleCodes.Collegial,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur },
            "principal"));

        ImportPipeline throwingPipeline = new(
            Array.Empty<IImportReader>(),
            Array.Empty<IImportValidator>(),
            Array.Empty<IImportCommitter>(),
            actorProvider);

        ImportCenterViewModel vm = new(
            throwingPipeline,
            ThrowingProxy.Create<IStudentRepository>(),
            ThrowingProxy.Create<IStudentYearClear>(),
            ThrowingProxy.Create<ISchoolIdentityStore>(),
            actorProvider,
            ThrowingProxy.Create<IAuditReader>(),
            new AlwaysConfirmPrompts(),
            new ResxLocalizer(),
            new StaticSchoolYearProvider(schoolYear),
            new RecordingErrorSink(),
            gradeUndo: ThrowingProxy.Create<IGradeImportUndo>(),
            messages: new SilentMessageService(),
            clock: new FakeTimeProvider(FixedNow),
            schoolCalendar: ThrowingProxy.Create<ISchoolCalendar>(),
            pilotGateway: gateway,
            pilotSession: pilot);

        return (vm, gateway, pilot);
    }

    private sealed class FakePilotPreviewClient(MassarRosterStagedPreviewResponse response) : IPilotMassarRosterPreviewClient
    {
        public Task<MassarRosterStagedPreviewResponse> PreviewAsync(
            Stream content,
            string fileName,
            PilotMassarRosterPreviewScope scope,
            CancellationToken ct = default) => Task.FromResult(response);
    }

    private sealed class FakeImportCenterPilotGateway : IImportCenterPilotGateway
    {
        public ImportCenterStateResponse CurrentState { get; set; } = new(
            CycleCodes.Collegial,
            "2026/2027",
            "12345X",
            "ثانوية الأمل",
            "active",
            null,
            0,
            0,
            false,
            null,
            0,
            0,
            0,
            0,
            0,
            [ImportKind.MassarStudents],
            [],
            [],
            []);

        public ImportCenterPreviewOutcome? NextPreviewOutcome { get; set; }
        public ImportCenterCommitOutcome? NextCommitOutcome { get; set; }
        public Func<MassarRosterStagedCommitRequest, string, ImportCenterCommitOutcome>? MassarCommitBehavior { get; set; }
        public Func<ImportCenterCommitRequest, string, ImportCenterCommitOutcome>? CommitBehavior { get; set; }

        public List<(ImportCenterCommitRequest Request, string OperationId)> RecordedCommits { get; } = [];
        public List<(MassarRosterStagedCommitRequest Request, string OperationId)> RecordedMassarCommits { get; } = [];
        public List<(string SchoolYear, int BatchId, string OperationId)> RecordedUndos { get; } = [];
        public List<(ImportDepartedStatusRequest Request, string OperationId)> RecordedDepartedUpdates { get; } = [];
        public List<(string SchoolYear, bool Reopen, string? Reason, string OperationId)> RecordedYearTransitions { get; } = [];

        public Task<ImportCenterStateResponse> GetStateAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(CurrentState);

        public Task<ImportCenterPreviewOutcome> PreviewAsync(
            Stream content,
            string fileName,
            ImportKind kind,
            string schoolYear,
            string? institutionCode = null,
            string? institutionName = null,
            CancellationToken ct = default) =>
            Task.FromResult(NextPreviewOutcome ?? throw new InvalidOperationException("No preview configured."));

        public Task<ImportCenterCommitOutcome> CommitAsync(
            ImportCenterCommitRequest request,
            string operationId,
            CancellationToken ct = default)
        {
            RecordedCommits.Add((request, operationId));
            if (CommitBehavior is not null)
            {
                return Task.FromResult(CommitBehavior(request, operationId));
            }

            return Task.FromResult(NextCommitOutcome ?? new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(request.Kind, "file.xlsx", 1, 0, [], ImportSaveState.FullySaved),
                    []),
                Failure: null));
        }

        public Task<ImportCenterCommitOutcome> CommitMassarRosterAsync(
            MassarRosterStagedCommitRequest request,
            string operationId,
            CancellationToken ct = default)
        {
            RecordedMassarCommits.Add((request, operationId));
            if (MassarCommitBehavior is not null)
            {
                return Task.FromResult(MassarCommitBehavior(request, operationId));
            }

            return Task.FromResult(NextCommitOutcome ?? new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(ImportKind.MassarStudents, "massar-roster.xlsx", 2, 0, [], ImportSaveState.FullySaved),
                    []),
                Failure: null));
        }

        public Task<GradeUndoResult> UndoGradeImportAsync(
            string schoolYear,
            int batchId,
            string operationId,
            CancellationToken ct = default)
        {
            RecordedUndos.Add((schoolYear, batchId, operationId));
            return Task.FromResult(new GradeUndoResult(Undone: true, batchId, InsertedDeleted: 2, UpdatedRestored: 1));
        }

        public Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
            ImportDepartedStatusRequest request,
            string operationId,
            CancellationToken ct = default)
        {
            RecordedDepartedUpdates.Add((request, operationId));
            return Task.FromResult(new ImportDepartedStatusResponse(request.Items.Count));
        }

        public Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
            string schoolYear,
            bool reopen,
            string? reason,
            string operationId,
            CancellationToken ct = default)
        {
            RecordedYearTransitions.Add((schoolYear, reopen, reason, operationId));
            string previous = CurrentState.SchoolYearState;
            string next = reopen ? "reopened" : "closed";
            CurrentState = CurrentState with
            {
                SchoolYearState = next,
                ReopenUntilUtc = reopen ? FixedNow.UtcDateTime.AddHours(24) : null,
            };
            return Task.FromResult(new CalendarYearTransitionResponse(schoolYear, previous, next, ConfigVersion: 2));
        }
    }

    private sealed class AlwaysConfirmPrompts : IUserPrompts
    {
        public Task<bool> ConfirmAsync(string title, string message, CancellationToken ct = default) =>
            Task.FromResult(true);

        public void Toast(string message, bool isError = false)
        {
        }
    }

    private sealed class SilentMessageService : IMessageService
    {
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => NoOpLoadingHandle.Instance;
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult(new ConfirmResult(Confirmed: true, Input: "تصحيح إداري", Dismissed: false));
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => Task.FromResult(0);
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }

        private sealed class NoOpLoadingHandle : ILoadingHandle
        {
            public static readonly NoOpLoadingHandle Instance = new();
            public void Update(string message) { }
            public void Dispose() { }
        }
    }

    private sealed class StaticSchoolYearProvider(string activeYear) : ISchoolYearProvider
    {
        private string _active = activeYear;
        public event Action<string>? ActiveYearChanged;
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([_active]);
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(_active);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            _active = schoolYear;
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    [SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "DispatchProxy requires an unsealed base type for runtime proxy subclass generation.")]
    public class ThrowingProxy : DispatchProxy
    {
        public static T Create<T>() where T : class => DispatchProxy.Create<T, ThrowingProxy>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException($"Local service {targetMethod?.DeclaringType?.Name}.{targetMethod?.Name} must not be called in Pilot mode.");
    }

    private sealed class StaticActorProvider(ActorContext context) : IActorProvider
    {
        public ActorContext Current { get; } = context;
    }

    private sealed class StubPilotClient : IPencil2PilotClient
    {
        public string? SessionToken { get; set; }
        public string? ActiveCycleCode { get; set; } = CycleCodes.Collegial;
        public string? SelectedSchoolYear { get; set; } = "2026/2027";
        public string AppVersion { get; set; } = "0.1.0";
        public long LastObservedConfigVersion { get; private set; } = 1;
        public event Action<long>? ConfigVersionChanged { add { } remove { } }
        public string Role { get; set; } = Roles.Directeur;

        public Task<HealthStatusResponse> GetHealthAsync(CancellationToken ct = default) =>
            Task.FromResult(new HealthStatusResponse("Healthy", "Sqlite", FixedNow, 1));

        public Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
        {
            SessionToken = "stub-session-token";
            SessionInfoDto session = new(
                1,
                request.UserName,
                $"{request.UserName}@school.ma",
                Role,
                MustChangePassword: false,
                [CycleCodes.Collegial, CycleCodes.Qualifiant],
                SelectedSchoolYear ?? "2026/2027",
                ConfigVersion: 1);
            return Task.FromResult(new LoginResponse(SessionToken, DateTimeOffset.UtcNow.AddHours(8), session));
        }

        public Task LogoutAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<SessionInfoDto> GetMeAsync(CancellationToken ct = default) =>
            Task.FromResult(new SessionInfoDto(
                1,
                "principal",
                "principal@school.ma",
                Role,
                MustChangePassword: false,
                [CycleCodes.Collegial],
                SelectedSchoolYear ?? "2026/2027",
                LastObservedConfigVersion));

        public Task<StudentListResponse> ListStudentsAsync(StudentListRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<StudentSearchResponse> SearchStudentsAsync(StudentSearchRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();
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
            Task.FromResult(new CorrectionPrepareResponse("corr-token", FixedNow.UtcDateTime.AddMinutes(10)));
        public Task<CalendarYearsOverviewResponse> GetCalendarYearsAsync(CancellationToken ct = default) =>
            Task.FromResult(new CalendarYearsOverviewResponse(CycleCodes.Collegial, SelectedSchoolYear, 1, [], []));
        public Task<SettingsBootstrapResponse> GetSettingsBootstrapAsync(CancellationToken ct = default) =>
            Task.FromResult(new SettingsBootstrapResponse(
                ActiveCycleCode ?? CycleCodes.Collegial,
                Role,
                ConfigVersion: 1,
                "ثانوية الأمل",
                "أكاديمية الرباط",
                "مديرية الصخيرات",
                "12345X",
                ["students-list", "settings-imports"],
                [Capability.ImportWrite.Name, Capability.YearReopen.Name, Capability.SchoolSettingsWrite.Name])
            {
                SupportedPages = ["settings-imports", "students-roster-preview"],
            });
    }

    [Fact]
    public async Task PilotMassarRosterPreviewSupportsAllowedSchoolNameSuggestionAndRequiresExplicitChoiceOrCancel()
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            new SessionContext(),
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        MassarRosterStagedPreviewResponse previewWithSuggestion = new(
            MassarRosterStagedPreviewResponse.PreviewOutcome,
            "upload-suggest",
            "massar-roster.xlsx",
            "sha-suggest",
            CycleCodes.Collegial,
            "2026/2027",
            ImportTargetKinds.MassarRoster,
            "stage-token-suggest",
            TotalRows: 2,
            AcceptedRows: 2,
            RejectedRows: 0,
            WarningCount: 1,
            RejectsTruncated: false,
            WarningsTruncated: false,
            Rejects: [],
            Warnings: [new MassarRosterPreviewIssue(0, ImportErrorCodes.InstitutionCodeMismatch, "الاسم المستخرج يختلف عن الاسم الحالي")],
            Scope: new MassarRosterPreviewScope(2, ["1AC-1"], []))
        {
            DestinationSchoolCode = "12345X",
            DestinationSchoolName = null,
            DestinationStatus = "Allowed",
            IsDestinationSchoolNameProvisional = true,
            SchoolNameSuggestion = new SchoolNameSuggestionDto(
                CurrentSchoolName: string.Empty,
                ExtractedSchoolName: "ثانوية النخيل التأهيلية",
                SourceLabel: "ورقة التلاميذ",
                CanApply: true),
        };

        FakeImportCenterPilotGateway gateway = new();
        using PilotMassarRosterPreviewViewModel vm = new(
            new FakePilotPreviewClient(previewWithSuggestion),
            pilot,
            new RecordingErrorSink(),
            localizer: new ResxLocalizer(),
            filePicker: () => "massar-roster.xlsx",
            openRead: _ => new MemoryStream([1, 2, 3]),
            importGateway: gateway);

        vm.ChooseFileCommand.Execute(null);
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);

        // Preview alone must never commit; preflight name warning must not block Allowed destination.
        Assert.Empty(gateway.RecordedMassarCommits);
        Assert.True(vm.HasSchoolNameSuggestion);
        Assert.Equal(SchoolNameUpdateAction.KeepCurrent, vm.SelectedSchoolNameAction);

        vm.ChangesConfirmed = true;
        Assert.True(vm.CanCommit);

        // Selecting EditManually requires a non-empty, non-placeholder school name.
        vm.IsEditManualSchoolName = true;
        Assert.False(vm.CanCommit);
        vm.ManualSchoolNameInput = SchoolIdentity.UnsetDisplayLabel;
        Assert.False(vm.CanCommit);

        // Choosing AdoptExtracted sends AdoptExtracted decision at commit.
        vm.IsAdoptExtractedSchoolName = true;
        vm.ChangesConfirmed = true;
        Assert.True(vm.CanCommit);

        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
        Assert.Single(gateway.RecordedMassarCommits);
        Assert.Equal(
            SchoolNameUpdateAction.AdoptExtracted,
            gateway.RecordedMassarCommits[0].Request.SchoolNameDecision?.Action);
    }

    [Fact]
    public async Task ImportCenterViewModelClearsSuggestionOnCloseWithoutCommitAndPreservesResultAcrossNameRefresh()
    {
        var initial = new FakeImportCenterPilotGateway().CurrentState with
        {
            InstitutionName = "الاسم المؤقت",
            StudentsCount = 10,
            AvailableKinds = [ImportKind.Grades],
        };
        var (vm, gateway, _) = await CreatePilotViewModelAsync("2026/2027", initial);
        vm.OpenFileStream = _ => new MemoryStream([1, 2, 3, 4]);
        gateway.NextPreviewOutcome = new ImportCenterPreviewOutcome(
            new ImportCenterStagedPreviewResponse(
                ImportCenterStagedPreviewResponse.PreviewOutcome,
                "u-1",
                ImportKind.Grades,
                "notes.xlsx",
                "sha-notes",
                CycleCodes.Collegial,
                "2026/2027",
                "import-center",
                "tok-notes",
                new ImportReviewReport(
                    ImportKind.Grades,
                    "notes.xlsx",
                    10,
                    10,
                    [],
                    [],
                    true)
                {
                    Warnings = [new RowReject(0, ImportErrorCodes.InstitutionCodeMismatch, "الاسم المؤقت != ثانوية الفتح")],
                })
            {
                DestinationSchoolCode = "12345X",
                DestinationSchoolName = "الاسم المؤقت",
                DestinationStatus = "Allowed",
                IsDestinationSchoolNameProvisional = true,
                SchoolNameSuggestion = new SchoolNameSuggestionDto(
                    "الاسم المؤقت",
                    "ثانوية الفتح",
                    "البيانات الوصفية لـ NotesCC",
                    true),
            },
            null);
        gateway.CommitBehavior = (request, _) =>
        {
            string currentInstitutionName = request.SchoolNameDecision?.ManualSchoolName ?? "ثانوية الفتح";
            gateway.CurrentState = gateway.CurrentState with { InstitutionName = currentInstitutionName };
            return new ImportCenterCommitOutcome(
                new ImportCenterCommitResponse(
                    ImportCenterCommitResponse.CommittedOutcome,
                    new ImportCommitResult(ImportKind.Grades, "notes.xlsx", 10, 0, [], ImportSaveState.FullySaved),
                    [])
                {
                    UpdatedSchoolName = currentInstitutionName,
                },
                null);
        };


        await vm.RefreshStateAsync();
        vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.Grades);
        vm.SetNavigationParameter(ImportKind.Grades);
        vm.OpenImportCommand.Execute(null);
        vm.FilePath = "notes.xlsx";

        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
        Assert.True(vm.HasSchoolNameSuggestion);
        vm.ChangesConfirmed = true;
        Assert.True(vm.CanCommit);
        Assert.Empty(gateway.RecordedCommits);

        // Cancelling/closing before commit leaves gateway untouched and clears suggestion.
        vm.CloseImportCommand.Execute(null);
        Assert.False(vm.HasSchoolNameSuggestion);
        Assert.Empty(gateway.RecordedCommits);

        // Re-preview and commit with AdoptExtracted; refresh updating Context.InstitutionName must preserve ImportResult.
        vm.SelectedCard = vm.Cards.First(c => c.Kind == ImportKind.Grades);
        vm.SetNavigationParameter(ImportKind.Grades);
        vm.OpenImportCommand.Execute(null);
        vm.FilePath = "notes.xlsx";
        await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);
        vm.IsAdoptExtractedSchoolName = true;
        vm.ChangesConfirmed = true;
        await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

        Assert.Single(gateway.RecordedCommits);
        Assert.Equal(SchoolNameUpdateAction.AdoptExtracted, gateway.RecordedCommits[0].Request.SchoolNameDecision?.Action);
        Assert.NotNull(vm.ImportResult);
        Assert.Equal(ImportSaveState.FullySaved, vm.ImportResult!.SaveState);
        Assert.Equal("ثانوية الفتح", vm.Context.InstitutionName);
    }
}
