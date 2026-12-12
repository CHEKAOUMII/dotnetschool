using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Errors;
using Pencil2.App.ImportCenter;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.App.Tests.TestSupport;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.ImportCenter.Fet;
using Pencil2.Application.Staff;
using Pencil2.Application.Students;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using Xunit;
using ISessionSchoolYearProvider = Pencil2.App.Common.Session.ISchoolYearProvider;
using IStaffSchoolYearProvider = Pencil2.Application.Staff.ISchoolYearProvider;

namespace Pencil2.App.Tests.ImportCenter;

[Collection(WpfUiCollectionDefinition.Name)]
public sealed class ImportCenterFetMappingTests
{
    private static readonly ILocalizer Localizer = new PassThroughLocalizer();

    private sealed class PassThroughLocalizer : ILocalizer
    {
        public System.Globalization.CultureInfo CurrentCulture { get; set; } =
            System.Globalization.CultureInfo.GetCultureInfo("ar");

        public string GetString(string key) => key;

        public string GetString(string key, params object?[] args) =>
            $"{key}:{string.Join(",", args)}";

        public bool TryGetString(string key, out string value)
        {
            value = key;
            return true;
        }
    }

    [Fact]
    public void GroupedComboBoxGeneratesVisibleItemContainersUnderGroupHeaders()
    {
        WpfTestApp.Run(() =>
        {
            var items = new ObservableCollection<FetTeacherCandidateOption>
            {
                new(1, "أحمد الدمسيري ★ (مقترح)", "مقترح", "suggested", "MATH"),
                new(2, "خالد الناصري", "المادة نفسها: الرياضيات", "same-subject", "MATH"),
            };

            ICollectionView view = CollectionViewSource.GetDefaultView(items);
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FetTeacherCandidateOption.GroupLabel)));

            var combo = new ComboBox
            {
                ItemsSource = view,
                SelectedValuePath = nameof(FetTeacherCandidateOption.TeacherId),
                DisplayMemberPath = nameof(FetTeacherCandidateOption.DisplayText),
                IsDropDownOpen = true,
                Width = 260,
                Height = 36,
            };
            ScrollViewer.SetCanContentScroll(combo, false);
            VirtualizingPanel.SetIsVirtualizing(combo, false);
            combo.GroupStyle.Add(new GroupStyle());

            var window = new Window
            {
                Content = combo,
                Width = 320,
                Height = 240,
                ShowInTaskbar = false,
            };
            window.Show();
            combo.ApplyTemplate();
            combo.IsDropDownOpen = true;
            combo.UpdateLayout();
            var popup = combo.Template.FindName("PART_Popup", combo) as System.Windows.Controls.Primitives.Popup;
            popup?.Child?.Measure(new Size(260, 320));
            popup?.Child?.Arrange(new Rect(0, 0, 260, 320));
            popup?.Child?.UpdateLayout();

            try
            {
                var container0 = combo.ItemContainerGenerator.ContainerFromIndex(0) as ComboBoxItem;
                var container1 = combo.ItemContainerGenerator.ContainerFromIndex(1) as ComboBoxItem;

                Assert.NotNull(container0);
                Assert.NotNull(container1);
                Assert.Equal(Visibility.Visible, container0.Visibility);
                Assert.Equal(Visibility.Visible, container1.Visibility);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void FetSubjectMappingItemPreselectsSuggestionAndTracksChanges()
    {
        var item = new FetSubjectItem(
            "علوم 4",
            SubjectCode: null,
            MatchStatus: "suggested",
            SuggestedCode: "EARTH_SCIENCES",
            LessonCount: 4,
            TeacherCount: 1,
            TeacherNames: ["خديجة الدنا"]);

        var vmItem = new FetSubjectMappingItem(
            item,
            [new FetSubjectCatalogOption("EARTH_SCIENCES", "علوم الحياة والأرض")],
            [new FetSubjectCatalogOption("MATH", "الرياضيات")],
            Localizer);

        Assert.False(vmItem.IsMatchedInitially);
        Assert.Equal("EARTH_SCIENCES", vmItem.SelectedSubjectCode);
        Assert.True(vmItem.HasChanges);

        vmItem.SelectedSubjectCode = null;
        Assert.False(vmItem.HasChanges);
    }

    [Fact]
    public void FetTeacherMappingItemFiltersCandidatesBySelectedSubjectAndShowAllTeachers()
    {
        var unresolved = new FetUnresolvedTeacher(
            Key: "tafwij:أحمد دمسيري",
            SourceName: "أحمد دمسيري",
            MatchStatus: "unmatched",
            Subjects: ["الرياضيات"],
            Classes: ["2APIC-7"],
            Candidates:
            [
                new FetTeacherCandidate(10, "أحمد الدمسيري", "الرياضيات", "suggested", "الرياضيات", "MATH", 0.95),
                new FetTeacherCandidate(11, "سعيد المرابط", "الرياضيات", "same-subject", "الرياضيات", "MATH", null),
                new FetTeacherCandidate(12, "خديجة الدنا", "علوم الحياة والأرض", "other", "علوم الحياة والأرض", "EARTH_SCIENCES", null),
                new FetTeacherCandidate(13, "أستاذ بدون مادة", null, "unclassified", null, null, null),
            ],
            SubjectOptions:
            [
                new FetSubjectOption("MATH", "الرياضيات", 4, IsTeacherSubject: true),
                new FetSubjectOption("EARTH_SCIENCES", "علوم الحياة والأرض", 0, IsTeacherSubject: false),
            ],
            PreselectedTeacherId: 10,
            IsTemporaryName: false);

        var vmItem = new FetTeacherMappingItem(unresolved, Localizer);

        Assert.Equal("MATH", vmItem.SelectedSubjectCode);
        Assert.Null(vmItem.SelectedTeacherId);
        vmItem.SelectedTeacherId = 10;
        Assert.Equal(10, vmItem.SelectedTeacherId);
        Assert.False(vmItem.ShowAllTeachers);

        // Filtered to MATH + unclassified
        FetTeacherCandidateOption[] mathVisible = vmItem.CandidateOptionsView.Cast<FetTeacherCandidateOption>().ToArray();
        Assert.Contains(mathVisible, c => c.TeacherId == 10);
        Assert.Contains(mathVisible, c => c.TeacherId == 11);
        Assert.Contains(mathVisible, c => c.TeacherId == 13);
        Assert.DoesNotContain(mathVisible, c => c.TeacherId == 12);

        // Switch subject filter to EARTH_SCIENCES
        vmItem.SelectedSubjectCode = "EARTH_SCIENCES";
        FetTeacherCandidateOption[] earthVisible = vmItem.CandidateOptionsView.Cast<FetTeacherCandidateOption>().ToArray();
        Assert.Contains(earthVisible, c => c.TeacherId == 12);
        Assert.Contains(earthVisible, c => c.TeacherId == 13);
        Assert.DoesNotContain(earthVisible, c => c.TeacherId == 10);

        // Enable ShowAllTeachers
        vmItem.ShowAllTeachers = true;
        FetTeacherCandidateOption[] allVisible = vmItem.CandidateOptionsView.Cast<FetTeacherCandidateOption>().ToArray();
        Assert.Equal(4, allVisible.Length);
    }

    [Theory]
    [InlineData("alias-suggested")]
    [InlineData("suggested")]
    [InlineData("ambiguous")]
    public void SectionSuggestionRequiresAnExplicitChoice(string status)
    {
        var source = new FetSectionItem("source", null, status, "CANONICAL",
            ["CANONICAL"], 1, 1, [], []);
        var item = new FetSectionMappingItem(source, [new FetSectionOption("CANONICAL", "Class")], Localizer);

        Assert.Null(item.SelectedSectionCode);
        Assert.False(item.HasChanges);
        item.SelectedSectionCode = "CANONICAL";
        Assert.True(item.HasChanges);
        item.SelectedSectionCode = null;
        Assert.False(item.HasChanges);
    }

    [Fact]
    public void HistoricalYearChangesSaveButtonLabels()
    {
        using TestHost host = new();
        var clock = new TestClock();
        var session = new TestCorrectionSession(CycleCodes.Qualifiant, "2026/2027", Roles.Directeur);
        var corrections = new CorrectionExecution(session, clock);

        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            session,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            Localizer,
            host.Services.GetRequiredService<ISessionSchoolYearProvider>(),
            new RecordingErrorSink(),
            messages: new FakeMessageService(),
            clock: clock,
            corrections: corrections);

        // Current school year
        vm.Context = new ImportContext("2026/2027", CycleCodes.Qualifiant, "SCH01", 0);
        Assert.False(vm.IsHistoricalYear);
        Assert.False(vm.IsFutureYear);
        Assert.False(vm.CanCorrectMappings);
        Assert.Equal("Import_Fet_Mapping_Confirm", vm.SaveMappingsText);
        Assert.Equal("Import_Fet_Step3_Confirm", vm.SaveSectionMappingsText);

        // Future school year
        vm.Context = new ImportContext("2027/2028", CycleCodes.Qualifiant, "SCH01", 0);
        Assert.False(vm.IsHistoricalYear);
        Assert.True(vm.IsFutureYear);
        Assert.False(vm.CanCorrectMappings);

        // Historical school year
        vm.Context = new ImportContext("2024/2025", CycleCodes.Qualifiant, "SCH01", 0);
        Assert.True(vm.IsHistoricalYear);
        Assert.False(vm.IsFutureYear);
        Assert.True(vm.CanCorrectMappings);
        Assert.Equal("تصحيح مطابقات الأساتذة", vm.SaveMappingsText);
        Assert.Equal("تصحيح مطابقات الأقسام", vm.SaveSectionMappingsText);
    }

    [Fact]
    public void HistoricalMappingCorrectionDeniedWithoutYearReopen()
    {
        using TestHost host = new();
        var clock = new TestClock();
        // Teacher role does not have YearReopen or ImportWrite
        var session = new TestCorrectionSession(CycleCodes.Qualifiant, "2024/2025", Roles.Censeur);
        var corrections = new CorrectionExecution(session, clock);

        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            session,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            Localizer,
            host.Services.GetRequiredService<ISessionSchoolYearProvider>(),
            new RecordingErrorSink(),
            clock: clock,
            corrections: corrections);

        vm.Context = new ImportContext("2024/2025", CycleCodes.Qualifiant, "SCH01", 0);
        Assert.True(vm.IsHistoricalYear);
        Assert.False(vm.CanCorrectMappings);
        Assert.False(vm.SaveMappingsCommand.CanExecute(null));
        Assert.False(vm.SaveSectionMappingsCommand.CanExecute(null));
    }

    [Fact]
    public async Task HistoricalTeacherMappingCorrectionWarnsAnnualAliasScopeAndPromptsReason()
    {
        using TestHost host = new();
        var clock = new TestClock();
        var session = new TestCorrectionSession(CycleCodes.Qualifiant, "2024/2025", Roles.Directeur);
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessageService
        {
            ConfirmResultToReturn = new ConfirmResult(true, "Correction reason confirmed", false)
        };

        var teacherStore = new FakeTeacherImportStore
        {
            Teachers = [new Teacher { Id = 10, SchoolYear = "2024/2025", FullName = "Official Teacher" }]
        };
        var timetableStore = new FakeTimetableStore
        {
            Json = UnresolvedTimetable("Prof One")
        };
        var uow = new FakeUnitOfWork();
        var auditSink = new FakeAuditSink();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);

        var service = new FetTeacherMappingService(
            teacherStore,
            timetableStore,
            new FakeSchoolYearProvider("2024/2025"),
            session,
            uow,
            auditSink,
            guard: guard);

        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            session,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            Localizer,
            host.Services.GetRequiredService<ISessionSchoolYearProvider>(),
            new RecordingErrorSink(),
            teacherImportStore: teacherStore,
            timetableDataStore: timetableStore,
            fetTeacherMappingService: service,
            unitOfWork: uow,
            importAuditSink: auditSink,
            messages: messages,
            clock: clock,
            corrections: corrections);

        vm.Context = new ImportContext("2024/2025", CycleCodes.Qualifiant, "SCH01", 0);

        var unresolved = new FetUnresolvedTeacher(
            "tafwij:Prof One", "Prof One", "unmatched", ["MATH"], ["1APIC-1"],
            [new FetTeacherCandidate(10, "Official Teacher", "MATH", "suggested", "MATH", "MATH", 0.9)],
            [new FetSubjectOption("MATH", "Math", 4, true)],
            10, false);
        var mappingItem = new FetTeacherMappingItem(unresolved, Localizer) { SelectedTeacherId = 10 };
        vm.FetMappings.Add(mappingItem);
        vm.SetTeacherReviewForTesting(new FetTeacherReview("2024/2025", CycleCodes.Qualifiant, 1, 1, timetableStore.GenerationId, session.CorrectionStamp));

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.SaveMappingsCommand).ExecuteAsync(null);

        Assert.NotNull(messages.LastConfirmRequest);
        Assert.True(messages.LastConfirmRequest.RequireInput);
        Assert.Contains("TeacherAlias", messages.LastConfirmRequest.Detail);
        Assert.Contains("سنوية", messages.LastConfirmRequest.Detail);
        Assert.Contains("2024/2025", messages.LastConfirmRequest.Message);
        Assert.Equal(1, auditSink.CorrectionEvents);
    }

    [Fact]
    public async Task HistoricalTeacherMappingCorrectionBlankReasonDisplaysErrorAndAborts()
    {
        using TestHost host = new();
        var clock = new TestClock();
        var session = new TestCorrectionSession(CycleCodes.Qualifiant, "2024/2025", Roles.Directeur);
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessageService
        {
            ConfirmResultToReturn = new ConfirmResult(true, "   ", false)
        };

        var teacherStore = new FakeTeacherImportStore
        {
            Teachers = [new Teacher { Id = 10, SchoolYear = "2024/2025", FullName = "Official Teacher" }]
        };
        var timetableStore = new FakeTimetableStore
        {
            Json = UnresolvedTimetable("Prof One")
        };
        var uow = new FakeUnitOfWork();
        var auditSink = new FakeAuditSink();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);

        var service = new FetTeacherMappingService(
            teacherStore,
            timetableStore,
            new FakeSchoolYearProvider("2024/2025"),
            session,
            uow,
            auditSink,
            guard: guard);

        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            session,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            Localizer,
            host.Services.GetRequiredService<ISessionSchoolYearProvider>(),
            new RecordingErrorSink(),
            teacherImportStore: teacherStore,
            timetableDataStore: timetableStore,
            fetTeacherMappingService: service,
            unitOfWork: uow,
            importAuditSink: auditSink,
            messages: messages,
            clock: clock,
            corrections: corrections);

        vm.Context = new ImportContext("2024/2025", CycleCodes.Qualifiant, "SCH01", 0);

        var unresolved = new FetUnresolvedTeacher(
            "tafwij:Prof One", "Prof One", "unmatched", ["MATH"], ["1APIC-1"],
            [new FetTeacherCandidate(10, "Official Teacher", "MATH", "suggested", "MATH", "MATH", 0.9)],
            [new FetSubjectOption("MATH", "Math", 4, true)],
            10, false);
        var mappingItem = new FetTeacherMappingItem(unresolved, Localizer) { SelectedTeacherId = 10 };
        vm.FetMappings.Add(mappingItem);
        vm.SetTeacherReviewForTesting(new FetTeacherReview("2024/2025", CycleCodes.Qualifiant, 1, 1, timetableStore.GenerationId, session.CorrectionStamp));

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.SaveMappingsCommand).ExecuteAsync(null);

        Assert.Equal("سبب التصحيح مطلوب", vm.FailureMessage);
        Assert.Equal(0, auditSink.CorrectionEvents);
    }

    [Fact]
    public async Task HistoricalTeacherMappingCorrectionCancelLeavesMappingsUnsaved()
    {
        using TestHost host = new();
        var clock = new TestClock();
        var session = new TestCorrectionSession(CycleCodes.Qualifiant, "2024/2025", Roles.Directeur);
        var corrections = new CorrectionExecution(session, clock);
        var messages = new FakeMessageService
        {
            ConfirmResultToReturn = new ConfirmResult(false, null, false)
        };

        var teacherStore = new FakeTeacherImportStore
        {
            Teachers = [new Teacher { Id = 10, SchoolYear = "2024/2025", FullName = "Official Teacher" }]
        };
        var timetableStore = new FakeTimetableStore
        {
            Json = UnresolvedTimetable("Prof One")
        };
        var uow = new FakeUnitOfWork();
        var auditSink = new FakeAuditSink();
        var guard = new AcademicWriteGuard(session, PermissiveSchoolYearCalendarSnapshot.Instance, clock);

        var service = new FetTeacherMappingService(
            teacherStore,
            timetableStore,
            new FakeSchoolYearProvider("2024/2025"),
            session,
            uow,
            auditSink,
            guard: guard);

        var vm = new ImportCenterViewModel(
            host.Services.GetRequiredService<ImportPipeline>(),
            host.Services.GetRequiredService<IStudentRepository>(),
            host.Services.GetRequiredService<IStudentYearClear>(),
            host.Services.GetRequiredService<ISchoolIdentityStore>(),
            session,
            host.Services.GetRequiredService<Pencil2.Infrastructure.Audit.IAuditReader>(),
            host.Services.GetRequiredService<IUserPrompts>(),
            Localizer,
            host.Services.GetRequiredService<ISessionSchoolYearProvider>(),
            new RecordingErrorSink(),
            teacherImportStore: teacherStore,
            timetableDataStore: timetableStore,
            fetTeacherMappingService: service,
            unitOfWork: uow,
            importAuditSink: auditSink,
            messages: messages,
            clock: clock,
            corrections: corrections);

        vm.Context = new ImportContext("2024/2025", CycleCodes.Qualifiant, "SCH01", 0);

        var unresolved = new FetUnresolvedTeacher(
            "tafwij:Prof One", "Prof One", "unmatched", ["MATH"], ["1APIC-1"],
            [new FetTeacherCandidate(10, "Official Teacher", "MATH", "suggested", "MATH", "MATH", 0.9)],
            [new FetSubjectOption("MATH", "Math", 4, true)],
            10, false);
        var mappingItem = new FetTeacherMappingItem(unresolved, Localizer) { SelectedTeacherId = 10 };
        vm.FetMappings.Add(mappingItem);
        vm.SetTeacherReviewForTesting(new FetTeacherReview("2024/2025", CycleCodes.Qualifiant, 1, 1, timetableStore.GenerationId, session.CorrectionStamp));

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)vm.SaveMappingsCommand).ExecuteAsync(null);

        Assert.Equal(0, auditSink.CorrectionEvents);
        Assert.Empty(teacherStore.Aliases);
    }

    private sealed class TestClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class TestCorrectionSession : ICorrectionSession
    {
        public ActorContext Current { get; }
        public CorrectionSessionStamp CorrectionStamp { get; }

        public TestCorrectionSession(string cycle, string year, string role = Roles.Directeur)
        {
            Current = new ActorContext(1, cycle, new HashSet<string> { role });
            CorrectionStamp = new CorrectionSessionStamp(1, 1, year);
        }
    }

    private sealed class FakeMessageService : IMessageService
    {
        public ConfirmRequest? LastConfirmRequest { get; private set; }
        public ConfirmResult ConfirmResultToReturn { get; set; } = new(true, "Valid reason", false);

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            LastConfirmRequest = request;
            return Task.FromResult(ConfirmResultToReturn);
        }

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => new NoopLoadingHandle();
        public void ReportValidation(System.Collections.Generic.IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<System.Collections.Generic.IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }

        private sealed class NoopLoadingHandle : ILoadingHandle
        {
            public void Dispose() { }
            public void Update(string message) { }
        }
    }

    private sealed class FakeTeacherImportStore : ITeacherImportStore
    {
        public IReadOnlyList<Teacher> Teachers { get; init; } = [];
        public List<TeacherAlias> Aliases { get; init; } = [];

        public Task<IReadOnlyList<Teacher>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Teacher>>(Teachers.Where(t => t.SchoolYear == schoolYear).ToArray());

        public Task<int> AddAsync(Teacher teacher, CancellationToken ct = default) =>
            Task.FromResult(teacher.Id);

        public Task UpdateAsync(Teacher teacher, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<TeacherAlias>> ListAliasesAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherAlias>>(Aliases.Where(a => a.SchoolYear == schoolYear).ToArray());

        public Task UpsertAliasAsync(int teacherId, string schoolYear, string aliasName, string source, CancellationToken ct = default)
        {
            string normalized = TeacherNameKey.NormalizeIdentityKey(aliasName);
            Aliases.Add(new TeacherAlias
            {
                TeacherId = teacherId,
                SchoolYear = schoolYear,
                AliasName = aliasName,
                AliasNormalized = normalized,
                Source = source,
            });
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTimetableStore : ITimetableDataStore
    {
        public string Json { get; set; } = string.Empty;
        public int Revision { get; set; } = 1;
        public string GenerationId { get; set; } = "gen1";

        public Task<TimetableDataRow?> GetAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<TimetableDataRow?>(new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = cycleCode,
                DataJson = Json,
                Revision = Revision,
                GenerationId = GenerationId,
            });

        public Task<IReadOnlyList<TimetableDataRow>> ListByYearAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TimetableDataRow>>([new TimetableDataRow
            {
                SchoolYear = schoolYear,
                CycleCode = CycleCodes.Qualifiant,
                DataJson = Json,
                Revision = Revision,
                GenerationId = GenerationId,
            }]);

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, int? expectedRevision = null, string? expectedGenerationId = null, string? policyJson = null, CancellationToken ct = default)
        {
            Revision++;
            Json = json;
            return Task.CompletedTask;
        }

        public Task UpsertAsync(string schoolYear, string cycleCode, string json, CancellationToken ct = default) =>
            UpsertAsync(schoolYear, cycleCode, json, null, null, null, ct);

        public Task DeleteAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeSchoolYearProvider(string year = "2024/2025") : IStaffSchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) => Task.FromResult<string?>(year);
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeAuditSink : IImportLifecycleAuditSink
    {
        public int CorrectionEvents { get; private set; }

        public Task RecordFetTeacherMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RecordFetSectionMappingsSavedAsync(int mappingCount, string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RecordFetTeacherMappingCorrectionAsync(string schoolYear, string cycleCode, long actorUserId, string reason, string beforeJson, string afterJson, CancellationToken ct = default)
        {
            CorrectionEvents++;
            return Task.CompletedTask;
        }

        public Task RecordFetSectionMappingCorrectionAsync(string schoolYear, string cycleCode, long actorUserId, string reason, string beforeJson, string afterJson, CancellationToken ct = default)
        {
            CorrectionEvents++;
            return Task.CompletedTask;
        }

        public Task RecordFetTimetableClearedAsync(string schoolYear, string cycleCode, long actorUserId, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static string UnresolvedTimetable(string sourceName)
    {
        string key = $"tafwij:{sourceName}";
        return $$"""
        {
          "version": 2,
          "teachers": [
            {
              "key": "{{key}}",
              "name": "{{key}}",
              "displayName": "{{sourceName}}",
              "sourceName": "{{sourceName}}",
              "sourceDisplayName": "{{sourceName}}",
              "teacherId": null,
              "teacherName": null,
              "matchStatus": "unmatched",
              "candidateTeacherIds": []
            }
          ],
          "teacherMetaByKey": {
            "{{key}}": {
              "key": "{{key}}",
              "name": "{{key}}",
              "displayName": "{{sourceName}}",
              "sourceName": "{{sourceName}}",
              "sourceDisplayName": "{{sourceName}}",
              "teacherId": null,
              "teacherName": null,
              "matchStatus": "unmatched",
              "candidateTeacherIds": []
            }
          },
          "timetables": {
            "{{key}}": {
              "الاثنين": {
                "morning": {
                  "H1": { "subject": "MATH", "students": "1APIC-1", "room": "" }
                }
              }
            }
          },
          "unresolvedTeacherKeys": ["{{key}}"]
        }
        """;
    }
}
