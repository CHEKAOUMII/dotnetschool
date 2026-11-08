using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Common;
using Pencil2.Domain.Grading;
using Pencil2.Domain.Students;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Pencil2.App.Tests;

public sealed class AppSessionTests
{
    private sealed class FakeSchoolIdentityStore : ISchoolIdentityStore
    {
        public SchoolIdentity Current { get; set; } = SchoolIdentity.Defaults;
        public int SaveCalls { get; private set; }
        public bool ThrowOnGet { get; set; }
        public Func<CancellationToken, Task<SchoolIdentity>>? ReadOverride { get; set; }
        public Func<SchoolIdentity, CancellationToken, Task>? SaveOverride { get; set; }

        public Task<SchoolIdentity> GetAsync(CancellationToken ct = default)
        {
            if (ThrowOnGet)
            {
                throw new InvalidOperationException("Store read failure");
            }

            if (ReadOverride is not null)
            {
                return ReadOverride(ct);
            }

            return Task.FromResult(Current);
        }


        public Task SaveAsync(SchoolIdentity identity, CancellationToken ct = default)
        {
            if (SaveOverride is not null)
            {
                return SaveOverride(identity, ct);
            }

            Current = identity;
            SaveCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStudentRepository : IStudentRepository
    {
        public IReadOnlyList<string> SchoolYears { get; set; } = [];

        public Task<IReadOnlyList<string>> ListSchoolYearsAsync(CancellationToken ct = default) =>
            Task.FromResult(SchoolYears);

        public Task<(IReadOnlyList<Student> Rows, int Total)> ListPagedAsync(string schoolYear, string cycleCode, int pageSize, int offset, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> GetActiveCodesAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByCodeAsync(string code, string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Student?> GetByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Student>> SearchAsync(string schoolYear, string cycleCode, string name, string className, string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<long> InsertAsync(Student student, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<BulkUpsertResult> UpsertBulkAsync(IReadOnlyList<StudentBulkUpsert> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateFieldsAsync(long id, string cycleCode, IReadOnlyDictionary<string, object?> fields, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> SoftDeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<StudentsByStatusResult> GetByStatusAsync(string schoolYear, string cycleCode, string status, string section, string searchTerm, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusBulkAsync(IReadOnlyList<(long StudentId, string Status)> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<CodeIndexEntry>> ListCodeIndexAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<string, string>> ListCodeCyclesAsync(string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentMovementRow>> ListMovementsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<MovementStats> GetMovementStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> ExistsInAnyCycleAsync(string studentCode, string schoolYear, CancellationToken ct = default) => throw new NotImplementedException();
        public Task InsertMovementAsync(StudentMovement movement, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateSectionAsync(long id, string cycleCode, string section, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> UpdateStatusAsync(long id, string cycleCode, StudentStatus status, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<StudentFileRow>> ListFilesByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task SetDocumentStatusAsync(string studentCode, string schoolYear, string cycleCode, string docKey, bool isPresent, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<FilesBulkResult> UpsertFilesBulkAsync(IReadOnlyList<FileUpsertItem> items, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountTotalAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Gender, int Count)>> CountByGenderAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string? Section, int Count)>> CountBySectionAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<(string Section, string? Level)>> ListSectionLevelsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeSchoolCalendar : ISchoolCalendar
    {
        public ISchoolYearCalendarSnapshot Snapshot { get; set; } = new SchoolYearCalendarSnapshot([]);
        public int RefreshCalls { get; private set; }

        public Task RefreshAsync(CancellationToken ct = default)
        {
            RefreshCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class SettableTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public SettableTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = new();
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    [Fact]
    public async Task BlankIdentityYearComputesAndPersistsCurrentAcademicYear()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "" }
        };

        // Date in October 2026 -> 2026/2027
        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store, null, clock);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal("2026/2027", appSession.ActiveSchoolYear);
        Assert.Equal("2026/2027", store.Current.SchoolYear);
        Assert.Equal(1, store.SaveCalls);
    }

    [Fact]
    public async Task DateBeforeSeptemberComputesPriorAcademicYear()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "" }
        };

        // Date in March 2026 -> 2025/2026
        SettableTimeProvider clock = new(new DateTimeOffset(2026, 3, 15, 12, 0, 0, TimeSpan.Zero));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store, null, clock);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal("2025/2026", appSession.ActiveSchoolYear);
        Assert.Equal("2025/2026", store.Current.SchoolYear);
        Assert.Equal(1, store.SaveCalls);
    }

    [Fact]
    public async Task ValidExistingIdentityYearIsPreservedWithoutSaving()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2023/2024" }
        };

        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store, null, clock);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal("2023/2024", appSession.ActiveSchoolYear);
        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public async Task InvalidIdentityYearIsReplacedAndSaved()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "invalid-year" }
        };

        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store, null, clock);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal("2026/2027", appSession.ActiveSchoolYear);
        Assert.Equal("2026/2027", store.Current.SchoolYear);
        Assert.Equal(1, store.SaveCalls);
    }

    [Fact]
    public async Task SetActiveSchoolYearValidatesAndPersists()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2025/2026" }
        };

        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store);
        ISchoolYearProvider provider = appSession;

        await provider.SetActiveAsync("2024/2025");

        Assert.Equal("2024/2025", appSession.ActiveSchoolYear);
        Assert.Equal("2024/2025", await provider.GetActiveAsync());
        Assert.Equal("2024/2025", store.Current.SchoolYear);

        // Invalid format rejected
        await Assert.ThrowsAsync<StudentValidationException>(() => provider.SetActiveAsync("invalid"));
        await Assert.ThrowsAsync<StudentValidationException>(() => provider.SetActiveAsync("2024-2025"));
        await Assert.ThrowsAsync<StudentValidationException>(() => provider.SetActiveAsync(""));
    }

    [Fact]
    public async Task NonAdminSetActiveSchoolYearChangesSessionYearWithoutPersistingToStore()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(2, "teacher", "teacher@school.test", "teacher"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2025/2026" }
        };

        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store);
        ISchoolYearProvider provider = appSession;

        await provider.SetActiveAsync("2024/2025");

        Assert.Equal("2024/2025", appSession.ActiveSchoolYear);
        Assert.Equal(0, store.SaveCalls);
        Assert.Equal("2025/2026", store.Current.SchoolYear);
    }

    [Fact]
    public async Task InFlightStoreReadCannotOverwriteSessionYearSwitch()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(2, "teacher", "teacher@school.test", "teacher"));
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2025/2026" }
        };
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store);
        ISchoolYearProvider provider = appSession;
        await appSession.InitializeAfterLoginAsync();

        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<SchoolIdentity> read = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.ReadOverride = _ =>
        {
            started.TrySetResult();
            return read.Task;
        };
        Task<string?> pending = provider.GetActiveAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await provider.SetActiveAsync("2024/2025");
        read.SetResult(store.Current with { SchoolYear = "2023/2024" });

        Assert.Equal("2024/2025", await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("2024/2025", appSession.ActiveSchoolYear);
    }

    [Fact]
    public async Task ReadStartedDuringAdminSaveCannotRevertCompletedSwitch()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));
        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2025/2026" }
        };
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store);
        ISchoolYearProvider provider = appSession;
        await appSession.InitializeAfterLoginAsync();

        TaskCompletionSource saveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finishSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SchoolIdentity previousIdentity = store.Current;
        store.SaveOverride = async (identity, _) =>
        {
            saveStarted.TrySetResult();
            await finishSave.Task;
            store.Current = identity;
        };
        Task switching = provider.SetActiveAsync("2024/2025");
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        TaskCompletionSource readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<SchoolIdentity> finishRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.ReadOverride = _ =>
        {
            readStarted.TrySetResult();
            return finishRead.Task;
        };
        Task<string?> pending = provider.GetActiveAsync();
        await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        finishSave.SetResult();
        await switching.WaitAsync(TimeSpan.FromSeconds(10));
        finishRead.SetResult(previousIdentity);

        Assert.Equal("2024/2025", await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("2024/2025", appSession.ActiveSchoolYear);
    }

    [Fact]
    public async Task SetActiveSchoolYearFiresActiveYearChangedEvent()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]));
        ISchoolYearProvider provider = appSession;

        string? receivedYear = null;
        provider.ActiveYearChanged += year => receivedYear = year;

        await provider.SetActiveAsync("2027/2028");

        Assert.Equal("2027/2028", receivedYear);
    }

    [Fact]
    public async Task ActivationHandlersFinishBeforeTheSwitchCompletesAndBeforeTheEvent()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]));
        ISchoolYearProvider provider = appSession;

        var order = new List<string>();
        var gate = new TaskCompletionSource();
        appSession.AddActivationHandler(async (year, _) =>
        {
            await gate.Task;
            order.Add("handler:" + year);
        });
        provider.ActiveYearChanged += year => order.Add("event:" + year);

        Task switching = provider.SetActiveAsync("2027/2028");
        Assert.False(switching.IsCompleted);
        Assert.Empty(order);

        gate.SetResult();
        await switching;

        Assert.Equal(["handler:2027/2028", "event:2027/2028"], order);
    }

    [Fact]
    public async Task FailingActivationHandlerDoesNotBlockTheSwitch()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]));
        ISchoolYearProvider provider = appSession;

        bool secondRan = false;
        string? receivedYear = null;
        appSession.AddActivationHandler((_, _) => throw new InvalidOperationException("provisioning failed"));
        appSession.AddActivationHandler((_, _) =>
        {
            secondRan = true;
            return Task.CompletedTask;
        });
        provider.ActiveYearChanged += year => receivedYear = year;

        await provider.SetActiveAsync("2027/2028");

        Assert.True(secondRan);
        Assert.Equal("2027/2028", receivedYear);
        Assert.Equal("2027/2028", appSession.ActiveSchoolYear);
    }

    [Fact]
    public async Task GetActiveAsyncSyncsWhenIdentityStoreUpdatedExternally()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
        };

        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store);
        await appSession.InitializeAfterLoginAsync();
        Assert.Equal("2024/2025", appSession.ActiveSchoolYear);

        // Simulate external store update (e.g. settings page)
        store.Current = store.Current with { SchoolYear = "2027/2028" };

        ISchoolYearProvider provider = appSession;
        string? active = await provider.GetActiveAsync();
        Assert.Equal("2027/2028", active);
        Assert.Equal("2027/2028", appSession.ActiveSchoolYear);
    }

    [Fact]
    public async Task GetActiveSchoolYearLogsWarningWhenIdentityStoreFails()
    {
        var collectingSink = new CollectingSink();
        var prevLogger = Log.Logger;
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .WriteTo.Sink(collectingSink)
            .CreateLogger();

        try
        {
            SessionContext session = new();
            session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

            FakeSchoolIdentityStore store = new()
            {
                Current = SchoolIdentity.Defaults with { SchoolYear = "2024/2025" }
            };

            AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store);
            await appSession.InitializeAfterLoginAsync();
            Assert.Equal("2024/2025", appSession.ActiveSchoolYear);

            store.ThrowOnGet = true;

            ISchoolYearProvider provider = appSession;
            string? active = await provider.GetActiveAsync();

            Assert.Equal("2024/2025", active);
            LogEvent warningEvent = Assert.Single(collectingSink.Events, e => e.Level == LogEventLevel.Warning);
            Assert.Contains("Failed to read identity store", warningEvent.MessageTemplate.Text, StringComparison.Ordinal);
            Assert.NotNull(warningEvent.Exception);
            Assert.IsType<InvalidOperationException>(warningEvent.Exception);
        }
        finally
        {
            Log.Logger = prevLogger;
        }
    }

    [Fact]
    public async Task UserWithNoSupportedCycleHasNullActiveCycleWithoutCrash()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(2, "teacher", "teacher@school.test", "teacher"));

        // User allowed only primary cycle (which is preview, not supported)
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([CycleCodes.Primary]));

        await appSession.InitializeAfterLoginAsync();

        Assert.Null(appSession.ActiveCycle);
        Assert.Equal(string.Empty, appSession.Current.CycleCode);
        Assert.NotNull(appSession.ActiveSchoolYear);
    }

    [Fact]
    public async Task ListAsyncReturnsUnionOfActiveDbAndRelativeYearsDescending()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2022/2023" }
        };

        FakeStudentRepository repo = new()
        {
            SchoolYears = ["2020/2021", "2025/2026", "2022/2023"]
        };

        // Clock in 2026/2027: relative years ± 1 are 2025/2026, 2026/2027, 2027/2028
        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        AppSession appSession = new(session, _ => Task.FromResult<IReadOnlyList<string>>([]), () => store, () => repo, clock);

        await appSession.InitializeAfterLoginAsync();
        ISchoolYearProvider provider = appSession;

        IReadOnlyList<string> options = await provider.ListAsync();

        // Expected union: 2027/2028, 2026/2027, 2025/2026, 2022/2023, 2020/2021
        Assert.Equal(["2027/2028", "2026/2027", "2025/2026", "2022/2023", "2020/2021"], options);
    }
    [Fact]
    public async Task InitializeAfterLoginSelectsFollowingPreparingYearWhenStoredYearIsClosedInAugust()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2026/2027" }
        };

        var year2026 = SchoolYearCalendar.CreateDefault("2026/2027") with
        {
            ClosedAt = new DateTime(2027, 8, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        var year2027 = SchoolYearCalendar.CreateDefault("2027/2028");

        SettableTimeProvider clock = new(new DateTimeOffset(2027, 8, 1, 10, 0, 0, TimeSpan.Zero));
        FakeSchoolCalendar calendar = new()
        {
            Snapshot = new SchoolYearCalendarSnapshot([year2026, year2027], clock),
        };

        AppSession appSession = new(
            session,
            _ => Task.FromResult<IReadOnlyList<string>>([]),
            () => store,
            null,
            clock,
            calendar);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal("2027/2028", appSession.ActiveSchoolYear);
        Assert.Equal("2027/2028", store.Current.SchoolYear);
        Assert.Equal(1, store.SaveCalls);
    }

    [Fact]
    public async Task InitializeAfterLoginFallsBackToComputedYearWhenCalendarIsEmpty()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "" }
        };

        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        FakeSchoolCalendar calendar = new()
        {
            Snapshot = new SchoolYearCalendarSnapshot([], clock),
        };

        AppSession appSession = new(
            session,
            _ => Task.FromResult<IReadOnlyList<string>>([]),
            () => store,
            null,
            clock,
            calendar);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal("2026/2027", appSession.ActiveSchoolYear);
        Assert.Equal("2026/2027", store.Current.SchoolYear);
    }

    [Fact]
    public async Task SetActiveSchoolYearRefreshesCalendarSnapshot()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2026/2027" }
        };

        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        FakeSchoolCalendar calendar = new();

        AppSession appSession = new(
            session,
            _ => Task.FromResult<IReadOnlyList<string>>([]),
            () => store,
            null,
            clock,
            calendar);

        await appSession.SetActiveSchoolYearAsync("2027/2028");

        Assert.Equal(1, calendar.RefreshCalls);
        Assert.Equal("2027/2028", appSession.ActiveSchoolYear);
    }

    [Fact]
    public async Task InitializeAfterLoginRefreshesCalendarSnapshot()
    {
        SessionContext session = new();
        session.SignIn(new SessionUser(1, "admin", "admin@school.test", "admin"));

        FakeSchoolIdentityStore store = new()
        {
            Current = SchoolIdentity.Defaults with { SchoolYear = "2026/2027" }
        };

        SettableTimeProvider clock = new(new DateTimeOffset(2026, 10, 10, 12, 0, 0, TimeSpan.Zero));
        FakeSchoolCalendar calendar = new();

        AppSession appSession = new(
            session,
            _ => Task.FromResult<IReadOnlyList<string>>([]),
            () => store,
            null,
            clock,
            calendar);

        await appSession.InitializeAfterLoginAsync();

        Assert.Equal(1, calendar.RefreshCalls);
    }
}
