using Pencil2.Application.Auth;
using Pencil2.Application.Staff;
using Pencil2.Application.Teachers;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Teachers;
using Xunit;

namespace Pencil2.Application.Tests.Staff;

/// <summary>Rebuild plan §6.5b: note groups, mention rows, details encoding, edit/delete.</summary>
public sealed class TagNoteServiceTests
{
    private const string Year = "2025/2026";
    private static readonly DateOnly Day = new(2025, 10, 13);

    private sealed class FakeTagNoteRepository : ITagNoteRepository
    {
        public List<List<SystemTag>> AddedGroups { get; } = [];
        public List<(string Group, List<SystemTag> Rows)> ReplacedGroups { get; } = [];
        public List<string> DeletedGroups { get; } = [];
        public List<SystemTag> Rows { get; } = [];

        public Task<IReadOnlyList<SystemTag>> ListByDateAsync(
            DateOnly day, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SystemTag>>(Rows);

        public Task<IReadOnlyList<SystemTag>> ListByEntityNameAsync(
            string entityName, string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SystemTag>>(Rows);

        public Task AddGroupAsync(IReadOnlyList<SystemTag> group, CancellationToken ct = default)
        {
            AddedGroups.Add([.. group]);
            return Task.CompletedTask;
        }

        public Task ReplaceGroupAsync(
            string noteGroup, IReadOnlyList<SystemTag> group, CancellationToken ct = default)
        {
            ReplacedGroups.Add((noteGroup, [.. group]));
            return Task.CompletedTask;
        }

        public Task DeleteGroupAsync(string noteGroup, CancellationToken ct = default)
        {
            DeletedGroups.Add(noteGroup);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeMentions(IReadOnlyList<MentionCandidate> resolved) : IMentionIndex
    {
        public List<string> ResolveTexts { get; } = [];

        public Task<IReadOnlyList<MentionCandidate>> SearchAsync(
            string query, string? type, int limit, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MentionCandidate>>([]);

        public Task<IReadOnlyList<MentionCandidate>> ResolveAsync(
            string text, CancellationToken ct = default)
        {
            ResolveTexts.Add(text);
            return Task.FromResult(resolved);
        }
    }

    private sealed class FakeSchoolYear : ISchoolYearProvider
    {
        public Task<string?> GetActiveAsync(CancellationToken ct = default) =>
            Task.FromResult<string?>(Year);
    }

    private sealed class ActorStub(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private static ActorStub Actor(params string[] roles) => new ActorStub(
        new ActorContext(1, CycleCodes.Collegial, new HashSet<string>(roles)));

    private sealed class FakeInspectorRepository : IInspectorRepository
    {
        public List<Inspector> Inspectors { get; } = [];
        public List<Inspector> UpdatedInspectors { get; } = [];

        public Task<IReadOnlyList<Inspector>> ListAsync(
            string schoolYear, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Inspector>>(Inspectors);

        public Task UpdateAsync(Inspector inspector, CancellationToken ct = default)
        {
            UpdatedInspectors.Add(inspector);
            return Task.CompletedTask;
        }

        public Task<InspectorStats> GetStatsAsync(
            string schoolYear, DateOnly today, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<Inspector?> GetAsync(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<string>> GetSpecialtiesAsync(
            string schoolYear, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task AddAsync(Inspector inspector, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task DeleteAsync(int id, CancellationToken ct = default) =>
            throw new NotImplementedException();
    }

    private static TagNoteService CreateService(
        FakeTagNoteRepository repo,
        IReadOnlyList<MentionCandidate> mentions,
        IActorProvider? actor = null,
        IInspectorRepository? inspectors = null) =>
        new(repo, new FakeMentions(mentions), actor ?? Actor(Roles.Directeur), new FakeSchoolYear(), inspectors);

    private static TagNoteSaveRequest Request(
        string text = "ملاحظة حول @أحمد العلمي",
        string tagKey = "meeting",
        string? title = "مجلس القسم",
        string? eventTime = "09:15") =>
        new(Day, tagKey, eventTime, title, text);

    [Fact]
    public async Task SaveWithoutMentionsCreatesOneGeneralRow()
    {
        FakeTagNoteRepository repo = new();
        TagNoteService service = CreateService(repo, []);

        await service.SaveAsync(Request(text: "عطلة استثنائية", tagKey: "holiday"));

        List<SystemTag> rows = Assert.Single(repo.AddedGroups);
        SystemTag row = Assert.Single(rows);
        Assert.Equal("general", row.EntityType);
        Assert.Null(row.EntityId);
        Assert.Equal("عطلة / توقف", row.EntityName);
        Assert.Equal("holiday", row.TagKey);
        Assert.Equal("عطلة / توقف", row.TagLabel);
        Assert.Equal("time::09:15|مجلس القسم", row.Details);
        Assert.Equal(Day, row.TagDate);
        Assert.Equal(Year, row.SchoolYear);
        Assert.Equal("عطلة استثنائية", row.NoteText);
        Assert.False(string.IsNullOrWhiteSpace(row.NoteGroup));
    }

    [Fact]
    public async Task SaveWithMentionsCreatesOneRowPerMentionInTheSameGroup()
    {
        FakeTagNoteRepository repo = new();
        TagNoteService service = CreateService(repo,
        [
            new MentionCandidate("teacher", 7, "أحمد العلمي"),
            new MentionCandidate("section", null, "1AS"),
        ]);

        await service.SaveAsync(Request());

        List<SystemTag> rows = Assert.Single(repo.AddedGroups);
        Assert.Equal(2, rows.Count);
        Assert.Equal("teacher", rows[0].EntityType);
        Assert.Equal("section", rows[1].EntityType);
        Assert.Equal(7, rows[0].EntityId);
        Assert.Equal("أحمد العلمي", rows[0].EntityName);
        Assert.Null(rows[1].EntityId);
        Assert.Equal("1AS", rows[1].EntityName);
        Assert.All(rows, row => Assert.Equal(rows[0].NoteGroup, row.NoteGroup));
        Assert.All(rows, row => Assert.Equal("meeting", row.TagKey));
        Assert.All(rows, row => Assert.Equal("ملاحظة حول @أحمد العلمي", row.NoteText));
        Assert.All(rows, row => Assert.Equal("time::09:15|مجلس القسم", row.Details));
    }

    [Fact]
    public async Task TitleOnlyDetailsKeepTheLegacyPlainTextShape()
    {
        FakeTagNoteRepository repo = new();
        TagNoteService service = CreateService(repo, []);

        await service.SaveAsync(Request(text: "نشاط", eventTime: null, title: "نشاط ثقافي"));

        SystemTag row = Assert.Single(Assert.Single(repo.AddedGroups));
        Assert.Equal("نشاط ثقافي", row.Details);
    }

    [Theory]
    [InlineData("meeting", "اجتماع")]
    [InlineData("holiday", "عطلة / توقف")]
    [InlineData("other", "أخرى")]
    public async Task UnknownAndKnownTagKeysUseTheCatalog(string key, string expectedLabel)
    {
        FakeTagNoteRepository repo = new();
        TagNoteService service = CreateService(repo, []);

        await service.SaveAsync(Request(text: "ملاحظة", tagKey: key, title: null, eventTime: null));

        SystemTag row = Assert.Single(Assert.Single(repo.AddedGroups));
        Assert.Equal(expectedLabel, row.TagLabel);
    }

    [Fact]
    public async Task UnknownTagKeyIsRejected()
    {
        TagNoteService service = CreateService(new FakeTagNoteRepository(), []);

        await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync(Request(text: "x", tagKey: "not_a_key")));
    }

    [Fact]
    public async Task EmptyNoteAndTitleAreRejected()
    {
        TagNoteService service = CreateService(new FakeTagNoteRepository(), []);

        await Assert.ThrowsAsync<BusinessRuleException>(
            () => service.SaveAsync(new TagNoteSaveRequest(Day, "meeting", null, null, "  ")));
    }

    [Fact]
    public async Task ViewerIsDeniedOnEveryWrite()
    {
        TagNoteService service = CreateService(
            new FakeTagNoteRepository(), [], Actor(Roles.Specialiste));

        await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveAsync(Request()));
        await Assert.ThrowsAsync<AuthorizationException>(
            () => service.UpdateAsync("g", Request()));
        await Assert.ThrowsAsync<AuthorizationException>(() => service.DeleteAsync("g"));
    }

    [Fact]
    public async Task UpdateReplacesTheWholeGroupWithTheSameKey()
    {
        FakeTagNoteRepository repo = new();
        TagNoteService service = CreateService(repo,
            [new MentionCandidate("teacher", 7, "أحمد العلمي")]);

        await service.UpdateAsync("group-1", Request(text: "ملاحظة حول @أحمد العلمي"));

        (string group, List<SystemTag> rows) = Assert.Single(repo.ReplacedGroups);
        Assert.Equal("group-1", group);
        Assert.All(rows, row => Assert.Equal("group-1", row.NoteGroup));
        Assert.Single(rows);
    }

    [Fact]
    public async Task DeleteRemovesTheGroup()
    {
        FakeTagNoteRepository repo = new();
        TagNoteService service = CreateService(repo, []);

        await service.DeleteAsync("group-1");

        Assert.Equal("group-1", Assert.Single(repo.DeletedGroups));
    }

    [Fact]
    public async Task ListGroupsRowsByGroupAndParsesTheLegacyDetails()
    {
        FakeTagNoteRepository repo = new();
        repo.Rows.AddRange(
        [
            new SystemTag
            {
                Id = 1, TagDate = Day, EntityType = "general", EntityName = "اجتماع",
                TagKey = "meeting", TagLabel = "اجتماع", NoteGroup = "g1",
                NoteText = "نص", Details = "time::09:15|مجلس القسم", SchoolYear = Year,
            },
            new SystemTag
            {
                Id = 2, TagDate = Day, EntityType = "teacher", EntityId = 7,
                EntityName = "أحمد العلمي", TagKey = "meeting", TagLabel = "اجتماع",
                NoteGroup = "g1", NoteText = "نص", Details = "time::09:15|مجلس القسم",
                SchoolYear = Year,
            },
            new SystemTag
            {
                Id = 3, TagDate = Day, EntityType = "general", EntityName = "أخرى",
                TagKey = "other", TagLabel = "أخرى", NoteGroup = null,
                NoteText = "قديم", Details = "تفاصيل", SchoolYear = Year,
            },
        ]);
        TagNoteService service = CreateService(repo, []);

        IReadOnlyList<TagNoteGroup> groups = await service.ListByDateAsync(Day);

        Assert.Equal(2, groups.Count);
        TagNoteGroup first = groups[0];
        Assert.Equal("g1", first.NoteGroup);
        Assert.Equal("09:15", first.EventTime);
        Assert.Equal("مجلس القسم", first.Title);
        Assert.Equal("أحمد العلمي", Assert.Single(first.Mentions));
        TagNoteGroup legacy = groups[1];
        Assert.Equal("tag-3", legacy.NoteGroup);
        Assert.Null(legacy.EventTime);
        Assert.Equal("تفاصيل", legacy.Title);
        Assert.Empty(legacy.Mentions);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, "عنوان", "عنوان")]
    [InlineData("09:15", null, "time::09:15|")]
    [InlineData("09:15", "مجلس", "time::09:15|مجلس")]
    public void DetailsEncodingRoundTrips(string? time, string? title, string? expected)
    {
        string? details = TagDetails.Format(time, title);
        Assert.Equal(expected, details);

        if (details is null)
        {
            Assert.Equal((null, null), TagDetails.Parse(details));
            return;
        }

        (string? parsedTime, string? parsedTitle) = TagDetails.Parse(details);
        Assert.Equal(time, parsedTime);
        Assert.Equal(title, parsedTitle);
    }

    [Fact]
    public async Task SaveInspectionTagNoteWithInspectorMentionUpdatesLastVisitDateWhenNewer()
    {
        FakeTagNoteRepository repo = new();
        FakeInspectorRepository inspectors = new();
        Inspector inspector = new()
        {
            Id = 1,
            LastName = "العلمي",
            FirstName = "أحمد",
            SchoolYear = Year,
            LastVisitDate = "2025-09-01",
        };
        inspectors.Inspectors.Add(inspector);
        TagNoteService service = CreateService(repo,
            [new MentionCandidate(MentionIndex.Inspector, 1, "العلمي أحمد")],
            inspectors: inspectors);

        await service.SaveAsync(Request(
            text: "زيارة تفتيشية مع @العلمي أحمد",
            tagKey: "inspection",
            title: "تفتيش"));

        Assert.Equal("2025-10-13", inspector.LastVisitDate);
        Assert.Contains(inspector, inspectors.UpdatedInspectors);
    }

    [Fact]
    public async Task SaveInspectionTagNoteDoesNotOverwriteNewerLastVisitDate()
    {
        FakeTagNoteRepository repo = new();
        FakeInspectorRepository inspectors = new();
        Inspector inspector = new()
        {
            Id = 1,
            LastName = "العلمي",
            FirstName = "أحمد",
            SchoolYear = Year,
            LastVisitDate = "2025-11-01",
        };
        inspectors.Inspectors.Add(inspector);
        TagNoteService service = CreateService(repo,
            [new MentionCandidate(MentionIndex.Inspector, 1, "العلمي أحمد")],
            inspectors: inspectors);

        await service.SaveAsync(Request(
            text: "زيارة تفتيشية مع @العلمي أحمد",
            tagKey: "inspection",
            title: "تفتيش"));

        Assert.Equal("2025-11-01", inspector.LastVisitDate);
        Assert.Empty(inspectors.UpdatedInspectors);
    }

    [Fact]
    public async Task SaveInspectionTagNoteWithMatchingInspectorTitleUpdatesLastVisitDate()
    {
        FakeTagNoteRepository repo = new();
        FakeInspectorRepository inspectors = new();
        Inspector inspector = new()
        {
            Id = 2,
            LastName = "العلمي",
            FirstName = "أحمد",
            SchoolYear = Year,
            LastVisitDate = null,
        };
        inspectors.Inspectors.Add(inspector);
        TagNoteService service = CreateService(repo, [], inspectors: inspectors);

        await service.SaveAsync(Request(
            text: "ملاحظة تفتيش",
            tagKey: "inspection",
            title: "العلمي أحمد"));

        Assert.Equal("2025-10-13", inspector.LastVisitDate);
        Assert.Contains(inspector, inspectors.UpdatedInspectors);
    }

    [Fact]
    public async Task UpdateInspectionTagNoteUpdatesLastVisitDateWhenNewer()
    {
        FakeTagNoteRepository repo = new();
        FakeInspectorRepository inspectors = new();
        Inspector inspector = new()
        {
            Id = 1,
            LastName = "العلمي",
            FirstName = "أحمد",
            SchoolYear = Year,
            LastVisitDate = "2025-10-01",
        };
        inspectors.Inspectors.Add(inspector);
        TagNoteService service = CreateService(repo,
            [new MentionCandidate(MentionIndex.Inspector, 1, "العلمي أحمد")],
            inspectors: inspectors);

        await service.UpdateAsync("group-1", Request(
            text: "تحديث التقرير @العلمي أحمد",
            tagKey: "inspection",
            title: "تفتيش"));

        Assert.Equal("2025-10-13", inspector.LastVisitDate);
        Assert.Contains(inspector, inspectors.UpdatedInspectors);
    }

    [Fact]
    public async Task SaveNonInspectionTagNoteWithInspectorMentionDoesNotUpdateLastVisitDate()
    {
        FakeTagNoteRepository repo = new();
        FakeInspectorRepository inspectors = new();
        Inspector inspector = new()
        {
            Id = 1,
            LastName = "العلمي",
            FirstName = "أحمد",
            SchoolYear = Year,
            LastVisitDate = "2025-09-01",
        };
        inspectors.Inspectors.Add(inspector);
        TagNoteService service = CreateService(repo,
            [new MentionCandidate(MentionIndex.Inspector, 1, "العلمي أحمد")],
            inspectors: inspectors);

        await service.SaveAsync(Request(
            text: "اجتماع مع @العلمي أحمد",
            tagKey: "meeting",
            title: "اجتماع"));

        Assert.Equal("2025-09-01", inspector.LastVisitDate);
        Assert.Empty(inspectors.UpdatedInspectors);
    }
}
