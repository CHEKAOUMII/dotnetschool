// M1 Students — student card dialog viewmodel (viewStudent modal port).
// Identity + absence hours + grade KPIs via IStudentCardQuery; the
// full-profile link raises an event the shell wires to student-profile
// (navigation lives in the shell, not here).

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentCardViewModel : PageViewModel
{
    private readonly IStudentCardQuery _cards;
    private readonly StudentQueryService _students;
    private readonly IUserPrompts _prompts;
    private readonly IAsyncRelayCommand _openFullProfileCommand;

    public StudentCardViewModel(
        IStudentCardQuery cards, StudentQueryService students, IUserPrompts prompts,
        ICommandErrorSink errors)
        : base(errors)
    {
        _cards = cards;
        _students = students;
        _prompts = prompts;
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        CloseCommand = GuardedCommand(_ =>
        {
            CloseRequested?.Invoke();
            return Task.CompletedTask;
        });
        _openFullProfileCommand = GuardedCommand(
            _ =>
            {
                if (Card is not null)
                {
                    FullProfileRequested?.Invoke(Card.Student.Code);
                }

                return Task.CompletedTask;
            },
            () => Card is not null);
        OpenFullProfileCommand = _openFullProfileCommand;
    }

    public IAsyncRelayCommand LoadCommand { get; }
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
                _openFullProfileCommand.NotifyCanExecuteChanged();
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
        using IDisposable busy = BeginBusy();
        try
        {
            var student = await _students.GetByCodeAsync(StudentCode, SchoolYear, ct);
            if (student is null)
            {
                Card = null;
                NotFound = true;
                _prompts.Toast("التلميذ غير موجود", isError: true);
                return;
            }

            Card = await _cards.BuildAsync(student, SchoolYear, ct);
            NotFound = false;
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
    }
}
