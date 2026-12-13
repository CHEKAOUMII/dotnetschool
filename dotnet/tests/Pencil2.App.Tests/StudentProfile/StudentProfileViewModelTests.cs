using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.StudentProfile;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Profile;
using Pencil2.Application.Students;
using Pencil2.Application.Auth;
using Pencil2.Application.Issuance;
using Pencil2.Contracts;
using Pencil2.Domain.Students;
using CommunityToolkit.Mvvm.Input;
using Xunit;

namespace Pencil2.App.Tests.StudentProfile;

/// <summary>M18: navigation sets the profile key fields after the view is bound.</summary>
public sealed class StudentProfileViewModelTests
{
    private static ProfileTabService CreateTabs(IProfileRepository repository, IActorProvider actor) =>
        new(repository, actor, new AcademicWriteGuard(actor,
            Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance, new AcademicYear2025Clock()));

    private sealed class EmptyProfileRepository : IProfileRepository
    {
        public string? LastUpdatedBy { get; private set; }
        public IReadOnlyList<ProfileTabRow> Rows { get; set; } = [];
        public int SaveCalls { get; private set; }
        public Task<SaveTabOutcome>? PendingSave { get; init; }
        public Task<IReadOnlyList<ProfileTabRow>>? PendingRead { get; set; }

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            PendingRead ?? Task.FromResult(Rows);

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
        {
            LastUpdatedBy = updatedBy;
            SaveCalls++;
            return PendingSave ?? Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow));
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel,
            string? updatedBy, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class GuidanceProfileQuery : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default)
        {
            Pencil2.Application.Students.StudentDto student = new(1, studentCode, "A", null, null, "", null,
                "2BACSP1", "1", "S", schoolYear, "active", "new", Pencil2.Domain.Grading.CycleCodes.Qualifiant);
            StudentProfileDto profile = new(student, true, null, [],
                new Dictionary<string, double> { ["اللغة العربية"] = 15, ["الرياضيات"] = 10 },
                true, true, false, 0, 0, [], true, [], true);
            return Task.FromResult(profile);
        }
    }

    private sealed class MissingProfileQuery : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(new StudentProfileDto(null, true, null, [], new Dictionary<string, double>(),
                true, true, false, 0, 0, [], true, [], true));
    }

    private sealed class RecordingPrinter : IStudentProfilePrintService
    {
        public List<StudentProfilePrintRequest> Requests { get; } = [];
        public Task PreviewAsync(StudentProfilePrintRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task PrintCommandsSendBlankOrLoadedProfileToPreview()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        RecordingPrinter printer = new();
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new GuidanceProfileQuery(), printer: printer) { SchoolYear = "2025/2026" };
        Assert.False(vm.PrintPreviewCommand.CanExecute(null));
        await ((IAsyncRelayCommand)vm.BlankTrackingCommand).ExecuteAsync(null);
        Assert.True(Assert.Single(printer.Requests).Blank);
        vm.SetNavigationParameter(new StudentProfileRequest("M42"));
        await vm.ActivateAsync();
        Assert.True(vm.PrintPreviewCommand.CanExecute(null));
        await ((IAsyncRelayCommand)vm.PrintPreviewCommand).ExecuteAsync(null);
        Assert.False(printer.Requests[1].Blank);
        Assert.Equal("M42", printer.Requests[1].Profile!.Student!.Code);
    }

    [Fact]
    public async Task ServerProfileDisablesLocalIssuanceAndAllowsBlankTemplate()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        RecordingPrinter printer = new();
        using var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), printer: printer, issuanceStore: UnavailablePort.Create<ICalculationIssuanceStore>(),
            remoteProfile: new StubProfileOverview()) { SchoolYear = "2025/2026" };
        vm.SetNavigationParameter(new StudentProfileRequest("M42"));
        await vm.ActivateAsync();

        Assert.Equal("M42", vm.Profile?.Student?.Code);
        Assert.False(vm.PrintPreviewCommand.CanExecute(null));
        Assert.False(vm.IssuanceHistoryCommand.CanExecute(null));
        await ((IAsyncRelayCommand)vm.PrintPreviewCommand).ExecuteAsync(null);
        Assert.Empty(printer.Requests);

        Assert.True(vm.BlankTrackingCommand.CanExecute(null));
        await ((IAsyncRelayCommand)vm.BlankTrackingCommand).ExecuteAsync(null);
        Assert.True(Assert.Single(printer.Requests).Blank);
    }

    private sealed class StubProfileOverview : IStudentProfileRemoteSource
    {
        public bool IsRemote => true;

        public Task<StudentProfileOverviewResponse> GetOverviewAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(new StudentProfileOverviewResponse(cycleCode, schoolYear, studentCode,
                Found: true, IdentityAvailable: true,
                new StudentProfileHeaderDto(1, studentCode, "A", "2BACSP1", "1", "active", null, null, "", "new"), []));
    }

    private sealed class ChangingActor : IActorProvider
    {
        public ActorContext Current { get; set; } = new(1, "secondary_qualifiant", new HashSet<string> { "directeur" });
    }

    private sealed class CycleProfileQuery(ChangingActor actor) : IStudentProfileQuery
    {
        public Task<StudentProfileDto> BuildAsync(string studentCode, string schoolYear, CancellationToken ct = default) =>
            actor.Current.CycleCode == "secondary_qualifiant"
                ? new GuidanceProfileQuery().BuildAsync(studentCode, schoolYear, ct)
                : new MissingProfileQuery().BuildAsync(studentCode, schoolYear, ct);
    }

    [Fact]
    public async Task NavigationParameterLoadsStudentAndNoParameterShowsPicker()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new GuidanceProfileQuery()) { SchoolYear = "2025/2026" };
        await vm.ActivateAsync();
        Assert.True(vm.ShowPicker);
        vm.SetNavigationParameter(new StudentProfileRequest("M42"));
        await vm.ActivateAsync();
        Assert.Equal("M42", vm.Profile!.Student!.Code);
        Assert.False(vm.ShowPicker);
    }

    [Fact]
    public async Task MissingStudentShowsContextMessageAndPicker()
    {
        var actor = TestActorProvider.Admin();
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new MissingProfileQuery()) { SchoolYear = "2025/2026" };
        vm.SetNavigationParameter(new StudentProfileRequest("M42"));
        await vm.ActivateAsync();
        Assert.True(vm.ShowPicker);
        Assert.Equal("التلميذ غير مسجل في السلك أو السنة المحددين", vm.PickerMessage);
    }

    private sealed class CountingStudentRepository : IStudentRepository
    {
        public List<Student> Students { get; } = [];
        public int ListByYearCalls { get; private set; }

        public Task<IReadOnlyList<Student>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListByYearCalls++;
            return Task.FromResult<IReadOnlyList<Student>>(Students);
        }

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static CountingStudentRepository RosterWith(string code)
    {
        var repo = new CountingStudentRepository();
        repo.Students.Add(new Student
        {
            Code = code,
            FullName = "تلميذ القائمة",
            SchoolYear = "2025/2026",
            CycleCode = Pencil2.Domain.Grading.CycleCodes.Qualifiant,
            Section = "1",
        });
        return repo;
    }

    [Fact]
    public async Task DirectRequestLoadsProfileWithoutLoadingPickerRoster()
    {
        // Phase 3 (page-data-loading-plan): opening a student's file directly
        // (students list → full profile) must not read the whole year roster
        // for a picker that stays hidden while the profile is shown.
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        CountingStudentRepository repo = RosterWith("M42");
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new GuidanceProfileQuery(), students: new StudentQueryService(repo, actor))
        { SchoolYear = "2025/2026" };
        vm.SetNavigationParameter(new StudentProfileRequest("M42"));

        await vm.ActivateAsync();

        Assert.Equal("M42", vm.Profile!.Student!.Code);
        Assert.False(vm.ShowPicker);
        Assert.Equal(0, repo.ListByYearCalls);
    }

    [Fact]
    public async Task MissingStudentLoadsPickerRosterOnlyForFallback()
    {
        // The picker roster is still loaded when the direct request cannot be
        // served and the picker becomes the user's next action.
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        CountingStudentRepository repo = RosterWith("M42");
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new MissingProfileQuery(), students: new StudentQueryService(repo, actor))
        { SchoolYear = "2025/2026" };
        vm.SetNavigationParameter(new StudentProfileRequest("M42"));

        await vm.ActivateAsync();

        Assert.True(vm.ShowPicker);
        Assert.Equal("التلميذ غير مسجل في السلك أو السنة المحددين", vm.PickerMessage);
        Assert.Equal(1, repo.ListByYearCalls);
        Assert.Contains(vm.FilteredStudents, student => student.Code == "M42");
    }

    [Fact]
    public async Task CycleRefreshReloadsStudentOrShowsPickerWhenNotEnrolled()
    {
        ChangingActor actor = new();
        StudentProfileRequest request = new("M42");
        StudentProfileViewModel Create() => new(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new CycleProfileQuery(actor)) { SchoolYear = "2025/2026" };
        StudentProfileViewModel first = Create();
        first.SetNavigationParameter(request);
        await first.ActivateAsync();
        Assert.Equal("M42", first.Profile!.Student!.Code);

        actor.Current = actor.Current with { CycleCode = "secondary_collegial" };
        StudentProfileViewModel refreshed = Create();
        refreshed.SetNavigationParameter(first.NavigationParameter);
        await refreshed.ActivateAsync();
        Assert.True(refreshed.ShowPicker);
        Assert.Equal("التلميذ غير مسجل في السلك أو السنة المحددين", refreshed.PickerMessage);
    }

    [Fact]
    public async Task LoadLinksGuidanceAndExplicitRefreshReplacesManualEdits()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor,
            new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "S1", SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        Assert.Equal(15, vm.Guidance.LitArabic);
        Assert.Equal(10, vm.Guidance.SciMath);
        Assert.Equal("sp", vm.Guidance.CurrentStream);
        Assert.NotNull(vm.GuidanceResult?.AlignmentScore);
        Assert.False(vm.IsDirty);
        vm.Guidance.LitArabic = 8;
        Assert.True(vm.IsDirty);
        vm.RefreshGuidanceCommand.Execute(null);
        Assert.Equal(15, vm.Guidance.LitArabic);
    }

    [Fact]
    public void KeyFieldsRaisePropertyChangedWhenNavigationSetsThem()
    {
        var vm = new StudentProfileViewModel(
            CreateTabs(new EmptyProfileRepository(), TestActorProvider.Admin()),
            TestActorProvider.Admin(),
            new RecordingErrorSink());
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.StudentCode = "S0001";
        vm.SchoolYear = "2025/2026";

        // Derived-property contract: changing the school year refreshes correction
        // eligibility/editor presence (RaiseCorrectionState) for both the year
        // change and the write-gate flags it drives, alongside the key fields.
        Assert.Equal(
        [
            "StudentCode",
            "SchoolYear",
            "CanCorrectHistoricalTab",
            "HasCorrectionEditor",
            "CanWriteProfile",
            "CanCorrectHistoricalTab",
            "HasCorrectionEditor",
            "ReadOnlyReason",
        ], changed);
        Assert.Equal("S0001", vm.StudentCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DraftDuringConflictReadCannotBeClearedOrSubmittedByAnEarlierAction(bool overwrite)
    {
        var actor = TestActorProvider.Admin();
        var repo = new EmptyProfileRepository();
        using var vm = new StudentProfileViewModel(CreateTabs(repo, actor), actor, new RecordingErrorSink())
        { StudentCode = "S1", SchoolYear = "2025/2026" };
        await vm.LoadAsync();
        vm.Economic.EcoStatus = "poor";
        var gate = new TaskCompletionSource<IReadOnlyList<ProfileTabRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        repo.PendingRead = gate.Task;
        Task operation = overwrite ? vm.OverwriteTabAsync("economic") : vm.ReloadTabAsync("economic");
        vm.Economic.EcoStatus = "stable";
        gate.SetResult([]);
        await operation;
        Assert.True(vm.IsDirty);
        Assert.Equal("stable", vm.Economic.EcoStatus);
        Assert.Equal(0, repo.SaveCalls);
    }

    [Fact]
    public async Task SavingOneTabKeepsOtherEditedTabsDirty()
    {
        var actor = TestActorProvider.Admin();
        var vm = new StudentProfileViewModel(CreateTabs(new EmptyProfileRepository(), actor), actor, new RecordingErrorSink())
        { StudentCode = "S1", SchoolYear = "2025/2026" };
        vm.Economic.EcoStatus = "poor";
        vm.Social.FamilyStatus = "stable";
        Assert.True(await vm.SaveTabAsync("economic"));
        Assert.True(vm.HasUnsavedChanges);
        Assert.True(await vm.SaveTabAsync("social"));
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task InvalidStoredTabDoesNotPreventLoadingOrOverwriteStoredData()
    {
        var actor = TestActorProvider.Admin();
        EmptyProfileRepository repository = new() { Rows = [new("health", "{broken", null), new("economic", "{\"eco_status\":\"poor\"}", null)] };
        var vm = new StudentProfileViewModel(CreateTabs(repository, actor), actor, new RecordingErrorSink(), new GuidanceProfileQuery())
        { StudentCode = "S1", SchoolYear = "2025/2026" };
        await vm.LoadAsync();
        Assert.True(vm.HasProfile);
        Assert.Equal("poor", vm.Economic.EcoStatus);
        Assert.Contains("الحفظ متوقف", vm.StatusMessage);
        await vm.SaveAllTabsAsync();
        Assert.False(await vm.SaveTabAsync("health"));
        Assert.Equal(0, repository.SaveCalls);
    }

    [Fact]
    public async Task TabEditMarksThePageDirtyAndSavesStampTheActorId()
    {
        EmptyProfileRepository repository = new();
        var actor = TestActorProvider.Admin();
        var vm = new StudentProfileViewModel(
            CreateTabs(repository, actor),
            actor,
            new RecordingErrorSink())
        {
            StudentCode = "S0001",
            SchoolYear = "2025/2026",
        };

        Assert.False(vm.IsDirty);

        vm.Economic.EcoStatus = "poor";
        Assert.True(vm.HasUnsavedChanges);
        Assert.True(vm.IsDirty);

        Assert.True(await vm.SaveTabAsync("economic"));
        Assert.Equal("1", repository.LastUpdatedBy);
        Assert.False(vm.IsDirty);
    }

    private sealed class ConflictProfileRepository : IProfileRepository
    {
        public Dictionary<string, ProfileTabRow> Tabs { get; } = new(StringComparer.Ordinal);
        public int SaveCalls { get; private set; }
        public int SnapshotCalls { get; private set; }

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<ProfileTabRow>>(Tabs.Values.ToList());
        }

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null, CancellationToken ct = default)
        {
            SaveCalls++;
            if (Tabs.TryGetValue(tabKey, out ProfileTabRow? current))
            {
                if (expectedUpdatedAt is null || expectedUpdatedAt.Value != current.UpdatedAt)
                {
                    return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Conflict, null));
                }
            }
            else if (expectedUpdatedAt is not null)
            {
                return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Conflict, null));
            }

            DateTime newTime = DateTime.UtcNow;
            ProfileTabRow updated = new(tabKey, sanitizedDataJson, updatedBy, newTime);
            Tabs[tabKey] = updated;
            return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, newTime));
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel,
            string? updatedBy, CancellationToken ct = default)
        {
            SnapshotCalls++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ConflictKeepsEditsAndOffersChoice()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        ConflictProfileRepository repo = new();
        DateTime initialTime = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"stable\"}", "1", initialTime);

        var vm = new StudentProfileViewModel(CreateTabs(repo, actor), actor, new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();

        Assert.Equal("stable", vm.Economic.EcoStatus);
        Assert.False(vm.HasUnsavedChanges);
        Assert.False(vm.HasConflict);

        vm.Economic.EcoStatus = "poor";
        Assert.True(vm.HasUnsavedChanges);

        // Remote concurrent modification
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"middle\"}", "2", initialTime.AddMinutes(5));

        bool saved = await vm.SaveTabAsync("economic");
        Assert.False(saved);
        Assert.True(vm.HasConflict);
        Assert.Equal("economic", vm.ConflictedTabKey);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("poor", vm.Economic.EcoStatus);
        Assert.True(vm.ReloadTabCommand.CanExecute("economic"));
        Assert.True(vm.OverwriteTabCommand.CanExecute("economic"));
    }

    [Fact]
    public async Task OverwriteAfterConflictSaves()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        ConflictProfileRepository repo = new();
        DateTime initialTime = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"stable\"}", "1", initialTime);

        var vm = new StudentProfileViewModel(CreateTabs(repo, actor), actor, new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();

        vm.Economic.EcoStatus = "poor";

        DateTime remoteTime = initialTime.AddMinutes(5);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"middle\"}", "2", remoteTime);

        bool saved = await vm.SaveTabAsync("economic");
        Assert.False(saved);
        Assert.True(vm.HasConflict);

        bool overwritten = await vm.OverwriteTabAsync("economic");
        Assert.True(overwritten);
        Assert.False(vm.HasConflict);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Contains("\"poor\"", repo.Tabs["economic"].DataJson);
    }

    [Fact]
    public async Task ReloadAfterConflictDiscardsEdits()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        ConflictProfileRepository repo = new();
        DateTime initialTime = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"stable\"}", "1", initialTime);

        var vm = new StudentProfileViewModel(CreateTabs(repo, actor), actor, new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();

        vm.Economic.EcoStatus = "poor";

        DateTime remoteTime = initialTime.AddMinutes(5);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"middle\"}", "2", remoteTime);

        bool saved = await vm.SaveTabAsync("economic");
        Assert.False(saved);
        Assert.True(vm.HasConflict);

        await vm.ReloadTabAsync("economic");
        Assert.False(vm.HasConflict);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal("middle", vm.Economic.EcoStatus);
    }

    [Fact]
    public async Task SaveAllReportsConflictedTabsAndTakesNoSnapshot()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        ConflictProfileRepository repo = new();
        DateTime initialTime = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"stable\"}", "1", initialTime);
        repo.Tabs["social"] = new ProfileTabRow("social", "{\"family_status\":\"stable\"}", "1", initialTime);

        var vm = new StudentProfileViewModel(CreateTabs(repo, actor), actor, new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();

        vm.Economic.EcoStatus = "poor";
        vm.Social.FamilyStatus = "orphan";

        DateTime remoteTime = initialTime.AddMinutes(5);
        repo.Tabs["social"] = new ProfileTabRow("social", "{\"family_status\":\"divorced\"}", "2", remoteTime);

        await vm.SaveAllTabsAsync();
        Assert.True(vm.HasConflict);
        Assert.Equal("social", vm.ConflictedTabKey);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(0, repo.SnapshotCalls);
    }

    [Fact]
    public async Task DirtyTabSummaryTracksEditsSaveReloadAndPartialFailure()
    {
        var actor = TestActorProvider.Admin(Pencil2.Domain.Grading.CycleCodes.Qualifiant);
        ConflictProfileRepository repo = new();
        DateTime initialTime = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        repo.Tabs["economic"] = new ProfileTabRow("economic", "{\"eco_status\":\"stable\"}", "1", initialTime);
        repo.Tabs["social"] = new ProfileTabRow("social", "{\"family_status\":\"complete\"}", "1", initialTime);

        var vm = new StudentProfileViewModel(CreateTabs(repo, actor), actor, new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        Assert.Equal(string.Empty, vm.DirtyTabSummary);
        Assert.False(vm.HasUnsavedChanges);

        vm.Economic.EcoStatus = "poor";
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("الجانب الاقتصادي", vm.DirtyTabSummary);

        vm.Social.FamilyStatus = "divorced";
        Assert.Contains("الجانب الاقتصادي", vm.DirtyTabSummary);
        Assert.Contains("الجانب الاجتماعي", vm.DirtyTabSummary);

        bool saved = await vm.SaveTabAsync("economic");
        Assert.True(saved);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("الجانب الاجتماعي", vm.DirtyTabSummary);

        await vm.ReloadTabAsync("social");
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(string.Empty, vm.DirtyTabSummary);

        // Edit both tabs again, and trigger partial failure in SaveAllTabsAsync
        vm.Economic.EcoStatus = "poor";
        vm.Social.FamilyStatus = "widow";
        DateTime remoteTime = initialTime.AddMinutes(5);
        repo.Tabs["social"] = new ProfileTabRow("social", "{\"family_status\":\"divorced\"}", "2", remoteTime);

        await vm.SaveAllTabsAsync();
        Assert.True(vm.HasConflict);
        Assert.Equal("social", vm.ConflictedTabKey);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal("الجانب الاجتماعي", vm.DirtyTabSummary);
        Assert.Contains("الجانب الاجتماعي", vm.StatusMessage);
    }

    private sealed class MutableCorrectionSession(ChangingActor actor) : ICorrectionSession
    {
        public ActorContext Current => actor.Current;
        public CorrectionSessionStamp Stamp { get; set; } = new(7, 42, "2025/2026");
        public CorrectionSessionStamp CorrectionStamp => Stamp;
    }

    /// <summary>Bumps the session context stamp on the first tab write, simulating a destination switch published mid-save.</summary>
    private sealed class ScopeBumpRepository(MutableCorrectionSession session) : IProfileRepository
    {
        public List<string> SavedTabs { get; } = [];
        public int SaveCalls { get; private set; }
        public int SnapshotCalls { get; private set; }

        public Task<IReadOnlyList<ProfileTabRow>> ListTabsAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProfileTabRow>>([]);

        public Task<SaveTabOutcome> SaveTabAsync(
            string studentCode, string schoolYear, string cycleCode, string tabKey,
            string sanitizedDataJson, string? updatedBy, DateTime? expectedUpdatedAt = null,
            CancellationToken ct = default)
        {
            SaveCalls++;
            SavedTabs.Add(tabKey);
            session.Stamp = session.Stamp with { ContextGeneration = 43, SelectedYear = "2026/2027" };
            return Task.FromResult(new SaveTabOutcome(SaveTabStatus.Saved, DateTime.UtcNow));
        }

        public Task SaveRiskSnapshotAsync(
            string studentCode, string schoolYear, string cycleCode, long? riskScore, string? riskLevel,
            string? updatedBy, CancellationToken ct = default)
        {
            SnapshotCalls++;
            return Task.CompletedTask;
        }
    }

    private static ProfileTabService CreateTabs(
        IProfileRepository repository, IActorProvider actor, ICorrectionSession? session) =>
        new(repository, actor, new AcademicWriteGuard(actor,
            Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance, new AcademicYear2025Clock()),
            session: session);

    [Fact]
    public async Task SaveAllPinsWritesToCapturedScopeWhenTheContextChangesMidSave()
    {
        ChangingActor actor = new();
        MutableCorrectionSession session = new(actor);
        ScopeBumpRepository repo = new(session);
        var vm = new StudentProfileViewModel(
            CreateTabs(repo, actor, session), actor, new RecordingErrorSink(), new GuidanceProfileQuery(),
            correctionSession: session)
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        vm.Economic.EcoStatus = "poor";
        vm.Social.FamilyStatus = "orphan";

        await vm.SaveAllTabsAsync();

        // The first tab committed in the captured scope; every later write and the
        // risk snapshot were refused because the session context moved on.
        Assert.Equal(["economic"], repo.SavedTabs);
        Assert.Equal(1, repo.SaveCalls);
        Assert.Equal(0, repo.SnapshotCalls);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Contains("فشل", vm.StatusMessage);
    }

    [Fact]
    public async Task LateTabConflictDoesNotChangeTheNewlyLoadedProfilesState()
    {
        var pending = new TaskCompletionSource<SaveTabOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new EmptyProfileRepository { PendingSave = pending.Task };
        var actor = TestActorProvider.Admin();
        var vm = new StudentProfileViewModel(CreateTabs(repository, actor), actor,
            new RecordingErrorSink(), new GuidanceProfileQuery())
        {
            StudentCode = "S1",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        vm.Economic.EcoStatus = "poor";
        Task<bool> save = vm.SaveTabAsync("economic");
        Assert.Equal(1, repository.SaveCalls);

        vm.StudentCode = "S2";
        await vm.LoadAsync();
        vm.Social.FamilyStatus = "orphan";
        pending.SetResult(new SaveTabOutcome(SaveTabStatus.Conflict, null));

        Assert.False(await save);
        Assert.Equal("S2", vm.Profile?.Student?.Code);
        Assert.False(vm.HasConflict);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Null(vm.StatusMessage);
    }

    [Fact]
    public async Task SaveTabRefusesWhenTheScopeDriftedBeforeTheSaveBegins()
    {
        ChangingActor actor = new();
        MutableCorrectionSession session = new(actor);
        ScopeBumpRepository repo = new(session);
        var vm = new StudentProfileViewModel(
            CreateTabs(repo, actor, session), actor, new RecordingErrorSink(), new GuidanceProfileQuery(),
            correctionSession: session)
        {
            StudentCode = "ST001",
            SchoolYear = "2025/2026",
        };
        await vm.LoadAsync();
        vm.Economic.EcoStatus = "poor";
        // A destination switch was published between loading and saving.
        session.Stamp = session.Stamp with { ContextGeneration = 43, SelectedYear = "2026/2027" };

        bool saved = await vm.SaveTabAsync("economic");

        Assert.False(saved);
        Assert.Equal(0, repo.SaveCalls);
        Assert.True(vm.HasUnsavedChanges);
        Assert.False(vm.HasConflict);
    }
}
