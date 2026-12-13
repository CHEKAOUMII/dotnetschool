using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

/// <summary>
/// Task 11 + ADR 0004: absence/correspondence writes are forbidden for an actor
/// without the capability and actor-scoped. Every stored role now holds
/// AbsencesWrite (and AbsenceLettersWrite), so the forbidden actor is the
/// retired <c>viewer</c> slug, which receives nothing.
/// </summary>
public sealed class AbsenceServiceAuthorizationTests
{
    private const string Year = "2025/2026";
    private const string ActorCycle = "Q";

    private static readonly TimeProvider Clock = new FixedClock();

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 10, 7, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static readonly ActorContext Admin =
        new(1, ActorCycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });
    private static readonly ActorContext Viewer =
        new(2, ActorCycle, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "viewer" });
    private static readonly ActorContext NoCycle =
        new(3, "", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur });

    private static Absence Row() => new()
    {
        StudentCode = "ST-1",
        AbsenceDate = new DateOnly(2025, 10, 7),
        Month = "2025-10",
        AbsenceType = AbsenceType.Unjustified,
        Hours = 2,
        SchoolYear = Year,
    };

    [Fact]
    public async Task ViewerCannotWriteAbsences()
    {
        RecordingAbsenceRepository repo = new();
        AbsenceService service = CreateService(Viewer, repo);

        await AssertForbidden(() => service.SaveOneAsync(Row()));
        await AssertForbidden(() => service.SaveBulkAsync([Row()]));
        await AssertForbidden(() => service.ReplaceByYearAsync(Year, [Row()], confirm: true));
        await AssertForbidden(() => service.DeleteByIdAsync(1));
        await AssertForbidden(() => service.DeleteByYearAsync(Year));

        Assert.Empty(repo.Upserts);
        Assert.Equal(0, repo.DeleteCalls);
    }

    [Fact]
    public async Task ViewerCannotPerformMonthlyOrDailyAbsenceWrites()
    {
        RecordingAbsenceRepository repo = new();
        AbsenceService service = CreateService(Viewer, repo);

        DateOnly date = new(2025, 10, 7);
        AbsenceDay dayRow = new()
        {
            StudentCode = "ST-1",
            AbsenceDate = date,
            SchoolYear = Year,
            AbsenceType = AbsenceType.Unjustified,
        };
        ClassSessionStatus status = new()
        {
            Section = "S1",
            SessionDate = date,
            Slot = "8-9",
            Status = "not_held",
            SchoolYear = Year,
        };

        await AssertForbidden(() => service.ImportMonthlyAsync(Year, [new MonthlyAbsenceWrite("ST-1", "2025-10", AbsenceType.Unjustified, 0, 2)]));
        await AssertForbidden(() => service.RecordDailySaveAsync(Year, "S1", date, [dayRow], [], [status]));
        await AssertForbidden(() => service.SaveDailyAbsencesAsync(Year, "S1", date, [dayRow], []));
        await AssertForbidden(() => service.SaveSessionStatusesAsync(Year, "S1", date, [status]));
    }

    [Fact]
    public async Task ViewerCannotWriteCorrespondence()
    {
        RecordingCorrespondenceRepository repo = new();
        CorrespondenceService service = CreateCorrespondenceService(Viewer, repo);

        await AssertForbidden(() => service.SaveAsync(new CorrespondenceLetter
        {
            StudentCode = "ST-1",
            LetterType = "convocation",
            SchoolYear = Year,
        }));
        await AssertForbidden(() => service.MarkPrintedAsync(1, Year));

        Assert.Empty(repo.Inserted);
        Assert.Equal(0, repo.MarkPrintedCalls);
    }

    [Fact]
    public async Task MissingCycleFailsWritesWithCycleRequired()
    {
        AbsenceService service = CreateService(NoCycle, new RecordingAbsenceRepository());
        CorrespondenceService correspondence =
            CreateCorrespondenceService(NoCycle, new RecordingCorrespondenceRepository());

        AuthorizationException absenceError = await Assert.ThrowsAsync<AuthorizationException>(
            () => service.SaveOneAsync(Row()));
        AuthorizationException correspondenceError = await Assert.ThrowsAsync<AuthorizationException>(
            () => correspondence.MarkPrintedAsync(1, Year));

        Assert.Equal(AuthorizationErrorCodes.CycleRequired, absenceError.Code);
        Assert.Equal(AuthorizationErrorCodes.CycleRequired, correspondenceError.Code);
    }

    [Fact]
    public async Task ReadsAndWritesUseTheActorCycleNotPayloadOrYear()
    {
        RecordingAbsenceRepository repo = new();
        StubResolver resolver = new()
        {
            Owner = new AbsenceStudentOwner(10, "ST-1", ActorCycle, ForeignCycle: false),
        };
        AbsenceService service = new(
            repo, resolver, new StubUnitOfWork(),
            new StubActorProvider(Admin), timeProvider: Clock);
        Absence row = Row();
        row.CycleCode = "C";
        row.StudentId = 999;

        await service.ListByYearAsync(Year);
        await service.SaveOneAsync(row);

        Assert.Equal((Year, ActorCycle), Assert.Single(repo.ListCalls));
        Absence saved = Assert.Single(repo.Upserts);
        Assert.Equal(ActorCycle, saved.CycleCode);
        Assert.Equal(10, saved.StudentId);
        Assert.Equal(ActorCycle, Assert.Single(resolver.ResolveCycles));
    }

    [Fact]
    public async Task SaveBulkStampsTheResolvedOwnerCycleOntoEveryRow()
    {
        RecordingAbsenceRepository repo = new();
        StubResolver resolver = new()
        {
            Owner = new AbsenceStudentOwner(11, "ST-1", ActorCycle, ForeignCycle: false),
        };
        AbsenceService service = new(
            repo, resolver, new StubUnitOfWork(),
            new StubActorProvider(Admin), timeProvider: Clock);
        Absence row = Row();
        row.CycleCode = "C";

        BulkAbsenceResultDto result = await service.SaveBulkAsync([row]);

        Assert.True(result.Success);
        Assert.Equal(1, result.Count);
        Assert.Equal(ActorCycle, Assert.Single(repo.Upserts).CycleCode);
        Assert.Equal(ActorCycle, Assert.Single(resolver.ResolveCycles));
    }

    [Fact]
    public async Task CorrespondenceIdFallbackResolvesTheActorCycle()
    {
        RecordingCorrespondenceRepository repo = new();
        StubResolver resolver = new()
        {
            Owner = new AbsenceStudentOwner(12, "ST-1", ActorCycle, ForeignCycle: false),
        };
        CorrespondenceService service = new(
            repo, resolver, new StubUnitOfWork(), new StubActorProvider(Admin),
            guard: new AcademicWriteGuard(new StubActorProvider(Admin), PermissiveSchoolYearCalendarSnapshot.Instance, Clock));

        long id = await service.SaveAsync(new CorrespondenceLetter
        {
            StudentId = 12,
            LetterType = "convocation",
            SchoolYear = Year,
        });

        Assert.True(id > 0);
        Assert.Equal(ActorCycle, Assert.Single(resolver.FindByIdCycles));
        Assert.Equal(Year, Assert.Single(resolver.FindByIdYears));
        Assert.Equal(12L, resolver.FindByIdId);
        Assert.Empty(resolver.ResolveCycles);
        Assert.Equal(ActorCycle, Assert.Single(repo.Inserted).CycleCode);
        Assert.Equal("ST-1", repo.Inserted[0].StudentCode);
    }

    private static AbsenceService CreateService(
        ActorContext actor, IAbsenceRepository repo) =>
        new(repo, new StubResolver
        {
            Owner = new AbsenceStudentOwner(1, "ST-1", actor.CycleCode, ForeignCycle: false),
        }, new StubUnitOfWork(), new StubActorProvider(actor), timeProvider: Clock);

    private static CorrespondenceService CreateCorrespondenceService(
        ActorContext actor, ICorrespondenceRepository repo) =>
        new(repo, new StubResolver
        {
            Owner = new AbsenceStudentOwner(1, "ST-1", actor.CycleCode, ForeignCycle: false),
        }, new StubUnitOfWork(), new StubActorProvider(actor),
        guard: new AcademicWriteGuard(new StubActorProvider(actor), PermissiveSchoolYearCalendarSnapshot.Instance, Clock));

    private static async Task AssertForbidden(Func<Task> action)
    {
        AuthorizationException error = await Assert.ThrowsAsync<AuthorizationException>(action);
        Assert.Equal(AuthorizationErrorCodes.Forbidden, error.Code);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
            work(ct);

        public Task<T> ExecuteAsync<T>(
            Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StubResolver : IAbsenceStudentResolver
    {
        public AbsenceStudentOwner? Owner { get; set; }

        public List<string> ResolveCycles { get; } = [];

        public List<string> FindByIdCycles { get; } = [];

        public List<string> FindByIdYears { get; } = [];

        public long? FindByIdId { get; private set; }

        public Task<AbsenceStudentOwner?> ResolveAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ResolveCycles.Add(cycleCode);
            return Task.FromResult(Owner);
        }

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(
            IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode,
            CancellationToken ct = default)
        {
            ResolveCycles.Add(cycleCode);
            return Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                keys.Select(_ => Owner).ToList());
        }

        public Task<AbsenceStudentOwner?> FindByIdAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            FindByIdId = id;
            FindByIdYears.Add(schoolYear);
            FindByIdCycles.Add(cycleCode);
            return Task.FromResult(Owner);
        }
    }

    private sealed class RecordingAbsenceRepository : IAbsenceRepository
    {
        public List<(string Year, string Cycle)> ListCalls { get; } = [];

        public List<Absence> Upserts { get; } = [];

        public int DeleteCalls { get; private set; }

        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            ListCalls.Add((schoolYear, cycleCode));
            return Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        }

        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(
            long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(
            string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(
            string section, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default)
        {
            Upserts.Add(row);
            return Task.FromResult(1);
        }

        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.FromResult(1);
        }

        public Task<int> DeleteByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            DeleteCalls++;
            return Task.FromResult(1);
        }

        public Task<AbsenceStatsDto> GetStatsAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>
            DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>([]);
    }

    private sealed class RecordingCorrespondenceRepository : ICorrespondenceRepository
    {
        public List<CorrespondenceLetter> Inserted { get; } = [];

        public int MarkPrintedCalls { get; private set; }

        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByYearAsync(
            string schoolYear, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CorrespondenceLetterDto>> ListByStudentAsync(
            long studentId, string cycleCode, CancellationToken ct = default) =>
            throw new NotImplementedException();
        public Task<IReadOnlyList<CorrespondenceRecordYear>> ListRecordYearsByIdsAsync(
            IReadOnlyCollection<long> letterIds, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CorrespondenceRecordYear>>(
                letterIds.Select(id => new CorrespondenceRecordYear(id, Year)).ToList());

        public Task<long> InsertAsync(
            CorrespondenceLetter letter, CancellationToken ct = default)
        {
            Inserted.Add(letter);
            return Task.FromResult(100L);
        }

        public Task MarkPrintedAsync(
            long id, string schoolYear, string cycleCode, CancellationToken ct = default)
        {
            MarkPrintedCalls++;
            return Task.CompletedTask;
        }
    }
}
