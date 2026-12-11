using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pencil2.Domain.Common;
using Pencil2.Domain.Staff;
using Pencil2.Domain.Teachers;
using Pencil2.Infrastructure.Data;
using Pencil2.Infrastructure.Repositories;
using Xunit;

namespace Pencil2.Infrastructure.Tests.Repositories;

public sealed class EfWorkCertificateRepositoryTests
{
    private const string Year = "2026/2027";
    private static readonly DateOnly IssueDate = new(2026, 11, 29);

    [Fact]
    public async Task ReissuingActiveSameNumberAndLanguageThrowsBusinessRuleExceptionDirectingToPreviewOrNewNumber()
    {
        await using CertificateTestDb db = await CertificateTestDb.CreateAsync();
        var repo = new EfWorkCertificateRepository(db.Scope);

        await db.Unit.ExecuteAsync(ct => repo.IssueAsync(Certificate(1, 1, WorkCertificateLanguage.Arabic, "أحمد الأول"), ct));

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Unit.ExecuteAsync(ct => repo.IssueAsync(Certificate(1, 1, WorkCertificateLanguage.Arabic, "أحمد المعدل"), ct)));

        Assert.Contains("جديد", ex.Message, StringComparison.Ordinal);
        Assert.Contains("معاين", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("احذف", ex.Message, StringComparison.Ordinal);

        WorkCertificate persisted = Assert.Single(await repo.ListAsync(Year, CancellationToken.None));
        Assert.Equal("أحمد الأول", persisted.EmployeeName);
    }

    [Fact]
    public async Task SoftDeletedNumberAndLanguageRemainsPermanentlyReserved()
    {
        await using CertificateTestDb db = await CertificateTestDb.CreateAsync();
        var repo = new EfWorkCertificateRepository(db.Scope);

        WorkCertificate saved = await db.Unit.ExecuteAsync(ct =>
            repo.IssueAsync(Certificate(1, 1, WorkCertificateLanguage.Arabic, "سلمى"), ct));
        await repo.RemoveAsync(Year, [saved.Id], CancellationToken.None);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            db.Unit.ExecuteAsync(ct => repo.IssueAsync(Certificate(1, 1, WorkCertificateLanguage.Arabic, "سلمى"), ct)));

        Assert.Contains("جديد", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TwoConcurrentConnectionsIssuingSameNumberAcrossLanguagesSerializeCleanly()
    {
        await using CertificateTestDb db1 = await CertificateTestDb.CreateAsync();
        var scope2 = new AmbientDbScope(db1.CreatePeerFactory());
        var unit2 = new EfUnitOfWork(scope2);
        var repo1 = new EfWorkCertificateRepository(db1.Scope);
        var repo2 = new EfWorkCertificateRepository(scope2);

        using var barrier = new Barrier(2);
        Task<Result> first = Task.Run(async () =>
        {
            barrier.SignalAndWait();
            try
            {
                await db1.Unit.ExecuteAsync(ct => repo1.IssueAsync(
                    Certificate(7, 1, WorkCertificateLanguage.Arabic, "الأستاذ الأول"), ct));
                return new Result(true, null);
            }
            catch (Exception ex)
            {
                return new Result(false, ex);
            }
        });
        Task<Result> second = Task.Run(async () =>
        {
            barrier.SignalAndWait();
            try
            {
                await unit2.ExecuteAsync(ct => repo2.IssueAsync(
                    Certificate(7, 2, WorkCertificateLanguage.French, "Professeur Deux"), ct));
                return new Result(true, null);
            }
            catch (Exception ex)
            {
                return new Result(false, ex);
            }
        });

        Result[] outcomes = await Task.WhenAll(first, second);
        Assert.Equal(1, outcomes.Count(r => r.Succeeded));
        Result failed = Assert.Single(outcomes, r => !r.Succeeded);
        Assert.IsType<BusinessRuleException>(failed.Error);
        Assert.Single(await repo1.ListAsync(Year, CancellationToken.None));
    }

    [Fact]
    public async Task RemoveAsyncWithEmptyIdsIsANoOp()
    {
        await using CertificateTestDb db = await CertificateTestDb.CreateAsync();
        var repo = new EfWorkCertificateRepository(db.Scope);

        await db.Unit.ExecuteAsync(ct => repo.IssueAsync(Certificate(3, 1, WorkCertificateLanguage.Arabic, "فاطمة"), ct));
        await repo.RemoveAsync(Year, [], CancellationToken.None);

        Assert.Single(await repo.ListAsync(Year, CancellationToken.None));
    }

    [Fact]
    public async Task NextNumberAsyncClampsAtMaxNumber()
    {
        await using CertificateTestDb db = await CertificateTestDb.CreateAsync();
        var repo = new EfWorkCertificateRepository(db.Scope);

        await db.Unit.ExecuteAsync(ct => repo.IssueAsync(
            Certificate(WorkCertificate.MaxNumber, 1, WorkCertificateLanguage.Arabic, "موظف"), ct));

        int next = await repo.NextNumberAsync(Year, CancellationToken.None);

        Assert.Equal(WorkCertificate.MaxNumber, next);
    }

    private sealed record Result(bool Succeeded, Exception? Error);

    private static WorkCertificate Certificate(int number, int teacherId, WorkCertificateLanguage language, string name) => new()
    {
        SchoolYear = Year,
        Number = number,
        IssueDate = IssueDate,
        TeacherId = teacherId,
        Language = language,
        EmployeeName = name,
    };

    private sealed class CertificateTestDb : IAsyncDisposable
    {
        private readonly byte[] _key;

        private CertificateTestDb(string dbPath, byte[] key, Pencil2DbContextFactory factory)
        {
            DbPath = dbPath;
            _key = key;
            Factory = factory;
            Scope = new AmbientDbScope(factory);
            Unit = new EfUnitOfWork(Scope);
        }

        public string DbPath { get; }
        public Pencil2DbContextFactory Factory { get; }
        public AmbientDbScope Scope { get; }
        public EfUnitOfWork Unit { get; }

        public Pencil2DbContextFactory CreatePeerFactory() =>
            new(DbPath, () => (byte[])_key.Clone(), true, TimeProvider.System, SystemCurrentUser.Instance);

        public static async Task<CertificateTestDb> CreateAsync()
        {
            byte[] key = RandomNumberGenerator.GetBytes(32);
            string dbPath = Path.Combine(
                Path.GetTempPath(), $"pencil2-cert-repo-{Guid.NewGuid():N}.db");
            var factory = new Pencil2DbContextFactory(
                dbPath, () => (byte[])key.Clone(), true, TimeProvider.System, SystemCurrentUser.Instance);

            await using (Pencil2DbContext db = factory.CreateDbContext())
            {
                await db.Database.MigrateAsync();
                db.Set<Teacher>().AddRange(
                    new Teacher { Id = 1, FullName = "Test teacher A", SchoolYear = Year },
                    new Teacher { Id = 2, FullName = "Test teacher B", SchoolYear = Year });
                await db.SaveChangesAsync();
            }

            return new CertificateTestDb(dbPath, key, factory);
        }

        public ValueTask DisposeAsync()
        {
            TestDb.ClearPool(DbPath);
            foreach (string suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                string file = DbPath + suffix;
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            return ValueTask.CompletedTask;
        }
    }
}
