// Slice 2 (staff detail/create/edit): VM + validation + dialog tests.
// Fakes are in-memory; real TeacherService/AffiliationService run over them.

using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Data;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Teachers;
using CommunityToolkit.Mvvm.Input;
using Xunit;

namespace Pencil2.App.Tests.Teachers;

public sealed class TeacherDetailEditTests
{
    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        private readonly List<Teacher> _rows = [];
        private int _nextId = 1;

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            _rows.Where(t => t.SchoolYear == schoolYear).ToList();

        public Teacher? Find(int id, CancellationToken ct = default) =>
            _rows.FirstOrDefault(t => t.Id == id);

        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            teacher.Id = _nextId++;
            _rows.Add(teacher);
            return teacher.Id;
        }

        public void Update(Teacher teacher, CancellationToken ct = default)
        {
        }

        public void SoftDelete(int id, CancellationToken ct = default) =>
            Find(id, ct)!.DeletedAt = DateTime.UtcNow;

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class FakeAffiliationRepository : IAffiliationRepository
    {
        private readonly FakeTeacherRepository _teachers;
        private readonly List<TeacherCycleAffiliation> _rows = [];

        public FakeAffiliationRepository(FakeTeacherRepository teachers) => _teachers = teachers;

        public void Seed(TeacherCycleAffiliation row) => _rows.Add(row);

        private TeacherCycleAffiliation? FindRow(int teacherId, string schoolYear, string cycleCode) =>
            _rows.FirstOrDefault(a =>
                a.TeacherId == teacherId && a.SchoolYear == schoolYear && a.CycleCode == cycleCode);

        public Task<TeacherCycleAffiliation?> FindAsync(int teacherId, string schoolYear,
            string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(FindRow(teacherId, schoolYear, cycleCode));

        public Task<IReadOnlyList<TeacherCycleAffiliation>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<TeacherCycleAffiliation>>(_rows
                .Where(a => a.TeacherId == teacherId && a.SchoolYear == schoolYear).ToList());

        public Task<Teacher?> FindTeacherAsync(int teacherId, CancellationToken ct = default) =>
            Task.FromResult(_teachers.Find(teacherId, ct));

        public Task<bool> IsKnownCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(cycleCode is "C1" or "C2");

        public Task<bool> IsInstitutionCycleAsync(string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(cycleCode is "C1" or "C2");

        public Task UpsertAsync(TeacherCycleAffiliation affiliation, CancellationToken ct = default)
        {
            var existing = FindRow(affiliation.TeacherId, affiliation.SchoolYear, affiliation.CycleCode);
            if (existing is null)
            {
                _rows.Add(affiliation);
            }
            else
            {
                existing.Source = affiliation.Source;
                existing.IsActive = affiliation.IsActive;
                existing.Note = affiliation.Note;
                existing.Reason = affiliation.Reason;
            }

            return Task.CompletedTask;
        }

        public Task DeleteManualAsync(int teacherId, string schoolYear, string cycleCode,
            CancellationToken ct = default)
        {
            var existing = FindRow(teacherId, schoolYear, cycleCode);
            if (existing is not null)
            {
                _rows.Remove(existing);
            }

            return Task.CompletedTask;
        }

        public Task AuditAsync(string kind, int teacherId, string schoolYear, string source,
            IReadOnlyList<string> cycles, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeMessages : IMessageService
    {
        public bool ConfirmAnswer { get; set; } = true;
        public List<ConfirmRequest> Confirms { get; } = [];
        public List<(string Message, MessageSeverity Severity)> Toasts { get; } = [];

        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised;
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported;

        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info)
        {
            Toasts.Add((message, severity));
            ToastRaised?.Invoke(this, (message, severity));
        }

        public ILoadingHandle Loading(string message) => new NullLoading();

        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Confirms.Add(request);
            return Task.FromResult(new ConfirmResult(ConfirmAnswer, null, !ConfirmAnswer));
        }

        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) =>
            Task.FromResult(-1);

        public void ReportValidation(IEnumerable<FieldValidation> issues) =>
            ValidationReported?.Invoke(this, issues.ToList());

        private sealed class NullLoading : ILoadingHandle
        {
            public void Update(string message)
            {
            }

            public void Dispose()
            {
            }
        }
    }

    private const string Year = "2025/2026";
    private static readonly TimeProvider Clock = new FixedClock();

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static AcademicWriteGuard PermissiveGuard(IActorProvider actor) =>
        new(actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);

    private static TeacherEditorViewModel NewEditor(
        FakeTeacherRepository repo, IMessageService? messages = null)
    {
        var actor = TestActorProvider.Admin();
        return new(
            new TeacherService(repo, actor, Clock, guard: PermissiveGuard(actor)),
            new RecordingErrorSink(),
            messages,
            clock: Clock);
    }

    private static TeacherDetailViewModel NewDetail(
        FakeTeacherRepository teachers, FakeAffiliationRepository affiliations,
        IMessageService? messages = null, AssignmentReviewService? assignmentReview = null)
    {
        var actor = TestActorProvider.Admin("C2");
        var guard = PermissiveGuard(actor);
        return new(
            new TeacherService(teachers, actor, Clock, guard: guard),
            teachers,
            affiliations,
            new AffiliationService(affiliations, actor, new StubUnitOfWork(), guard),
            new RecordingErrorSink(),
            messages,
            assignmentReview);
    }

    private sealed class FakeAssignmentReviewRepository : IAssignmentReviewRepository
    {
        public List<AssignmentReviewRow> Rows { get; } = [];

        public Task<IReadOnlyList<AssignmentReviewRow>> ListForTeacherAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>(
                Rows.Where(row => row.Assignment.TeacherId == teacherId).ToList());

        public Task<IReadOnlyList<AssignmentReviewRow>> ListReviewQueueAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AssignmentReviewRow>>(Rows);

        public Task<AssignmentReviewRow?> FindAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(Rows.FirstOrDefault(row => row.Assignment.Id == id));

        public Task<IReadOnlySet<int>> FindSuggestionTeachersInScopeAsync(
            IReadOnlyCollection<int> teacherIds, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlySet<int>>(teacherIds.ToHashSet());

        public Task<int> AddSuggestionsAsync(
            IReadOnlyList<TeacherTeachingAssignment> suggestions, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task UpdateDecisionAsync(
            int id, string cycleCode, string confidence, string decisionSource,
            int? decidedByUserId, string decidedAt, bool isActive, CancellationToken ct = default)
        {
            TeacherTeachingAssignment? row = Rows.Select(item => item.Assignment)
                .FirstOrDefault(item => item.Id == id);
            if (row is not null)
            {
                row.CycleCode = cycleCode;
                row.Confidence = confidence;
                row.DecisionSource = decisionSource;
                row.DecidedByUserId = decidedByUserId;
                row.DecidedAt = decidedAt;
                row.IsActive = isActive;
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FixedYear : Pencil2.Application.Staff.ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private static int SeedTeacher(FakeTeacherRepository repo, string name = "أحمد العلوي",
        string? functionCode = "E001") => repo.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = name,
            Ppr = "123",
            Subject = "الرياضيات",
            FunctionCode = functionCode,
            Phone = "0612345678",
            Email = "a@example.ma",
        });

    [Fact]
    public async Task DetailDrawerPopulatesAdministrativeProfessionalAndPersonalSections()
    {
        FakeTeacherRepository repo = new();
        int id = repo.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = "أحمد العلوي",
            Gender = "ذكر",
            Cadre = "إطار أكاديمي",
            Grade = "2",
            Echelon = 3,
            FunctionTitle = "مدرس",
            SpecialtySubject = "الرياضيات",
            BirthDate = "1985-01-01",
            BirthPlace = "الرباط",
            Cin = "AB123456",
            MaritalStatus = "متزوج",
            Address = "شارع محمد الخامس",
            HireDate = "2010-09-01",
            FullNameFr = "Ahmed Alaoui",
            Source = "agent_xml",
            IsSurplus = true,
            IsAssigned = true,
            Position = "مدرس",
            Statut = "مؤدى",
            Active = true,
        });
        var affiliations = new FakeAffiliationRepository(repo);
        TeacherDetailViewModel vm = NewDetail(repo, affiliations);

        Assert.True(await vm.LoadAsync(id));

        Assert.Contains(vm.PersonalInfo, row => row.Label == "تاريخ الازدياد" && row.Value == "1985-01-01");
        Assert.Contains(vm.PersonalInfo, row => row.Label == "العنوان" && row.Value == "شارع محمد الخامس");
        Assert.Contains(vm.ProfessionalInfo, row => row.Label == "الإطار" && row.Value == "إطار أكاديمي");
        Assert.Contains(vm.ProfessionalInfo, row => row.Label == "الرتبة" && row.Value == "3");
        Assert.Contains(vm.ProfessionalInfo, row => row.Label == "الاسم بالفرنسية" && row.Value == "Ahmed Alaoui");
        Assert.Contains(vm.AdministrativeInfo, row => row.Label == "المصدر" && row.Value == "الوزارة");
        Assert.Contains(vm.AdministrativeInfo, row => row.Label == "فائض" && row.Value == "نعم");
        Assert.Contains(vm.AdministrativeInfo, row => row.Label == "نشط" && row.Value == "نعم");
    }

    [Fact]
    public async Task DrawerListsAssignmentsAndConfirmUpdatesTheRow()
    {
        FakeTeacherRepository repo = new();
        int id = SeedTeacher(repo);
        FakeAssignmentReviewRepository assignmentRepo = new();
        assignmentRepo.Rows.Add(new AssignmentReviewRow(
            new TeacherTeachingAssignment
            {
                Id = 5,
                TeacherId = id,
                SchoolYear = Year,
                CycleCode = "C",
                LevelCode = "1",
                Section = "A",
                SubjectCode = "MATH",
                SubjectLabel = "الرياضيات",
                Source = "agent_xml",
                Confidence = AssignmentConfidence.ReviewRequired,
                IsActive = true,
            },
            "أحمد العلوي"));
        var review = new AssignmentReviewService(
            assignmentRepo, TestActorProvider.Admin("C"), new FixedYear(), clock: Clock,
            guard: new AcademicWriteGuard(TestActorProvider.Admin("C"), PermissiveSchoolYearCalendarSnapshot.Instance, Clock));
        var affiliations = new FakeAffiliationRepository(repo);
        TeacherDetailViewModel vm = NewDetail(repo, affiliations, assignmentReview: review);

        Assert.True(await vm.LoadAsync(id));

        Assert.True(vm.CanReviewAssignments);
        TeacherAssignmentRow row = Assert.Single(vm.AssignmentRows);
        Assert.Equal("يحتاج مراجعة", row.ConfidenceLabel);
        Assert.True(row.IsReviewRequired);
        Assert.Equal("الوزارة", row.SourceLabel);

        await ((IAsyncRelayCommand<TeacherAssignmentRow>)vm.ConfirmAssignmentCommand)
            .ExecuteAsync(row);

        TeacherAssignmentRow updated = Assert.Single(vm.AssignmentRows);
        Assert.Equal("مؤكد", updated.ConfidenceLabel);
        Assert.False(updated.IsReviewRequired);
        Assert.Equal(AssignmentConfidence.Confirmed, assignmentRepo.Rows[0].Assignment.Confidence);
    }

    [Fact]
    public void ValidationRequiresName()
    {
        var issues = TeacherFormValidation.Validate(
            new TeacherFormFields("  ", null, null, null, null, null));

        Assert.Contains(issues, i => i.Field == TeacherFormValidation.FullNameField);
    }

    [Fact]
    public void ValidationAcceptsMinimalValidForm()
    {
        var issues = TeacherFormValidation.Validate(
            new TeacherFormFields("أحمد العلوي", null, null, null, null, null));

        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("not-an-email", true)]
    [InlineData("a@b", true)]
    [InlineData("a@example.ma", false)]
    public void ValidationChecksEmailFormat(string email, bool expectIssue)
    {
        var issues = TeacherFormValidation.Validate(
            new TeacherFormFields("أحمد", null, null, null, null, email));

        Assert.Equal(expectIssue,
            issues.Any(i => i.Field == TeacherFormValidation.EmailField));
    }

    [Theory]
    [InlineData("abc", true)]
    [InlineData("123", true)]
    [InlineData("0612345678", false)]
    [InlineData("+212 6 12 34 56 78", false)]
    public void ValidationChecksPhoneFormat(string phone, bool expectIssue)
    {
        var issues = TeacherFormValidation.Validate(
            new TeacherFormFields("أحمد", null, null, null, phone, null));

        Assert.Equal(expectIssue,
            issues.Any(i => i.Field == TeacherFormValidation.PhoneField));
    }

    [Fact]
    public async Task EditorBlankNameBlocksSaveAndSetsInlineError()
    {
        var repo = new FakeTeacherRepository();
        var vm = NewEditor(repo, new FakeMessages());
        await vm.BeginNewAsync(Year);
        vm.FullName = "  ";

        bool saved = await vm.SaveAsync();

        Assert.False(saved);
        Assert.NotNull(vm.FullNameError);
        Assert.True(vm.HasErrors);
        Assert.Empty(repo.List(Year));
    }

    [Fact]
    public async Task EditorValidFormCreatesTeacherAndRaisesSaved()
    {
        var repo = new FakeTeacherRepository();
        var vm = NewEditor(repo, new FakeMessages());
        TeacherSavedEventArgs? saved = null;
        vm.Saved += (_, e) => saved = e;
        await vm.BeginNewAsync(Year);
        vm.FullName = "أحمد العلوي";
        vm.Email = "a@example.ma";

        bool ok = await vm.SaveAsync();

        Assert.True(ok);
        Assert.False(vm.IsDirty);
        Assert.NotNull(saved);
        Assert.True(saved.IsNew);
        var stored = Assert.Single(repo.List(Year));
        Assert.Equal("أحمد العلوي", stored.FullName);
        Assert.Equal(TeacherQuery.SourceManual, stored.Source);
    }

    [Fact]
    public async Task EditorDuplicatePprSetsInlinePprErrorAndRefusesSave()
    {
        var repo = new FakeTeacherRepository();
        SeedTeacher(repo, name: "أستاذ أول");
        var messages = new FakeMessages();
        var vm = NewEditor(repo, messages);
        await vm.BeginNewAsync(Year);
        vm.FullName = "أستاذ ثان";
        vm.Ppr = "123";

        bool ok = await vm.SaveAsync();

        Assert.False(ok);
        Assert.NotNull(vm.PprError);
        Assert.True(vm.HasErrors);
        Assert.True(vm.StatusIsError);
        Assert.Single(repo.List(Year));
    }

    [Fact]
    public async Task EditorCloseCommandCancelsAndRaisesCloseRequested()
    {
        var repo = new FakeTeacherRepository();
        var vm = NewEditor(repo);
        await vm.BeginNewAsync(Year);
        int closeCount = 0;
        vm.CloseRequested += (_, _) => closeCount++;

        Assert.True(vm.CloseCommand.CanExecute(null));
        vm.CloseCommand.Execute(null);
        Assert.Equal(1, closeCount);

        vm.FullName = "غير محفوظ";
        Assert.True(vm.IsDirty);
        vm.CloseCommand.Execute(null);
        Assert.Equal(2, closeCount);
        Assert.False(vm.IsDirty);
        Assert.Equal(string.Empty, vm.FullName);
    }

    [Fact]
    public async Task EditorPopulatesSubjectAndFunctionDropdownsAndPersistsSelectedFunction()
    {
        var repo = new FakeTeacherRepository();
        repo.Add(new Teacher
        {
            SchoolYear = Year,
            FullName = "حارس تجريبي",
            Subject = "مادة خاصة بالمؤسسة",
            FunctionCode = "C010",
            FunctionTitle = "حارس عام",
        });

        var vm = NewEditor(repo, new FakeMessages());
        await vm.BeginNewAsync(Year);

        Assert.False(vm.IsDirty);
        Assert.Contains("الرياضيات", vm.SubjectOptions);
        Assert.Contains("اللغة العربية", vm.SubjectOptions);
        Assert.Contains("مادة خاصة بالمؤسسة", vm.SubjectOptions);
        Assert.DoesNotContain("المواظبة والسلوك", vm.SubjectOptions);

        Assert.Contains(vm.FunctionOptions, o => o.Code == "E001" && o.Title == "مدرس");
        Assert.Contains(vm.FunctionOptions, o => o.Code == "E002" && o.Title == "مدرس (فائض)");
        Assert.Contains(vm.FunctionOptions, o => o.Code == "E003" && o.Title == "إدارة");
        Assert.Contains(vm.FunctionOptions, o => o.Code == "C010" && o.Title == "حارس عام");

        vm.FullName = "أستاذ جديد";
        vm.Subject = "الرياضيات";
        vm.FunctionCode = "E001";
        Assert.True(await vm.SaveAsync());

        Teacher? saved = repo.List(Year).FirstOrDefault(t => t.FullName == "أستاذ جديد");
        Assert.NotNull(saved);
        Assert.Equal("الرياضيات", saved.Subject);
        Assert.Equal("E001", saved.FunctionCode);
        Assert.Equal("مدرس", saved.FunctionTitle);
    }

    [Fact]
    public async Task EditorBeginEditLoadsUpdateAndCancelRestores()
    {
        var repo = new FakeTeacherRepository();
        int id = SeedTeacher(repo);
        var vm = NewEditor(repo);

        Assert.True(await vm.BeginEditAsync(id));
        Assert.False(vm.IsNew);
        Assert.Equal("أحمد العلوي", vm.FullName);
        Assert.Equal("E001", vm.FunctionCode);
        Assert.StartsWith("تعديل:", vm.Title);

        vm.FullName = "اسم معدل";
        Assert.True(vm.IsDirty);
        vm.Cancel();
        Assert.Equal("أحمد العلوي", vm.FullName);
        Assert.False(vm.IsDirty);

        vm.Phone = "0699999999";
        Assert.True(await vm.SaveAsync());
        Assert.Equal("0699999999", repo.Find(id)!.Phone);
    }

    [Fact]
    public async Task EditorBeginEditMissingTeacherReturnsFalse()
    {
        var vm = NewEditor(new FakeTeacherRepository());

        Assert.False(await vm.BeginEditAsync(99));
        Assert.Equal("الأستاذ غير موجود", vm.StatusMessage);
    }

    [Fact]
    public async Task DetailLoadPopulatesSectionsAndBadges()
    {
        var teachers = new FakeTeacherRepository();
        var affiliations = new FakeAffiliationRepository(teachers);
        int id = SeedTeacher(teachers);
        affiliations.Seed(new TeacherCycleAffiliation
        {
            TeacherId = id, SchoolYear = Year, CycleCode = "C1",
            Source = AffiliationSource.Ministry, IsActive = true,
        });
        affiliations.Seed(new TeacherCycleAffiliation
        {
            TeacherId = id, SchoolYear = Year, CycleCode = "C2",
            Source = AffiliationSource.Manual, IsActive = true, Note = "تكليف",
        });
        var vm = NewDetail(teachers, affiliations);

        Assert.True(await vm.LoadAsync(id));

        Assert.True(vm.IsOpen);
        Assert.True(vm.HasTeacher);
        Assert.Equal("أحمد العلوي", vm.FullName);
        Assert.Equal("مكلّف", vm.ScopeLabel);
        Assert.False(vm.NeedsReview);
        Assert.Equal("أا", vm.Initials);
        Assert.Equal(2, vm.AffiliationRows.Count);
        Assert.Contains(vm.AffiliationRows, r => r.CycleCode == "C1" && !r.CanRemove);
        Assert.Contains(vm.AffiliationRows, r => r.CycleCode == "C2" && r.CanRemove);
    }

    [Fact]
    public async Task DetailLoadBlankFunctionCodeSetsReviewFlag()
    {
        var teachers = new FakeTeacherRepository();
        var affiliations = new FakeAffiliationRepository(teachers);
        int id = SeedTeacher(teachers, functionCode: null);
        var vm = NewDetail(teachers, affiliations);

        Assert.True(await vm.LoadAsync(id));

        Assert.True(vm.NeedsReview);
        Assert.Equal("مكلّف", vm.ScopeLabel);
    }

    [Fact]
    public async Task DetailLoadMissingTeacherClosesDrawer()
    {
        var teachers = new FakeTeacherRepository();
        var vm = NewDetail(teachers, new FakeAffiliationRepository(teachers));

        Assert.False(await vm.LoadAsync(42));
        Assert.False(vm.HasTeacher);
        Assert.False(vm.IsOpen);
    }

    [Fact]
    public async Task DetailRemoveMinistryAffiliationRefusedWithNotice()
    {
        var teachers = new FakeTeacherRepository();
        var affiliations = new FakeAffiliationRepository(teachers);
        int id = SeedTeacher(teachers);
        affiliations.Seed(new TeacherCycleAffiliation
        {
            TeacherId = id, SchoolYear = Year, CycleCode = "C1",
            Source = AffiliationSource.Ministry, IsActive = true,
        });
        var messages = new FakeMessages();
        var vm = NewDetail(teachers, affiliations, messages);
        await vm.LoadAsync(id);

        bool removed = await vm.RemoveAffiliationAsync("C1");

        Assert.False(removed);
        Assert.Empty(messages.Confirms);
        Assert.NotNull(await affiliations.FindAsync(id, Year, "C1"));
        Assert.Contains("وزاري", vm.StatusMessage);
    }

    [Fact]
    public async Task DetailRemoveManualAffiliationConfirmsThenRemoves()
    {
        var teachers = new FakeTeacherRepository();
        var affiliations = new FakeAffiliationRepository(teachers);
        int id = SeedTeacher(teachers);
        affiliations.Seed(new TeacherCycleAffiliation
        {
            TeacherId = id, SchoolYear = Year, CycleCode = "C2",
            Source = AffiliationSource.Manual, IsActive = true,
        });
        var messages = new FakeMessages { ConfirmAnswer = true };
        var vm = NewDetail(teachers, affiliations, messages);
        await vm.LoadAsync(id);

        bool removed = await vm.RemoveAffiliationAsync("C2");

        Assert.True(removed);
        var confirm = Assert.Single(messages.Confirms);
        Assert.Equal(ConfirmType.Warning, confirm.Type);
        Assert.Null(await affiliations.FindAsync(id, Year, "C2"));
        Assert.Empty(vm.AffiliationRows);
    }

    [Fact]
    public async Task DetailDeleteConfirmedSoftDeletesAndRaisesDeleted()
    {
        var teachers = new FakeTeacherRepository();
        var affiliations = new FakeAffiliationRepository(teachers);
        int id = SeedTeacher(teachers);
        var messages = new FakeMessages { ConfirmAnswer = true };
        var vm = NewDetail(teachers, affiliations, messages);
        int? deleted = null;
        vm.Deleted += (_, teacherId) => deleted = teacherId;
        await vm.LoadAsync(id);

        bool ok = await vm.DeleteTeacherAsync();

        Assert.True(ok);
        Assert.Equal(id, deleted);
        Assert.False(vm.IsOpen);
        Assert.NotNull(teachers.Find(id)!.DeletedAt);
        var confirm = Assert.Single(messages.Confirms);
        Assert.Equal(ConfirmType.Danger, confirm.Type);
        Assert.Contains("أحمد العلوي", confirm.Message);
    }

    [Fact]
    public async Task DetailDeleteCancelledKeepsTeacher()
    {
        var teachers = new FakeTeacherRepository();
        var affiliations = new FakeAffiliationRepository(teachers);
        int id = SeedTeacher(teachers);
        var vm = NewDetail(teachers, affiliations, new FakeMessages { ConfirmAnswer = false });
        await vm.LoadAsync(id);

        bool ok = await vm.DeleteTeacherAsync();

        Assert.False(ok);
        Assert.True(vm.HasTeacher);
        Assert.Null(teachers.Find(id)!.DeletedAt);
    }

    [Fact]
    public void DialogsDeleteRequestIsDangerWithName()
    {
        var request = TeacherStaffDialogs.DeleteTeacherRequest("ليلى");

        Assert.Equal(ConfirmType.Danger, request.Type);
        Assert.Contains("ليلى", request.Message);
    }

    private sealed class ConflictTeacherRepository : ITeacherRepository
    {
        public List<Teacher> Rows { get; } = [];
        private int _nextId = 1;

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Rows.Where(t => t.SchoolYear == schoolYear).ToList();

        public Teacher? Find(int id, CancellationToken ct = default)
        {
            Teacher? t = Rows.FirstOrDefault(x => x.Id == id);
            if (t is null)
            {
                return null;
            }
            return new Teacher
            {
                Id = t.Id,
                FullName = t.FullName,
                SchoolYear = t.SchoolYear,
                Ppr = t.Ppr,
                Subject = t.Subject,
                FunctionCode = t.FunctionCode,
                Phone = t.Phone,
                Email = t.Email,
                CreatedAt = t.CreatedAt,
                UpdatedAt = t.UpdatedAt,
                DeletedAt = t.DeletedAt
            };
        }

        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            teacher.Id = _nextId++;
            Rows.Add(teacher);
            return teacher.Id;
        }

        public void Update(Teacher teacher, CancellationToken ct = default) =>
            Update(teacher, null, ct);

        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default)
        {
            Teacher? existing = Rows.FirstOrDefault(t => t.Id == teacher.Id);
            if (existing is not null && expectedUpdatedAt.HasValue && existing.UpdatedAt != expectedUpdatedAt.Value)
            {
                throw new Pencil2.Domain.Common.BusinessRuleException("تم تعديل بيانات الأستاذ في جلسة أخرى", "CONCURRENT_CHANGE");
            }

            if (existing is not null)
            {
                existing.FullName = teacher.FullName;
                existing.Ppr = teacher.Ppr;
                existing.Subject = teacher.Subject;
                existing.FunctionCode = teacher.FunctionCode;
                existing.Phone = teacher.Phone;
                existing.Email = teacher.Email;
                existing.UpdatedAt = teacher.UpdatedAt;
            }
        }

        public void SoftDelete(int id, CancellationToken ct = default) =>
            Find(id, ct)!.DeletedAt = DateTime.UtcNow;

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
    }

    [Fact]
    public async Task TeacherEditorShowsConflictBannerOnConcurrentChange()
    {
        ConflictTeacherRepository repo = new();
        DateTime t1 = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
        int teacherId = repo.Add(new Teacher
        {
            FullName = "أستاذ تجريبي",
            SchoolYear = "2025/2026",
            CreatedAt = t1,
            UpdatedAt = t1
        });

        var actor = TestActorProvider.Admin();
        var teacherService = new TeacherService(repo, actor, Clock, guard: PermissiveGuard(actor));
        var messages = new FakeMessages();
        var vm = new TeacherEditorViewModel(teacherService, new RecordingErrorSink(), messages, clock: Clock);

        await vm.BeginEditAsync(teacherId);
        Assert.Equal("أستاذ تجريبي", vm.FullName);
        Assert.False(vm.HasConflict);

        // Concurrent update in background:
        repo.Rows[0].UpdatedAt = t1.AddMinutes(5);
        repo.Rows[0].FullName = "أستاذ تم تعديله خارجياً";

        vm.FullName = "تعديل محلي بالأستاذ";
        bool saved = await vm.SaveAsync();
        Assert.False(saved);
        Assert.True(vm.HasConflict);
        Assert.Contains("جلسة أخرى", vm.ConflictMessage);

        // Now reload
        await ((IAsyncRelayCommand)vm.ReloadCommand).ExecuteAsync(null);
        Assert.False(vm.HasConflict);
        Assert.Equal("أستاذ تم تعديله خارجياً", vm.FullName);
    }

    private sealed class AdvancingClock : TimeProvider
    {
        private DateTimeOffset _now = new(2025, 11, 4, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);

        public override DateTimeOffset GetUtcNow() => _now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task ConsecutiveSavesAndCreateThenEditKeepConcurrencyTokenAndNormalizedFieldsFresh()
    {
        var repo = new ConflictTeacherRepository();
        var clock = new AdvancingClock();
        var actor = TestActorProvider.Admin();
        var guard = new AcademicWriteGuard(actor, PermissiveSchoolYearCalendarSnapshot.Instance, clock);
        var service = new TeacherService(repo, actor, clock, guard: guard);
        var vm = new TeacherEditorViewModel(service, new RecordingErrorSink(), new FakeMessages(), clock: clock);

        int? savedId = null;
        bool? savedIsNew = null;
        vm.Saved += (_, e) =>
        {
            savedId = e.TeacherId;
            savedIsNew = e.IsNew;
        };

        await vm.BeginNewAsync("2025/2026");
        vm.FullName = "  أستاذ جديد  ";
        vm.Ppr = " ab١٢٣ ";
        Assert.True(await vm.SaveAsync());
        Assert.True(savedIsNew);
        Assert.NotNull(savedId);
        Assert.False(vm.IsNew);
        Assert.Equal("أستاذ جديد", vm.FullName);
        Assert.Equal("AB123", vm.Ppr);
        Assert.Single(repo.Rows);

        // Advance clock and save again without BeginEditAsync: must update the created row, not insert or conflict.
        clock.Advance(TimeSpan.FromMinutes(2));
        vm.FullName = "تعديل أول";
        Assert.True(await vm.SaveAsync());
        Assert.False(savedIsNew);
        Assert.Single(repo.Rows);
        Assert.Equal("تعديل أول", repo.Rows[0].FullName);

        // Advance clock again and save a second consecutive update without BeginEditAsync.
        clock.Advance(TimeSpan.FromMinutes(3));
        vm.FullName = "تعديل ثان";
        Assert.True(await vm.SaveAsync());
        Assert.False(vm.HasConflict);
        Assert.Equal("تعديل ثان", repo.Rows[0].FullName);
    }
}
