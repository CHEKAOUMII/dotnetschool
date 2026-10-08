// M1 Students — movements viewmodel (students-movement page).
// Movement list (newest first) + type stats + add-movement form. Ownership resolves
// from the student code; unknown/foreign-cycle codes surface as validation toasts.

using System.Windows.Input;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentMovementsViewModel : ViewModelBase
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;

    public StudentMovementsViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts)
    {
        _queries = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        LoadCommand = new AsyncRelayCommand(_ => LoadAsync(_));
        AddCommand = new AsyncRelayCommand(_ => AddAsync(_));
    }

    public ICommand LoadCommand { get; }
    public ICommand AddCommand { get; }

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetProperty(ref _schoolYear, value); }

    private IReadOnlyList<StudentMovementRow> _rows = Array.Empty<StudentMovementRow>();
    public IReadOnlyList<StudentMovementRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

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

    private string _movementDate = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    public string MovementDate { get => _movementDate; set => SetProperty(ref _movementDate, value); }

    private string? _notes;
    public string? Notes { get => _notes; set => SetProperty(ref _notes, value); }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            Rows = await _queries.ListMovementsAsync(SchoolYear, _actor.Current, ct);
            Stats = await _queries.GetMovementStatsAsync(SchoolYear, _actor.Current, ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task AddAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            await _commands.AddMovementAsync(new AddMovementRequest(
                StudentCode, MovementType, FromSection, ToSection, MovementDate, Notes, SchoolYear),
                _actor.Current, ct);
            _prompts.Toast("تم تسجيل الحركة");
            StudentCode = string.Empty;
            Notes = null;
            await LoadAsync(ct);
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
