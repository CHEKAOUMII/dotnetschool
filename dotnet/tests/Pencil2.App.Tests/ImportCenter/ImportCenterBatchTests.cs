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
        IUnitOfWork? unitOfWork = null)
    {
        ILocalizer localizer = host.Services.GetRequiredService<ILocalizer>();
        return new ImportPipeline(
            [new PathGradesReader(metadata)],
            [new DiffGradesValidator()],
            [committer ?? new RecordingGradesCommitter()],
            host.Services.GetRequiredService<IActorProvider>(),
            localizer.GetString,
            unitOfWork: unitOfWork);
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

        public Task<NotesCcIdentity> ReadIdentityAsync(string path, CancellationToken ct = default)
        {
            Calls++;
            OnRead?.Invoke(Calls);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(identities[path]);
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

        public Task<IReadOnlyList<(string CycleCode, string LabelAr, bool IsActive, string Capability)>> ListAsync(
            CancellationToken ct = default) => Task.FromResult(_cycles);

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
