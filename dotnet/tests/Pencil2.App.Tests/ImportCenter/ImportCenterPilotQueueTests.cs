using System.Net;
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

public sealed class ImportCenterPilotQueueTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task PilotGradesQueuePreviewsSequentiallyAndAdvancesOnlyAfterConfirmedCommit()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            string[] paths = QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx");

            await vm.LoadFilesAsync(paths);

            Assert.True(vm.HasPilotQueue);
            Assert.True(vm.IsPilotQueueInProgress);
            Assert.False(vm.HasBatch);
            Assert.Empty(vm.BatchFiles);
            Assert.False(vm.HasAbsenceBatch);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(1, vm.ActivePilotQueueItem!.Index);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem.Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[1].Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[2].Status);
            Assert.Contains("1 من 3", vm.PilotQueueProgressText);
            Assert.Equal(0d, vm.PilotQueueProgress);
            Assert.True(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(2, vm.ActivePilotQueueItem!.Index);
            Assert.Equal(1d / 3, vm.PilotQueueProgress);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem.Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[2].Status);
            Assert.Equal(1, vm.PilotQueueCommittedCount);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);
            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades2.xlsx", "grades3.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(1, gateway.MaxActivePreviews);
            Assert.Equal(
                ["stage-grades1", "stage-grades2", "stage-grades3"],
                gateway.Commits.Select(commit => commit.Request.StageToken));
            Assert.All(vm.PilotQueueFiles, file =>
                Assert.Equal(PilotQueueFileStatus.Committed, file.Status));
            Assert.Null(vm.ActivePilotQueueItem);
            Assert.False(vm.IsPilotQueueInProgress);
            Assert.Equal(3, vm.PilotQueueCommittedCount);
            Assert.Equal(1d, vm.PilotQueueProgress);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueCountsReflectLiveStatesForOfficeTelemetry()
    {
        (ImportCenterViewModel vm, _, _) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            Assert.Null(vm.BuildPilotQueueCounts());

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            OfficeImportQueueCounts counts = Assert.IsType<OfficeImportQueueCounts>(vm.BuildPilotQueueCounts());
            Assert.Equal(2, counts.Pending);
            Assert.Equal(1, counts.AwaitingReview);
            Assert.Equal(0, counts.Previewing);
            Assert.Equal(0, counts.Committed);
            Assert.Equal(0, counts.Failed);
            Assert.Equal(0, counts.Uncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueRequiresPerFileConfirmationAndNeverAdvancesPastUnconfirmedReview()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.PreviewBehavior = (fileName, kind) =>
                ReadyPreview(fileName, kind, changed: fileName == "grades1.xlsx" ? 3 : 0);

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.True(vm.RequiresChangeConfirmation);
            Assert.False(vm.CanCommit);

            vm.ChangesConfirmed = true;
            Assert.True(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.True(gateway.Commits[0].Request.ChangesConfirmed);
            Assert.Equal(2, vm.ActivePilotQueueItem!.Index);
            Assert.False(vm.ChangesConfirmed);
            Assert.True(vm.CanCommit);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueSkipAdvancesExplicitlyPastBlockedPreviewWithoutCommittingIt()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.PreviewBehavior = (fileName, kind) => fileName == "grades1.xlsx"
                ? new ImportCenterPreviewOutcome(
                    null,
                    new ImportFailure(
                        ImportErrorCodes.TemplateUnknown,
                        ImportSaveState.NoneSaved,
                        fileName,
                        []))
                : ReadyPreview(fileName, kind);

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Blocked, vm.PilotQueueFiles[0].Status);
            Assert.False(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Skipped, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Single(gateway.Commits);
            Assert.Equal("stage-grades2", gateway.Commits[0].Request.StageToken);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueCancelRemainingCancelsPendingButKeepsActiveReviewCommittable()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            vm.CancelPilotQueueRemainingCommand.Execute(null);

            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[1].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[2].Status);
            Assert.Equal(2, vm.PilotQueueCancelledCount);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.IsPilotQueueInProgress);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueStopsOnUncertainCommitAndManualRetryReusesOperationId()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            int attempt = 0;
            gateway.CommitBehavior = (request, _) =>
            {
                attempt++;
                return attempt == 1
                    ? throw new HttpRequestException("transient server timeout")
                    : SuccessCommit(request);
            };

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.True(vm.IsCommitOutcomeUncertain);
            Assert.Equal(PilotQueueFileStatus.Uncertain, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.SkipPilotQueueFileCommand.CanExecute(null));

            Assert.False(vm.CanEditPilotQueueConfirmation);
            Assert.False(vm.PickFileCommand.CanExecute(null));
            Assert.False(vm.ResetImportCommand.CanExecute(null));
            vm.ChangesConfirmed = true;
            vm.AcknowledgeStaleFile = true;
            vm.HandleFileDrop(QueuePaths("replacement.xlsx"));
            await vm.LoadFilesAsync(QueuePaths("replacement.xlsx"));
            Assert.True(vm.IsCommitOutcomeUncertain);
            Assert.False(vm.ChangesConfirmed);
            Assert.False(vm.AcknowledgeStaleFile);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Uncertain, vm.PilotQueueFiles[0].Status);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(2, gateway.Commits.Count);
            Assert.Equal(gateway.Commits[0].OperationId, gateway.Commits[1].OperationId);
            Assert.Equal(gateway.Commits[0].Request, gateway.Commits[1].Request);
            Assert.True(vm.CanEditPilotQueueConfirmation);
            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.IsCommitOutcomeUncertain);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueStopsOnDefinitiveCommitFailureUntilExplicitSkip()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.CommitBehavior = (request, _) => request.StageToken == "stage-grades1"
                ? new ImportCenterCommitOutcome(
                    null,
                    new ImportFailure(
                        ImportErrorCodes.Unknown,
                        ImportSaveState.NoneSaved,
                        "grades1.xlsx",
                        []))
                : SuccessCommit(request);

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.False(vm.IsCommitOutcomeUncertain);
            Assert.Equal(PilotQueueFileStatus.Failed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Skipped, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx", "grades2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Theory]
    [InlineData("year")]
    [InlineData("cycle")]
    [InlineData("actor")]
    public async Task PilotQueueLatePreviewResultIgnoredAfterContextChange(string change)
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, MutableActorProvider actor) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.GatedFileName = "grades1.xlsx";

            Task load = vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            Task started = await Task.WhenAny(
                gateway.PreviewStarted.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.Same(gateway.PreviewStarted.Task, started);

            vm.Context = change switch
            {
                "year" => vm.Context with { SchoolYear = "2025/2026" },
                "cycle" => vm.Context with { CycleCode = CycleCodes.Primary },
                _ => vm.Context with { ActorUserId = 2 },
            };
            if (change == "actor")
            {
                actor.Current = new ActorContext(
                    2,
                    CycleCodes.Collegial,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur },
                    "principal");
            }

            Assert.False(vm.HasPilotQueue);

            gateway.PreviewGate.TrySetResult();
            await load.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.False(vm.HasPilotQueue);
            Assert.Null(vm.ActivePilotQueueItem);
            Assert.Null(vm.Review);
            Assert.Empty(gateway.Commits);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueRefusesSelectionAboveBoundWithoutPreviewingAnyFile()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            string[] paths = Enumerable.Range(1, ImportCenterViewModel.PilotQueueMaxFiles + 1)
                .Select(index => $@"C:\fake\pilot-queue\grades{index}.xlsx")
                .ToArray();

            await vm.LoadFilesAsync(paths);

            Assert.False(vm.HasPilotQueue);
            Assert.Empty(gateway.PreviewFileNames);
            Assert.Empty(gateway.Commits);
            Assert.Contains("الحد الأقصى", vm.FailureMessage);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotSingleFileLoadStillUsesSingleFlowWithoutQueue()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx"));

            Assert.False(vm.HasPilotQueue);
            Assert.Empty(vm.PilotQueueFiles);
            Assert.NotNull(vm.Review);
            Assert.True(vm.CanCommit);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Single(gateway.Commits);
            Assert.False(vm.HasPilotQueue);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotAbsencesQueueUsesServerPreviewSequentiallyWithoutLocalBatch()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Absences);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("absences1.xlsx", "absences2.xlsx"));

            Assert.True(vm.HasPilotQueue);
            Assert.False(vm.HasAbsenceBatch);
            Assert.Empty(vm.AbsenceBatchFiles);
            Assert.Equal([ImportKind.Absences], gateway.PreviewKinds);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal([ImportKind.Absences, ImportKind.Absences], gateway.PreviewKinds);
            Assert.Equal(["absences1.xlsx", "absences2.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(ImportKind.Absences, gateway.Commits[0].Request.Kind);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotMultipleFilesForNonQueueKindStillRefusedWithoutQueue()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.MassarStudents);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("massar1.xlsx", "massar2.xlsx"));

            Assert.False(vm.HasPilotQueue);
            Assert.Empty(gateway.PreviewFileNames);
            Assert.Contains("PILOT_WRITE_NOT_SUPPORTED", vm.FailureMessage);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueBlocksSecondCommitOfContentAlreadyCommittedInSameQueue()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            gateway.PreviewBehavior = (fileName, kind) => ReadyPreview(
                fileName,
                kind,
                sha: fileName == "grades3.xlsx" ? "sha-other" : "sha-same");

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            await ((IAsyncRelayCommand)vm.CommitCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.Committed, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Duplicate, vm.PilotQueueFiles[1].Status);
            Assert.False(vm.CanCommit);
            Assert.Single(gateway.Commits);

            await ((IAsyncRelayCommand)vm.SkipPilotQueueFileCommand).ExecuteAsync(null);

            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.ActivePilotQueueItem!.Status);
            Assert.Equal("grades3.xlsx", vm.ActivePilotQueueItem.FileName);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueuePreviewRetryRepreviewsOnlyTheActiveFile()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            int grades1Previews = 0;
            gateway.PreviewBehavior = (fileName, kind) =>
            {
                if (fileName != "grades1.xlsx")
                {
                    return ReadyPreview(fileName, kind);
                }

                grades1Previews++;
                return grades1Previews == 1
                    ? new ImportCenterPreviewOutcome(
                        null,
                        new ImportFailure(
                            ImportErrorCodes.FileReadError,
                            ImportSaveState.NoneSaved,
                            fileName,
                            []))
                    : ReadyPreview(fileName, kind);
            };

            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));

            Assert.Equal(PilotQueueFileStatus.Blocked, vm.PilotQueueFiles[0].Status);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);

            await ((IAsyncRelayCommand)vm.PreviewCommand).ExecuteAsync(null);

            Assert.Equal(["grades1.xlsx", "grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Pending, vm.PilotQueueFiles[1].Status);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Fact]
    public async Task PilotQueueClosingScreenCancelsPendingWaitingOnly()
    {
        (ImportCenterViewModel vm, FakePilotQueueGateway gateway, _) =
            await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        try
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx", "grades3.xlsx"));

            vm.CloseImportCommand.Execute(null);

            Assert.False(vm.IsImportDialogOpen);
            Assert.Equal(PilotQueueFileStatus.AwaitingReview, vm.PilotQueueFiles[0].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[1].Status);
            Assert.Equal(PilotQueueFileStatus.Cancelled, vm.PilotQueueFiles[2].Status);
        }
        finally
        {
            vm.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AccountChangeWithoutDestinationRefreshInvalidatesQueue(bool duringPreview)
    {
        var (vm, gateway, actor) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        using (vm)
        {
            if (duringPreview)
            {
                gateway.GatedFileName = "grades1.xlsx";
            }

            Task load = vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await (duringPreview ? gateway.PreviewStarted.Task : load).WaitAsync(TimeSpan.FromSeconds(10));
            actor.Current = actor.Current with { UserId = 2 };
            gateway.PreviewGate.TrySetResult();
            await load.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(vm.CanCommit);
            await vm.CommitAsync(default);
            Assert.False(vm.HasPilotQueue);
            Assert.Null(vm.Review);
            Assert.Empty(gateway.Commits);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowPreviewCanBeCancelledBeforeGatewayResponds(bool close)
    {
        var (vm, gateway, _) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        using (vm)
        {
            gateway.GatedFileName = "grades1.xlsx";
            Task load = vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await gateway.PreviewStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            try
            {
                Assert.True(vm.IsBusy);
                Assert.False(vm.ShowImportBusyOverlay);
                var command = close ? vm.CloseImportCommand : vm.CancelPilotQueueRemainingCommand;
                Assert.True(command.CanExecute(null));
                command.Execute(null);
                Assert.Equal(2, vm.PilotQueueCancelledCount);
            }
            finally
            {
                gateway.PreviewGate.TrySetResult();
            }

            await load.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(vm.IsBusy);
            Assert.Null(vm.Review);
            Assert.False(vm.CanCommit);
            Assert.Equal(["grades1.xlsx"], gateway.PreviewFileNames);
            Assert.Empty(gateway.Commits);
        }
    }

    [Fact]
    public async Task SingleFileReplacesQueueAndCommitsOnlyTheNewPreview()
    {
        var (vm, gateway, _) = await CreatePilotQueueViewModelAsync(ImportKind.Grades);
        using (vm)
        {
            await vm.LoadFilesAsync(QueuePaths("grades1.xlsx", "grades2.xlsx"));
            await vm.LoadFilesAsync(QueuePaths("replacement.xlsx"));
            Assert.Equal(["grades1.xlsx", "replacement.xlsx"], gateway.PreviewFileNames);
            Assert.False(vm.HasPilotQueue);
            Assert.True(vm.CanCommit);
            await vm.CommitAsync(default);
            Assert.Equal("stage-replacement", Assert.Single(gateway.Commits).Request.StageToken);
        }
    }

    private static string[] QueuePaths(params string[] names) =>
        names.Select(name => $@"C:\fake\pilot-queue\{name}").ToArray();

    private static ImportCenterPreviewOutcome ReadyPreview(
        string fileName,
        ImportKind kind,
        string? sha = null,
        bool canCommit = true,
        int changed = 0)
    {
        string fullName = Path.GetFileName(fileName);
        string suffix = Path.GetFileNameWithoutExtension(fullName);
        ImportReviewReport review = new(
            kind,
            fullName,
            TotalRows: 10,
            ValidRows: 10,
            Rejects: [],
            UnmappableCodes: [],
            CanCommit: canCommit)
        {
            Diff = changed > 0
                ? new GradeDiff(
                    "1AC-1",
                    ["الفرض الأول"],
                    New: 0,
                    Changed: changed,
                    Unchanged: 10 - changed,
                    Kept: 0,
                    RejectedCells: 0,
                    Changes: [])
                : null,
        };

        return new ImportCenterPreviewOutcome(
            new ImportCenterStagedPreviewResponse(
                ImportCenterStagedPreviewResponse.PreviewOutcome,
                $"upload-{suffix}",
                kind,
                fullName,
                sha ?? $"sha-{suffix}",
                CycleCodes.Collegial,
                "2026/2027",
                kind == ImportKind.Grades ? ImportTargetKinds.Grades : ImportTargetKinds.Absences,
                $"stage-{suffix}",
                review),
            Failure: null);
    }

    private static ImportCenterCommitOutcome SuccessCommit(ImportCenterCommitRequest request) => new(
        new ImportCenterCommitResponse(
            ImportCenterCommitResponse.CommittedOutcome,
            new ImportCommitResult(
                request.Kind,
                request.StageToken,
                CommittedRows: 1,
                SkippedRows: 0,
                Rejects: [],
                ImportSaveState.FullySaved)
            {
                ImportBatchId = 100,
            },
            DepartedStudents: []),
        Failure: null);

    private static async Task<(ImportCenterViewModel ViewModel, FakePilotQueueGateway Gateway, MutableActorProvider Actor)>
        CreatePilotQueueViewModelAsync(ImportKind cardKind)
    {
        StubPilotClient stub = new() { Role = Roles.Directeur };
        Uri server = new("https://staging.example.test/");
        SessionContext actorContext = new();
        PilotSessionState pilot = new(
            new ServerPilotOptions(Enabled: true, BaseUrl: server.AbsoluteUri),
            actorContext,
            _ => stub);
        await pilot.LoginAsync(server, "principal", "Pass123!");
        await pilot.RefreshBootstrapAsync();
        pilot.SyncDestination(CycleCodes.Collegial, "2026/2027");

        FakePilotQueueGateway gateway = new()
        {
            CurrentState = new ImportCenterStateResponse(
                CycleCodes.Collegial,
                "2026/2027",
                "12345X",
                "ثانوية الأمل",
                "active",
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
                AvailableKinds: [ImportKind.Grades, ImportKind.Absences, ImportKind.MassarStudents],
                Attempts: [],
                AuditLogs: [],
                UndoableGradeBatchIds: []),
        };

        MutableActorProvider actorProvider = new(new ActorContext(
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
            ImportCenterPilotModeTests.ThrowingProxy.Create<IStudentRepository>(),
            ImportCenterPilotModeTests.ThrowingProxy.Create<IStudentYearClear>(),
            ImportCenterPilotModeTests.ThrowingProxy.Create<ISchoolIdentityStore>(),
            actorProvider,
            ImportCenterPilotModeTests.ThrowingProxy.Create<IAuditReader>(),
            new AlwaysConfirmPrompts(),
            new ResxLocalizer(),
            new StaticSchoolYearProvider("2026/2027"),
            new RecordingErrorSink(),
            gradeUndo: ImportCenterPilotModeTests.ThrowingProxy.Create<IGradeImportUndo>(),
            messages: new SilentMessageService(),
            clock: new FakeTimeProvider(FixedNow),
            schoolCalendar: ImportCenterPilotModeTests.ThrowingProxy.Create<ISchoolCalendar>(),
            pilotGateway: gateway,
            pilotSession: pilot);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.First(card => card.Kind == cardKind);
        vm.OpenFileStream = _ => new MemoryStream([1, 2, 3]);

        return (vm, gateway, actorProvider);
    }

    private sealed class MutableActorProvider(ActorContext initial) : IActorProvider
    {
        public ActorContext Current { get; set; } = initial;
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

    private sealed class FakePilotQueueGateway : IImportCenterPilotGateway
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
            [ImportKind.Grades],
            [],
            [],
            []);

        public List<string> PreviewFileNames { get; } = [];
        public List<ImportKind> PreviewKinds { get; } = [];
        public List<(ImportCenterCommitRequest Request, string OperationId)> Commits { get; } = [];

        public Func<string, ImportKind, ImportCenterPreviewOutcome>? PreviewBehavior { get; set; }
        public Func<ImportCenterCommitRequest, string, ImportCenterCommitOutcome>? CommitBehavior { get; set; }
        public string? GatedFileName { get; set; }
        public TaskCompletionSource PreviewStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PreviewGate { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int MaxActivePreviews { get; private set; }

        private int _activePreviews;

        public Task<ImportCenterStateResponse> GetStateAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(CurrentState);

        public async Task<ImportCenterPreviewOutcome> PreviewAsync(
            Stream content,
            string fileName,
            ImportKind kind,
            string schoolYear,
            string? institutionCode = null,
            string? institutionName = null,
            CancellationToken ct = default)
        {
            int active = Interlocked.Increment(ref _activePreviews);
            MaxActivePreviews = Math.Max(MaxActivePreviews, active);
            PreviewFileNames.Add(fileName);
            PreviewKinds.Add(kind);
            try
            {
                if (string.Equals(fileName, GatedFileName, StringComparison.Ordinal))
                {
                    PreviewStarted.TrySetResult();
                    await PreviewGate.Task.ConfigureAwait(false);
                }

                return PreviewBehavior?.Invoke(fileName, kind) ?? ReadyPreview(fileName, kind);
            }
            finally
            {
                Interlocked.Decrement(ref _activePreviews);
            }
        }

        public Task<ImportCenterCommitOutcome> CommitAsync(
            ImportCenterCommitRequest request,
            string operationId,
            CancellationToken ct = default)
        {
            Commits.Add((request, operationId));
            return Task.FromResult(CommitBehavior?.Invoke(request, operationId) ?? SuccessCommit(request));
        }

        public Task<ImportCenterCommitOutcome> CommitMassarRosterAsync(
            MassarRosterStagedCommitRequest request,
            string operationId,
            CancellationToken ct = default) =>
            Task.FromResult(SuccessCommit(
                new ImportCenterCommitRequest(request.StageToken, ImportKind.MassarStudents)));

        public Task<GradeUndoResult> UndoGradeImportAsync(
            string schoolYear,
            int batchId,
            string operationId,
            CancellationToken ct = default) =>
            Task.FromResult(new GradeUndoResult(Undone: true, batchId, InsertedDeleted: 0, UpdatedRestored: 0));

        public Task<ImportDepartedStatusResponse> UpdateDepartedStatusAsync(
            ImportDepartedStatusRequest request,
            string operationId,
            CancellationToken ct = default) =>
            Task.FromResult(new ImportDepartedStatusResponse(request.Items.Count));

        public Task<CalendarYearTransitionResponse> TransitionSchoolYearAsync(
            string schoolYear,
            bool reopen,
            string? reason,
            string operationId,
            CancellationToken ct = default)
        {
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
        public Task<CorrectionPrepareResponse> CorrectAbsenceDayAsync(CorrectionPrepareRequest request, CancellationToken ct = default) =>
            Task.FromResult(new CorrectionPrepareResponse(SessionToken ?? "corr-token", FixedNow.UtcDateTime.AddMinutes(10)));
        public Task<CorrectionPrepareResponse> PrepareCorrectionAsync(CorrectionPrepareRequest request, CancellationToken ct = default) =>
            Task.FromResult(new CorrectionPrepareResponse(SessionToken ?? "corr-token", FixedNow.UtcDateTime.AddMinutes(10)));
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
}
