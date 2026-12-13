// Task 17: GradeService binds the cycle and actor from IActorProvider; a caller
// can no longer read or write another cycle by supplying it explicitly.
using Pencil2.Application.Auth;
using Pencil2.Application.Grades;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Grading;
using Xunit;

namespace Pencil2.Application.Tests.Grades;

public sealed class GradeServiceTests
{
    private sealed class AcademicYearClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
    // Directeur stands in for the former teacher writer: it holds GradesWrite.
    private static readonly ActorContext Writer =
        new(7, CycleCodes.Collegial, new HashSet<string> { Roles.Directeur });

    [Fact]
    public async Task ListOverwritesAForeignCycleFilter()
    {
        var store = new RecordingGradeStore();
        var service = new GradeService(store, new StubActorProvider(Writer), clock: new AcademicYearClock());
        var filter = new GradeFilter
        {
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Qualifiant,
        };

        await service.ListAsync(filter);

        Assert.Same(filter, store.LastFilter);
        Assert.Equal(CycleCodes.Collegial, store.LastFilter!.CycleCode);
    }

    [Fact]
    public async Task ListByStudentUsesTheActorCycle()
    {
        var store = new RecordingGradeStore();
        var service = new GradeService(store, new StubActorProvider(Writer), clock: new AcademicYearClock());

        await service.ListByStudentAsync("S1", "2025/2026");

        Assert.Equal(CycleCodes.Collegial, store.LastStudentCycle);
    }

    [Fact]
    public async Task SaveStampsTheActorIdAndCycle()
    {
        var store = new RecordingGradeStore();
        var service = new GradeService(store, new StubActorProvider(Writer), clock: new AcademicYearClock());
        var record = new GradeRecord
        {
            SchoolYear = "2025/2026",
            StudentCode = "S1",
            Subject = "MATH",
            Grade = 15,
        };

        await service.SaveAsync(record);

        Assert.Equal("7", store.LastActor);
        Assert.Equal(CycleCodes.Collegial, store.LastRecord!.CycleCode);
    }

    [Fact]
    public async Task SaveManyWithResultsStampsTheActorIdAndCycle()
    {
        var store = new RecordingGradeStore();
        var service = new GradeService(store, new StubActorProvider(Writer), clock: new AcademicYearClock());
        var record = new GradeRecord
        {
            SchoolYear = "2025/2026",
            StudentCode = "S1",
            Subject = "MATH",
            SubjectCode = "MATH",
            Assessment = "EXAM_1",
            Grade = 15,
            HasCellValue = true,
        };

        IReadOnlyList<GradeWriteResult> results = await service.SaveManyWithResultsAsync([record]);

        Assert.Empty(results);
        Assert.Equal("7", store.LastActor);
        Assert.Equal(CycleCodes.Collegial, store.LastRecord!.CycleCode);
    }

    [Fact]
    public async Task SaveRefusesARecordFromAnotherCycle()
    {
        var store = new RecordingGradeStore();
        var service = new GradeService(store, new StubActorProvider(Writer), clock: new AcademicYearClock());
        var record = new GradeRecord
        {
            SchoolYear = "2025/2026",
            CycleCode = CycleCodes.Qualifiant,
            StudentCode = "S1",
            Subject = "MATH",
            Grade = 15,
        };

        AuthorizationException error =
            await Assert.ThrowsAsync<AuthorizationException>(() => service.SaveAsync(record));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Null(store.LastRecord);
    }

    [Fact]
    public async Task DeleteRefusesARecordFromAnotherCycle()
    {
        var store = new RecordingGradeStore
        {
            StoredRecord = new GradeRecord
            {
                Id = 42,
                SchoolYear = "2025/2026",
                CycleCode = CycleCodes.Qualifiant,
                StudentCode = "S1",
                Subject = "MATH",
                Grade = 15,
            },
        };
        var service = new GradeService(store, new StubActorProvider(Writer), clock: new AcademicYearClock());

        AuthorizationException error =
            await Assert.ThrowsAsync<AuthorizationException>(() => service.DeleteAsync(42, "test reason"));

        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
        Assert.Null(store.LastDeletedId);
    }

    private sealed class RecordingGradeStore : IGradeStore
    {
        public GradeFilter? LastFilter { get; private set; }
        public string? LastStudentCycle { get; private set; }
        public GradeRecord? LastRecord { get; private set; }
        public string? LastActor { get; private set; }
        public GradeRecord? StoredRecord { get; set; }
        public int? LastDeletedId { get; private set; }

        public Task<GradeRecord?> FindByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(StoredRecord);

        public Task<GradePage> ListAsync(GradeFilter filter, CancellationToken ct = default)
        {
            LastFilter = filter;
            return Task.FromResult(new GradePage());
        }

        public Task<IReadOnlyList<GradeRecord>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task<IReadOnlyList<GradeRecord>> ListByStudentAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            LastStudentCycle = cycleCode;
            return Task.FromResult<IReadOnlyList<GradeRecord>>([]);
        }

        public Task<IReadOnlyList<GradeRecord>> ListZeroGradesAsync(
            GradeFilter filter, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GradeRecord>>([]);

        public Task SaveAsync(GradeRecord record, string? actor, CancellationToken ct = default)
        {
            LastRecord = record;
            LastActor = actor;
            return Task.CompletedTask;
        }

        public Task SaveManyAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            LastRecord = records.Count == 0 ? null : records[0];
            LastActor = actor;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<GradeWriteResult>> SaveManyWithResultsAsync(
            IReadOnlyList<GradeRecord> records, string? actor, CancellationToken ct = default)
        {
            LastRecord = records.Count == 0 ? null : records[0];
            LastActor = actor;
            return Task.FromResult<IReadOnlyList<GradeWriteResult>>([]);
        }

        public Task DeleteAsync(
            int id, string? actor, string? reason, CancellationToken ct = default)
        {
            LastDeletedId = id;
            return Task.CompletedTask;
        }
    }
}
