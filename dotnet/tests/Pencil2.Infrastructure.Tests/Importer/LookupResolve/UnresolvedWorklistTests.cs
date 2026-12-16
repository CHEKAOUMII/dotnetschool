using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Common;
using Pencil2.Domain.Lookups;
using Pencil2.Domain.Students;
using Pencil2.Infrastructure.Audit;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Encryption;
using Pencil2.Infrastructure.Importer.LookupResolve;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Importer.LookupResolve;

/// <summary>
/// Step 2b unresolved worklist: status-preserving upsert (re-runs never
/// duplicate or resurrect reviewed rows), withdraw-on-soft-delete, and the
/// worklist service (count, accept → alias + re-resolution, reject).
/// </summary>
public sealed class UnresolvedWorklistTests : IDisposable
{
    private const string Qualifiant = "secondary_qualifiant";

    private sealed class Reviewer : IActorProvider
    {
        public ActorContext Current { get; } =
            new(77, Qualifiant, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur }, "reviewer");
    }

    private static readonly IUnitOfWork NoTransactionUnit = new PassthroughUnitOfWork();

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pencil2-worklist-" + Guid.NewGuid().ToString("N"));
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public UnresolvedWorklistTests()
    {
        SqliteConnectionFactory.EnsureInitialized();
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        TestDb.ClearPoolsIn(_dir);
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private Pencil2DbContextFactory TargetFactory(string name, long? actorId = null) =>
        new(
            Path.Combine(_dir, name),
            () => (byte[])_key.Clone(),
            true,
            TimeProvider.System,
            actorId is null ? null : new FixedUser(actorId.Value));

    private static async Task<long> CreateStudentAsync(
        Pencil2DbContextFactory factory, string code, string level = "")
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        db.Cycles.Add(new Cycle { Code = Qualifiant, LabelAr = Qualifiant });
        await db.SaveChangesAsync();
        Student student = new()
        {
            Code = code,
            FullName = "Worklist Student",
            SchoolYear = "2025-2026",
            CycleCode = Qualifiant,
            Level = level,
        };
        db.Students.Add(student);
        await db.SaveChangesAsync();
        return student.Id;
    }

    private sealed class FixedUser(long id) : ICurrentUser
    {
        public long? UserId => id;

        public string? UserName => "worklist-tester";
    }

    private sealed class PassthroughUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(work);
            return work(ct);
        }

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(work);
            return work(ct);
        }
    }

    private sealed class FailingMarkReviewedSink(IUnresolvedReferenceSink inner) : IUnresolvedReferenceSink
    {
        public Task UpsertAsync(UnresolvedReferenceRow row, CancellationToken ct = default) =>
            inner.UpsertAsync(row, ct);

        public Task WithdrawForOwnerAsync(
            string entityType, long entityRowId, CancellationToken ct = default) =>
            inner.WithdrawForOwnerAsync(entityType, entityRowId, ct);

        public Task<long> CountAsync(string? status = null, CancellationToken ct = default) =>
            inner.CountAsync(status, ct);

        public Task<IReadOnlyList<UnresolvedReferenceRow>> ListAsync(
            string? status = null, int take = 200, CancellationToken ct = default) =>
            inner.ListAsync(status, take, ct);

        public Task<UnresolvedReferenceRow?> GetAsync(
            string entityType, long entityRowId, string columnName, CancellationToken ct = default) =>
            inner.GetAsync(entityType, entityRowId, columnName, ct);

        public Task MarkReviewedAsync(
            string entityType, long entityRowId, string columnName,
            string status, string? reviewedBy, DateTime reviewedAt, CancellationToken ct = default) =>
            throw new InvalidOperationException("simulated review failure");
    }

    private static async Task EnsureTargetAsync(Pencil2DbContextFactory factory)
    {
        await using Pencil2DbContext db = factory.CreateDbContext();
        await db.Database.EnsureCreatedAsync();
    }

    private static UnresolvedReferenceRow PendingRow(
        string entityType = "students", long entityRowId = 3, string column = "level",
        string raw = "Tronc Commun", string? suggested = null, double? score = null) =>
        new(entityType, entityRowId, column, raw, suggested, score, UnresolvedStatus.Pending, null, null);

    [Fact]
    public async Task UpsertInsertsPendingRow()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);

        await store.UpsertAsync(PendingRow(suggested: "TCS", score: 0.9));

        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("Tronc Commun", row.RawText);
        Assert.Equal("TCS", row.SuggestedCanonical);
        Assert.Equal(0.9, row.Score);
        Assert.Equal("pending", row.Status);
        Assert.Equal(1, await store.CountAsync());
    }

    [Fact]
    public async Task RerunRefreshesPendingEvidenceWithoutDuplicating()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);

        await store.UpsertAsync(PendingRow(raw: "v1", suggested: "A"));
        await store.UpsertAsync(PendingRow(raw: "v2", suggested: "B", score: 0.5));

        Assert.Equal(1, await store.CountAsync());
        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("v2", row.RawText);
        Assert.Equal("B", row.SuggestedCanonical);
        Assert.Equal("pending", row.Status);
    }

    [Fact]
    public async Task RerunNeverResurrectsReviewedRejection()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);
        DateTime reviewedAt = new(2026, 10, 11, 12, 0, 0, DateTimeKind.Utc);

        await store.UpsertAsync(PendingRow(raw: "v1", suggested: "A"));
        await store.MarkReviewedAsync("students", 3, "level", "rejected", "auditor", reviewedAt);
        await store.UpsertAsync(PendingRow(raw: "v2", suggested: "B", score: 0.99));

        Assert.Equal(1, await store.CountAsync());
        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("rejected", row.Status);
        Assert.Equal("v1", row.RawText);
        Assert.Equal("A", row.SuggestedCanonical);
        Assert.Equal("auditor", row.ReviewedBy);
        Assert.Equal(reviewedAt, row.ReviewedAt);
    }

    [Fact]
    public async Task AcceptedRowsAreFrozenToo()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);

        await store.UpsertAsync(PendingRow(raw: "v1", suggested: "A"));
        await store.MarkReviewedAsync("students", 3, "level", "accepted", "auditor", DateTime.UtcNow);
        await store.UpsertAsync(PendingRow(raw: "v2", suggested: "B"));

        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("accepted", row.Status);
        Assert.Equal("v1", row.RawText);
    }

    [Fact]
    public async Task WithdrawFlipsPendingOnlyAndStaysWithdrawn()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);

        await store.UpsertAsync(PendingRow(column: "level", raw: "a"));
        await store.UpsertAsync(PendingRow(column: "section", raw: "b"));
        await store.UpsertAsync(PendingRow(column: "subject", raw: "c"));
        await store.MarkReviewedAsync("students", 3, "subject", "rejected", "auditor", DateTime.UtcNow);

        await store.WithdrawForOwnerAsync("students", 3);

        Assert.Equal("withdrawn", (await store.GetAsync("students", 3, "level"))!.Status);
        Assert.Equal("withdrawn", (await store.GetAsync("students", 3, "section"))!.Status);
        Assert.Equal("rejected", (await store.GetAsync("students", 3, "subject"))!.Status);

        await store.UpsertAsync(PendingRow(column: "level", raw: "a2"));
        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("withdrawn", row.Status);
        Assert.Equal("a", row.RawText);
    }

    [Fact]
    public async Task MarkReviewedOnlyTransitionsPending()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);

        await store.UpsertAsync(PendingRow());
        await store.MarkReviewedAsync("students", 3, "level", "rejected", "a", DateTime.UtcNow);
        await store.MarkReviewedAsync("students", 3, "level", "accepted", "b", DateTime.UtcNow);

        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("rejected", row.Status);
        Assert.Equal("a", row.ReviewedBy);
    }

    [Fact]
    public async Task ListAndCountFilterByStatus()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);

        await store.UpsertAsync(PendingRow(entityRowId: 1));
        await store.UpsertAsync(PendingRow(entityRowId: 2));
        await store.UpsertAsync(PendingRow(entityRowId: 3));
        await store.MarkReviewedAsync("students", 3, "level", "rejected", "a", DateTime.UtcNow);

        Assert.Equal(3, await store.CountAsync());
        Assert.Equal(2, await store.CountAsync("pending"));
        Assert.Equal(1, await store.CountAsync("rejected"));
        Assert.Equal(2, (await store.ListAsync("pending")).Count);
        Assert.Equal(3, (await store.ListAsync()).Count);
    }

    [Fact]
    public async Task InMemoryUpsertIsStatusPreserving()
    {
        var store = new InMemoryUnresolvedReferenceStore();

        await store.UpsertAsync(PendingRow(raw: "v1", suggested: "A"));
        await store.UpsertAsync(PendingRow(raw: "v2", suggested: "B"));
        Assert.Equal(1, await store.CountAsync());
        Assert.Equal("v2", (await store.GetAsync("students", 3, "level"))!.RawText);

        await store.MarkReviewedAsync("students", 3, "level", "rejected", "a", DateTime.UtcNow);
        await store.UpsertAsync(PendingRow(raw: "v3"));
        UnresolvedReferenceRow? row = await store.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("rejected", row.Status);
        Assert.Equal("v2", row.RawText);
    }

    [Fact]
    public async Task InMemoryWithdrawAndCountsMatchEfSemantics()
    {
        var store = new InMemoryUnresolvedReferenceStore();

        await store.UpsertAsync(PendingRow(entityRowId: 1));
        await store.UpsertAsync(PendingRow(entityRowId: 1, column: "section"));
        await store.WithdrawForOwnerAsync("students", 1);

        Assert.Equal(0, await store.CountAsync("pending"));
        Assert.Equal(2, await store.CountAsync("withdrawn"));
        Assert.Equal(2, await store.CountAsync());
    }

    [Fact]
    public async Task AcceptCreatesAliasMarksAcceptedAndReResolves()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow(
            entityType: "grades", entityRowId: 4, column: "subject", raw: "رياضيات", suggested: "MATH", score: 1.0));
        var writer = new RecordingAliasWriter();
        int reResolveCalls = 0;
        var service = new UnresolvedWorklistService(
            sink, writer, NoTransactionUnit, new Reviewer(),
            reResolve: _ => { reResolveCalls++; return Task.FromResult(2); });

        int reResolved = await service.AcceptSuggestionAsync(
            "grades", 4, "subject", "reviewer", scopeCycle: Qualifiant);

        Assert.Equal(2, reResolved);
        Assert.Equal(1, reResolveCalls);
        SubjectAliasRow alias = Assert.Single(writer.Subjects);
        Assert.Equal(Qualifiant, alias.CycleCode);
        Assert.Equal("رياضيات", alias.RawAlias);
        Assert.Equal(LookupNormalizer.Normalize("رياضيات"), alias.NormalizedAlias);
        Assert.Equal(LookupNormalizer.Version, alias.NormalizerVersion);
        Assert.Equal("MATH", alias.SubjectCode);
        Assert.Equal("worklist", alias.Source);
        UnresolvedReferenceRow? row = await sink.GetAsync("grades", 4, "subject");
        Assert.NotNull(row);
        Assert.Equal("accepted", row.Status);
        Assert.Equal("reviewer", row.ReviewedBy);
        Assert.NotNull(row.ReviewedAt);
    }

    [Fact]
    public async Task AcceptWritesTheCanonicalValueBackToTheEntityRow()
    {
        Pencil2DbContextFactory factory = TargetFactory("writeback.db");
        await EnsureTargetAsync(factory);
        long studentId = await CreateStudentAsync(factory, "WB1");
        var scope = new AmbientDbScope(factory);
        var sink = new EfUnresolvedReferenceStore(factory, scope);
        await sink.UpsertAsync(PendingRow(entityRowId: studentId, suggested: "TCS"));
        var service = new UnresolvedWorklistService(
            sink,
            new RecordingAliasWriter(),
            new EfUnitOfWork(scope),
            new Reviewer(),
            entityWriter: new EfUnresolvedEntityWriter(factory, scope));

        int applied = await service.AcceptSuggestionAsync(
            "students", studentId, "level", "reviewer", scopeCycle: Qualifiant);

        Assert.Equal(1, applied);
        await using Pencil2DbContext db = factory.CreateDbContext();
        Student stored = await db.Students.AsNoTracking().SingleAsync(s => s.Id == studentId);
        Assert.Equal("TCS", stored.Level);
    }

    [Fact]
    public async Task AcceptWritesCanonicalValueAndOneUpdatedAuditRowWithActor()
    {
        Pencil2DbContextFactory factory = TargetFactory("writeback-audit.db", actorId: 77);
        await EnsureTargetAsync(factory);
        long studentId = await CreateStudentAsync(factory, "AUD1");
        var scope = new AmbientDbScope(factory);
        var sink = new EfUnresolvedReferenceStore(factory, scope);
        await sink.UpsertAsync(PendingRow(entityRowId: studentId, suggested: "TCS"));
        var service = new UnresolvedWorklistService(
            sink,
            new RecordingAliasWriter(),
            new EfUnitOfWork(scope),
            new Reviewer(),
            entityWriter: new EfUnresolvedEntityWriter(factory, scope));

        int applied = await service.AcceptSuggestionAsync(
            "students", studentId, "level", "reviewer", scopeCycle: Qualifiant);

        Assert.Equal(1, applied);
        await using Pencil2DbContext db = factory.CreateDbContext();
        Student stored = await db.Students.AsNoTracking().SingleAsync(s => s.Id == studentId);
        Assert.Equal("TCS", stored.Level);
        AuditLogEntry audit = await db.AuditLog.AsNoTracking().SingleAsync(
            a => a.EntityType == nameof(Student)
                && a.EntityId == studentId.ToString(CultureInfo.InvariantCulture)
                && a.Action == AuditAction.Updated);
        Assert.Equal(77L, audit.ActorUserId);
    }

    [Fact]
    public async Task AcceptDoesNotTouchASoftDeletedStudent()
    {
        Pencil2DbContextFactory factory = TargetFactory("soft-deleted.db");
        await EnsureTargetAsync(factory);
        long studentId = await CreateStudentAsync(factory, "GONE1");
        var repo = new EfStudentRepository(factory);
        Assert.Equal(1, await repo.SoftDeleteByIdAsync(studentId, Qualifiant));

        var scope = new AmbientDbScope(factory);
        var sink = new EfUnresolvedReferenceStore(factory, scope);
        await sink.UpsertAsync(PendingRow(entityRowId: studentId, suggested: "TCS"));
        var service = new UnresolvedWorklistService(
            sink,
            new RecordingAliasWriter(),
            new EfUnitOfWork(scope),
            new Reviewer(),
            entityWriter: new EfUnresolvedEntityWriter(factory, scope));

        int applied = await service.AcceptSuggestionAsync(
            "students", studentId, "level", "reviewer", scopeCycle: Qualifiant);

        Assert.Equal(0, applied);
        await using Pencil2DbContext db = factory.CreateDbContext();
        Student stored = await db.Students.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(s => s.Id == studentId);
        Assert.Equal(string.Empty, stored.Level);
        Assert.Equal(
            0,
            await db.AuditLog.AsNoTracking().CountAsync(
                a => a.EntityType == nameof(Student) && a.Action == AuditAction.Updated));
    }

    [Fact]
    public async Task AcceptRollsBackTheEntityChangeWhenMarkReviewedFails()
    {
        Pencil2DbContextFactory factory = TargetFactory("rollback.db");
        await EnsureTargetAsync(factory);
        long studentId = await CreateStudentAsync(factory, "ROLL1");
        var inner = new InMemoryUnresolvedReferenceStore();
        await inner.UpsertAsync(PendingRow(entityRowId: studentId, suggested: "TCS"));
        var scope = new AmbientDbScope(factory);
        var service = new UnresolvedWorklistService(
            new FailingMarkReviewedSink(inner),
            new RecordingAliasWriter(),
            new EfUnitOfWork(scope),
            new Reviewer(),
            entityWriter: new EfUnresolvedEntityWriter(factory, scope));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AcceptSuggestionAsync(
            "students", studentId, "level", "reviewer", scopeCycle: Qualifiant));

        await using Pencil2DbContext db = factory.CreateDbContext();
        Student stored = await db.Students.AsNoTracking().SingleAsync(s => s.Id == studentId);
        Assert.Equal(string.Empty, stored.Level);
        Assert.Equal(
            0,
            await db.AuditLog.AsNoTracking().CountAsync(
                a => a.EntityType == nameof(Student) && a.Action == AuditAction.Updated));
    }

    [Fact]
    public async Task AcceptRejectsAnUnboundEntityColumn()
    {
        Pencil2DbContextFactory factory = TargetFactory("unbound.db");
        await EnsureTargetAsync(factory);
        var writer = new EfUnresolvedEntityWriter(factory);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            writer.ApplyAsync("students", 3, "password_hash", "x"));
    }

    [Fact]
    public async Task AcceptRoutesLevelAndSectionKindsToTheirHomes()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow(column: "level", suggested: "TCS"));
        await sink.UpsertAsync(PendingRow(column: "from_section", suggested: "2BACSM-1"));
        var writer = new RecordingAliasWriter();
        var service = new UnresolvedWorklistService(sink, writer, NoTransactionUnit, new Reviewer());

        await service.AcceptSuggestionAsync("students", 3, "level", "r", scopeCycle: Qualifiant);
        await service.AcceptSuggestionAsync("students", 3, "from_section", "r", scopeCycle: Qualifiant);

        Assert.Equal("TCS", Assert.Single(writer.Levels).LevelCode);
        Assert.Equal("2BACSM-1", Assert.Single(writer.Sections).SectionCode);
    }

    [Fact]
    public async Task AcceptRequiresScopeSuggestionAndPendingRow()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow(suggested: "TCS"));
        await sink.UpsertAsync(PendingRow(entityRowId: 8, suggested: null));
        var service = new UnresolvedWorklistService(sink, new RecordingAliasWriter(), NoTransactionUnit, new Reviewer());

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AcceptSuggestionAsync("students", 3, "level", "r"));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AcceptSuggestionAsync("students", 8, "level", "r", scopeCycle: Qualifiant));
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AcceptSuggestionAsync("students", 404, "level", "r", scopeCycle: Qualifiant));

        await service.RejectAsync("students", 3, "level", "r");
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AcceptSuggestionAsync("students", 3, "level", "r", scopeCycle: Qualifiant));
    }

    [Fact]
    public async Task AcceptCycleColumnThrowsWithoutAliasTable()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow(column: "cycle_code", suggested: Qualifiant));
        var service = new UnresolvedWorklistService(sink, new RecordingAliasWriter(), NoTransactionUnit, new Reviewer());

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.AcceptSuggestionAsync("students", 3, "cycle_code", "r", scopeCycle: Qualifiant));
        Assert.Contains("السلك", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RejectMarksRejectedAndCountTracks()
    {
        var sink = new InMemoryUnresolvedReferenceStore();
        await sink.UpsertAsync(PendingRow());
        var service = new UnresolvedWorklistService(sink, new RecordingAliasWriter(), NoTransactionUnit, new Reviewer());

        Assert.Equal(1, await service.PendingCountAsync());
        await service.RejectAsync("students", 3, "level", "reviewer");

        Assert.Equal(0, await service.PendingCountAsync());
        UnresolvedReferenceRow? row = await sink.GetAsync("students", 3, "level");
        Assert.NotNull(row);
        Assert.Equal("rejected", row.Status);
        Assert.Equal("reviewer", row.ReviewedBy);
    }

    [Fact]
    public async Task ReResolveWithoutCallbackReturnsZero()
    {
        var service = new UnresolvedWorklistService(
            new InMemoryUnresolvedReferenceStore(), new RecordingAliasWriter(), NoTransactionUnit, new Reviewer());

        Assert.Equal(0, await service.ReResolveAsync());
        Assert.Empty(await service.PendingAsync());
    }

    [Fact]
    public async Task SoftDeleteWithdrawsPendingUnresolvedRows()
    {
        Pencil2DbContextFactory factory = TargetFactory("target.db");
        await EnsureTargetAsync(factory);
        var store = new EfUnresolvedReferenceStore(factory);
        var repo = new EfStudentRepository(factory, store);

        await using (Pencil2DbContext db = factory.CreateDbContext())
        {
            db.Cycles.Add(new Cycle { Code = Qualifiant, LabelAr = Qualifiant });
            await db.SaveChangesAsync();
        }

        long id = await repo.InsertAsync(new Student
        {
            Code = "W1",
            FullName = "Withdraw Me",
            SchoolName = "School",
            SchoolYear = "2025-2026",
            CycleCode = Qualifiant,
            Level = "1",
        });
        await store.UpsertAsync(PendingRow(entityRowId: id));

        Assert.Equal(1, await store.CountAsync(UnresolvedStatus.Pending));
        Assert.Equal(1, await repo.SoftDeleteByIdAsync(id, Qualifiant));

        Assert.Equal(0, await store.CountAsync(UnresolvedStatus.Pending));
        UnresolvedReferenceRow? row = await store.GetAsync("students", id, "level");
        Assert.NotNull(row);
        Assert.Equal("withdrawn", row.Status);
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
