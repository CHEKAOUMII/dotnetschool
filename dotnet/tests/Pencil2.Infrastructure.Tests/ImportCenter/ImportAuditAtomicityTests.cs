using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Application.Auth;
using Pencil2.Application.ImportCenter;
using Pencil2.Domain.Lookups;
using Pencil2.Infrastructure.Data;
using Xunit;

namespace Pencil2.Infrastructure.Tests.ImportCenter;

/// <summary>P2: the audit row and imported rows commit or roll back together.</summary>
public sealed class ImportAuditAtomicityTests
{
    private sealed class TestClock : TimeProvider
    {
        public static readonly TestClock Instance = new();
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 15, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class StubActorProvider(ActorContext actor) : IActorProvider
    {
        public ActorContext Current { get; } = actor;
    }

    private sealed class AmbientCycleCommitter(AmbientDbScope scope) : IImportCommitter
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public async Task<ImportCommitResult> CommitAsync(
            IReadOnlyList<ImportRow> validRows,
            ImportReviewReport review,
            ImportContext context,
            CancellationToken ct = default)
        {
            await using DbContextLease lease = scope.Lease();
            lease.Context.Cycles.Add(new Cycle { Code = "audit-atomicity", LabelAr = "test" });
            await lease.Context.SaveChangesAsync(ct);
            return new ImportCommitResult(
                Kind: Kind,
                FileName: review.FileName,
                CommittedRows: 1,
                SkippedRows: 0,
                Rejects: Array.Empty<RowReject>(),
                SaveState: ImportSaveState.FullySaved);
        }
    }

    private sealed class PassingValidator : IImportValidator
    {
        public ImportKind Kind => ImportKind.MassarStudents;

        public Task<ImportReviewReport> ValidateAsync(
            IReadOnlyList<ImportRow> rows, string fileName, ImportContext context, CancellationToken ct = default) =>
            Task.FromResult(new ImportReviewReport(
                Kind, fileName, rows.Count, rows.Count, Array.Empty<RowReject>(), Array.Empty<string>(), true));
    }

    private sealed class ThrowingAuditSink : IImportAuditSink
    {
        public Task RecordCommittedAsync(
            ImportCommitResult result, ImportContext context, CancellationToken ct = default) =>
            throw new InvalidOperationException("audit insert failed");
    }

    [Fact]
    public async Task AuditFailureRollsBackTheImportedRows()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        string dbPath = Path.Combine(Path.GetTempPath(), $"pencil2-import-audit-{Guid.NewGuid():N}.db");
        var factory = new Pencil2DbContextFactory(dbPath, () => (byte[])key.Clone(), true);
        try
        {
            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
            }

            var scope = new AmbientDbScope(factory);
            var unit = new EfUnitOfWork(scope);
            var actor = new StubActorProvider(new ActorContext(
                1, "qualifiant", new HashSet<string> { Roles.Directeur }));
            var pipeline = new ImportPipeline(
                Array.Empty<IImportReader>(),
                [new PassingValidator()],
                [new AmbientCycleCommitter(scope)],
                actor,
                auditSink: new ThrowingAuditSink(),
                unitOfWork: unit,
                clock: TestClock.Instance);

            var context = new ImportContext(
                SchoolYear: "2025/2026",
                InstitutionCode: "LYCEE_IBN_SINA",
                CycleCode: "qualifiant",
                ActorUserId: 1);
            var review = new ImportReviewReport(
                Kind: ImportKind.MassarStudents,
                FileName: "students.xlsx",
                TotalRows: 1,
                ValidRows: 1,
                Rejects: Array.Empty<RowReject>(),
                UnmappableCodes: Array.Empty<string>(),
                CanCommit: true);

            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => pipeline.CommitAsync(pipeline.RegisterStageForTesting(
                    ImportKind.MassarStudents, "students.xlsx", Array.Empty<ImportRow>(), review, context)));
            Assert.Contains("audit insert failed", error.Message);

            await using Pencil2DbContext verify = factory.CreateDbContext();
            Assert.False(await verify.Cycles.AnyAsync(c => c.Code == "audit-atomicity"));
        }
        finally
        {
            TestDb.ClearPool(dbPath);
            try
            {
                File.Delete(dbPath);
            }
            catch (IOException)
            {
                // best effort: SQLite may still hold a handle briefly
            }
        }
    }
}
