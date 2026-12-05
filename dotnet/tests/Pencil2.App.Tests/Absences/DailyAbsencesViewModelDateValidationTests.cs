using Pencil2.App.Absences;
using Pencil2.App.Common.Session;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Xunit;

namespace Pencil2.App.Tests.Absences;

public sealed class DailyAbsencesViewModelDateValidationTests
{
    private const string Year = "2025/2026";
    private const string NewYear = "2026/2027";
    private const string Cycle = "C";

    private sealed class FixtureClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2025, 12, 1, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class StubActorProvider : IActorProvider
    {
        public ActorContext Current { get; } =
            new(1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Admin });
    }

    private sealed class CallbackHolidayProvider(Func<DateOnly, bool> callback) : IHolidayProvider
    {
        public bool IsHoliday(DateOnly targetDate) => callback(targetDate);
        public ISet<DateOnly> GetHolidays() => new HashSet<DateOnly>();
    }

    private sealed class DelayedYearProvider(Task<string?> activeYear) : ISchoolYearProvider
    {
        public event Action<string>? ActiveYearChanged;

        public Task<string?> GetActiveAsync(CancellationToken ct = default) => activeYear.WaitAsync(ct);
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([Year]);
        public Task SetActiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ActiveYearChanged?.Invoke(schoolYear);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ActivationWaitsForLazyBackgroundValidationWithoutCallingTheProviderEarly()
    {
        var year = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validationStarted = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseValidation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int callerThread = Environment.CurrentManagedThreadId;
        int calls = 0;
        CallbackHolidayProvider holidays = new(_ =>
        {
            Interlocked.Increment(ref calls);
            validationStarted.TrySetResult(Environment.CurrentManagedThreadId);
            releaseValidation.Task.GetAwaiter().GetResult();
            return false;
        });
        using DailyAbsencesViewModel vm = CreateViewModel(holidays, years: new DelayedYearProvider(year.Task));

        Task activation = vm.ActivateAsync();

        Assert.Equal(0, Volatile.Read(ref calls));
        year.SetResult(Year);
        int validationThread = await validationStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotEqual(callerThread, validationThread);
        Assert.True(vm.IsDateValidationPending);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsDateValid);
        Assert.False(vm.CanLoadRoster);
        Assert.False(vm.CanSave);
        Assert.False(activation.IsCompleted);

        releaseValidation.SetResult(true);
        await activation.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
        Assert.False(vm.IsDateValidationPending);
    }

    [Fact]
    public async Task ChangingDateCancelsAndIgnoresAStaleHolidayResult()
    {
        DateOnly staleDate = new(2025, 10, 6);
        DateOnly latestDate = new(2025, 10, 7);
        var staleStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStale = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CallbackHolidayProvider holidays = new(date =>
        {
            if (date != staleDate)
            {
                return false;
            }

            staleStarted.TrySetResult(true);
            releaseStale.Task.GetAwaiter().GetResult();
            return true;
        });
        using DailyAbsencesViewModel vm = CreateViewModel(holidays);
        vm.SchoolYear = Year;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));

        vm.Date = staleDate;
        Task staleValidation = vm.ValidateDateAsync();
        await staleStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.Date = latestDate;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);

        releaseStale.SetResult(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => staleValidation.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(latestDate, vm.Date);
        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
        Assert.False(vm.IsDateValidationPending);
    }

    [Fact]
    public async Task ChangingSchoolYearIgnoresTheEarlierValidationResult()
    {
        var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        CallbackHolidayProvider holidays = new(_ =>
        {
            if (Interlocked.Increment(ref call) != 1)
            {
                return false;
            }

            firstStarted.TrySetResult(true);
            releaseFirst.Task.GetAwaiter().GetResult();
            return true;
        });
        using DailyAbsencesViewModel vm = CreateViewModel(holidays);

        vm.SchoolYear = Year;
        Task staleValidation = vm.ValidateDateAsync();
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        vm.SchoolYear = NewYear;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));
        releaseFirst.SetResult(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => staleValidation.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.Equal(NewYear, vm.SchoolYear);
        Assert.True(vm.IsDateValid);
        Assert.Null(vm.DateValidationError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackgroundValidationPublishesAllowedDatesAndHolidaysFailClosed(bool isHoliday)
    {
        CallbackHolidayProvider holidays = new(_ => isHoliday);
        using DailyAbsencesViewModel vm = CreateViewModel(holidays);

        vm.SchoolYear = Year;
        await vm.ValidateDateAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(!isHoliday, vm.IsDateValid);
        Assert.False(vm.IsDateValidationPending);
        Assert.False(vm.IsBusy);
        if (isHoliday)
        {
            Assert.Contains("عطلة", vm.DateValidationError);
            Assert.False(vm.CanLoadRoster);
            Assert.False(vm.CanSave);
        }
        else
        {
            Assert.Null(vm.DateValidationError);
        }
    }

    private static DailyAbsencesViewModel CreateViewModel(
        IHolidayProvider holidays,
        ISchoolYearProvider? years = null)
    {
        FixtureClock clock = new();
        ActorContext actor = new(1, Cycle, new HashSet<string>(StringComparer.Ordinal) { Roles.Admin });
        AbsenceService service = new(
            UnavailablePort.Create<IAbsenceRepository>(),
            UnavailablePort.Create<IAbsenceStudentResolver>(),
            UnavailablePort.Create<IUnitOfWork>(),
            new StubActorProvider(),
            clock,
            holidays);

        return new DailyAbsencesViewModel(
            service,
            new RecordingErrorSink(),
            schoolYears: years,
            cycleCode: actor.CycleCode,
            timeProvider: clock);
    }
}
