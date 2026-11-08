using Pencil2.App.Absences;
using Pencil2.App.Common.Errors;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.App.Tests.TestDoubles;
using Pencil2.Application.Absences;
using Pencil2.Application.Auth;
using Pencil2.Application.Data;
using Pencil2.Domain.Absences;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.App.Tests.Absences;

public sealed class DailyAbsenceCorrectionUiTests
{
    private const string Year = "2025/2026";
    private const string Cycle = "C";
    private static readonly DateOnly Date = new(2026, 6, 15);

    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class Session : ICorrectionSession
    {
        public ActorContext Current { get; set; } = new(7, Cycle, new HashSet<string> { Roles.Admin });
        public CorrectionSessionStamp CorrectionStamp { get; set; } = new(1, 1, Year);
    }

    private sealed class CorrectionStore : IAbsenceCorrectionStore
    {
        public int Writes { get; private set; }
        public AbsenceCorrectionRequest? Saved { get; private set; }

        public Task<AbsenceCorrectionSnapshot?> ReadSnapshotAsync(
            long studentId, string schoolYear, string cycleCode, DateOnly date, CancellationToken ct = default) =>
            Task.FromResult<AbsenceCorrectionSnapshot?>(new AbsenceCorrectionSnapshot(
                studentId, "S1", "تلميذ تجريبي", "S1", schoolYear, cycleCode, date,
                null, [], [], "snapshot-hash"));

        public Task CorrectAsync(AbsenceCorrectionRequest request, CancellationToken ct = default)
        {
            Assert.NotNull(ConfirmedCorrection.Current);
            Assert.True(ConfirmedCorrection.Current.Matches(AbsenceCorrection.For(request)));
            Writes++;
            Saved = request;
            return Task.CompletedTask;
        }
    }

    private sealed class Messages : IMessageService
    {
        public ConfirmResult Answer { get; set; } = new(true, "سبب موثق", false);
        public Action? DuringDialog { get; set; }
        public ConfirmRequest? Request { get; private set; }
        public Task<ConfirmResult> ConfirmAsync(ConfirmRequest request, CancellationToken ct = default)
        {
            Request = request;
            DuringDialog?.Invoke();
            return Task.FromResult(Answer);
        }
        public void Toast(string message, MessageSeverity severity = MessageSeverity.Info) { }
        public ILoadingHandle Loading(string message) => throw new NotSupportedException();
        public Task<int> ActionAsync(ActionRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public void ReportValidation(IEnumerable<FieldValidation> issues) { }
        public event EventHandler<(string Message, MessageSeverity Severity)>? ToastRaised { add { } remove { } }
        public event EventHandler<IReadOnlyList<FieldValidation>>? ValidationReported { add { } remove { } }
    }

    private sealed class Harness : IDisposable
    {
        public Harness()
        {
            Session = new Session();
            Store = new CorrectionStore();
            Messages = new Messages();
            Clock clock = new();
            var actor = new ActorContext(7, Cycle, new HashSet<string> { Roles.Admin });
            var guard = new AcademicWriteGuard(Session, Pencil2.Application.Calendar.PermissiveSchoolYearCalendarSnapshot.Instance, clock);
            var service = new AbsenceService(new EmptyRepository(), new StudentResolver(), new Unit(), Session,
                clock, new ConfiguredHolidayProvider(), guard, Store);
            Vm = new DailyAbsencesViewModel(service, new RecordingErrorSink(), cycleCode: Cycle,
                timeProvider: clock, guard: guard, messages: Messages, correctionSession: Session,
                corrections: new CorrectionExecution(Session, clock));
            Vm.SchoolYear = Year;
            Vm.Date = Date;
            Vm.SelectedSection = "S1";
            Vm.RefreshCommand.ExecutionTask?.GetAwaiter().GetResult();
            DailyAbsenceStudentRow row = new() { StudentId = 1, StudentCode = "S1", FullName = "تلميذ تجريبي" };
            Vm.Students.Add(row);
            Vm.SelectedCorrectionStudent = row;
        }

        public Session Session { get; }
        public CorrectionStore Store { get; }
        public Messages Messages { get; }
        public DailyAbsencesViewModel Vm { get; }
        public async Task OpenAsync()
        {
            await Vm.BeginAbsenceCorrectionCommand.ExecuteAsync(null);
            Assert.NotNull(Vm.CorrectionEditor);
        }
        public void Dispose() => Vm.Dispose();
    }

    [Fact]
    public async Task SelectedHistoricalStudentCanConfirmAnExactMissedDayWithMonthlyWarning()
    {
        using Harness harness = new();
        await harness.OpenAsync();
        harness.Vm.CorrectionEditor!.IsFullDay = true;
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);

        AbsenceCorrectionRequest saved = Assert.IsType<AbsenceCorrectionRequest>(harness.Store.Saved);
        Assert.Equal(1, harness.Store.Writes);
        Assert.Equal(new AbsenceDayCorrectionProposal(true, string.Empty, 0, AbsenceType.Unjustified, null), saved.ProposedDay);
        Assert.Equal("سبب موثق", saved.Reason);
        Assert.True(harness.Messages.Request!.RequireInput);
        Assert.Contains("يوم كامل", harness.Messages.Request.Detail, StringComparison.Ordinal);
        Assert.Contains("1 يوم/0 ساعة", harness.Messages.Request.Detail, StringComparison.Ordinal);
        Assert.Null(harness.Vm.CorrectionEditor);
    }

    [Theory]
    [InlineData(false, "سبب موثق", false)]
    [InlineData(true, " ", false)]
    [InlineData(true, "سبب موثق", true)]
    public async Task CancelBlankReasonOrChangedSessionDoesNotWrite(bool confirmed, string reason, bool changeContext)
    {
        using Harness harness = new();
        harness.Messages.Answer = new(confirmed, reason, !confirmed);
        if (changeContext)
        {
            harness.Messages.DuringDialog = () => harness.Session.CorrectionStamp = new(1, 2, Year);
        }
        await harness.OpenAsync();
        harness.Vm.CorrectionEditor!.IsFullDay = true;
        await harness.Vm.ConfirmAbsenceCorrectionCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Store.Writes);
        if (!confirmed || changeContext)
        {
            Assert.Null(harness.Vm.CorrectionEditor);
        }
        else
        {
            Assert.NotNull(harness.Vm.CorrectionEditor);
            Assert.Contains("سبب التصحيح مطلوب", harness.Vm.StatusMessage, StringComparison.Ordinal);
        }
    }

    private sealed class Unit : IUnitOfWork
    {
        public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) => work(ct);
        public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) => work(ct);
    }

    private sealed class StudentResolver : IAbsenceStudentResolver
    {
        public Task<AbsenceStudentOwner?> ResolveAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(1, studentCode, cycleCode, false));
        public Task<IReadOnlyList<AbsenceStudentOwner?>> ResolveManyAsync(IReadOnlyList<(string StudentCode, string SchoolYear)> keys,
            string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceStudentOwner?>>(
                keys.Select(key => (AbsenceStudentOwner?)new AbsenceStudentOwner(1, key.StudentCode, cycleCode, false)).ToArray());
        public Task<AbsenceStudentOwner?> FindByIdAsync(long id, string schoolYear, string cycleCode, CancellationToken ct = default) =>
            Task.FromResult<AbsenceStudentOwner?>(new AbsenceStudentOwner(id, "S1", cycleCode, false));
    }

    private sealed class EmptyRepository : IAbsenceRepository
    {
        public Task<IReadOnlyList<AbsenceDto>> ListByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentIdAsync(long studentId, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetByStudentCodeAsync(string studentCode, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<IReadOnlyList<AbsenceDto>> GetBySectionAsync(string section, string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AbsenceDto>>([]);
        public Task<int> UpsertAsync(Absence row, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByIdAsync(long id, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(0);
        public Task<AbsenceStatsDto> GetStatsAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult(new AbsenceStatsDto(0, [], [], []));
        public Task<IReadOnlyList<StudentAbsenceSummaryDto>> GetSummaryByStudentAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StudentAbsenceSummaryDto>>([]);
        public Task<IReadOnlyList<(string StudentCode, string Month, string AbsenceType)>> DistinctKeysByYearAsync(string schoolYear, string cycleCode, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<(string, string, string)>>([]);
    }
}
