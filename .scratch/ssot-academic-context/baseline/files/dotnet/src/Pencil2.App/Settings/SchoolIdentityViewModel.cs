// M0 minimum settings — school identity viewmodel (settings-school page).
// Loads/saves the identity record; dirty tracking drives the navigation guard.
// Admin-only save (settings:set policy); reads are open to the session.

using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using Pencil2.App.Common.Mvvm;
using Pencil2.App.Navigation;
using Pencil2.Application.Auth;
using Pencil2.Application.SettingsMin;
using Pencil2.Application.Students;
using Pencil2.Domain.Students;

namespace Pencil2.App.Settings;

public sealed class SchoolIdentityViewModel : PageViewModel, IPageActivation
{
    private readonly ISchoolIdentityStore _store;
    private readonly IActorProvider _actor;
    private readonly IUserPrompts _prompts;
    private readonly ISchoolYearProvider? _schoolYears;
    private readonly IAsyncRelayCommand _saveCommand;

    public SchoolIdentityViewModel(
        ISchoolIdentityStore store,
        IActorProvider actor,
        IUserPrompts prompts,
        ICommandErrorSink errors,
        ISchoolYearProvider? schoolYears = null)
        : base(errors)
    {
        _store = store;
        _actor = actor;
        _prompts = prompts;
        _schoolYears = schoolYears;
        CanWrite = IsWriteAllowed(actor);
        LoadCommand = GuardedCommand(ct => LoadAsync(ct));
        // C1: saving empty defaults over the stored record must be impossible;
        // the command only lights up once the stored values are on screen.
        _saveCommand = GuardedCommand(ct => SaveAsync(ct), () => IsLoaded && CanWrite);
    }

    public ICommand LoadCommand { get; }
    public ICommand SaveCommand => _saveCommand;

    /// <summary>D-RF2c: admin and principal may edit the identity; guardian is read-only.</summary>
    public bool CanWrite { get; }

    public bool IsReadOnly => !CanWrite;

    private bool _isLoaded;

    /// <summary>True once <see cref="LoadAsync"/> put the stored record on screen.</summary>
    public bool IsLoaded
    {
        get => _isLoaded;
        private set
        {
            if (SetProperty(ref _isLoaded, value))
            {
                _saveCommand.NotifyCanExecuteChanged();
            }
        }
    }

    private string _country = string.Empty;
    public string Country { get => _country; set => SetTracked(ref _country, value); }

    private string _ministry = string.Empty;
    public string Ministry { get => _ministry; set => SetTracked(ref _ministry, value); }

    private string _academy = string.Empty;
    public string Academy { get => _academy; set => SetTracked(ref _academy, value); }

    private string _directorate = string.Empty;
    public string Directorate { get => _directorate; set => SetTracked(ref _directorate, value); }

    private string _schoolName = string.Empty;
    public string SchoolName { get => _schoolName; set => SetTracked(ref _schoolName, value); }

    private string _schoolCode = string.Empty;
    public string SchoolCode { get => _schoolCode; set => SetTracked(ref _schoolCode, value); }

    private string _directorName = string.Empty;
    public string DirectorName { get => _directorName; set => SetTracked(ref _directorName, value); }

    private string _directorTitle = string.Empty;
    public string DirectorTitle { get => _directorTitle; set => SetTracked(ref _directorTitle, value); }

    private string _city = string.Empty;
    public string City { get => _city; set => SetTracked(ref _city, value); }

    private string _commune = string.Empty;
    public string Commune { get => _commune; set => SetTracked(ref _commune, value); }

    private string _schoolYear = string.Empty;
    public string SchoolYear
    {
        get => _schoolYear;
        set
        {
            if (SetProperty(ref _schoolYear, value))
            {
                SchoolYearError = null;
                MarkDirty();
            }
        }
    }

    private string? _schoolYearError;
    public string? SchoolYearError
    {
        get => _schoolYearError;
        private set => SetProperty(ref _schoolYearError, value);
    }

    private string _footerText = string.Empty;
    public string FooterText { get => _footerText; set => SetTracked(ref _footerText, value); }

    private void SetTracked<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name))
        {
            MarkDirty();
        }
    }

    /// <summary>Shell activation: loads the stored identity (C1 — the page used to open empty).</summary>
    public Task ActivateAsync(CancellationToken ct = default) => LoadAsync(ct);

    /// <summary>
    /// Fail closed when the composition root builds the page before login (as the
    /// container smoke test does); an unauthenticated actor can never write.
    /// </summary>
    private static bool IsWriteAllowed(IActorProvider actor)
    {
        try
        {
            return AccessPolicy.IsAllowed(actor.Current, Capability.SchoolSettingsWrite);
        }
        catch (AuthorizationException)
        {
            return false;
        }
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        using IDisposable busy = BeginBusy();
        try
        {
            var identity = await _store.GetAsync(ct);
            Country = identity.Country;
            Ministry = identity.Ministry;
            Academy = identity.Academy;
            Directorate = identity.Directorate;
            SchoolName = identity.SchoolName;
            SchoolCode = identity.SchoolCode;
            DirectorName = identity.DirectorName;
            DirectorTitle = identity.DirectorTitle;
            City = identity.City;
            Commune = identity.Commune;
            SchoolYear = identity.SchoolYear;
            FooterText = identity.FooterText;
            MarkClean();
            IsLoaded = true;
        }
        catch (Exception ex) { ReportError(ex); }
    }

    public async Task SaveAsync(CancellationToken ct = default)
    {
        AccessPolicy.Require(_actor.Current, Capability.SchoolSettingsWrite);
        using IDisposable busy = BeginBusy();

        SchoolYearError = null;
        string validatedYear;
        try
        {
            validatedYear = StudentValidation.RequireSchoolYear(SchoolYear);
        }
        catch (StudentValidationException ex)
        {
            SchoolYearError = DescribeError(ex).Message;
            return;
        }

        try
        {
            var current = await _store.GetAsync(ct);
            await _store.SaveAsync(current with
            {
                Country = Country, Ministry = Ministry, Academy = Academy,
                Directorate = Directorate, SchoolName = SchoolName, SchoolCode = SchoolCode,
                DirectorName = DirectorName, DirectorTitle = DirectorTitle,
                City = City, Commune = Commune, SchoolYear = validatedYear, FooterText = FooterText,
            }, ct);
            if (_schoolYears is not null)
            {
                await _schoolYears.SetActiveAsync(validatedYear, ct);
            }
            _prompts.Toast("تم حفظ هوية المؤسسة");
            MarkClean();
        }
        catch (Exception ex)
        {
            ReportError(ex);
        }
    }
}
