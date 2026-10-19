// M1 Students — student card dialog viewmodel (viewStudent modal port).
// Identity + absence hours + grade KPIs via IStudentCardQuery; the
// full-profile link raises an event the shell wires to student-profile
// (navigation lives in the shell, not here).

using System.Windows.Input;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentCardViewModel : ViewModelBase
{
    private readonly IStudentCardQuery _cards;
    private readonly StudentQueryService _students;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;

    public StudentCardViewModel(
        IStudentCardQuery cards, StudentQueryService students,
        IActorProvider actor, IUserPrompts prompts)
    {
        _cards = cards;
        _students = students;
        _actor = actor;
        _prompts = prompts;
        LoadCommand = new AsyncRelayCommand(_ => LoadAsync(_));
        CloseCommand = new AsyncRelayCommand(_ =>
        {
            CloseRequested?.Invoke();
            return Task.CompletedTask;
        });
        OpenFullProfileCommand = new AsyncRelayCommand(_ =>
        {
            if (Card is not null)
            {
                FullProfileRequested?.Invoke(Card.Student.Code);
            }

            return Task.CompletedTask;
        },
        () => Card is not null);
    }

    public ICommand LoadCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand OpenFullProfileCommand { get; }

    /// <summary>Raised when the dialog should close (bound by the host window).</summary>
    public event Action? CloseRequested;

    /// <summary>Raised with the Massar code when "full profile" is requested.</summary>
    public event Action<string>? FullProfileRequested;

    private string _studentCode = string.Empty;
    public string StudentCode
    {
        get => _studentCode;
        set => SetProperty(ref _studentCode, value);
    }

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set => SetProperty(ref _schoolYear, value);
    }

    private StudentCardDto? _card;
    public StudentCardDto? Card
    {
        get => _card;
        private set
        {
            if (SetProperty(ref _card, value))
            {
                ((AsyncRelayCommand)OpenFullProfileCommand).RaiseCanExecuteChanged();
            }
        }
    }

    private bool _notFound;
    public bool NotFound
    {
        get => _notFound;
        private set => SetProperty(ref _notFound, value);
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var student = await _students.GetByCodeAsync(StudentCode, SchoolYear, _actor.Current, ct);
            if (student is null)
            {
                Card = null;
                NotFound = true;
                _prompts.Toast("التلميذ غير موجود", isError: true);
                return;
            }

            Card = await _cards.BuildAsync(student, SchoolYear, _actor.Current, ct);
            NotFound = false;
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
