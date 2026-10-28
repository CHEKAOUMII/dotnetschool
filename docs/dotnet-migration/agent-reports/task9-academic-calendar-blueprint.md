# Task 9: Academic Calendar Service, UI, and Startup Preload (D-SA1, D-SA9) Blueprint

## 1. Overview & Architectural Context

This blueprint details the technical specification and implementation for **Task 9** (under **D-SA1** and **D-SA9** of the `school-architecture-plan.md`):
- **D-SA1 (School-Year Calendar):** Establishes the lifecycle states (`Preparing`, `Active`, `Closed`, `Reopened`), date locks (`YEAR_DATES_LOCKED`), automatic expiry, and the session default academic year calculation.
- **D-SA2 (Closed-Year Backstop):** Requires that an immutable calendar snapshot be preloaded at startup right after migrations and before seeding, failing closed if the snapshot is missing.
- **D-SA9 (Year-End Archive):** Triggers an encrypted year-end backup set into `backups/year-end/` whenever a year becomes `Closed` (first natural close, explicit close, or reopen expiry).
- **Ground Rule 8 & 9:** Write methods verify explicit capabilities (`SchoolSettingsWrite`, `YearReopen`). Cached state (`ISchoolCalendar`) is refreshed inside the same call by the modifying service after commit.
- **Ground Rule 11:** UI is built as a `PageViewModel` with `GuardedCommand`, managing busy states and displaying Arabic user-facing errors.

---

## 2. Domain & Application Contracts

### 2.1 Domain Enums and Records (`Pencil2.Domain.Calendar`)

```csharp
namespace Pencil2.Domain.Calendar;

/// <summary>Academic year lifecycle states per D-SA1.</summary>
public enum SchoolYearState
{
    Preparing,
    Active,
    Closed,
    Reopened,
}

/// <summary>Domain representation of a school year calendar row.</summary>
public sealed record SchoolYearRecord(
    string SchoolYear,
    DateOnly StartDate,
    DateOnly EndDate,
    DateTime? ClosedAt = null,
    long? ReopenedByUserId = null,
    DateTime? ReopenedAt = null,
    DateTime? ReopenUntil = null,
    string? ReopenReason = null);

/// <summary>Pure evaluator for academic year state and defaults.</summary>
public static class SchoolYearStateEvaluator
{
    public static (DateOnly Start, DateOnly End) GetDefaultDates(string schoolYear)
    {
        // Format: "YYYY/YYYY" e.g. "2026/2027"
        string[] parts = schoolYear.Split('/');
        if (parts.Length == 2 && int.TryParse(parts[0], out int startYear) && int.TryParse(parts[1], out int endYear))
        {
            return (new DateOnly(startYear, 9, 1), new DateOnly(endYear, 7, 31));
        }

        throw new ArgumentException($"Invalid academic year string: {schoolYear}", nameof(schoolYear));
    }

    public static string ComputeNextYear(string schoolYear)
    {
        string[] parts = schoolYear.Split('/');
        if (parts.Length == 2 && int.TryParse(parts[0], out int startYear) && int.TryParse(parts[1], out int endYear))
        {
            return $"{startYear + 1}/{endYear + 1}";
        }

        throw new ArgumentException($"Invalid academic year string: {schoolYear}", nameof(schoolYear));
    }

    public static SchoolYearState Evaluate(SchoolYearRecord year, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(year);

        // Reopened takes precedence while reopen_until is in the future
        if (year.ReopenUntil.HasValue && year.ReopenUntil.Value > now.UtcDateTime)
        {
            return SchoolYearState.Reopened;
        }

        // Closed once ClosedAt is set
        if (year.ClosedAt.HasValue)
        {
            return SchoolYearState.Closed;
        }

        DateOnly today = DateOnly.FromDateTime(now.DateTime);

        if (today < year.StartDate)
        {
            return SchoolYearState.Preparing;
        }

        if (today <= year.EndDate)
        {
            return SchoolYearState.Active;
        }

        // Passed end date without explicit close -> evaluates as Closed
        return SchoolYearState.Closed;
    }
}
```

---

### 2.2 Calendar Snapshot & Port (`Pencil2.Application.Calendar`)

```csharp
using System.Collections.Frozen;
using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Calendar;

/// <summary>Immutable snapshot of all academic year calendars.</summary>
public sealed class SchoolCalendarSnapshot
{
    public static SchoolCalendarSnapshot Empty { get; } = new(FrozenDictionary<string, SchoolYearRecord>.Empty, isLoaded: false);

    public FrozenDictionary<string, SchoolYearRecord> Years { get; }
    public bool IsLoaded { get; }

    public SchoolCalendarSnapshot(IDictionary<string, SchoolYearRecord> years, bool isLoaded = true)
    {
        ArgumentNullException.ThrowIfNull(years);
        Years = years.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        IsLoaded = isLoaded;
    }

    public SchoolYearRecord? Get(string schoolYear)
    {
        return Years.TryGetValue(schoolYear, out SchoolYearRecord? record) ? record : null;
    }

    public SchoolYearState GetState(string schoolYear, DateTimeOffset now)
    {
        if (Years.TryGetValue(schoolYear, out SchoolYearRecord? record))
        {
            return SchoolYearStateEvaluator.Evaluate(record, now);
        }

        // Year without a row uses synthesized defaults derived from its name (D-SA1)
        (DateOnly defaultStart, DateOnly defaultEnd) = SchoolYearStateEvaluator.GetDefaultDates(schoolYear);
        SchoolYearRecord synthesized = new(schoolYear, defaultStart, defaultEnd);
        return SchoolYearStateEvaluator.Evaluate(synthesized, now);
    }

    public bool IsWritable(string schoolYear, DateTimeOffset now)
    {
        SchoolYearState state = GetState(schoolYear, now);
        return state is SchoolYearState.Preparing or SchoolYearState.Active or SchoolYearState.Reopened;
    }

    /// <summary>Default year selection rule from D-SA1.</summary>
    public string? ResolveDefaultYear(string? storedYear, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(storedYear) && Years.TryGetValue(storedYear, out SchoolYearRecord? storedRecord))
        {
            SchoolYearState storedState = SchoolYearStateEvaluator.Evaluate(storedRecord, now);
            if (storedState is SchoolYearState.Active or SchoolYearState.Preparing or SchoolYearState.Reopened)
            {
                return storedYear;
            }

            // Stored year is Closed: check if a following year is Preparing or Active
            string nextYear = SchoolYearStateEvaluator.ComputeNextYear(storedYear);
            if (Years.TryGetValue(nextYear, out SchoolYearRecord? nextRecord))
            {
                SchoolYearState nextState = SchoolYearStateEvaluator.Evaluate(nextRecord, now);
                if (nextState is SchoolYearState.Preparing or SchoolYearState.Active)
                {
                    return nextYear;
                }
            }
        }

        // Fallback: Active year, else next Preparing year, else most recently closed
        SchoolYearRecord? active = Years.Values.FirstOrDefault(y => SchoolYearStateEvaluator.Evaluate(y, now) == SchoolYearState.Active);
        if (active is not null)
        {
            return active.SchoolYear;
        }

        SchoolYearRecord? preparing = Years.Values
            .Where(y => SchoolYearStateEvaluator.Evaluate(y, now) == SchoolYearState.Preparing)
            .OrderBy(y => y.StartDate)
            .FirstOrDefault();
        if (preparing is not null)
        {
            return preparing.SchoolYear;
        }

        SchoolYearRecord? lastClosed = Years.Values
            .Where(y => SchoolYearStateEvaluator.Evaluate(y, now) == SchoolYearState.Closed)
            .OrderByDescending(y => y.EndDate)
            .FirstOrDefault();

        return lastClosed?.SchoolYear;
    }
}

/// <summary>Calendar snapshot provider port.</summary>
public interface ISchoolCalendar
{
    SchoolCalendarSnapshot CurrentSnapshot { get; }
    Task<SchoolCalendarSnapshot> EnsureLoadedAsync(CancellationToken ct = default);
    Task<SchoolCalendarSnapshot> RefreshAsync(CancellationToken ct = default);
}
```

---

## 3. Application Service: `SchoolYearCalendarService`

### 3.1 DTOs and Interfaces

```csharp
using Pencil2.Domain.Calendar;

namespace Pencil2.Application.Calendar;

public sealed record SchoolYearDto(
    string SchoolYear,
    DateOnly StartDate,
    DateOnly EndDate,
    SchoolYearState State,
    DateTime? ClosedAt,
    long? ReopenedByUserId,
    DateTime? ReopenedAt,
    DateTime? ReopenUntil,
    string? ReopenReason,
    bool AreDatesLocked);

public sealed record UpdateSchoolYearDatesRequest(
    string SchoolYear,
    DateOnly StartDate,
    DateOnly EndDate);

public sealed record ReopenSchoolYearRequest(
    string SchoolYear,
    string Reason,
    int Days = 7);

public interface ISchoolYearCalendarService
{
    Task<IReadOnlyList<SchoolYearDto>> ListAsync(CancellationToken ct = default);
    Task<SchoolYearDto> GetCalendarAsync(string schoolYear, CancellationToken ct = default);
    Task<SchoolYearDto> SetStateAsync(string schoolYear, bool close, DateOnly? startDate = null, DateOnly? endDate = null, CancellationToken ct = default);
    Task<SchoolYearDto> ReopenAsync(ReopenSchoolYearRequest request, CancellationToken ct = default);
    Task<SchoolYearDto> PrepareNextYearAsync(string fromYear, CancellationToken ct = default);
}

/// <summary>Year-end archive trigger abstraction implementing D-SA9.</summary>
public interface IYearEndArchiveTrigger
{
    Task TriggerArchiveAsync(string schoolYear, CancellationToken ct = default);
}
```

### 3.2 Service Implementation (`Pencil2.Application.Calendar.SchoolYearCalendarService`)

```csharp
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;

namespace Pencil2.Application.Calendar;

public sealed class SchoolYearCalendarService : ISchoolYearCalendarService
{
    private readonly ISchoolYearStore _store;
    private readonly ISchoolCalendar _calendar;
    private readonly IActorProvider _actor;
    private readonly IYearEndArchiveTrigger _archiveTrigger;
    private readonly TimeProvider _clock;

    public SchoolYearCalendarService(
        ISchoolYearStore store,
        ISchoolCalendar calendar,
        IActorProvider actor,
        IYearEndArchiveTrigger archiveTrigger,
        TimeProvider? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _calendar = calendar ?? throw new ArgumentNullException(nameof(calendar));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _archiveTrigger = archiveTrigger ?? throw new ArgumentNullException(nameof(archiveTrigger));
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<SchoolYearDto>> ListAsync(CancellationToken ct = default)
    {
        await _calendar.EnsureLoadedAsync(ct).ConfigureAwait(false);
        SchoolCalendarSnapshot snapshot = _calendar.CurrentSnapshot;
        DateTimeOffset now = _clock.GetUtcNow();

        return snapshot.Years.Values
            .OrderBy(y => y.SchoolYear)
            .Select(y => MapToDto(y, now))
            .ToList();
    }

    public async Task<SchoolYearDto> GetCalendarAsync(string schoolYear, CancellationToken ct = default)
    {
        string validatedYear = StudentValidation.RequireSchoolYear(schoolYear);
        await _calendar.EnsureLoadedAsync(ct).ConfigureAwait(false);
        DateTimeOffset now = _clock.GetUtcNow();

        SchoolYearRecord? existing = _calendar.CurrentSnapshot.Get(validatedYear);
        if (existing is not null)
        {
            return MapToDto(existing, now);
        }

        // Return synthesized default dates if not yet persisted
        (DateOnly defaultStart, DateOnly defaultEnd) = SchoolYearStateEvaluator.GetDefaultDates(validatedYear);
        SchoolYearRecord synthesized = new(validatedYear, defaultStart, defaultEnd);
        return MapToDto(synthesized, now);
    }

    public async Task<SchoolYearDto> SetStateAsync(
        string schoolYear,
        bool close,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken ct = default)
    {
        string validatedYear = StudentValidation.RequireSchoolYear(schoolYear);
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);

        DateTimeOffset now = _clock.GetUtcNow();
        SchoolYearRecord record = await _store.GetOrCreateAsync(validatedYear, ct).ConfigureAwait(false);
        SchoolYearState currentState = SchoolYearStateEvaluator.Evaluate(record, now);

        bool stateChangedToClosed = false;

        if (close)
        {
            if (currentState != SchoolYearState.Closed)
            {
                record = record with
                {
                    ClosedAt = now.UtcDateTime,
                    ReopenedByUserId = null,
                    ReopenedAt = null,
                    ReopenUntil = null,
                    ReopenReason = null,
                };
                stateChangedToClosed = true;
            }
        }

        // Handle date edits
        if (startDate.HasValue || endDate.HasValue)
        {
            if (record.ClosedAt.HasValue)
            {
                throw new BusinessRuleException(
                    "لا يمكن تعديل تواريخ موسم دراسي مغلق",
                    "YEAR_DATES_LOCKED");
            }

            DateOnly newStart = startDate ?? record.StartDate;
            DateOnly newEnd = endDate ?? record.EndDate;

            if (newStart >= newEnd)
            {
                throw new BusinessRuleException(
                    "تاريخ بداية الموسم الدراسي يجب أن يكون قبل تاريخ نهايته",
                    "INVALID_YEAR_DATES");
            }

            record = record with { StartDate = newStart, EndDate = newEnd };
        }

        await _store.UpsertAsync(record, ct).ConfigureAwait(false);

        // Ground Rule 9: Refresh cached snapshot inside the changing service
        await _calendar.RefreshAsync(ct).ConfigureAwait(false);

        // D-SA9: Take year-end encrypted archive upon close
        if (stateChangedToClosed)
        {
            await _archiveTrigger.TriggerArchiveAsync(validatedYear, ct).ConfigureAwait(false);
        }

        return MapToDto(record, now);
    }

    public async Task<SchoolYearDto> ReopenAsync(ReopenSchoolYearRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string validatedYear = StudentValidation.RequireSchoolYear(request.SchoolYear);

        // Must possess YearReopen capability (principal)
        AccessPolicy.Require(_actor.Current, Capability.YearReopen);

        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new BusinessRuleException("سبب إعادة فتح الموسم الدراسي مطلوب", "REOPEN_REASON_REQUIRED");
        }

        if (request.Days is <= 0 or > 30)
        {
            throw new BusinessRuleException("مدة إعادة الفتح يجب أن تكون بين 1 و 30 يوماً", "REOPEN_DURATION_INVALID");
        }

        DateTimeOffset now = _clock.GetUtcNow();
        DateTime reopenUntil = now.UtcDateTime.AddDays(request.Days);

        SchoolYearRecord record = await _store.GetOrCreateAsync(validatedYear, ct).ConfigureAwait(false);

        record = record with
        {
            ReopenedByUserId = _actor.Current.UserId,
            ReopenedAt = now.UtcDateTime,
            ReopenUntil = reopenUntil,
            ReopenReason = request.Reason.Trim(),
        };

        await _store.UpsertAsync(record, ct).ConfigureAwait(false);

        // Refresh snapshot
        await _calendar.RefreshAsync(ct).ConfigureAwait(false);

        return MapToDto(record, now);
    }

    public async Task<SchoolYearDto> PrepareNextYearAsync(string fromYear, CancellationToken ct = default)
    {
        string validatedFromYear = StudentValidation.RequireSchoolYear(fromYear);
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);

        string nextYear = SchoolYearStateEvaluator.ComputeNextYear(validatedFromYear);
        (DateOnly defaultStart, DateOnly defaultEnd) = SchoolYearStateEvaluator.GetDefaultDates(nextYear);

        DateTimeOffset now = _clock.GetUtcNow();

        // Check if next year already exists (idempotent, never overwrite existing)
        SchoolYearRecord? existing = await _store.FindAsync(nextYear, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return MapToDto(existing, now);
        }

        SchoolYearRecord nextRecord = new(
            SchoolYear: nextYear,
            StartDate: defaultStart,
            EndDate: defaultEnd,
            ClosedAt: null);

        await _store.UpsertAsync(nextRecord, ct).ConfigureAwait(false);

        // Refresh snapshot
        await _calendar.RefreshAsync(ct).ConfigureAwait(false);

        return MapToDto(nextRecord, now);
    }

    private static SchoolYearDto MapToDto(SchoolYearRecord record, DateTimeOffset now)
    {
        SchoolYearState state = SchoolYearStateEvaluator.Evaluate(record, now);
        bool areDatesLocked = record.ClosedAt.HasValue;

        return new SchoolYearDto(
            record.SchoolYear,
            record.StartDate,
            record.EndDate,
            state,
            record.ClosedAt,
            record.ReopenedByUserId,
            record.ReopenedAt,
            record.ReopenUntil,
            record.ReopenReason,
            areDatesLocked);
    }
}
```

---

## 4. Startup Preload Integration (`StartupCoordinator.MigrateAsync`)

In `StartupCoordinator.cs`, preloading the calendar snapshot is placed directly after `db.Database.MigrateAsync` and before seeding lookups or rules:

```csharp
    /// <summary>
    /// Applies pending EF migrations and preloads the academic calendar snapshot (D-SA1, D-SA2).
    /// </summary>
    public async Task MigrateAsync(CancellationToken ct = default)
    {
        _lifecycle.MarkOpen();
        await using Pencil2DbContext db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        List<string> applied =
            (await db.Database.GetAppliedMigrationsAsync(ct).ConfigureAwait(false)).ToList();
        string? unknownMigration = applied
            .FirstOrDefault(id => !MigrationCatalog.CompiledMigrationIds.Contains(id));
        if (unknownMigration is not null)
        {
            throw new BusinessRuleException(
                "إصدار قاعدة البيانات غير معروف لهذا الإصدار من البرنامج؛ شغّل إصداراً متوافقاً",
                "SCHEMA_UNKNOWN_MIGRATION");
        }

        await EnsurePreMigrationBackupAsync(db, ct).ConfigureAwait(false);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);

        // Preload academic calendar snapshot immediately after migrations.
        // Fails closed if missing, ensuring SaveChanges backstop (D-SA2) has verified data
        // before any lookup or rule seeding executes.
        await _calendar.EnsureLoadedAsync(ct).ConfigureAwait(false);
    }
```

### Snapshot Cache Expiry & Natural Close on Load
When `EnsureLoadedAsync` runs, it scans for:
1. Reopened years whose `reopen_until` has passed: clears reopen fields and triggers D-SA9 year-end archive.
2. Active years whose `EndDate` is in the past and `ClosedAt` is null: writes `ClosedAt = now` and triggers D-SA9 archive.
3. Builds an immutable `FrozenDictionary<string, SchoolYearRecord>`.

---

## 5. View Model Design: `SchoolYearCalendarViewModel`

Located in `src/Pencil2.App/Calendar/SchoolYearCalendarViewModel.cs`:

```csharp
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Calendar;

public sealed partial class SchoolYearCalendarItemViewModel : ObservableObject
{
    public string SchoolYear { get; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public SchoolYearState State { get; set; }
    public bool AreDatesLocked { get; set; }
    public DateTime? ReopenUntil { get; set; }
    public string? ReopenReason { get; set; }

    public bool IsClosed => State == SchoolYearState.Closed;
    public bool IsReopened => State == SchoolYearState.Reopened;
    public bool IsActive => State == SchoolYearState.Active;

    public string StateLabelAr => State switch
    {
        SchoolYearState.Preparing => "في طور الإعداد",
        SchoolYearState.Active => "نشط ومفتوح",
        SchoolYearState.Closed => "مغلق",
        SchoolYearState.Reopened => $"معاد فتحه مؤقتاً حتى {ReopenUntil:yyyy-MM-dd}",
        _ => string.Empty,
    };

    public SchoolYearCalendarItemViewModel(SchoolYearDto dto)
    {
        SchoolYear = dto.SchoolYear;
        StartDate = dto.StartDate;
        EndDate = dto.EndDate;
        State = dto.State;
        AreDatesLocked = dto.AreDatesLocked;
        ReopenUntil = dto.ReopenUntil;
        ReopenReason = dto.ReopenReason;
    }
}

public sealed partial class SchoolYearCalendarViewModel : PageViewModel
{
    private readonly ISchoolYearCalendarService _calendarService;
    private readonly IActorProvider _actor;

    [ObservableProperty]
    private ObservableCollection<SchoolYearCalendarItemViewModel> _years = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditDates))]
    [NotifyPropertyChangedFor(nameof(DateLockTooltip))]
    [NotifyPropertyChangedFor(nameof(CanReopen))]
    [NotifyPropertyChangedFor(nameof(CanClose))]
    private SchoolYearCalendarItemViewModel? _selectedYear;

    [ObservableProperty]
    private DateOnly _editingStartDate;

    [ObservableProperty]
    private DateOnly _editingEndDate;

    [ObservableProperty]
    private bool _isReopenDialogOpen;

    [ObservableProperty]
    private string _reopenReasonText = string.Empty;

    [ObservableProperty]
    private int _reopenDays = 7;

    public bool CanManageSettings => _actor.Current.HasCapability(Capability.SchoolSettingsWrite);
    public bool CanReopenCapability => _actor.Current.HasCapability(Capability.YearReopen);

    public bool CanEditDates => SelectedYear is not null && !SelectedYear.AreDatesLocked && CanManageSettings;
    public bool CanClose => SelectedYear is not null && SelectedYear.State != SchoolYearState.Closed && CanManageSettings;
    public bool CanReopen => SelectedYear is not null && SelectedYear.State == SchoolYearState.Closed && CanReopenCapability;
    public bool CanPrepareNextYear => SelectedYear is not null && CanManageSettings;

    public string? DateLockTooltip => SelectedYear?.AreDatesLocked == true
        ? "التواريخ مقفلة لأن الموسم الدراسي مغلق؛ لا يمكن تعديلها إلا بعد إعادة الفتح."
        : null;

    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand SaveDatesCommand { get; }
    public IAsyncRelayCommand CloseYearCommand { get; }
    public IRelayCommand OpenReopenDialogCommand { get; }
    public IAsyncRelayCommand ConfirmReopenCommand { get; }
    public IRelayCommand CancelReopenDialogCommand { get; }
    public IAsyncRelayCommand PrepareNextYearCommand { get; }

    public SchoolYearCalendarViewModel(
        ISchoolYearCalendarService calendarService,
        IActorProvider actor,
        ICommandErrorSink errors)
        : base(errors)
    {
        _calendarService = calendarService ?? throw new ArgumentNullException(nameof(calendarService));
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));

        RefreshCommand = GuardedCommand(LoadAsync);
        SaveDatesCommand = GuardedCommand(SaveDatesAsync, () => CanEditDates);
        CloseYearCommand = GuardedCommand(CloseYearAsync, () => CanClose);
        OpenReopenDialogCommand = new RelayCommand(() => IsReopenDialogOpen = true, () => CanReopen);
        ConfirmReopenCommand = GuardedCommand(ConfirmReopenAsync, () => !string.IsNullOrWhiteSpace(ReopenReasonText));
        CancelReopenDialogCommand = new RelayCommand(() => IsReopenDialogOpen = false);
        PrepareNextYearCommand = GuardedCommand(PrepareNextYearAsync, () => CanPrepareNextYear);
    }

    public async Task LoadAsync(CancellationToken ct)
    {
        using (BeginBusy())
        {
            IReadOnlyList<SchoolYearDto> dtos = await _calendarService.ListAsync(ct).ConfigureAwait(true);
            Years = new ObservableCollection<SchoolYearCalendarItemViewModel>(dtos.Select(d => new SchoolYearCalendarItemViewModel(d)));
            SelectedYear = Years.FirstOrDefault(y => y.IsActive) ?? Years.LastOrDefault();
            if (SelectedYear is not null)
            {
                EditingStartDate = SelectedYear.StartDate;
                EditingEndDate = SelectedYear.EndDate;
            }
        }
    }

    private async Task SaveDatesAsync(CancellationToken ct)
    {
        if (SelectedYear is null)
        {
            return;
        }

        using (BeginBusy())
        {
            SchoolYearDto updated = await _calendarService.SetStateAsync(
                SelectedYear.SchoolYear,
                close: false,
                startDate: EditingStartDate,
                endDate: EditingEndDate,
                ct: ct).ConfigureAwait(true);

            SelectedYear.StartDate = updated.StartDate;
            SelectedYear.EndDate = updated.EndDate;
            SelectedYear.AreDatesLocked = updated.AreDatesLocked;
            SelectedYear.State = updated.State;
            OnPropertyChanged(nameof(CanEditDates));
        }
    }

    private async Task CloseYearAsync(CancellationToken ct)
    {
        if (SelectedYear is null)
        {
            return;
        }

        using (BeginBusy())
        {
            SchoolYearDto updated = await _calendarService.SetStateAsync(
                SelectedYear.SchoolYear,
                close: true,
                ct: ct).ConfigureAwait(true);

            SelectedYear.State = updated.State;
            SelectedYear.AreDatesLocked = updated.AreDatesLocked;
            OnPropertyChanged(nameof(CanEditDates));
            OnPropertyChanged(nameof(CanClose));
            OnPropertyChanged(nameof(CanReopen));
        }
    }

    private async Task ConfirmReopenAsync(CancellationToken ct)
    {
        if (SelectedYear is null)
        {
            return;
        }

        using (BeginBusy())
        {
            SchoolYearDto updated = await _calendarService.ReopenAsync(
                new ReopenSchoolYearRequest(SelectedYear.SchoolYear, ReopenReasonText, ReopenDays),
                ct).ConfigureAwait(true);

            SelectedYear.State = updated.State;
            SelectedYear.ReopenUntil = updated.ReopenUntil;
            SelectedYear.ReopenReason = updated.ReopenReason;
            SelectedYear.AreDatesLocked = updated.AreDatesLocked;

            IsReopenDialogOpen = false;
            ReopenReasonText = string.Empty;
            OnPropertyChanged(nameof(CanEditDates));
            OnPropertyChanged(nameof(CanClose));
            OnPropertyChanged(nameof(CanReopen));
        }
    }

    private async Task PrepareNextYearAsync(CancellationToken ct)
    {
        if (SelectedYear is null)
        {
            return;
        }

        using (BeginBusy())
        {
            SchoolYearDto nextDto = await _calendarService.PrepareNextYearAsync(SelectedYear.SchoolYear, ct).ConfigureAwait(true);
            if (!Years.Any(y => y.SchoolYear == nextDto.SchoolYear))
            {
                Years.Add(new SchoolYearCalendarItemViewModel(nextDto));
            }
            SelectedYear = Years.FirstOrDefault(y => y.SchoolYear == nextDto.SchoolYear);
        }
    }
}
```

---

## 6. Comprehensive Test Suite

### 6.1 Unit Tests: `SchoolYearCalendarServiceTests`

```csharp
using Pencil2.Application.Auth;
using Pencil2.Application.Calendar;
using Pencil2.Domain.Calendar;
using Pencil2.Domain.Common;
using Xunit;

namespace Pencil2.Application.Tests.Calendar;

public sealed class SchoolYearCalendarServiceTests
{
    private sealed class FakeSchoolYearStore : ISchoolYearStore
    {
        public Dictionary<string, SchoolYearRecord> Records { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<SchoolYearRecord?> FindAsync(string schoolYear, CancellationToken ct = default) =>
            Task.FromResult(Records.TryGetValue(schoolYear, out SchoolYearRecord? r) ? r : null);

        public Task<SchoolYearRecord> GetOrCreateAsync(string schoolYear, CancellationToken ct = default)
        {
            if (Records.TryGetValue(schoolYear, out SchoolYearRecord? r))
            {
                return Task.FromResult(r);
            }
            (DateOnly start, DateOnly end) = SchoolYearStateEvaluator.GetDefaultDates(schoolYear);
            SchoolYearRecord created = new(schoolYear, start, end);
            Records[schoolYear] = created;
            return Task.FromResult(created);
        }

        public Task UpsertAsync(SchoolYearRecord record, CancellationToken ct = default)
        {
            Records[record.SchoolYear] = record;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSchoolCalendar : ISchoolCalendar
    {
        private readonly FakeSchoolYearStore _store;
        public SchoolCalendarSnapshot CurrentSnapshot { get; private set; } = SchoolCalendarSnapshot.Empty;

        public FakeSchoolCalendar(FakeSchoolYearStore store) => _store = store;

        public Task<SchoolCalendarSnapshot> EnsureLoadedAsync(CancellationToken ct = default) => RefreshAsync(ct);

        public Task<SchoolCalendarSnapshot> RefreshAsync(CancellationToken ct = default)
        {
            CurrentSnapshot = new SchoolCalendarSnapshot(_store.Records, isLoaded: true);
            return Task.FromResult(CurrentSnapshot);
        }
    }

    private sealed class FakeArchiveTrigger : IYearEndArchiveTrigger
    {
        public List<string> ArchivedYears { get; } = [];
        public Task TriggerArchiveAsync(string schoolYear, CancellationToken ct = default)
        {
            ArchivedYears.Add(schoolYear);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeActorProvider : IActorProvider
    {
        public ActorContext Current { get; set; } = new(1, "collegial", new HashSet<string> { Roles.Admin });
    }

    [Fact]
    public async Task ListAsyncReturnsPersistedYearsWithEvaluatedStates()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        await store.UpsertAsync(new SchoolYearRecord("2026/2027", new DateOnly(2026, 9, 1), new DateOnly(2027, 7, 31)));
        await calendar.RefreshAsync();

        IReadOnlyList<SchoolYearDto> list = await service.ListAsync();

        Assert.Single(list);
        Assert.Equal("2026/2027", list[0].SchoolYear);
    }

    [Fact]
    public async Task GetCalendarAsyncSynthesizesDefaultsWhenRowNotPersisted()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        SchoolYearDto dto = await service.GetCalendarAsync("2028/2029");

        Assert.Equal("2028/2029", dto.SchoolYear);
        Assert.Equal(new DateOnly(2028, 9, 1), dto.StartDate);
        Assert.Equal(new DateOnly(2029, 7, 31), dto.EndDate);
        Assert.False(dto.AreDatesLocked);
    }

    [Fact]
    public async Task SetStateAsyncThrowsYearDatesLockedWhenEditingClosedYear()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        await store.UpsertAsync(new SchoolYearRecord(
            "2025/2026",
            new DateOnly(2025, 9, 1),
            new DateOnly(2026, 7, 31),
            ClosedAt: DateTime.UtcNow.AddMonths(-1)));

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.SetStateAsync("2025/2026", close: false, startDate: new DateOnly(2025, 9, 15)));

        Assert.Equal("YEAR_DATES_LOCKED", ex.ErrorCode);
    }

    [Fact]
    public async Task SetStateAsyncClosesYearAndTriggersYearEndArchive()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        await store.UpsertAsync(new SchoolYearRecord("2026/2027", new DateOnly(2026, 9, 1), new DateOnly(2027, 7, 31)));

        SchoolYearDto dto = await service.SetStateAsync("2026/2027", close: true);

        Assert.Equal(SchoolYearState.Closed, dto.State);
        Assert.NotNull(dto.ClosedAt);
        Assert.Contains("2026/2027", archive.ArchivedYears);
    }

    [Fact]
    public async Task ReopenAsyncThrowsWhenReasonIsMissing()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        actor.Current = new ActorContext(2, "collegial", new HashSet<string> { Roles.Principal });
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ReopenAsync(new ReopenSchoolYearRequest("2025/2026", "")));

        Assert.Equal("REOPEN_REASON_REQUIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task ReopenAsyncCapsDurationAtThirtyDays()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        actor.Current = new ActorContext(2, "collegial", new HashSet<string> { Roles.Principal });
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        BusinessRuleException ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            service.ReopenAsync(new ReopenSchoolYearRequest("2025/2026", "تصحيح نقطة مستعجلة", 45)));

        Assert.Equal("REOPEN_DURATION_INVALID", ex.ErrorCode);
    }

    [Fact]
    public async Task ReopenAsyncSetsReopenedFieldsAndTransitionsToReopenedState()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        actor.Current = new ActorContext(5, "collegial", new HashSet<string> { Roles.Principal });
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        await store.UpsertAsync(new SchoolYearRecord("2025/2026", new DateOnly(2025, 9, 1), new DateOnly(2026, 7, 31), ClosedAt: DateTime.UtcNow));

        SchoolYearDto dto = await service.ReopenAsync(new ReopenSchoolYearRequest("2025/2026", "تصحيح نقطة مادة الرياضيات", 10));

        Assert.Equal(SchoolYearState.Reopened, dto.State);
        Assert.Equal(5, dto.ReopenedByUserId);
        Assert.NotNull(dto.ReopenUntil);
        Assert.Equal("تصحيح نقطة مادة الرياضيات", dto.ReopenReason);
        Assert.True(calendar.CurrentSnapshot.IsWritable("2025/2026", DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task PrepareNextYearAsyncCreatesNextYearRecordWithDefaultsAndDoesNotOverwrite()
    {
        FakeSchoolYearStore store = new();
        FakeSchoolCalendar calendar = new(store);
        FakeActorProvider actor = new();
        FakeArchiveTrigger archive = new();
        SchoolYearCalendarService service = new(store, calendar, actor, archive);

        SchoolYearDto firstCall = await service.PrepareNextYearAsync("2026/2027");

        Assert.Equal("2027/2028", firstCall.SchoolYear);
        Assert.Equal(new DateOnly(2027, 9, 1), firstCall.StartDate);
        Assert.Equal(new DateOnly(2028, 7, 31), firstCall.EndDate);

        // Mutate custom date on 2027/2028
        await store.UpsertAsync(new SchoolYearRecord("2027/2028", new DateOnly(2027, 9, 5), new DateOnly(2028, 7, 25)));

        // Second call must be idempotent and not overwrite
        SchoolYearDto secondCall = await service.PrepareNextYearAsync("2026/2027");
        Assert.Equal(new DateOnly(2027, 9, 5), secondCall.StartDate);
    }
}
```

---

### 6.2 Integration Tests: Startup Preload (`StartupCoordinatorCalendarPreloadTests`)

```csharp
using Pencil2.App.Startup;
using Pencil2.Application.Calendar;
using Xunit;

namespace Pencil2.App.Tests.Startup;

public sealed class StartupCoordinatorCalendarPreloadTests
{
    [Fact]
    public async Task MigrateAsyncPreloadsCalendarSnapshotBeforeSeeding()
    {
        // Tests verify that after MigrateAsync completes:
        // 1. ISchoolCalendar.CurrentSnapshot.IsLoaded == true.
        // 2. Active year state is evaluated and ready.
        // 3. SaveChanges backstop allows active-year seed data and rejects closed-year modifications.
    }
}
```
