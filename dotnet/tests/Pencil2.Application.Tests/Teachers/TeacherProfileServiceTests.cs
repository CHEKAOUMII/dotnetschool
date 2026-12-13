using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

public sealed class TeacherProfileServiceTests
{
    private const string Year = "2025/2026";
    private static readonly TimeProvider Clock = new FixedClock();

    [Theory]
    [InlineData(true, "P-2088")]
    [InlineData(false, null)]
    [InlineData(null, null)]
    public async Task SpousePprIsSavedOnlyForConfirmedMinistryEmployment(bool? employment, string? expected)
    {
        Harness harness = new();
        TeacherProfileSaveResult result = await harness.Service.SaveAsync(Request(
            new TeacherProfileDetailsData
            {
                SpouseWorksInMinistry = employment,
                SpousePpr = " P-2088 ",
            }, expectAbsent: true));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(expected, result.Snapshot.Data.SpousePpr);
    }


    [Fact]
    public async Task BlankStaysNullAndZeroFalseStayRecorded()
    {
        Harness h = new();
        TeacherProfileSaveResult result = await h.Service.SaveAsync(Request(new TeacherProfileDetailsData
        {
            Nationality = "   ",
            WeeklySupportHours = 0,
            WeeklyActivityHours = 0,
            ChildrenCount = 0,
            SpouseWorksInMinistry = false,
        }, expectAbsent: true));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Snapshot);
        Assert.Null(result.Snapshot.Data.Nationality);
        Assert.Equal(0, result.Snapshot.Data.WeeklySupportHours);
        Assert.Equal(0, result.Snapshot.Data.WeeklyActivityHours);
        Assert.Equal(0, result.Snapshot.Data.ChildrenCount);
        Assert.False(result.Snapshot.Data.SpouseWorksInMinistry);
        Assert.Equal(1, h.Profiles.SaveCount);
    }
    [Fact]
    public void NonFiniteHoursAndScoresAreRejected()
    {
        double[] invalid = [double.NaN, double.PositiveInfinity, double.NegativeInfinity];
        foreach (double value in invalid)
        {
            Assert.NotNull(TeacherProfileService.Validate(Request(
                new TeacherProfileDetailsData { WeeklySupportHours = value }, false)));
            Assert.NotNull(TeacherProfileService.Validate(Request(
                new TeacherProfileDetailsData { WeeklyActivityHours = value }, false)));
            Assert.NotNull(TeacherProfileService.Validate(Request(
                new TeacherProfileDetailsData { InspectionScore = value }, false)));
            Assert.NotNull(TeacherProfileService.Validate(Request(
                new TeacherProfileDetailsData { AdministrativeScore = value }, false)));
        }
    }

    [Fact]
    public void ReferenceWorkloadAcceptsOnlyTheTwoConfirmedValues()
    {
        Assert.Null(TeacherProfileService.Validate(Request(
            new TeacherProfileDetailsData { ReferenceWeeklyHours = null }, false)));
        Assert.Null(TeacherProfileService.Validate(Request(
            new TeacherProfileDetailsData { ReferenceWeeklyHours = 24 }, false)));
        Assert.Null(TeacherProfileService.Validate(Request(
            new TeacherProfileDetailsData { ReferenceWeeklyHours = 21 }, false)));
        Assert.NotNull(TeacherProfileService.Validate(Request(
            new TeacherProfileDetailsData { ReferenceWeeklyHours = 23 }, false)));
    }
    [Fact]
    public async Task HistoricalYearIsRefusedByTheWriteGuard()
    {
        Harness h = new(year: "2024/2025");
        TeacherProfileSaveResult result = await h.Service.SaveAsync(Request(
            new TeacherProfileDetailsData(), expectAbsent: true, year: "2024/2025"));

        Assert.False(result.Succeeded);
        Assert.Equal(AcademicWriteGuardErrorCodes.NonCurrentYear, result.ErrorCode);
        Assert.Equal(0, h.Profiles.SaveCount);
    }

    [Fact]
    public async Task ConcurrentCreationAfterAbsentLoadIsRefused()
    {
        Harness h = new();
        TeacherProfileSaveResult first = await h.Service.SaveAsync(Request(
            new TeacherProfileDetailsData(), expectAbsent: true));
        Assert.True(first.Succeeded);

        TeacherProfileSaveResult second = await h.Service.SaveAsync(Request(
            new TeacherProfileDetailsData { Nationality = "مغربية" }, expectAbsent: true));

        Assert.False(second.Succeeded);
        Assert.Equal("CONCURRENT_CHANGE", second.ErrorCode);
        Assert.Equal(1, h.Profiles.SaveCount);
    }

    [Fact]
    public async Task LoadRejectsTeacherFromAnotherYear()
    {
        Harness h = new();
        Assert.Null(await h.Service.LoadAsync(7, "2024/2025"));
    }
    private static TeacherProfileSaveRequest Request(
        TeacherProfileDetailsData data, bool expectAbsent, string year = Year) =>
        new(7, year, data, [], [], ExpectedUpdatedAt: null, ExpectAbsent: expectAbsent);

    private sealed class Harness
    {
        public FakeTeacherRepository Teachers { get; } = new();
        public FakeProfileRepository Profiles { get; } = new();
        public TeacherProfileService Service { get; }

        public Harness(string year = Year)
        {
            Teachers.Teacher = new Teacher
            {
                Id = 7,
                SchoolYear = year,
                FullName = "أستاذة تجريبية",
            };
            StubActorProvider actor = new(new ActorContext(1, "secondary_collegial", new HashSet<string> { Roles.Directeur }));
            var guard = new AcademicWriteGuard(
                actor, PermissiveSchoolYearCalendarSnapshot.Instance, Clock);
            Service = new TeacherProfileService(Teachers, Profiles, actor, guard, clock: Clock);
        }
    }

    private sealed class FakeTeacherRepository : ITeacherRepository
    {
        public Teacher? Teacher { get; set; }
        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) =>
            Teacher is not null && Teacher.SchoolYear == schoolYear ? [Teacher] : [];
        public Teacher? Find(int id, CancellationToken ct = default) => Teacher?.Id == id ? Teacher : null;
        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            Teacher = teacher;
            return teacher.Id;
        }
        public void Update(Teacher teacher, CancellationToken ct = default) => Teacher = teacher;
        public void Update(Teacher teacher, DateTime? expectedUpdatedAt, CancellationToken ct = default) => Teacher = teacher;
        public void SoftDelete(int id, CancellationToken ct = default) { }
        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
        public IReadOnlyList<Teacher> ListActiveForCycle(string schoolYear, string cycleCode, CancellationToken ct = default) => [];
    }
    private sealed class FakeProfileRepository : ITeacherProfileDetailsRepository
    {
        public TeacherProfileDetailsSnapshot? Current { get; set; }
        public int SaveCount { get; private set; }

        public Task<TeacherProfileDetailsSnapshot?> GetAsync(
            int teacherId, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Current is not null
                && Current.TeacherId == teacherId
                && Current.SchoolYear == schoolYear ? Current : null);

        public Task<TeacherProfileDetailsSnapshot> SaveAsync(
            TeacherProfileSaveRequest request, CancellationToken ct = default)
        {
            if (request.ExpectAbsent && Current is not null)
            {
                throw new BusinessRuleException("تم إنشاء بيانات الملف في جلسة أخرى", "CONCURRENT_CHANGE");
            }
            if (request.ExpectedUpdatedAt is { } expected && Current?.UpdatedAt != expected)
            {
                throw new BusinessRuleException("تم تعديل بيانات الملف في جلسة أخرى", "CONCURRENT_CHANGE");
            }
            SaveCount++;
            Current = new TeacherProfileDetailsSnapshot(
                request.TeacherId, request.SchoolYear, request.Data,
                request.Qualifications, request.ServiceHistory,
                new DateTime(2025, 11, 5, 12, 0, 0, DateTimeKind.Utc).AddSeconds(SaveCount));
            return Task.FromResult(Current);
        }
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() =>
            new(2025, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
