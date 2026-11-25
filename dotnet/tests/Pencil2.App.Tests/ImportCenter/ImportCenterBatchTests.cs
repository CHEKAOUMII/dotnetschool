using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Session;
using Pencil2.App.ImportCenter;
using Pencil2.App.Services;
using Pencil2.App.Settings;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.NotesCc;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Xunit;

namespace Pencil2.App.Tests.ImportCenter;

/// <summary>
/// Task 9: one Grades batch path for several files/folders (design §8). Every test
/// uses generated/synthetic files; no real Massar export is ever read here.
/// </summary>
public sealed class ImportCenterBatchTests : IDisposable
{
    private const string Password = "Adm1n-passw0rd!";
    private readonly string _folder = Path.Combine(
        Path.GetTempPath(), $"pencil2-batch-{Guid.NewGuid():N}");

    public ImportCenterBatchTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task GroupsFilesByYearAndCycleAndPreviewsOnlyTheActiveGroup()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();

        string current1 = CreateFile("current-1.xlsx");
        string current2 = CreateFile("current-2.xlsx");
        string other = CreateFile("other.xlsx");

        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [current1] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [current2] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
            [other] = Identity("1APIC-1", "0019", "2AC", "2027/2028", "18"),
        });
        var pipeline = CreatePipeline(host, path => Metadata(
            year: path == other ? "2027/2028" : "2026/2027",
            yearId: path == other ? "18" : "17",
            section: path == current2 ? "1APIC-2" : "1APIC-1"));
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe, new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);

        await vm.LoadFilesAsync([current1, current2, other]);

        Assert.Equal(3, vm.BatchFiles.Count);
        Assert.NotNull(vm.ActiveBatchGroup);
        Assert.Equal("2026/2027", vm.ActiveBatchGroup!.SchoolYear);
        Assert.Equal(2, vm.ActiveBatchGroup.FileCount);
        BatchGroupItem group = Assert.Single(vm.OtherBatchGroups);
        Assert.Equal("2027/2028", group.SchoolYear);
        Assert.Equal(CycleCodes.Collegial, group.CycleCode);
        Assert.True(group.CanSwitch);
        Assert.True(group.HasStudentsNote);
        Assert.Equal(localizer.GetString("Import_Batch_Status_Ready"), vm.BatchFiles[0].StatusText);
        Assert.Equal(localizer.GetString("Import_Batch_Status_Ready"), vm.BatchFiles[1].StatusText);
        Assert.Equal(localizer.GetString("Import_Batch_Status_Pending"), vm.BatchFiles[2].StatusText);
        Assert.Null(vm.FailureMessage);
    }

    [Fact]
    public async Task BatchOtherGroupShowsHeaderGuidanceAndNoInlineSwitchButton()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();

        string current = CreateFile("current.xlsx");
        string other = CreateFile("other.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [current] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [other] = Identity("1APIC-2", "0019", "2AC", "2027/2028", "18"),
        });
        var pipeline = CreatePipeline(host, path => Metadata(
            year: path == other ? "2027/2028" : "2026/2027",
            yearId: path == other ? "18" : "17",
            section: path == other ? "1APIC-2" : "1APIC-1"));
        var slot = new ImportResumeSlot();
        var switcher = new FakeDestinationSwitcher(result: true);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            switcher, slot);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([current, other]);

        BatchGroupItem group = Assert.Single(vm.OtherBatchGroups);
        Assert.True(group.IsBannerVisible);
        Assert.True(group.CanSwitch);
        Assert.False(group.IsSwitchButtonVisible);
        Assert.True(group.IsGuidanceVisible);
        Assert.Equal(localizer.GetString("Import_Switch_HeaderGuidance"), group.HeaderGuidanceText);
        Assert.False(vm.SwitchToGroupCommand.CanExecute(group));
        Assert.Null(slot.Take(TimeSpan.FromMinutes(5)));
        Assert.Empty(switcher.Calls);
    }

    [Fact]
    public async Task NewestFileWinsAndOlderCopiesAreMarkedDuplicate()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string older = CreateFile("notes_1APIC-1_0019_01102024120000.xlsx");
        string oldest = CreateFile("notes_1APIC-1_0019_01092024120000.xlsx");
        string newest = CreateFile("notes_1APIC-1_0019_02102024120000.xlsx");

        NotesCcIdentity identity = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [older] = identity,
            [oldest] = identity,
            [newest] = identity,
        });
        var pipeline = CreatePipeline(host, _ => Metadata(year: "2026/2027", yearId: "17"));
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([older, oldest, newest]);

        BatchFileItem winner = vm.BatchFiles.Single(file => file.Path == newest);
        Assert.Equal(BatchFileStatus.Ready, winner.Status);
        Assert.Equal(1, vm.BatchReadyCount);
        Assert.Equal(2, vm.BatchDuplicateCount);
        Assert.All(
            vm.BatchFiles.Where(file => file.Path != newest),
            duplicate =>
            {
                Assert.Equal(BatchFileStatus.Duplicate, duplicate.Status);
                Assert.Equal(winner.FileName, duplicate.DuplicateOfFileName);
                Assert.False(duplicate.CanCommit);
            });
    }

    [Fact]
    public async Task CommitAllRequiresOneConfirmationAndCommitsEveryReadyFile()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
        });
        var committer = new RecordingGradesCommitter();
        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == second ? "1APIC-2" : "1APIC-1"),
            committer);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second]);

        Assert.Equal(2, vm.BatchReadyCount);
        Assert.True(vm.RequiresChangeConfirmation);
        Assert.False(vm.CanCommitBatch);
        Assert.False(vm.CommitAllCommand.CanExecute(null));

        vm.ChangesConfirmed = true;
        Assert.True(vm.CanCommitBatch);
        Assert.True(vm.CommitAllCommand.CanExecute(null));
        await ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null);

        Assert.Equal(2, committer.Calls.Count);
        Assert.All(committer.Calls, call => Assert.True(call.ChangesConfirmed));
        Assert.Equal(2, vm.BatchCommittedCount);
        Assert.Equal(0, vm.BatchReadyCount);
        Assert.All(vm.BatchFiles, file => Assert.False(string.IsNullOrWhiteSpace(file.ResultText)));
        Assert.False(vm.ChangesConfirmed);
        Assert.Contains("2", vm.BatchNotice);
    }

    [Fact]
    public async Task LoadingSecondGradesBatchDiscardsAllPreviousBatchStages()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        string replacement = CreateFile("replacement.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
            [replacement] = Identity("1APIC-3", "0019", "2AC", "2026/2027", "17"),
        });
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == first
                    ? "1APIC-1"
                    : path == second
                        ? "1APIC-2"
                        : "1APIC-3"),
            stages: stages);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second]);

        Assert.Equal(2, vm.BatchReadyCount);
        Assert.Equal(2, stages.GetUsage().LiveStages);
        ImportStageToken[] previousTokens = vm.BatchFiles.Select(file => file.Token!).ToArray();

        await vm.LoadFilesAsync([replacement]);

        Assert.Single(vm.BatchFiles);
        Assert.Equal(1, stages.GetUsage().LiveStages);
        Assert.All(previousTokens, token =>
        {
            Assert.Null(stages.Claim(token, out string? errorCode));
            Assert.Equal(ImportErrorCodes.StageExpired, errorCode);
        });
    }

    [Fact]
    public async Task CommittingGradesBatchReleasesStagePayloadAndClearsItemTokens()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
        });
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == second ? "1APIC-2" : "1APIC-1"),
            stages: stages);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second]);
        vm.ChangesConfirmed = true;

        await ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null);

        ImportStageUsage usage = stages.GetUsage();
        Assert.Equal(0, usage.LiveStages);
        Assert.Equal(0, usage.LiveRows);
        Assert.Equal(0, usage.LiveEstimatedBytes);
        Assert.Equal(2, usage.CommittedTombstones);
        Assert.All(vm.BatchFiles, item => Assert.Null(item.Token));
    }

    [Fact]
    public async Task GradesBatchStopsPreviewLoopAndReportsNoticeWhenStageCapacityExceeded()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        string third = CreateFile("third.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
            [third] = Identity("1APIC-3", "0019", "2AC", "2026/2027", "17"),
        });
        var stages = new ImportStageStore(
            budget: new ImportStageBudgetOptions(MaxLiveStages: 1));
        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == second ? "1APIC-2" : "1APIC-1"),
            stages: stages);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second, third]);

        BatchFileItem ready = Assert.Single(vm.BatchFiles, file => file.Status == BatchFileStatus.Ready);
        BatchFileItem blocked = Assert.Single(vm.BatchFiles, file => file.Status == BatchFileStatus.Blocked);
        BatchFileItem pending = Assert.Single(vm.BatchFiles, file => file.Status == BatchFileStatus.Pending);
        Assert.Equal(first, ready.Path);
        Assert.Equal(second, blocked.Path);
        Assert.Equal(third, pending.Path);
        Assert.Null(pending.Token);
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, blocked.PreviewFailure?.Code);
        Assert.Equal(1, stages.GetUsage().LiveStages);
        Assert.Contains(
            localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.StageCapacityExceeded)),
            vm.BatchNotice);
    }

    [Fact]
    public async Task ClearingGradesCardDuringCommitDiscardsReleasedStage()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        string path = CreateFile("grades.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [path] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
        });
        var stages = new ImportStageStore();
        var committer = new RecordingGradesCommitter();
        ImportPipeline pipeline = CreatePipeline(
            host,
            _ => Metadata(year: "2026/2027", yearId: "17", section: "1APIC-1"),
            committer,
            stages: stages);
        using ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));
        committer.OnCommitting = (_, _) =>
        {
            vm.SelectedCard = null;
            return Task.CompletedTask;
        };

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([path]);
        ImportStageToken token = Assert.IsType<ImportStageToken>(Assert.Single(vm.BatchFiles).Token);
        vm.ChangesConfirmed = true;

        await ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null);

        Assert.Single(committer.Calls);
        Assert.Empty(vm.BatchFiles);
        Assert.Equal(default, stages.GetUsage());
        Assert.Null(stages.Claim(token, out string? errorCode));
        Assert.Equal(ImportErrorCodes.StageExpired, errorCode);
    }

    [Fact]
    public async Task CancellingDuringCommitStopsBeforeTheNextFileAndKeepsResults()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
        });
        var committer = new RecordingGradesCommitter();
        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == second ? "1APIC-2" : "1APIC-1"),
            committer);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));
        committer.AfterCommit = _ => vm.CancelBatchCommand.Execute(null);

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second]);
        vm.ChangesConfirmed = true;

        await ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null);

        Assert.Single(committer.Calls);
        Assert.Equal(1, vm.BatchCommittedCount);
        Assert.Equal(1, vm.BatchReadyCount);
        Assert.Equal(BatchFileStatus.Ready, vm.BatchFiles.Single(file => file.Path == second).Status);
        Assert.Contains("1", vm.BatchNotice);
    }

    [Fact]
    public async Task CancellingActiveCommitRollsBackActiveFileAndStopsLaterFilesWhilePreservingCommitted()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        string third = CreateFile("third.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
            [third] = Identity("1APIC-3", "0019", "2AC", "2026/2027", "17"),
        });

        var secondFileStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecondFile = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IStudentRepository students = host.Services.GetRequiredService<IStudentRepository>();

        var committer = new RecordingGradesCommitter
        {
            OnCommitting = async (fileName, ct) =>
            {
                await students.InsertAsync(new Student
                {
                    Code = "BATCH-" + fileName,
                    FullName = "Synthetic import " + fileName,
                    SchoolYear = "2026/2027",
                    CycleCode = CycleCodes.Collegial,
                    Level = "1",
                    SchoolName = "Synthetic School",
                }, ct);
                if (fileName == "second.xlsx")
                {
                    secondFileStarted.TrySetResult();
                    await releaseSecondFile.Task.WaitAsync(TimeSpan.FromSeconds(15), ct);
                }
            },
        };

        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == third ? "1APIC-3" : path == second ? "1APIC-2" : "1APIC-1"),
            committer,
            host.Services.GetRequiredService<IUnitOfWork>());

        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second, third]);
        vm.ChangesConfirmed = true;

        Task commitTask = ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null);

        await secondFileStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
        vm.CancelBatchCommand.Execute(null);
        await commitTask.WaitAsync(TimeSpan.FromSeconds(15));

        IReadOnlyList<Student> saved = await students.ListByYearAsync("2026/2027", CycleCodes.Collegial);
        Assert.Equal(["BATCH-first.xlsx"], saved.Where(row => row.Code.StartsWith("BATCH-", StringComparison.Ordinal))
            .Select(row => row.Code));
        Assert.Equal(1, vm.BatchCommittedCount);
        Assert.Equal(2, vm.BatchReadyCount);
        Assert.Equal(BatchFileStatus.Committed, vm.BatchFiles.Single(file => file.Path == first).Status);
        Assert.Equal(BatchFileStatus.Ready, vm.BatchFiles.Single(file => file.Path == second).Status);
        Assert.Equal(BatchFileStatus.Ready, vm.BatchFiles.Single(file => file.Path == third).Status);

        Assert.Contains("1", vm.BatchNotice);
        Assert.False(vm.IsBatchRunning);
        Assert.False(vm.ChangesConfirmed);

        releaseSecondFile.SetResult();
        vm.ChangesConfirmed = true;
        await ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(15));

        saved = await students.ListByYearAsync("2026/2027", CycleCodes.Collegial);
        Assert.Equal(["BATCH-first.xlsx", "BATCH-second.xlsx", "BATCH-third.xlsx"],
            saved.Where(row => row.Code.StartsWith("BATCH-", StringComparison.Ordinal))
                .Select(row => row.Code).Order(StringComparer.Ordinal));
        Assert.Equal(3, vm.BatchCommittedCount);
        Assert.Equal(0, vm.BatchReadyCount);
    }

    [Fact]
    public async Task LoadingSecondAbsencesBatchDiscardsAllPreviousStages()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first1 = CreateFile("abs-1.xlsx");
        string first2 = CreateFile("abs-2.xlsx");
        string second = CreateFile("abs-3.xlsx");
        var stages = new ImportStageStore();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, stages: stages);
        using ImportCenterViewModel vm = CreateVm(
            host, pipeline, new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>()),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);

        await vm.LoadAbsencesBatchAsync([first1, first2]);
        ImportStageToken[] initialTokens = vm.AbsenceBatchFiles
            .Select(item => Assert.IsType<ImportStageToken>(item.StageToken))
            .ToArray();
        Assert.Equal(2, stages.GetUsage().LiveStages);

        await vm.LoadAbsencesBatchAsync([second]);

        Assert.Equal(1, stages.GetUsage().LiveStages);
        foreach (ImportStageToken staleToken in initialTokens)
        {
            Assert.Null(stages.Claim(staleToken, out string? errorCode));
            Assert.Equal(ImportErrorCodes.StageExpired, errorCode);
        }
    }

    [Fact]
    public async Task CommittingAbsencesBatchReleasesStagePayloadsAndClearsTokens()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("abs-commit-1.xlsx");
        string second = CreateFile("abs-commit-2.xlsx");
        var stages = new ImportStageStore();
        var committer = new RecordingAbsencesCommitter();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, committer, stages: stages);
        using ImportCenterViewModel vm = CreateVm(
            host, pipeline, new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>()),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([first, second]);
        ImportStageToken[] tokens = vm.AbsenceBatchFiles
            .Select(item => Assert.IsType<ImportStageToken>(item.StageToken))
            .ToArray();

        await vm.CommitAllAbsencesAsync();

        Assert.Equal(2, committer.Calls.Count);
        Assert.All(vm.AbsenceBatchFiles, item =>
        {
            Assert.Equal(AbsenceBatchStatus.Committed, item.Status);
            Assert.Null(item.StageToken);
        });
        ImportStageUsage usage = stages.GetUsage();
        Assert.Equal(0, usage.LiveStages);
        Assert.Equal(0, usage.LiveRows);
        Assert.Equal(0, usage.LiveEstimatedBytes);
        Assert.Equal(2, usage.CommittedTombstones);
        foreach (ImportStageToken token in tokens)
        {
            Assert.Null(stages.Claim(token, out string? replayCode));
            Assert.Equal(ImportErrorCodes.AlreadyCommitted, replayCode);
        }
    }

    [Fact]
    public async Task AbsencesBatchStopsPreviewLoopWhenStageCapacityExceeded()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();

        string first = CreateFile("abs-cap-1.xlsx");
        string second = CreateFile("abs-cap-2.xlsx");
        string third = CreateFile("abs-cap-3.xlsx");
        var stages = new ImportStageStore(budget: new ImportStageBudgetOptions(MaxLiveStages: 1));
        ImportPipeline pipeline = CreateAbsencesPipeline(host, stages: stages);
        using ImportCenterViewModel vm = CreateVm(
            host, pipeline, new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>()),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([first, second, third]);

        AbsenceBatchItem ready = Assert.Single(vm.AbsenceBatchFiles, f => f.Status == AbsenceBatchStatus.Ready);
        AbsenceBatchItem blocked = Assert.Single(vm.AbsenceBatchFiles, f => f.Status == AbsenceBatchStatus.Blocked);
        AbsenceBatchItem pending = Assert.Single(vm.AbsenceBatchFiles, f => f.Status == AbsenceBatchStatus.Pending);
        Assert.Equal(first, ready.Path);
        Assert.Equal(second, blocked.Path);
        Assert.Equal(third, pending.Path);
        Assert.Null(pending.StageToken);
        Assert.Equal(ImportErrorCodes.StageCapacityExceeded, blocked.Failure?.Code);
        Assert.Equal(1, stages.GetUsage().LiveStages);
        Assert.Equal(
            localizer.GetString(ImportErrorCodes.MessageKey(ImportErrorCodes.StageCapacityExceeded)),
            vm.AbsenceBatchSummary);
    }

    [Fact]
    public async Task SingleFileAbsencePreviewClearsActiveAbsenceBatchTokensAndDisplaysSingleReview()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("abs-batch-1.xlsx");
        string second = CreateFile("abs-batch-2.xlsx");
        string single = CreateFile("abs-single.xlsx");
        var stages = new ImportStageStore();
        ImportPipeline pipeline = CreateAbsencesPipeline(host, stages: stages);
        using ImportCenterViewModel vm = CreateVm(
            host, pipeline, new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>()),
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Absences);
        await vm.LoadAbsencesBatchAsync([first, second]);
        ImportStageToken[] batchTokens = vm.AbsenceBatchFiles
            .Select(item => Assert.IsType<ImportStageToken>(item.StageToken))
            .ToArray();
        Assert.True(vm.HasAbsenceBatch);
        Assert.Equal(2, stages.GetUsage().LiveStages);

        vm.FilePath = single;
        await vm.PreviewAsync(default);

        Assert.False(vm.HasAbsenceBatch);
        Assert.Empty(vm.AbsenceBatchFiles);
        Assert.True(vm.HasReview);
        Assert.True(vm.IsSingleReview);
        Assert.NotNull(vm.StageTokenForTesting);
        Assert.Equal(1, stages.GetUsage().LiveStages);
        foreach (ImportStageToken staleBatchToken in batchTokens)
        {
            Assert.Null(stages.Claim(staleBatchToken, out string? errorCode));
            Assert.Equal(ImportErrorCodes.StageExpired, errorCode);
        }
    }

    [Fact]
    public async Task CancellingTheProbeLeavesTheBatchStoppedWithoutStartingPreviews()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        var cts = new CancellationTokenSource();
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
        })
        {
            OnRead = calls =>
            {
                if (calls == 2)
                {
                    cts.Cancel();
                }
            },
        };
        var pipeline = CreatePipeline(host, _ => Metadata(year: "2026/2027", yearId: "17"));
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second], cts.Token);

        Assert.False(vm.IsBatchRunning);
        Assert.Equal(localizer.GetString("Import_Batch_Cancelled"), vm.BatchNotice);
        Assert.Equal(2, vm.BatchFiles.Count);
        Assert.All(vm.BatchFiles, file => Assert.Equal(BatchFileStatus.Pending, file.Status));
    }

    [Fact]
    public async Task AWorkbookChangedBetweenProbeAndPreviewIsReprobedAndReroutedWithoutStaleGroup()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        var identities = new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
        };
        // The first workbook is rewritten after its own probe (during the second
        // file's probe) and then stays stable. Preflight sees the new year so the
        // re-probe moves the workbook to the group that matches its actual bytes.
        var probe = new FakeIdentityProbe(identities)
        {
            OnRead = calls =>
            {
                if (calls == 2)
                {
                    File.WriteAllText(first, "synthetic-rewritten");
                    identities[first] = Identity("1APIC-9", "0019", "2AC", "2027/2028", "18");
                }
            },
        };
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(
            host,
            path => path == first
                ? Metadata(year: "2027/2028", yearId: "18", section: "1APIC-9")
                : Metadata(year: "2026/2027", yearId: "17", section: "1APIC-2"),
            stages: stages);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second]);

        BatchFileItem changed = vm.BatchFiles.Single(file => file.Path == first);
        BatchFileItem stable = vm.BatchFiles.Single(file => file.Path == second);

        Assert.Equal(3, probe.Calls);
        // The stale (year, cycle) group from the first routing pass was not reused.
        Assert.Equal("2027/2028", changed.Identity!.YearLabel);
        Assert.Equal("2027/2028", changed.GroupYear);
        Assert.Equal(BatchFileStatus.Pending, changed.Status);
        Assert.Null(changed.Token);
        Assert.Equal("2026/2027", stable.GroupYear);
        Assert.Equal(BatchFileStatus.Ready, stable.Status);
        Assert.Equal(1, vm.BatchReadyCount);
        Assert.Equal(1, stages.GetUsage().LiveStages);
        Assert.Equal("2026/2027", vm.ActiveBatchGroup!.SchoolYear);
        BatchGroupItem other = Assert.Single(vm.OtherBatchGroups);
        Assert.Equal("2027/2028", other.SchoolYear);
    }

    [Fact]
    public async Task AStaleDuplicateDecisionIsDiscardedWhenTheWinnerWorkbookChangesBetweenProbeAndPreview()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string older = CreateFile("notes_1APIC-1_0019_01102024120000.xlsx");
        string newest = CreateFile("notes_1APIC-1_0019_02102024120000.xlsx");
        NotesCcIdentity same = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17");
        var identities = new Dictionary<string, NotesCcIdentity>
        {
            [older] = same,
            [newest] = same,
        };
        // The newest workbook changes after its own probe (it is the last file
        // probed, so the rewrite happens during routing, before its preview) and
        // then stays stable: it re-binds to its staged preview and the duplicate
        // decision from the first pass must not survive the re-route.
        var probe = new FakeIdentityProbe(identities);
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(
            host,
            path => path == newest
                ? Metadata(year: "2027/2028", yearId: "18")
                : Metadata(year: "2026/2027", yearId: "17"),
            stages: stages);
        int listCalls = 0;
        var cycleProvider = new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported"))
        {
            OnList = () =>
            {
                if (Interlocked.Increment(ref listCalls) == 1)
                {
                    File.WriteAllText(newest, "synthetic-rewritten");
                    identities[newest] = Identity("1APIC-1", "0019", "2AC", "2027/2028", "18");
                }
            },
        };
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            cycleProvider,
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([older, newest]);

        BatchFileItem wasDuplicate = vm.BatchFiles.Single(file => file.Path == older);
        BatchFileItem winner = vm.BatchFiles.Single(file => file.Path == newest);

        Assert.Equal(3, probe.Calls);
        Assert.Equal(0, vm.BatchDuplicateCount);
        // The earlier duplicate mark was recomputed, not reused.
        Assert.Null(wasDuplicate.DuplicateOfPath);
        Assert.Equal(BatchFileStatus.Ready, wasDuplicate.Status);
        Assert.Equal("2026/2027", wasDuplicate.GroupYear);
        Assert.NotNull(wasDuplicate.Token);
        // The winner needs a fresh preview in its own destination.
        Assert.Equal("2027/2028", winner.GroupYear);
        Assert.Equal(BatchFileStatus.Pending, winner.Status);
        Assert.Null(winner.Token);
        Assert.Equal(1, vm.BatchReadyCount);
        Assert.Equal(1, stages.GetUsage().LiveStages);
    }

    [Fact]
    public async Task AWorkbookChangedAgainBeforeTheReprobeIsRefusedWithSourceChangedAndItsStageDiscarded()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string first = CreateFile("first.xlsx");
        string second = CreateFile("second.xlsx");
        var identities = new Dictionary<string, NotesCcIdentity>
        {
            [first] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
            [second] = Identity("1APIC-2", "0019", "2AC", "2026/2027", "17"),
        };
        var probe = new FakeIdentityProbe(identities)
        {
            OnRead = calls =>
            {
                if (calls == 2)
                {
                    // Changed after the probe, before the preview.
                    File.WriteAllText(first, "synthetic-v2");
                }
                else if (calls == 3)
                {
                    // Changed again before the re-probe: it cannot bind to the
                    // staged preview, so the preview is refused as source-changed.
                    File.WriteAllText(first, "synthetic-v3");
                }
            },
        };
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(
            host,
            path => Metadata(
                year: "2026/2027",
                yearId: "17",
                section: path == second ? "1APIC-2" : "1APIC-1"),
            stages: stages);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([first, second]);

        BatchFileItem changed = vm.BatchFiles.Single(file => file.Path == first);
        BatchFileItem stable = vm.BatchFiles.Single(file => file.Path == second);

        Assert.Equal(3, probe.Calls);
        Assert.Equal(BatchFileStatus.Blocked, changed.Status);
        Assert.Equal(ImportErrorCodes.SourceChanged, changed.PreviewFailure?.Code);
        Assert.Equal(ImportErrorCodes.SourceChanged, changed.Detail);
        Assert.Null(changed.Token);
        Assert.Null(changed.Review);
        // Only the stable file's stage survives; the refused stage was discarded.
        Assert.Equal(1, stages.GetUsage().LiveStages);
        Assert.Equal(BatchFileStatus.Ready, stable.Status);
        Assert.Equal(1, vm.BatchBlockedCount);
        Assert.Equal(1, vm.BatchReadyCount);
    }

    [Fact]
    public async Task CancellingAReprobeDiscardsTheUnboundPreviewStage()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");
        using var cancellation = new CancellationTokenSource();
        string path = CreateFile("changed.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [path] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
        })
        {
            OnRead = calls =>
            {
                if (calls == 2)
                {
                    cancellation.Cancel();
                }
            },
        };
        var cycles = new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported"))
        {
            OnList = () => File.WriteAllText(path, "synthetic-rewritten"),
        };
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(host, _ => Metadata(year: "2026/2027", yearId: "17"), stages: stages);
        ImportCenterViewModel vm = CreateVm(host, pipeline, probe, cycles, new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([path], cancellation.Token);

        Assert.Equal(2, probe.Calls);
        Assert.Null(Assert.Single(vm.BatchFiles).Token);
        Assert.Equal(0, stages.GetUsage().LiveStages);
    }

    [Fact]
    public async Task AWorkbookChangedAfterPreviewIsRejectedAtCommitWithSourceChanged()
    {
        using TestHost host = await CreateSignedInHostWithStudentAsync();
        await host.Services.GetRequiredService<ISchoolYearProvider>().SetActiveAsync("2026/2027");

        string only = CreateFile("only.xlsx");
        var probe = new FakeIdentityProbe(new Dictionary<string, NotesCcIdentity>
        {
            [only] = Identity("1APIC-1", "0019", "2AC", "2026/2027", "17"),
        });
        var committer = new RecordingGradesCommitter();
        var stages = new ImportStageStore();
        var pipeline = CreatePipeline(
            host,
            _ => Metadata(year: "2026/2027", yearId: "17"),
            committer,
            stages: stages);
        ImportCenterViewModel vm = CreateVm(
            host, pipeline, probe,
            new FakeCycleProvider((CycleCodes.Collegial, "الثانوي الإعدادي", true, "supported")),
            new FakeDestinationSwitcher(result: true));

        await vm.ActivateAsync();
        vm.SelectedCard = vm.Cards.Single(card => card.Kind == ImportKind.Grades);
        await vm.LoadFilesAsync([only]);

        BatchFileItem item = Assert.Single(vm.BatchFiles);
        Assert.Equal(BatchFileStatus.Ready, item.Status);
        Assert.NotNull(item.Token);

        // The workbook changes after the preview was staged.
        File.WriteAllText(only, "changed-after-preview");

        vm.ChangesConfirmed = true;
        await ((IAsyncRelayCommand)vm.CommitAllCommand).ExecuteAsync(null);

        Assert.Equal(BatchFileStatus.Failed, item.Status);
        Assert.Equal(ImportErrorCodes.SourceChanged, item.CommitFailure?.Code);
        Assert.Null(item.Token);
        Assert.Empty(committer.Calls);
    }

    private string CreateFile(string fileName)
    {
        string path = Path.Combine(_folder, fileName);
        // The OS temp cleaner can remove an idle per-test folder mid-run.
        Directory.CreateDirectory(_folder);
        File.WriteAllText(path, "synthetic");
        return path;
    }

    private static NotesCcIdentity Identity(
        string section,
        string subjectCode,
        string levelCode,
        string yearLabel,
        string yearId) =>
        new(
            SchoolCode: "INST1",
            ClassId: "CLASS1",
            TeachingType: "1",
            SubjectCode: subjectCode,
            YearId: yearId,
            LevelCode: levelCode,
            SchoolName: "Synthetic School",
            LevelLabel: "الثانية إعدادي",
            Section: section,
            TeacherName: "Synthetic Teacher",
            Session: "الدورة الأولى",
            SubjectLabel: "الرياضيات",
            YearLabel: yearLabel);

    private static Dictionary<string, string?> Metadata(
        string year,
        string yearId,
        string section = "1APIC-1") =>
        new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [NotesCcMetadataKeys.SchoolCode] = "INST1",
            [NotesCcMetadataKeys.SchoolName] = "Synthetic School",
            [NotesCcMetadataKeys.LevelCode] = "2AC",
            [NotesCcMetadataKeys.LevelLabel] = "الثانية إعدادي",
            [NotesCcMetadataKeys.YearLabel] = year,
            [NotesCcMetadataKeys.YearId] = yearId,
            [NotesCcMetadataKeys.TeachingType] = "1",
            [NotesCcMetadataKeys.SubjectCode] = "0019",
            [NotesCcMetadataKeys.SubjectLabel] = "الرياضيات",
            [NotesCcMetadataKeys.Section] = section,
            [NotesCcMetadataKeys.Session] = "الدورة الأولى",
            [NotesCcMetadataKeys.Markers] = "G:#1#",
            [NotesCcMetadataKeys.AssessmentHeaders] = "G:الفرض الأول",
        };

    private static ImportPipeline CreatePipeline(
        TestHost host,
        Func<string, IReadOnlyDictionary<string, string?>> metadata,
        RecordingGradesCommitter? committer = null,
        IUnitOfWork? unitOfWork = null,
        ImportStageStore? stages = null)
    {
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        return new ImportPipeline(
            [new PathGradesReader(metadata)],
            [new DiffGradesValidator()],
            [committer ?? new RecordingGradesCommitter()],
            host.Services.GetRequiredService<IActorProvider>(),
            localizer.GetString,
            unitOfWork: unitOfWork,
            stages: stages);
    }

    private static ImportPipeline CreateAbsencesPipeline(
        TestHost host,
        RecordingAbsencesCommitter? committer = null,
        ImportStageStore? stages = null)
    {
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        return new ImportPipeline(
            [new PathAbsencesReader()],
            [new DiffAbsencesValidator()],
            [committer ?? new RecordingAbsencesCommitter()],
            host.Services.GetRequiredService<IActorProvider>(),
            localizer.GetString,
            stages: stages);
    }

    private sealed class PathAbsencesReader : IKindImportReader
    {
        private static readonly IReadOnlyList<ImportRow> Rows =
        [
            new(11, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "SYN-001",
                ["month"] = "10",
            }),
        ];

        public ImportKind Kind => ImportKind.Absences;

        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult(Rows);

        public Task<ImportReadResult> ReadWithMetadataAsync(
            string path, CancellationToken ct = default) =>
            Task.FromResult(new ImportReadResult(
                Rows,
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["section"] = "1APIC-1",
                    ["absence.month"] = Path.GetFileNameWithoutExtension(path),
                    ["absence.layout"] = "L1",
                }));
    }

    private sealed class DiffAbsencesValidator : IKindImportValidator
    {
        public ImportKind Kind => ImportKind.Absences;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default) =>
            ValidateAsync(rows, fileName, context, new Dictionary<string, string?>(), ct);

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            IReadOnlyDictionary<string, string?> metadata,
            CancellationToken ct = default)
        {
            var diff = new AbsenceDiff(1, 0, 0, 0, 0, [])
            {
                Section = metadata.TryGetValue("section", out string? s) ? s : "1APIC-1",
                Month = metadata.TryGetValue("absence.month", out string? m) ? m : Path.GetFileNameWithoutExtension(fileName),
                Layout = metadata.TryGetValue("absence.layout", out string? l) ? l : "L1",
            };
            return Task.FromResult(new ImportReviewReport(
                ImportKind.Absences,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true)
            {
                AbsenceDiff = diff,
            });
        }
    }

    private sealed class RecordingAbsencesCommitter : IImportCommitter
    {
        public List<string> Calls { get; } = [];
        public ImportKind Kind => ImportKind.Absences;

        public Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            Calls.Add(review.FileName);
            return Task.FromResult(new ImportCommitResult(
                ImportKind.Absences,
                review.FileName,
                validRows.Count,
                0,
                Array.Empty<RowReject>(),
                ImportSaveState.FullySaved));
        }
    }

    private static ImportCenterViewModel CreateVm(
        TestHost host,
        ImportPipeline pipeline,
        INotesCcIdentityProbe probe,
        ICycleProvider cycleProvider,
        IDestinationSwitcher switcher,
        ImportResumeSlot? slot = null) =>
        new(
            pipeline,
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            host.Services.GetRequiredService<IActorProvider>(),
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            host.Services.GetRequiredService<ILocalizer>(),
            host.Services.GetRequiredService<ISchoolYearProvider>(),
            new RecordingErrorSink(),
            slot,
            cycleProvider,
            switcher,
            probe);

    private static async Task<TestHost> CreateSignedInHostWithStudentAsync()
    {
        TestHost host = new();
        await host.Services.GetRequiredService<IFirstRunSetup>()
            .CreateInitialAdminAsync("admin", string.Empty, Password);
        Assert.True((await host.Services.GetRequiredService<LoginService>().LoginAsync("admin", Password)).Succeeded);
        await host.Services.GetRequiredService<AppSession>().InitializeAfterLoginAsync();
        await host.Services.GetRequiredService<IStudentRepository>().InsertAsync(new Student
        {
            Code = "SYN-001",
            FullName = "Synthetic Student",
            SchoolYear = "2026/2027",
            CycleCode = CycleCodes.Collegial,
            Level = "1",
            SchoolName = "Synthetic School",
        });
        return host;
    }

    private sealed class FakeIdentityProbe(
        IReadOnlyDictionary<string, NotesCcIdentity> identities) : INotesCcIdentityProbe
    {
        public int Calls { get; private set; }
        public Action<int>? OnRead { get; init; }

        public Task<NotesCcIdentityProbeResult> ReadIdentityAsync(string path, CancellationToken ct = default)
        {
            Calls++;
            OnRead?.Invoke(Calls);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new NotesCcIdentityProbeResult(identities[path], ComputeFingerprint(path)));
        }

        // Binds the fake probe to the real file bytes like the production probe does,
        // so the preview fingerprint check behaves as in production; null when the
        // file does not exist (the pipeline then also cannot hash it).
        private static string? ComputeFingerprint(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }

                using var stream = File.OpenRead(path);
                return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private sealed class PathGradesReader(
        Func<string, IReadOnlyDictionary<string, string?>> metadata) : IKindImportReader
    {
        private static readonly IReadOnlyList<ImportRow> Rows =
        [
            new(18, new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["code"] = "SYN-001",
                ["massar.studentId"] = "9001",
                ["mark.EXAM_1"] = "12",
            }),
        ];

        public ImportKind Kind => ImportKind.Grades;

        public bool CanRead(string fileName) => true;

        public Task<IReadOnlyList<ImportRow>> ReadAsync(
            string path, ImportKind kind, CancellationToken ct = default) =>
            Task.FromResult(Rows);

        public Task<ImportReadResult> ReadWithMetadataAsync(
            string path, CancellationToken ct = default) =>
            Task.FromResult(new ImportReadResult(Rows, metadata(path)));
    }

    private sealed class DiffGradesValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.Grades;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows,
            string fileName,
            ImportContext context,
            CancellationToken ct = default)
        {
            var diff = new GradeDiff(
                Destination: "1APIC-1 · الرياضيات · الدورة الأولى",
                Assessments: ["EXAM_1"],
                New: 0,
                Changed: 1,
                Unchanged: 0,
                Kept: 0,
                RejectedCells: 0,
                Changes: []);
            return Task.FromResult(new ImportReviewReport(
                ImportKind.Grades,
                fileName,
                rows.Count,
                rows.Count,
                Array.Empty<RowReject>(),
                Array.Empty<string>(),
                CanCommit: true)
            {
                Diff = diff,
            });
        }
    }

    private sealed class RecordingGradesCommitter : IImportCommitter
    {
        public List<(string FileName, bool ChangesConfirmed)> Calls { get; } = [];
        public Action<string>? AfterCommit { get; set; }
        public Func<string, CancellationToken, Task>? OnCommitting { get; set; }

        public ImportKind Kind => ImportKind.Grades;

        public async Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            Calls.Add((review.FileName, context.ChangesConfirmed));
            if (OnCommitting is not null)
            {
                await OnCommitting(review.FileName, ct);
            }

            ct.ThrowIfCancellationRequested();
            AfterCommit?.Invoke(review.FileName);
            return new ImportCommitResult(
                ImportKind.Grades,
                review.FileName,
                validRows.Count,
                0,
                Array.Empty<RowReject>(),
                ImportSaveState.FullySaved);
        }
    }

    private sealed class FakeCycleProvider : ICycleProvider
    {
        private readonly IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)> _cycles;

        public FakeCycleProvider(
            params (string CycleCode, string LabelAr, bool IsActive, string Capability)[] cycles) =>
            _cycles = cycles;

        /// <summary>Optional hook fired on each ListAsync (routing passes call it before previewing).</summary>
        public Action? OnList { get; init; }

        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
            CancellationToken ct = default)
        {
            OnList?.Invoke();
            return Task.FromResult(_cycles);
        }

        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(_cycles.FirstOrDefault(c => c.IsActive).CycleCode);

        public Task SetActiveAsync(string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeDestinationSwitcher(bool result) : IDestinationSwitcher
    {
        public List<(string? Year, string? Cycle)> Calls { get; } = [];

        public Task<bool> SwitchAsync(
            string? schoolYear, string? cycleCode, CancellationToken ct = default)
        {
            Calls.Add((schoolYear, cycleCode));
            return Task.FromResult(result);
        }
    }
}
