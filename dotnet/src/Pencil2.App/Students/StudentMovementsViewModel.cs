// M1 Students — movements viewmodel (students-movement page).
// Movement list (newest first) + type stats + add-movement form. Ownership resolves
// from the student code; unknown/foreign-cycle codes surface as validation toasts.

using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.App.Services;
using Pencil2.Application.Auth;
using Pencil2.Application.Students;
using CommunityToolkit.Mvvm.Input;
using Pencil2.Domain.Calendar;

namespace Pencil2.App.Students;

public sealed partial class StudentMovementsViewModel : PageViewModel, IPageActivation
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private TimeProvider _clock;

    public StudentMovementsViewModel(
        StudentQueryService queries,
        StudentCommandService commands,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null,
        TimeProvider? clock = null)
        : this(queries, commands, prompts, errors, schoolYears, null, null, null, null, clock)
    {
    }

    [ActivatorUtilitiesConstructor]
    public StudentMovementsViewModel(
        StudentQueryService queries,
        StudentCommandService commands,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears,
        StudentMovementCorrectionService? movementCorrectionService,
        ICorrectionSession? correctionSession,
        CorrectionExecution? corrections,
        IMessageService? messages,
        TimeProvider? clock = null)
        : base(errors)
    {
        _queries = queries;
        _commands = commands;
        _prompts = prompts;
        _schoolYears = schoolYears;
        _clock = clock ?? TimeProvider.System;
        _movementDate = _clock.GetLocalNow().DateTime.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        AddCommand = GuardedCommand(ct => AddAsync(ct), () => CanAddMovement);
        CancelCorrectionCommand = GuardedSyncCommand(CancelCorrection);
        BeginHistoricalCorrectionCommand = GuardedCommand(ct => BeginHistoricalCorrectionAsync(ct), () => CanCorrectHistoricalMovement);

        InitializeCorrection(movementCorrectionService, correctionSession, corrections, messages, _clock);
    }

    public async Task ActivateAsync(CancellationToken ct = default)
    {
        if (_schoolYears != null)
        {
            SchoolYear = await _schoolYears.GetActiveAsync(ct).ConfigureAwait(true) ?? string.Empty;
        }

        await LoadAsync(ct).ConfigureAwait(true);
    }

    public ICommand LoadCommand { get; }
    public ICommand AddCommand { get; }

    public bool IsHistoricalYear =>
        !string.IsNullOrWhiteSpace(SchoolYear)
        && string.CompareOrdinal(SchoolYear, SchoolYearCalendar.FromTimeProvider(_clock)) < 0;

    public bool CanAddMovement => !IsHistoricalYear && !IsBusy;

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                OnPropertyChanged(nameof(IsHistoricalYear));
                OnPropertyChanged(nameof(CanAddMovement));
                (AddCommand as IAsyncRelayCommand)?.NotifyCanExecuteChanged();
                OnCorrectionContextChanged();
            }
        }
    }

    private StudentMovementRow? _selectedRow;
    public StudentMovementRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (SetProperty(ref _selectedRow, value))
            {
                OnPropertyChanged(nameof(HasSelectedMovement));
                CancelCorrection();
                RaiseCorrectionState();
            }
        }
    }

    public bool HasSelectedMovement => SelectedRow is not null && SelectedRow.Id > 0;

    private IReadOnlyList<StudentMovementRow> _rows = Array.Empty<StudentMovementRow>();
    public IReadOnlyList<StudentMovementRow> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool IsEmpty => Rows.Count == 0;

    private MovementStats? _stats;
    public MovementStats? Stats { get => _stats; private set => SetProperty(ref _stats, value); }

    private string _studentCode = string.Empty;
    public string StudentCode { get => _studentCode; set => SetProperty(ref _studentCode, value); }

    private string _movementType = "internal";
    public string MovementType { get => _movementType; set => SetProperty(ref _movementType, value); }

    private string? _fromSection;
    public string? FromSection { get => _fromSection; set => SetProperty(ref _fromSection, value); }

    private string? _toSection;
    public string? ToSection { get => _toSection; set => SetProperty(ref _toSection, value); }

    private string _movementDate = string.Empty;
    public string MovementDate { get => _movementDate; set => SetProperty(ref _movementDate, value); }

    private string? _notes;
    public string? Notes { get => _notes; set => SetProperty(ref _notes, value); }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            Rows = await _queries.ListMovementsAsync(SchoolYear, ct);
            Stats = await _queries.GetMovementStatsAsync(SchoolYear, ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task AddAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            await _commands.AddMovementAsync(new AddMovementRequest(
                StudentCode, MovementType, FromSection, ToSection, MovementDate, Notes, SchoolYear), ct);
            _prompts.Toast("تم تسجيل الحركة");
            StudentCode = string.Empty;
            Notes = null;
            await LoadAsync(ct);
        }
        catch (Exception ex) { ReportError(ex); }
    }
}
