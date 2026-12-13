using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.Teachers;
using Pencil2.Application.Timetable;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Timetable;

public sealed class TimetableCandidateTeachersProviderTests
{
    private const string SchoolYear = "2026/2027";
    private const string CycleCode = CycleCodes.Qualifiant;

    [Fact]
    public void GetAllCandidateTeachersReturnsOnlyActiveCycleAffiliatedTeachersAndExcludesInactiveOrDeleted()
    {
        var repo = new StubTeacherRepository(
        [
            new Teacher { Id = 1, SchoolYear = SchoolYear, FullName = "الأستاذ النشط", SpecialtySubject = "الرياضيات", Active = true },
            new Teacher { Id = 2, SchoolYear = SchoolYear, FullName = "الأستاذ المتوقف", SpecialtySubject = "الرياضيات", Active = false },
            new Teacher
            {
                Id = 3,
                SchoolYear = SchoolYear,
                FullName = "الأستاذ المحذوف",
                SpecialtySubject = "الرياضيات",
                Active = true,
                DeletedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
            },
        ]);

        var meta = new TimetableTeacherMeta
        {
            Key = "fet:active",
            TeacherId = 1,
            DisplayName = "الأستاذ النشط",
            TeacherName = "الأستاذ النشط",
        };
        var document = new TimetableDocument
        {
            Teachers = [meta],
            TeacherMetaByKey = new Dictionary<string, TimetableTeacherMeta> { [meta.Key] = meta },
        };

        var provider = new TimetableCandidateTeachersProvider(repo);

        IReadOnlyList<RedistributionCandidateTeacher> candidates =
            provider.GetAllCandidateTeachers($" {SchoolYear} ", $" {CycleCode} ", document);

        Assert.Equal(SchoolYear, repo.LastSchoolYear);
        Assert.Equal(CycleCode, repo.LastCycleCode);
        var only = Assert.Single(candidates);
        Assert.Equal(1, only.TeacherId);
        Assert.Equal("fet:active", only.TeacherKey);
        Assert.Equal("الأستاذ النشط", only.DisplayName);
        Assert.Equal("الرياضيات", only.SpecialtySubject);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GetAllCandidateTeachersBlankCycleCodeReturnsEmpty(string blankCycle)
    {
        var repo = new StubTeacherRepository(
        [
            new Teacher { Id = 1, SchoolYear = SchoolYear, FullName = "أستاذ", Active = true },
        ]);
        var provider = new TimetableCandidateTeachersProvider(repo);

        IReadOnlyList<RedistributionCandidateTeacher> result =
            provider.GetAllCandidateTeachers(SchoolYear, blankCycle, new TimetableDocument());

        Assert.Empty(result);
        Assert.Null(repo.LastCycleCode);
    }

    [Fact]
    public void GetCandidateTeachersOrdersMatchingSpecialtyBeforeAlternativeSpecialty()
    {
        var repo = new StubTeacherRepository(
        [
            new Teacher { Id = 2, SchoolYear = SchoolYear, FullName = "زينب الفيزياء", SpecialtySubject = "الفيزياء", Active = true },
            new Teacher { Id = 1, SchoolYear = SchoolYear, FullName = "أحمد الرياضيات", SpecialtySubject = "الرياضيات", Active = true },
        ]);
        var provider = new TimetableCandidateTeachersProvider(repo);

        IReadOnlyList<RedistributionCandidateTeacher> candidates = provider.GetCandidateTeachers(
            SchoolYear,
            CycleCode,
            new TimetableDocument(),
            "MATH",
            "الرياضيات");

        Assert.Equal(2, candidates.Count);
        Assert.Equal("أحمد الرياضيات", candidates[0].DisplayName);
        Assert.False(candidates[0].IsAlternativeSpecialty);
        Assert.Null(candidates[0].Warning);
        Assert.Equal("dbteacher:1", candidates[0].TeacherKey);

        Assert.Equal("زينب الفيزياء", candidates[1].DisplayName);
        Assert.True(candidates[1].IsAlternativeSpecialty);
        Assert.Equal("تخصص: الفيزياء", candidates[1].Warning);
        Assert.Equal("dbteacher:2", candidates[1].TeacherKey);
    }

    [Fact]
    public async Task EvaluateCandidateAsyncIneligibleTargetTeacherReturnsCannotSyncWithoutQueryingGrades()
    {
        var store = new ThrowingPreviewGradeStore(isEligible: false);
        var actor = new ActorContext(1, CycleCode, new HashSet<string> { Roles.Directeur, Capability.GradesWrite.Name });
        var guard = new AcademicWriteGuard(new StaticActorProvider(actor), () => PermissiveSchoolYearCalendarSnapshot.Instance);
        var service = new GradeReassignmentReviewService(store, guard);

        GradeSyncReviewItem review = await service.EvaluateCandidateAsync(
            $" {SchoolYear} ",
            $" {CycleCode} ",
            "2BAC-1",
            "MATH",
            "الرياضيات",
            "T1",
            1,
            "أستاذ قديم",
            "dbteacher:9",
            9,
            "أستاذ غير منتسب",
            [new StudentGroupReference("2BAC-1", null, "2BAC-1")],
            [1],
            actor);

        Assert.False(review.CanSync);
        Assert.Equal(0, review.MatchedRecordsCount);
        Assert.Empty(review.PreviewedGradeIds);
        Assert.False(review.IsSubgroupAmbiguous);
        Assert.False(review.IsPermissionDenied);
        Assert.Contains("غير نشط أو غير منتسب", review.Reason);
        Assert.Equal((9, SchoolYear, CycleCode), store.LastEligibilityCheck);
    }

    [Fact]
    public async Task EvaluateCandidateAsyncEligibleTargetTeacherQueriesPreviewAndReturnsCanSyncTrue()
    {
        var store = new EligiblePreviewGradeStore(
            isEligible: true,
            new GradeRecord { Id = 44, TeacherId = 1 });
        var actor = new ActorContext(1, CycleCode, new HashSet<string> { Roles.Directeur, Capability.GradesWrite.Name });
        var guard = new AcademicWriteGuard(new StaticActorProvider(actor), () => PermissiveSchoolYearCalendarSnapshot.Instance);
        var service = new GradeReassignmentReviewService(store, guard);

        GradeSyncReviewItem review = await service.EvaluateCandidateAsync(
            SchoolYear,
            CycleCode,
            "2BAC-1",
            "MATH",
            "الرياضيات",
            "T1",
            1,
            "أستاذ قديم",
            "T2",
            2,
            "أستاذ مؤهل",
            [new StudentGroupReference("2BAC-1", null, "2BAC-1")],
            [1],
            actor);

        Assert.True(review.CanSync);
        Assert.Equal(1, review.MatchedRecordsCount);
        Assert.Equal([44], review.PreviewedGradeIds);
        Assert.True(store.PreviewCalled);
    }

    private sealed class StubTeacherRepository(IReadOnlyList<Teacher> teachers) : ITeacherRepository
    {
        public string? LastSchoolYear { get; private set; }
        public string? LastCycleCode { get; private set; }

        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            LastSchoolYear = schoolYear;
            LastCycleCode = cycleCode;
            return teachers;
        }

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            throw new NotSupportedException("Should query ListActiveForCycle instead of unscoped List.");

        public Teacher? Find(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int Add(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, CancellationToken ct = default) => throw new NotSupportedException();
        public void SoftDelete(int id, CancellationToken ct = default) => throw new NotSupportedException();
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => throw new NotSupportedException();
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Update(teacher, ct);
    }

    private sealed class StaticActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current => actor;
    }

    private sealed class ThrowingPreviewGradeStore(bool isEligible) : IGradeStore
    {
        public (int TeacherId, string SchoolYear, string CycleCode)? LastEligibilityCheck { get; private set; }

        public Task<bool> IsTeacherEligibleForCycleAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            LastEligibilityCheck = (teacherId, schoolYear, cycleCode);
            return Task.FromResult(isEligible);
        }

        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default) =>
            throw new InvalidOperationException("PreviewReassignmentAsync must not be called for an ineligible target teacher.");

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class EligiblePreviewGradeStore(bool isEligible, params GradeRecord[] previewRows) : IGradeStore
    {
        public bool PreviewCalled { get; private set; }

        public Task<bool> IsTeacherEligibleForCycleAsync(int teacherId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(isEligible);

        public Task<IReadOnlyList<GradeRecord>> PreviewReassignmentAsync(ReassignGradeTeacherRequest request, CancellationToken ct = default)
        {
            PreviewCalled = true;
            return Task.FromResult<IReadOnlyList<GradeRecord>>(previewRows);
        }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(GradeFilter filter, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveManyAsync(IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
