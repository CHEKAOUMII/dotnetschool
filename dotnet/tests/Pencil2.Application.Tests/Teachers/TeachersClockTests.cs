using Pencil2.Application.Auth;
using Pencil2.Application.Teachers;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Teachers;

/// <summary>M24: teacher and notification timestamps come from TimeProvider.</summary>
public sealed class TeachersClockTests
{
    private static readonly DateTimeOffset FixedNow = new(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly ActorContext Writer =
        new(1, "collegial", new HashSet<string> { "principal" });

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => FixedNow;
    }

    private sealed class CapturingTeacherRepository : ITeacherRepository
    {
        public Teacher? Added { get; private set; }
        public Teacher? Updated { get; private set; }

        public IReadOnlyList<Teacher> List(string schoolYear, CancellationToken ct = default) => [];

        public Teacher? Find(int id, CancellationToken ct = default) => Updated;

        public int Add(Teacher teacher, CancellationToken ct = default)
        {
            Added = teacher;
            return 1;
        }

        public void Update(Teacher teacher, CancellationToken ct = default) => Updated = teacher;

        public void SoftDelete(int id, CancellationToken ct = default)
        {
        }

        public int SoftDeleteByYear(string schoolYear, CancellationToken ct = default) => 0;
    }

    private sealed class CapturingDomainRepository : ISmallDomainRepository
    {
        public Notification? Added { get; private set; }

        public IReadOnlyList<Inspector> ListInspectors(string schoolYear, CancellationToken ct = default) => [];
        public void UpsertInspector(Inspector inspector, CancellationToken ct = default) { }
        public void DeleteInspector(int id, CancellationToken ct = default) { }
        public IReadOnlyList<SchoolEvent> ListEvents(string schoolYear, CancellationToken ct = default) => [];
        public void UpsertEvent(SchoolEvent schoolEvent, CancellationToken ct = default) { }
        public void DeleteEvent(int id, CancellationToken ct = default) { }
        public IReadOnlyList<SystemTag> ListTags(CancellationToken ct = default) => [];
        public void UpsertTag(SystemTag tag, CancellationToken ct = default) { }
        public void DeleteTag(int id, CancellationToken ct = default) { }
        public IReadOnlyList<Notification> ListNotifications(bool unreadOnly, CancellationToken ct = default) => [];

        public void AddNotification(Notification notification, CancellationToken ct = default) =>
            Added = notification;

        public void MarkRead(int id, CancellationToken ct = default) { }
    }

    private static TeacherUpsert Upsert() =>
        new("Teacher", "2025/2026", null, null, null, null, null);

    [Theory]
    [InlineData("1", true, false)]
    [InlineData("2", false, true)]
    [InlineData("12", true, false)]
    [InlineData("ذكر", true, false)]
    [InlineData("أنثى", false, true)]
    [InlineData("", false, false)]
    public void GenderClassificationIsExclusive(string value, bool male, bool female)
    {
        Assert.Equal(male, TeacherListPredicates.IsMale(value));
        Assert.Equal(female, TeacherListPredicates.IsFemale(value));
    }

    [Fact]
    public void AddingATeacherUsesTheInjectedClock()
    {
        var repo = new CapturingTeacherRepository();
        var service = new TeacherService(repo, new StubActorProvider(Writer), new FixedClock());

        TeacherFailure? failure = service.Add(Upsert());

        Assert.Null(failure);
        Assert.NotNull(repo.Added);
        Assert.Equal(FixedNow.UtcDateTime, repo.Added.CreatedAt);
        Assert.Equal(FixedNow.UtcDateTime, repo.Added.UpdatedAt);
    }

    [Fact]
    public void UpdatingATeacherUsesTheInjectedClock()
    {
        var existing = new Teacher
        {
            Id = 1,
            FullName = "Old",
            SchoolYear = "2025/2026",
            CreatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var repo = new CapturingTeacherRepository();
        repo.Update(existing);
        var service = new TeacherService(repo, new StubActorProvider(Writer), new FixedClock());

        TeacherFailure? failure = service.Update(1, Upsert());

        Assert.Null(failure);
        Assert.Equal(FixedNow.UtcDateTime, repo.Updated!.UpdatedAt);
    }

    [Fact]
    public void NotificationsUseTheInjectedClock()
    {
        var repo = new CapturingDomainRepository();
        var service = new SmallDomainService(repo, new StubActorProvider(Writer), new FixedClock());

        service.Notify("title", null, null, null);

        Assert.NotNull(repo.Added);
        Assert.Equal(FixedNow.UtcDateTime, repo.Added.CreatedAt);
    }
}
