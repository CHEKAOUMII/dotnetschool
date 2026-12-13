using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Grades;
using Pencil2.Application.ImportCenter;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class GradeServiceClosedYearTests
{
    private const string ActiveYear = "2026/2027";
    private const string ClosedYear = "2025/2026";
    private const string ActorCycle = CycleCodes.Collegial;

    private static readonly ActorContext Principal =
        new(10, ActorCycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Directeur });

    private sealed class ClosedCalendarSnapshot : ISchoolYearCalendarSnapshot
    {
        public bool IsClosed(string schoolYear) =>
            string.Equals(schoolYear, ClosedYear, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakeGradeStore : IGradeStore
    {
        public List<GradeRecord> Saved { get; } = [];
        public int DeleteCalls { get; private set; }
        public GradeRecord? ExistingRecord { get; set; }

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult(new GradePage());

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(ExistingRecord);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default)
        {
            Saved.Add(record);
            return Task.CompletedTask;
        }

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            Saved.AddRange(records);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            Saved.AddRange(records);
            return Task.FromResult<IReadOnlyList<GradeWriteResult>>([]);
        }

        public Task DeleteAsync(int id, string? actor, string? reason, CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.CompletedTask;
        }
    }

    private static (GradeService Service, FakeGradeStore Store) CreateService()
    {
        var store = new FakeGradeStore();
        var actor = new StubActorProvider(Principal);
        var guard = new AcademicWriteGuard(actor, new ClosedCalendarSnapshot());
        var service = new GradeService(store, actor, guard);
        return (service, store);
    }

    [Fact]
    public async Task SaveAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, store) = CreateService();

        var closedRecord = new GradeRecord
        {
            SchoolYear = ClosedYear,
            StudentCode = "S1",
            Subject = "MATH",
            Grade = 15,
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveAsync(closedRecord));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(store.Saved);

        var activeRecord = new GradeRecord
        {
            SchoolYear = ActiveYear,
            StudentCode = "S1",
            Subject = "MATH",
            Grade = 15,
        };

        await service.SaveAsync(activeRecord);
        Assert.Single(store.Saved);
    }

    [Fact]
    public async Task SaveManyAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, store) = CreateService();

        var closedRecords = new[]
        {
            new GradeRecord
            {
                SchoolYear = ClosedYear,
                StudentCode = "S1",
                Subject = "MATH",
                Grade = 15,
            },
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveManyAsync(closedRecords));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Empty(store.Saved);

        var activeRecords = new[]
        {
            new GradeRecord
            {
                SchoolYear = ActiveYear,
                StudentCode = "S1",
                Subject = "MATH",
                Grade = 15,
            },
        };

        await service.SaveManyAsync(activeRecords);
        Assert.Single(store.Saved);
    }

    [Fact]
    public async Task SaveManyWithResultsAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, store) = CreateService();

        var closedRecords = new[]
        {
            new GradeRecord
            {
                SchoolYear = ClosedYear,
                StudentCode = "S1",
                Subject = "MATH",
                Grade = 15,
            },
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SaveManyWithResultsAsync(closedRecords));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);

        var activeRecords = new[]
        {
            new GradeRecord
            {
                SchoolYear = ActiveYear,
                StudentCode = "S1",
                Subject = "MATH",
                Grade = 15,
            },
        };

        await service.SaveManyWithResultsAsync(activeRecords);
        Assert.Single(store.Saved);
    }

    [Fact]
    public async Task DeleteAsyncRefusesClosedYearAndAcceptsActiveYear()
    {
        var (service, store) = CreateService();

        store.ExistingRecord = new GradeRecord
        {
            Id = 42,
            SchoolYear = ClosedYear,
            StudentCode = "S1",
            Subject = "MATH",
        };

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.DeleteAsync(42, "Correction"));
        Assert.Equal(AcademicWriteGuardErrorCodes.YearClosed, ex.Code);
        Assert.Equal(0, store.DeleteCalls);

        store.ExistingRecord = new GradeRecord
        {
            Id = 43,
            SchoolYear = ActiveYear,
            StudentCode = "S1",
            Subject = "MATH",
        };

        await service.DeleteAsync(43, "Correction");
        Assert.Equal(1, store.DeleteCalls);
    }
}
