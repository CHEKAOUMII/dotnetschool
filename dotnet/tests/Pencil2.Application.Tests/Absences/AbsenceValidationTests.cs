using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Application.Tests.Auth;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Absences;

public sealed class AbsenceValidationTests
{
    [Fact]
    public void AbsenceValidationExceptionInheritsUserFacingException()
    {
        var ex = new AbsenceValidationException("error message", "SOME_CODE");
        Assert.True(ex is UserFacingException);
        Assert.Equal("error message", ex.Message);
        Assert.Equal("SOME_CODE", ex.Code);
    }

    [Fact]
    public void ValidateRowWithInvalidMonthThrowsAbsenceValidationExceptionWithInvalidMonthCode()
    {
        var absence = new Absence
        {
            StudentCode = "ST-1",
            SchoolYear = "2024-2025",
            Month = "2024-13",
            AbsenceType = AbsenceType.Unjustified,
        };

        var ex = Assert.Throws<AbsenceValidationException>(() => AbsenceService.ValidateRow(absence));
        Assert.Equal("INVALID_MONTH", ex.Code);
        Assert.Equal("month: صيغة الشهر غير صحيحة (رقم 1-12 أو YYYY-MM أو «سنوي»)", ex.Message);
    }

    [Fact]
    public async Task DailyAbsenceSaveRefusesFutureDate()
    {
        var repo = new BareAbsenceRepository();
        var students = new FakeResolver();
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        var fixedTime = new FixedTimeProvider(new DateTimeOffset(2025, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var service = new AbsenceService(repo, students, new StubUnitOfWork(), actor, fixedTime);

        DateOnly futureDate = new(2025, 10, 16);
        var dayRow = new AbsenceDay
        {
            StudentCode = "ST-1",
            AbsenceDate = futureDate,
            SchoolYear = "2025/2026",
            AbsenceType = AbsenceType.Unjustified,
        };

        var ex = await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.RecordDailySaveAsync("2025/2026", "S1", futureDate, [dayRow], []));
        Assert.Equal("FUTURE_DATE", ex.Code);
    }

    [Fact]
    public async Task DailyAbsenceSaveRefusesForeignCycleStudent()
    {
        var repo = new BareAbsenceRepository();
        var foreignResolver = new FakeResolver(new AbsenceStudentOwner(1, "FOREIGN-1", "OTHER", ForeignCycle: true));
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        var fixedTime = new FixedTimeProvider(new DateTimeOffset(2025, 10, 15, 10, 0, 0, TimeSpan.Zero));
        var service = new AbsenceService(repo, foreignResolver, new StubUnitOfWork(), actor, fixedTime);

        DateOnly validDate = new(2025, 10, 15);
        var dayRow = new AbsenceDay
        {
            StudentCode = "FOREIGN-1",
            AbsenceDate = validDate,
            SchoolYear = "2025/2026",
            AbsenceType = AbsenceType.Unjustified,
        };

        var ex = await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.RecordDailySaveAsync("2025/2026", "S1", validDate, [dayRow], []));
        Assert.Equal("CYCLE_SCOPE_MISMATCH", ex.Code);
    }

    [Fact]
    public async Task DailyAbsenceSaveRefusesSundayAndHoliday()
    {
        var repo = new BareAbsenceRepository();
        var students = new FakeResolver();
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        var fixedTime = new FixedTimeProvider(new DateTimeOffset(2025, 10, 20, 10, 0, 0, TimeSpan.Zero));
        DateOnly holiday = new(2025, 10, 14);
        var service = new AbsenceService(repo, students, new StubUnitOfWork(), actor, fixedTime, new ConfiguredHolidayProvider([holiday]));

        DateOnly sunday = new(2025, 10, 12);
        var dayRowSunday = new AbsenceDay
        {
            StudentCode = "ST-1",
            AbsenceDate = sunday,
            SchoolYear = "2025/2026",
        };
        var exSunday = await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.RecordDailySaveAsync("2025/2026", "S1", sunday, [dayRowSunday], []));
        Assert.Equal("SUNDAY", exSunday.Code);

        var dayRowHoliday = new AbsenceDay
        {
            StudentCode = "ST-1",
            AbsenceDate = holiday,
            SchoolYear = "2025/2026",
        };
        var exHoliday = await Assert.ThrowsAsync<AbsenceValidationException>(
            () => service.RecordDailySaveAsync("2025/2026", "S1", holiday, [dayRowHoliday], []));
        Assert.Equal("HOLIDAY", exHoliday.Code);
    }

    [Fact]
    public async Task DailyAbsenceSavePropagatesHolidayProviderFailureBeforeUnitOrRepositoryWrite()
    {
        var repo = new RecordingAbsenceRepository();
        var unit = new RecordingUnitOfWork();
        var students = new FakeResolver();
        var actor = new StubActorProvider(new ActorContext(1, "C", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Roles.Directeur }));
        var fixedTime = new FixedTimeProvider(new DateTimeOffset(2025, 10, 20, 10, 0, 0, TimeSpan.Zero));
        var service = new AbsenceService(repo, students, unit, actor, fixedTime, new ThrowingHolidayProvider());

        DateOnly validDate = new(2025, 10, 15);
        var dayRow = new AbsenceDay
        {
            StudentCode = "ST-1",
            AbsenceDate = validDate,
            SchoolYear = "2025/2026",
            AbsenceType = AbsenceType.Unjustified,
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.RecordDailySaveAsync("2025/2026", "S1", validDate, [dayRow], []));

        Assert.Equal("holiday store unavailable", ex.Message);
        Assert.Equal(0, unit.ExecuteCalls);
        Assert.Equal(0, repo.WriteCalls);
    }

    private sealed class ThrowingHolidayProvider : IHolidayProvider
    {
        public bool IsHoliday(DateOnly targetDate) => throw new InvalidOperationException("holiday store unavailable");
        public ISet<DateOnly> GetHolidays() => throw new InvalidOperationException("holiday store unavailable");
    }

    private sealed class RecordingUnitOfWork : IUnitOfWork
    {
        public int ExecuteCalls { get; private set; }

        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            ExecuteCalls++;
            return work(ct);
        }

        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
        {
            ExecuteCalls++;
            return work(ct);
        }
    }

    private sealed class RecordingAbsenceRepository : IAbsenceRepository
    {
        public int WriteCalls { get; private set; }
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) { WriteCalls++; return Task.FromResult(0); }
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) { WriteCalls++; return Task.FromResult(0); }
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) { WriteCalls++; return Task.FromResult(0); }
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>([]);
        public Task<int> SaveDailyAbsencesAsync(string schoolYear, string cycleCode, string section, DateOnly absenceDate, IReadOnlyList<AbsenceDay> dayRows, IReadOnlyList<string> deleteStudentCodes, CancellationToken ct = default)
        {
            WriteCalls++;
            return Task.FromResult(0);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FakeResolver(AbsenceStudentOwner? owner = null) : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(owner);

        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(IReadOnlyList<(string StudentCode, string SchoolYear)> keys, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(keys.Select(_ => owner).ToList());

        public Task<AbsenceStudentOwner?> FindByIdAsync(long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult(owner);
    }

    private sealed class StubUnitOfWork : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class BareAbsenceRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>>([]);
    }
}
