// M1 Students — register/edit viewmodel (students-register page).
// Edit exists wherever Add exists (per-module DoD); dirty tracking drives the
// navigation guard; every async result ends in a toast.

using System.Windows.Input;
using Pencil2.Application.Students;

namespace Pencil2.App.Students;

public sealed class StudentEditorViewModel : ViewModelBase
{
    private readonly StudentQueryService _queries;
    private readonly StudentCommandService _commands;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private long? _editingId;

    public StudentEditorViewModel(
        StudentQueryService queries, StudentCommandService commands,
        IActorProvider actor, IUserPrompts prompts)
    {
        _queries = queries;
        _commands = commands;
        _actor = actor;
        _prompts = prompts;
        SaveCommand = new AsyncRelayCommand(_ => SaveAsync(_));
        NewCommand = new AsyncRelayCommand(_ => { BeginNew(SchoolYear); return Task.CompletedTask; });
    }

    public ICommand SaveCommand { get; }
    public ICommand NewCommand { get; }

    public bool IsNew => _editingId is null;

    private string _schoolYear = string.Empty;
    public string SchoolYear { get => _schoolYear; set => SetTracked(ref _schoolYear, value); }

    private string _code = string.Empty;
    public string Code { get => _code; set => SetTracked(ref _code, value); }

    private string _fullName = string.Empty;
    public string FullName { get => _fullName; set => SetTracked(ref _fullName, value); }

    private string? _familyName;
    public string? FamilyName { get => _familyName; set => SetTracked(ref _familyName, value); }

    private string? _birthDate;
    public string? BirthDate { get => _birthDate; set => SetTracked(ref _birthDate, value); }

    private string? _birthPlace;
    public string? BirthPlace { get => _birthPlace; set => SetTracked(ref _birthPlace, value); }

    private string? _gender;
    public string? Gender { get => _gender; set => SetTracked(ref _gender, value); }

    private string? _section;
    public string? Section { get => _section; set => SetTracked(ref _section, value); }

    private string? _level;
    public string? Level { get => _level; set => SetTracked(ref _level, value); }

    private string? _schoolName;
    public string? SchoolName { get => _schoolName; set => SetTracked(ref _schoolName, value); }

    private string? _status;
    public string? Status { get => _status; set => SetTracked(ref _status, value); }

    private string? _registrationType;
    public string? RegistrationType { get => _registrationType; set => SetTracked(ref _registrationType, value); }

    private void SetTracked<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            MarkDirty();
        }
    }

    public void BeginNew(string schoolYear)
    {
        _editingId = null;
        SchoolYear = schoolYear;
        Code = FullName = string.Empty;
        FamilyName = BirthDate = BirthPlace = Gender = Section = Level = SchoolName = Status = RegistrationType = null;
        MarkClean();
    }

    public async Task BeginEditAsync(long id, CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            var rows = await _queries.ListCodeIndexAsync(SchoolYear, _actor.Current, ct);
            if (!rows.Any(r => r.Id == id))
            {
                _prompts.Toast("التلميذ غير موجود", isError: true);
                return;
            }
            _editingId = id;
            MarkClean();
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        IsBusy = true;
        try
        {
            if (_editingId is null)
            {
                await _commands.CreateAsync(new CreateStudentRequest(
                    Code, FullName, FamilyName, BirthDate, BirthPlace, Gender,
                    Section, Level, SchoolName, SchoolYear, Status, RegistrationType),
                    _actor.Current, ct);
                _prompts.Toast("تم تسجيل التلميذ");
            }
            else
            {
                var fields = new Dictionary<string, object?>
                {
                    ["code"] = Code, ["full_name"] = FullName, ["family_name"] = FamilyName,
                    ["birth_date"] = BirthDate, ["birth_place"] = BirthPlace, ["gender"] = Gender,
                    ["section"] = Section, ["level"] = Level, ["school_name"] = SchoolName,
                    ["school_year"] = SchoolYear, ["status"] = Status,
                    ["registration_type"] = RegistrationType,
                };
                var (success, error, _) = await _commands.UpdateAsync(_editingId.Value, fields, _actor.Current, ct);
                if (!success) { _prompts.Toast(error ?? "تعذر الحفظ", isError: true); return; }
                _prompts.Toast("تم حفظ التعديلات");
            }
            MarkClean();
        }
        catch (Exception ex) { _prompts.Toast(ex.Message, isError: true); }
        finally { IsBusy = false; }
    }
}
