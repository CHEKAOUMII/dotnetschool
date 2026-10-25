// Slice 2 (staff detail/create/edit): VM + validation + dialog tests.
// Fakes are in-memory; real TeacherService/AffiliationService run over them.

using Pencil2.App.Common.Mvvm;
using Pencil2.App.Services;
using Pencil2.App.Teachers;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Data;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Teachers;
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

    private static TeacherEditorViewModel NewEditor(
        FakeTeacherRepository repo, IMessageService? messages = null) =>
        new(new TeacherService(repo, TestActorProvider.Admin()), repo, new RecordingErrorSink(), messages);

    private static TeacherDetailViewModel NewDetail(
        FakeTeacherRepository teachers, FakeAffiliationRepository affiliations,
        IMessageService? messages = null) =>
        new(new TeacherService(teachers, TestActorProvider.Admin()), teachers, affiliations,
            new AffiliationService(affiliations, TestActorProvider.Admin(), new StubUnitOfWork()),
            new RecordingErrorSink(), messages);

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
        vm.BeginNew(Year);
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
        vm.BeginNew(Year);
        vm.FullName = "أحمد العلوي";
        vm.Email = "a@example.ma";

        bool ok = await vm.SaveAsync();

        Assert.True(ok);
        Assert.False(vm.IsDirty);
        Assert.NotNull(saved);
        Assert.True(saved.IsNew);
        var stored = Assert.Single(repo.List(Year));
        Assert.Equal("أحمد العلوي", stored.FullName);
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
}
