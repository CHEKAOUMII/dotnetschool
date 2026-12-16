using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer.LookupResolve;

public sealed class UnresolvedWorklistAuthorizationTests
{
    private const string Qualifiant = "qualifiant";

    [Fact]
    public void MissingActorCannotBecomeADirecteur()
    {
        Assert.Throws<ArgumentNullException>("actor", () => new UnresolvedWorklistService(
            new InMemoryUnresolvedReferenceStore(), new RecordingAliasWriter(), new NoOpUnitOfWork(), null!));
    }

    private static UnresolvedReferenceRow PendingRow(
        string entityType, long entityRowId, string column, string raw,
        string? suggested = null, double? score = null) =>
        new(entityType, entityRowId, column, raw, suggested, score, UnresolvedStatus.Pending, null, null);

    [Fact]
    public async Task ViewerRoleCallingAcceptSuggestionIsRefusedWithForbidden()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow("grades", 1, "subject", "رياضيات", "MATH", 1.0));

        var writer = new RecordingAliasWriter();
        var actor = new StubActor(new ActorContext(1, Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Specialiste }, "viewer_user"));
        var service = new UnresolvedWorklistService(sink, writer, new NoOpUnitOfWork(), actor);

        var ex = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.AcceptSuggestionAsync("grades", 1, "subject", scopeCycle: Qualifiant));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
    }

    [Fact]
    public async Task ViewerRoleCallingRejectIsRefusedWithForbidden()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow("grades", 2, "subject", "رياضيات", "MATH", 1.0));

        var writer = new RecordingAliasWriter();
        var actor = new StubActor(new ActorContext(1, Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Specialiste }, "viewer_user"));
        var service = new UnresolvedWorklistService(sink, writer, new NoOpUnitOfWork(), actor);

        var ex = await Assert.ThrowsAsync<AuthorizationException>(() =>
            service.RejectAsync("grades", 2, "subject"));
        Assert.Equal(AuthorizationErrorCodes.Forbidden, ex.Code);
    }

    [Fact]
    public async Task AuthorizedActorCallingAcceptRecordsActorUsername()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow("grades", 3, "subject", "رياضيات", "MATH", 1.0));

        var writer = new RecordingAliasWriter();
        var actor = new StubActor(new ActorContext(2, Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }, "principal_john"));
        var service = new UnresolvedWorklistService(sink, writer, new NoOpUnitOfWork(), actor);

        await service.AcceptSuggestionAsync("grades", 3, "subject", scopeCycle: Qualifiant);

        UnresolvedReferenceRow? row = await sink.GetAsync("grades", 3, "subject");
        Assert.NotNull(row);
        Assert.Equal(UnresolvedStatus.Accepted, row.Status);
        Assert.Equal("principal_john", row.ReviewedBy);
    }

    [Fact]
    public async Task AuthorizedActorCallingRejectRecordsActorUsername()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow("grades", 4, "subject", "رياضيات", "MATH", 1.0));

        var writer = new RecordingAliasWriter();
        var actor = new StubActor(new ActorContext(3, Qualifiant, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Censeur }, "supervisor_jane"));
        var service = new UnresolvedWorklistService(sink, writer, new NoOpUnitOfWork(), actor);

        await service.RejectAsync("grades", 4, "subject");

        UnresolvedReferenceRow? row = await sink.GetAsync("grades", 4, "subject");
        Assert.NotNull(row);
        Assert.Equal(UnresolvedStatus.Rejected, row.Status);
        Assert.Equal("supervisor_jane", row.ReviewedBy);
    }

    private sealed class StubActor(ActorContext current) : IActorProvider
    {
        public ActorContext Current => current;
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
            work(ct);
    }

    private sealed class RecordingAliasWriter : IAliasWriter
    {
        public List<LevelAliasRow> Levels { get; } = [];
        public List<SubjectAliasRow> Subjects { get; } = [];
        public List<TeacherAliasRow> Teachers { get; } = [];
        public List<SectionAliasRow> Sections { get; } = [];

        public Task WriteLevelAliasesAsync(IReadOnlyList<LevelAliasRow> rows, CancellationToken ct = default)
        {
            Levels.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task WriteSubjectAliasesAsync(IReadOnlyList<SubjectAliasRow> rows, CancellationToken ct = default)
        {
            Subjects.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task WriteTeacherAliasesAsync(IReadOnlyList<TeacherAliasRow> rows, CancellationToken ct = default)
        {
            Teachers.AddRange(rows);
            return Task.CompletedTask;
        }

        public Task WriteSectionAliasesAsync(IReadOnlyList<SectionAliasRow> rows, CancellationToken ct = default)
        {
            Sections.AddRange(rows);
            return Task.CompletedTask;
        }
    }
}
